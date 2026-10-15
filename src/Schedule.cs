using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PellicanLock
{
    sealed class Booking
    {
        public string Id;
        public long StartTs;   // secondes Unix (UTC)
        public long EndTs;
        public string FirstName;
    }

    /// <summary>
    /// Horaire de la baie, lu périodiquement sur le serveur (Lambda).
    /// L'heure de référence est celle du serveur : à chaque lecture, on mémorise l'heure
    /// renvoyée par le serveur, puis on avance avec une horloge monotone. Changer l'heure
    /// de Windows ne change donc rien.
    /// </summary>
    sealed class Schedule : IDisposable
    {
        readonly Config cfg;
        readonly object gate = new object();
        readonly Stopwatch sinceSync = Stopwatch.StartNew();
        System.Threading.Timer poller;
        List<Booking> bookings = new List<Booking>();
        double serverNowAtSync;         // secondes Unix renvoyées par le serveur
        bool synced;
        DateTime lastSuccessUtc = DateTime.MinValue;
        int inFlight;

        public string LastError { get; private set; }
        public bool HasData { get { lock (gate) return synced; } }

        public Schedule(Config cfg)
        {
            this.cfg = cfg;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            if (cfg.Demo) LoadDemo();
        }

        public void Start()
        {
            if (cfg.Demo) return;
            poller = new System.Threading.Timer(_ => Poll(), null, 0, cfg.PollSeconds * 1000);
        }

        /// <summary>Relire maintenant (ex. raccourci clavier).</summary>
        public void RefreshNow()
        {
            if (cfg.Demo) { LoadDemo(); return; }
            ThreadPool.QueueUserWorkItem(_ => Poll());
        }

        /// <summary>Heure actuelle selon le serveur, en secondes Unix.</summary>
        public double Now
        {
            get
            {
                lock (gate)
                {
                    if (!synced) return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                    return serverNowAtSync + sinceSync.Elapsed.TotalSeconds;
                }
            }
        }

        public List<Booking> Snapshot()
        {
            lock (gate) return new List<Booking>(bookings);
        }

        /// <summary>Hors ligne depuis plus de 3 lectures ratées ?</summary>
        public bool IsStale =>
            !cfg.Demo && (lastSuccessUtc == DateTime.MinValue ||
                          (DateTime.UtcNow - lastSuccessUtc).TotalSeconds > cfg.PollSeconds * 3 + 5);

        void Poll()
        {
            if (Interlocked.Exchange(ref inFlight, 1) == 1) return;
            try
            {
                string url = cfg.ApiUrl + (cfg.ApiUrl.Contains("?") ? "&" : "?") +
                             "station=" + Uri.EscapeDataString(cfg.Station) +
                             "&key=" + Uri.EscapeDataString(cfg.Key);
                string json;
                using (var wc = new TimeoutWebClient { Encoding = Encoding.UTF8 })
                {
                    wc.Headers[HttpRequestHeader.CacheControl] = "no-cache";
                    json = wc.DownloadString(url);
                }
                var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
                double now = Convert.ToDouble(root["now"]);
                var list = new List<Booking>();
                foreach (var o in (IEnumerable)root["sessions"])
                {
                    var d = (Dictionary<string, object>)o;
                    list.Add(new Booking
                    {
                        Id = Convert.ToString(d["booking_id"]),
                        StartTs = Convert.ToInt64(d["start_ts"]),
                        EndTs = Convert.ToInt64(d["end_ts"]),
                        FirstName = d.ContainsKey("first_name") ? Convert.ToString(d["first_name"]) : ""
                    });
                }
                list.Sort((a, b) => a.StartTs.CompareTo(b.StartTs));
                lock (gate)
                {
                    bookings = list;
                    serverNowAtSync = now;
                    sinceSync.Restart();
                    synced = true;
                }
                lastSuccessUtc = DateTime.UtcNow;
                LastError = null;
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                LastError = resp != null && resp.StatusCode == HttpStatusCode.Forbidden
                    ? "Clé refusée par le serveur" : "Serveur injoignable";
            }
            catch (Exception)
            {
                LastError = "Réponse du serveur illisible";
            }
            finally
            {
                Interlocked.Exchange(ref inFlight, 0);
            }
        }

        /// <summary>
        /// Horaire fictif : période de préparation tout de suite (début dans 40 s), deux clients
        /// à la suite (1 min chacun), puis une réservation plus tard dans la journée.
        /// </summary>
        void LoadDemo()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lock (gate)
            {
                bookings = new List<Booking>
                {
                    new Booking { Id = "demo-1", StartTs = now + 40, EndTs = now + 100, FirstName = "Alexandre" },
                    new Booking { Id = "demo-2", StartTs = now + 100, EndTs = now + 160, FirstName = "Béatrice" },
                    new Booking { Id = "demo-3", StartTs = now + 3 * 3600, EndTs = now + 4 * 3600, FirstName = "Julien" },
                };
                serverNowAtSync = now;
                sinceSync.Restart();
                synced = true;
            }
            lastSuccessUtc = DateTime.UtcNow;
        }

        public void Dispose()
        {
            poller?.Dispose();
        }

        sealed class TimeoutWebClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                var r = base.GetWebRequest(address);
                if (r != null) r.Timeout = 10000;
                return r;
            }
        }
    }
}
