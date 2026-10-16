using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Compte à rebours dans le coin supérieur droit pendant la partie.
    /// Deux états pour ne pas déranger sur le simulateur : une barre mince collée au bord droit (réduit),
    /// et le panneau complet (ouvert). Toucher la barre ouvre le panneau, qui reste ouvert jusqu'à ce qu'on le
    /// touche de nouveau. Il s'ouvre aussi seul quelques secondes quand l'état change (début de partie,
    /// fin de la préparation…), et reste ouvert à la fin de la partie (avertissement).
    /// Ne vole jamais le focus (WS_EX_NOACTIVATE) : le client continue de jouer dans Trackman.
    /// </summary>
    sealed class OverlayForm : Form
    {
        public bool AllowClose;
        public readonly TapGesture AdminTap = new TapGesture();   // 5 clics rapides sur le compte à rebours (ou la barre)

        const int OpenMs = 8000;        // durée de l'ouverture automatique (début de partie, changement d'état)
        const int SlideMs = 220;        // durée du glissement entre la barre et le panneau

        readonly float s;
        readonly int warnSeconds;
        readonly Font labelFont, timeFont;
        readonly Rectangle panelBounds, barBounds;
        TimeSpan remaining;
        bool preparation;     // période de préparation : compte à rebours jusqu'au début de la réservation
        bool expanded = true;
        bool pinned;             // ouvert par le client : reste ouvert jusqu'à ce qu'il le referme
        long collapseAt;
        readonly Timer slide = new Timer { Interval = 15 };
        float open = 1f;         // affichage actuel : 0 = barre, 1 = panneau (glisse vers « expanded »)
        float slideFrom;
        long slideStart;

        public OverlayForm(Screen screen, int warnSeconds)
        {
            this.warnSeconds = warnSeconds;
            s = Theme.ScaleFor(screen.Bounds);
            labelFont = Theme.Font(13, s, FontStyle.Bold);
            timeFont = Theme.Font(46, s, FontStyle.Regular, "Segoe UI Semibold");

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            Opacity = 0.95;

            // Panneau et barre collés au bord droit : le doigt qui touche la barre reste sur le panneau ouvert.
            int top = screen.Bounds.Top + (int)(24 * s), h = (int)(104 * s);
            int panelW = (int)(270 * s), barW = Math.Max(6, (int)(10 * s));
            panelBounds = new Rectangle(screen.Bounds.Right - panelW, top, panelW, h);
            barBounds = new Rectangle(screen.Bounds.Right - barW, top, barW, h);
            Bounds = panelBounds;
            slide.Tick += (o, e) => SlideStep();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x80 /* WS_EX_TOOLWINDOW */ | 0x8 /* WS_EX_TOPMOST */;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateRegion();
        }

        /// <summary>Coins arrondis à gauche seulement : le côté droit touche le bord de l'écran.</summary>
        void UpdateRegion()
        {
            if (!IsHandleCreated) return;
            // Assez large pour toute largeur de fenêtre : seuls les coins de gauche sont visibles.
            float r = Lerp(barBounds.Width / 2f, 20 * s, open);
            var old = Region;
            using (var path = Theme.Rounded(new RectangleF(0, 0, panelBounds.Width + r, Height), r))
                Region = new Region(path);
            old?.Dispose();
        }

        static float Lerp(float a, float b, float t) => a + (b - a) * t;

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) Expand();   // début de partie : le panneau glisse, puis se réduit en barre
            else { pinned = false; slide.Stop(); open = expanded ? 1f : 0f; ApplyFrame(); }
        }

        /// <summary>Largeur entre la barre et le panneau selon « open », toujours collée au bord droit.</summary>
        void ApplyFrame()
        {
            int w = (int)Math.Round(Lerp(barBounds.Width, panelBounds.Width, open));
            UpdateRegion();
            Bounds = new Rectangle(panelBounds.Right - w, panelBounds.Top, w, panelBounds.Height);
            Invalidate();
        }

        void SlideStep()
        {
            float target = expanded ? 1f : 0f;
            float dur = SlideMs * Math.Abs(target - slideFrom);   // un aller-retour interrompu reste à la même vitesse
            float p = dur <= 0 ? 1f : Math.Min(1f, (Clock.NowMs - slideStart) / dur);
            float eased = 1f - (1f - p) * (1f - p) * (1f - p);   // décélère en arrivant
            open = Lerp(slideFrom, target, eased);
            ApplyFrame();
            if (p >= 1f) slide.Stop();
        }

        /// <summary>Ouverture automatique : se réduit après OpenMs, sauf si le client l'a ouvert lui-même.</summary>
        void Expand()
        {
            collapseAt = Clock.NowMs + OpenMs;
            SetExpanded(true);
        }

        void SetExpanded(bool on)
        {
            if (on == expanded) return;
            expanded = on;
            slideFrom = open;
            slideStart = Clock.NowMs;
            if (Visible) slide.Start();
            else { open = on ? 1f : 0f; ApplyFrame(); }
        }

        enum Phase { Preparation, Remaining, Warning, Critical }

        Phase CurrentPhase
        {
            get
            {
                double secs = remaining.TotalSeconds;
                if (preparation) return Phase.Preparation;
                if (secs <= Math.Max(10, warnSeconds / 3.0)) return Phase.Critical;
                return secs <= warnSeconds ? Phase.Warning : Phase.Remaining;
            }
        }

        Phase lastPhase;

        bool Warning => CurrentPhase >= Phase.Warning;

        /// <summary>
        /// Appelé à chaque tic : le panneau s'ouvre quand l'état change (préparation → temps restant, nouveau client…),
        /// reste ouvert pendant l'avertissement de fin, sinon se réduit une fois le délai passé (sauf ouvert par le client).
        /// </summary>
        void UpdateState()
        {
            Phase phase = CurrentPhase;
            if (phase != lastPhase) { lastPhase = phase; Expand(); }
            if (phase >= Phase.Warning) SetExpanded(true);
            else if (expanded && !pinned && Clock.NowMs >= collapseAt) SetExpanded(false);
        }

        public void SetPreparation(TimeSpan untilStart)
        {
            preparation = true;
            remaining = untilStart < TimeSpan.Zero ? TimeSpan.Zero : untilStart;
            UpdateState();
            Invalidate();
        }

        public void SetRemaining(TimeSpan r)
        {
            preparation = false;
            remaining = r < TimeSpan.Zero ? TimeSpan.Zero : r;
            UpdateState();
            Invalidate();
        }

        static string Format(TimeSpan r)
        {
            int total = (int)Math.Ceiling(r.TotalSeconds);
            int h = total / 3600, m = total % 3600 / 60, sec = total % 60;
            return h > 0 ? $"{h}:{m:00}:{sec:00}" : $"{m:00}:{sec:00}";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            Phase phase = CurrentPhase;
            bool critical = phase == Phase.Critical;
            bool warning = phase >= Phase.Warning;
            Color accent = critical ? Theme.Error : warning ? Theme.Warn : Theme.Accent;
            bool blinkOff = critical && DateTime.Now.Millisecond >= 500;

            // La bande colorée devient la barre en mode réduit ; le texte glisse avec le bord gauche.
            using (var b = new SolidBrush(accent))
                g.FillRectangle(b, 0, 0, Lerp(barBounds.Width, 7 * s, open), Height);
            if (open <= 0f) return;

            string caption = preparation ? "PÉRIODE DE PRÉPARATION"
                           : critical ? "DERNIÈRES SECONDES" : warning ? "BIENTÔT TERMINÉ" : "TEMPS RESTANT";
            TextRenderer.DrawText(g, caption, labelFont, new Point((int)(26 * s), (int)(14 * s)),
                warning ? accent : Theme.Muted, TextFormatFlags.NoPadding);

            TextRenderer.DrawText(g, Format(remaining), timeFont,
                new Rectangle((int)(22 * s), (int)(32 * s), (int)(220 * s), (int)(62 * s)),
                blinkOff ? Theme.Muted : (warning ? accent : Theme.Text),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            // Toucher la barre l'ouvre (et il reste ouvert), toucher le panneau le réduit
            // (sauf pendant l'avertissement de fin). Les deux occupent le même coin,
            // donc 5 touchers au même endroit comptent toujours pour l'admin.
            if (!expanded) { pinned = true; SetExpanded(true); }
            else if (!Warning) { pinned = false; SetExpanded(false); }
            AdminTap.Tap();
            base.OnMouseClick(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { slide.Dispose(); labelFont.Dispose(); timeFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Bandeau d'accueil (« Bienvenue Alexandre ») affiché quelques secondes au début
    /// d'une réservation, y compris quand un client en remplace un autre sans verrouillage.
    /// </summary>
    sealed class WelcomeForm : Form
    {
        public bool AllowClose;
        readonly float s;
        readonly Font big, small;
        string title = "", subtitle = "";

        public WelcomeForm(Screen screen)
        {
            s = Theme.ScaleFor(screen.Bounds);
            big = Theme.Font(40, s, FontStyle.Regular, "Segoe UI Semibold");
            small = Theme.Font(18, s);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            Opacity = 0.96;
            Size = new Size((int)(640 * s), (int)(170 * s));
            Location = new Point(screen.Bounds.Left + (screen.Bounds.Width - Width) / 2,
                                 screen.Bounds.Top + (int)(screen.Bounds.Height * 0.12));
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x20 /* WS_EX_TRANSPARENT : clics traversent */;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (var path = Theme.Rounded(new RectangleF(0, 0, Width, Height), 24 * s))
                Region = new Region(path);
        }

        public void SetText(string t, string sub)
        {
            title = t; subtitle = sub; Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            using (var b = new SolidBrush(Theme.Accent))
                g.FillRectangle(b, 0, Height - 6 * s, Width, 6 * s);
            TextRenderer.DrawText(g, title, big, new Rectangle(0, (int)(28 * s), Width, (int)(64 * s)), Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, subtitle, small, new Rectangle(0, (int)(98 * s), Width, (int)(36 * s)), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { big.Dispose(); small.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
