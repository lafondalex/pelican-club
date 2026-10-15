using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Petit compte à rebours dans le coin supérieur droit pendant la partie.
    /// Ne vole jamais le focus (WS_EX_NOACTIVATE) : le client continue de jouer dans Trackman.
    /// </summary>
    sealed class OverlayForm : Form
    {
        public bool AllowClose;
        public readonly TapGesture AdminTap = new TapGesture();   // 5 clics rapides sur le compte à rebours

        readonly float s;
        readonly int warnSeconds;
        readonly Font labelFont, timeFont;
        TimeSpan remaining;
        bool preparation;     // période de préparation : compte à rebours jusqu'au début de la réservation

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
            Size = new Size((int)(270 * s), (int)(104 * s));
            Location = new Point(screen.WorkingArea.Right - Width - (int)(24 * s), screen.Bounds.Top + (int)(24 * s));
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
            using (var path = Theme.Rounded(new RectangleF(0, 0, Width, Height), 20 * s))
                Region = new Region(path);
        }

        public void SetPreparation(TimeSpan untilStart)
        {
            preparation = true;
            remaining = untilStart < TimeSpan.Zero ? TimeSpan.Zero : untilStart;
            Invalidate();
        }

        public void SetRemaining(TimeSpan r)
        {
            preparation = false;
            remaining = r < TimeSpan.Zero ? TimeSpan.Zero : r;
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

            double secs = remaining.TotalSeconds;
            bool critical = !preparation && secs <= Math.Max(10, warnSeconds / 3.0);
            bool warning = !preparation && secs <= warnSeconds;
            Color accent = critical ? Theme.Error : warning ? Theme.Warn : Theme.Accent;
            bool blinkOff = critical && DateTime.Now.Millisecond >= 500;

            using (var b = new SolidBrush(accent))
                g.FillRectangle(b, 0, 0, 7 * s, Height);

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
            if (disposing) { labelFont.Dispose(); timeFont.Dispose(); }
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
