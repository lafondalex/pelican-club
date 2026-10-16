using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Verrouille / déverrouille la baie selon l'horaire des réservations.
    /// - Réservation en cours → déverrouillé, compte à rebours avec le prénom du client.
    /// - Deux réservations qui se suivent (écart ≤ ChainGapSeconds) → pas de verrouillage entre les deux.
    /// - Sinon → écran verrouillé avec la prochaine réservation.
    /// Trackman n'est jamais fermé : il reste ouvert derrière l'écran.
    /// </summary>
    sealed class SessionController : ApplicationContext
    {
        readonly Config cfg;
        readonly Schedule schedule;
        readonly LockForm main;
        readonly List<BlankForm> blanks = new List<BlankForm>();
        readonly OverlayForm overlay;
        readonly WelcomeForm welcome;
        readonly AdminPinForm adminPin;      // null si aucun NIP configuré
        readonly KeyboardHook hook;
        readonly Timer timer = new Timer { Interval = 250 };

        bool locked;
        string currentId;            // réservation affichée en ce moment (null = verrouillé)
        long welcomeUntil;           // ms (horloge monotone)
        long thanksUntil;
        long lastEnforce;

        public SessionController(Config cfg)
        {
            this.cfg = cfg;
            schedule = new Schedule(cfg);
            var primary = Screen.PrimaryScreen;

            main = new LockForm(cfg, primary);
            foreach (var sc in Screen.AllScreens)
                if (!sc.Primary) blanks.Add(new BlankForm(cfg, sc));
            overlay = new OverlayForm(primary, cfg.WarnSeconds);
            welcome = new WelcomeForm(primary);

            var unused = main.Handle;  // le hook a besoin du handle
            hook = new KeyboardHook(main) { ShouldBlock = () => locked };
            hook.RefreshHotkey += schedule.RefreshNow;
            if (cfg.AdminPin.Length > 0)
            {
                adminPin = new AdminPinForm(primary, cfg.AdminPin);
                adminPin.Accepted += Quit;
            }
            hook.QuitHotkey += OnQuitHotkey;
            // Sans clavier (ex. Splashtop) : 5 clics rapides sur l'horloge ou sur le compte à rebours.
            main.AdminTap.Triggered += OnQuitHotkey;
            main.AdminRequested += OnQuitHotkey;   // écran tactile : cadenas en bas à droite
            overlay.AdminTap.Triggered += OnQuitHotkey;

            timer.Tick += (o, e) => Tick();
            Lock();
            schedule.Start();
            timer.Start();
        }

        // ---------- Boucle principale ----------

        void Tick()
        {
            long mono = Clock.NowMs;
            double now = schedule.Now;
            bool preparing = false;
            Booking active = cfg.IsConfigured
                ? FindActive(schedule.Snapshot(), now,
                             cfg.ChainGapSeconds, currentId != null, cfg.PrepSeconds, out preparing) : null;

            if (active != null)
            {
                if (locked) Unlock();
                if (active.Id != currentId)
                {
                    currentId = active.Id;
                    ShowWelcome(active);
                }
                if (preparing)
                    overlay.SetPreparation(TimeSpan.FromSeconds(active.StartTs - now));
                else
                    overlay.SetRemaining(TimeSpan.FromSeconds(active.EndTs - now));
                if (mono - lastEnforce > 1000) { lastEnforce = mono; Native.KeepOnTop(overlay.Handle); }
            }
            else
            {
                if (!locked)
                {
                    Lock();
                    thanksUntil = mono + 30000;
                }
                UpdateLockScreen(now, mono);
                Enforce(false);
            }

            if (welcome.Visible && mono > welcomeUntil) welcome.Hide();
        }

        /// <summary>
        /// Réservation en cours. Pendant un court écart entre deux réservations qui se suivent,
        /// on considère que la suivante a déjà commencé (pas de verrouillage entre les deux).
        /// </summary>
        internal static Booking FindActive(List<Booking> list, double now, int chainGap, bool unlocked)
        {
            bool prep;
            return FindActive(list, now, chainGap, unlocked, 0, out prep);
        }

        /// <param name="prepSeconds">Déverrouillage anticipé (période de préparation) avant une réservation,
        /// seulement si aucune autre réservation n'occupe la baie pendant cette période.</param>
        /// <param name="preparing">true si on est dans la période de préparation (avant l'heure de début).</param>
        internal static Booking FindActive(List<Booking> list, double now, int chainGap, bool unlocked,
                                           int prepSeconds, out bool preparing)
        {
            preparing = false;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b.StartTs <= now && now < b.EndTs) return b;
                if (now < b.StartTs && i > 0)
                {
                    var prev = list[i - 1];
                    bool chained = b.StartTs - prev.EndTs <= chainGap;
                    if (chained && prev.EndTs <= now && unlocked) return b;
                }
            }
            if (prepSeconds <= 0) return null;
            foreach (var b in list)
            {
                if (now >= b.StartTs || now < b.StartTs - prepSeconds) continue;
                bool occupied = list.Exists(o => o != b && o.StartTs < b.StartTs && o.EndTs > b.StartTs - prepSeconds);
                if (occupied) continue;
                preparing = true;
                return b;
            }
            return null;
        }

        void UpdateLockScreen(double now, long mono)
        {
            main.TickClock();

            if (!cfg.IsConfigured)
            {
                main.SetStatus("Configuration manquante", "Voir PellicanLock.ini (station, api, key)", Theme.Warn);
                main.SetNetwork("");
                return;
            }

            if (!schedule.HasData)
                main.SetNetwork("Connexion au serveur…");
            else if (schedule.IsStale)
                main.SetNetwork("● Hors ligne — " + (schedule.LastError ?? "serveur injoignable"));
            else
                main.SetNetwork("");

            string next = NextText(now) ?? "Baie libre — réservez via l'application Le Pelican Club ou sur lepelicanclub.com";
            string thanks = mono < thanksUntil ? "Votre session est terminée. Merci et à bientôt !" : "";
            main.SetStatus(next, thanks, Theme.Muted);
        }

        /// <summary>« Prochaine réservation à 20 h » / « … demain à 9 h 30 », ou null.</summary>
        string NextText(double now)
        {
            foreach (var b in schedule.Snapshot())
            {
                if (b.StartTs <= now) continue;
                DateTime start = DateTimeOffset.FromUnixTimeSeconds(b.StartTs).LocalDateTime;
                DateTime today = DateTimeOffset.FromUnixTimeMilliseconds((long)(now * 1000)).LocalDateTime.Date;
                string when = Heure(start);
                if (start.Date == today) return "Prochaine réservation à " + when;
                if (start.Date == today.AddDays(1)) return "Prochaine réservation demain à " + when;
                return null;
            }
            return null;
        }

        static string Heure(DateTime t) => t.Minute == 0 ? $"{t.Hour} h" : $"{t.Hour} h {t.Minute:00}";

        void ShowWelcome(Booking b)
        {
            DateTime end = DateTimeOffset.FromUnixTimeSeconds(b.EndTs).LocalDateTime;
            string title = string.IsNullOrEmpty(b.FirstName) ? "Bienvenue !" : "Bienvenue " + b.FirstName + " !";
            welcome.SetText(title, $"Bonne partie sur {cfg.StationLabel} — jusqu'à {Heure(end)}");
            welcome.Show();
            Native.KeepOnTop(welcome.Handle);
            welcomeUntil = Clock.NowMs + 6000;
        }

        /// <summary>Ctrl+Alt+Q ou 5 clics : sortie directe en démo / allow-quit=1, sinon demande du NIP administrateur.</summary>
        void OnQuitHotkey()
        {
            if (cfg.Demo || cfg.AllowQuit) { Quit(); return; }
            adminPin?.Open();
        }

        // ---------- Transitions ----------

        void Lock()
        {
            locked = true;
            currentId = null;
            overlay.Hide();
            welcome.Hide();
            foreach (var b in blanks) b.Show();
            main.Show();
            main.Activate();
            Enforce(true);
        }

        void Unlock()
        {
            locked = false;
            main.Hide();
            foreach (var b in blanks) b.Hide();
            overlay.Show();
            Native.KeepOnTop(overlay.Handle);
        }

        /// <summary>Garde l'écran de verrouillage au-dessus de tout et reprend le focus clavier.</summary>
        void Enforce(bool force)
        {
            long now = Clock.NowMs;
            if (!force && now - lastEnforce < 1000) return;
            lastEnforce = now;
            foreach (var b in blanks) Native.KeepOnTop(b.Handle);
            Native.KeepOnTop(main.Handle);
            if (adminPin != null && adminPin.Visible)
            {
                Native.KeepOnTop(adminPin.Handle);   // la fenêtre du NIP reste au-dessus de l'écran verrouillé
                Native.ForceForeground(adminPin.Handle);
                return;
            }
            Native.ForceForeground(main.Handle);
        }

        void Quit()
        {
            timer.Stop();
            schedule.Dispose();
            hook.Dispose();
            main.AllowClose = true;
            overlay.AllowClose = true;
            welcome.AllowClose = true;
            if (adminPin != null) { adminPin.AllowClose = true; adminPin.Close(); }
            foreach (var b in blanks) { b.AllowClose = true; b.Close(); }
            welcome.Close();
            overlay.Close();
            main.Close();
            ExitThread();
        }
    }
}
