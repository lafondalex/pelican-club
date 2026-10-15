using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Paramètres. Lus dans PellicanLock.ini (à côté de l'exe), puis remplacés par la ligne de commande :
    ///   PellicanLock.exe --station baie-1 --api https://…lambda-url…/ --key SECRET
    ///   PellicanLock.exe --demo        (horaire fictif pour tester sans serveur)
    /// </summary>
    sealed class Config
    {
        public string Station = "";          // identifiant du fichier, ex. « baie-1 »
        public string StationLabel = "";     // nom affiché, ex. « Baie 1 » (déduit de Station si vide)
        public string ApiUrl = "";
        public string Key = "";
        public int PollSeconds = 30;         // fréquence de lecture de l'horaire
        public int WarnSeconds = 300;        // avertissement 5 min avant la fin
        public int ChainGapSeconds = 120;
        public int PrepSeconds = 120;        // déverrouillage 2 min avant si la baie était libre (0 = désactivé)    // deux réservations séparées de ≤ 2 min ne reverrouillent pas
        public bool Demo;
        public bool AllowQuit;               // 1 = Ctrl+Alt+Q ferme l'app sans NIP (tests seulement)
        public string AdminPin = "";         // NIP administrateur (4 à 8 chiffres) demandé par Ctrl+Alt+Q
        public bool Hints = true;

        public static Config Load(string[] args)
        {
            var c = new Config();
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PellicanLock.ini");
            if (File.Exists(ini))
            {
                foreach (string raw in File.ReadAllLines(ini))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (!a.StartsWith("--")) continue;
                string name = a.Substring(2);
                bool isFlag = i + 1 >= args.Length || args[i + 1].StartsWith("--");
                values[name] = isFlag ? "1" : args[++i];
            }

            string v;
            if (values.TryGetValue("station", out v)) c.Station = v.Trim().ToLowerInvariant();
            if (values.TryGetValue("label", out v)) c.StationLabel = v.Trim();
            if (values.TryGetValue("api", out v)) c.ApiUrl = v.Trim();
            if (values.TryGetValue("key", out v)) c.Key = v.Trim();
            if (values.TryGetValue("poll", out v)) int.TryParse(v, out c.PollSeconds);
            if (values.TryGetValue("warn", out v)) int.TryParse(v, out c.WarnSeconds);
            if (values.TryGetValue("gap", out v)) int.TryParse(v, out c.ChainGapSeconds);
            if (values.TryGetValue("prep", out v)) int.TryParse(v, out c.PrepSeconds);
            if (values.TryGetValue("demo", out v)) c.Demo = v != "0";
            if (values.TryGetValue("allow-quit", out v)) c.AllowQuit = v != "0";
            if (values.TryGetValue("admin-pin", out v)) c.AdminPin = v.Trim();
            if (values.TryGetValue("no-hints", out v)) c.Hints = v == "0";
            if (values.TryGetValue("hints", out v)) c.Hints = v != "0";

            if (c.PollSeconds < 5) c.PollSeconds = 30;
            if (c.WarnSeconds < 10) c.WarnSeconds = 300;
            if (c.ChainGapSeconds < 0) c.ChainGapSeconds = 120;
            if (c.PrepSeconds < 0) c.PrepSeconds = 0;
            if (c.AdminPin.Length < 4 || c.AdminPin.Length > 8 || !IsDigits(c.AdminPin)) c.AdminPin = "";
            if (c.Demo && c.Station.Length == 0) c.Station = "baie-1";
            if (c.StationLabel.Length == 0) c.StationLabel = LabelFrom(c.Station);
            return c;
        }

        static bool IsDigits(string s)
        {
            foreach (char ch in s) if (ch < '0' || ch > '9') return false;
            return true;
        }

        /// <summary>« baie-3 » → « Baie 3 ».</summary>
        static string LabelFrom(string station)
        {
            if (string.IsNullOrEmpty(station)) return "Baie";
            string s = station.Replace('-', ' ').Replace('_', ' ');
            return CultureInfo.GetCultureInfo("fr-CA").TextInfo.ToTitleCase(s);
        }

        public bool IsConfigured => Demo || (Station.Length > 0 && ApiUrl.Length > 0 && Key.Length > 0);
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Une seule instance par PC.
            bool created;
            using (var mutex = new Mutex(true, "PellicanLock_SingleInstance", out created))
            {
                if (!created) return;
                Native.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SessionController(Config.Load(args)));
                GC.KeepAlive(mutex);
            }
        }
    }
}
