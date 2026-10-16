using System;
using System.Drawing;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Écran plein écran affiché quand la baie est libre (pas de réservation en cours).
    /// Rien à saisir : la baie se déverrouille seule à l'heure d'une réservation.
    /// </summary>
    sealed class LockForm : Form
    {
        public bool AllowClose;
        public readonly TapGesture AdminTap = new TapGesture();   // 5 clics rapides sur l'horloge
        public event Action AdminRequested;                       // petit cadenas en bas à droite (écrans tactiles)

        readonly float s;
        readonly Label clock, status, detail, network;

        public LockForm(Config cfg, Screen screen)
        {
            s = Theme.ScaleFor(screen.Bounds);

            Text = "Le Pelican Club";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen.Bounds;
            BackColor = Theme.Bg;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;

            // Même mise en page que la version avec code (logo, baie, ligne d'info), sans le pavé.
            var size = screen.Bounds.Size;
            float logoH = 170 * s;
            float W = 400 * s, H = 300 * s + logoH;
            float x = (size.Width - W) / 2f;
            float y = (size.Height - H) / 2f - 30 * s;

            Controls.Add(new LogoBox
            {
                Bounds = Rectangle.Round(new RectangleF(x - 60 * s, y, W + 120 * s, logoH - 12 * s))
            });
            y += logoH - 30 * s; // le reste du contenu commence sous le logo
            AddLabel(cfg.StationLabel, 54, FontStyle.Regular, "Segoe UI Semibold", Theme.Text,
                new RectangleF(x - 200 * s, y + 30 * s, W + 400 * s, 72 * s));
            status = AddLabel("", 19, FontStyle.Regular, "Segoe UI", Theme.Muted,
                new RectangleF(x - 200 * s, y + 104 * s, W + 400 * s, 32 * s));
            detail = AddLabel("", 17, FontStyle.Regular, "Segoe UI", Theme.Muted,
                new RectangleF(x - 200 * s, y + 152 * s, W + 400 * s, 32 * s));

            clock = AddLabel(DateTime.Now.ToString("HH:mm"), 46, FontStyle.Regular, "Segoe UI Light", Theme.Text,
                new RectangleF(size.Width - 340 * s, 28 * s, 300 * s, 64 * s), ContentAlignment.MiddleRight);
            clock.Click += (o, e) => AdminTap.Tap();

            network = AddLabel("", 15, FontStyle.Regular, "Segoe UI", Theme.Warn,
                new RectangleF(40 * s, 40 * s, size.Width / 2f, 30 * s), ContentAlignment.MiddleLeft);

            string footer = "Besoin d'aide ? Communiquez avec nous au 819-679-8030";
            if (cfg.Demo)
                footer += "\nDÉMO  ·  Ctrl+Alt+Maj+D : relancer la démo  ·  Ctrl+Alt+Q : quitter";
            AddLabel(footer, 15, FontStyle.Regular, "Segoe UI", Theme.Muted,
                new RectangleF(0, size.Height - 96 * s, size.Width, 72 * s));

            // Cadenas discret pour ouvrir le pavé du NIP sans clavier. Zone tactile plus grande que l'icône.
            if (cfg.Demo || cfg.AllowQuit || cfg.AdminPin.Length > 0)
            {
                var admin = AddLabel("\uE72E", 22, FontStyle.Regular, "Segoe MDL2 Assets", Theme.Dim,
                    new RectangleF(size.Width - 104 * s, size.Height - 104 * s, 80 * s, 80 * s));
                admin.Cursor = Cursors.Hand;
                admin.Click += (o, e) => AdminRequested?.Invoke();
                admin.BringToFront();   // par-dessus la ligne du bas, qui couvre toute la largeur
            }
        }

        Label AddLabel(string text, float px, FontStyle style, string family, Color color, RectangleF r,
                       ContentAlignment align = ContentAlignment.MiddleCenter)
        {
            var l = new Label
            {
                Text = text,
                Font = Theme.Font(px, s, style, family),
                ForeColor = color,
                BackColor = Theme.Bg,
                TextAlign = align,
                AutoSize = false,
                UseMnemonic = false,
                Bounds = Rectangle.Round(r)
            };
            Controls.Add(l);
            return l;
        }

        static void Set(Label l, string text, Color color)
        {
            if (l.Text != text) l.Text = text;
            if (l.ForeColor != color) l.ForeColor = color;
        }

        /// <summary>Ligne sous le nom de la baie (comme « Entrez votre code… » avant), et message en dessous.</summary>
        public void SetStatus(string main, string sub, Color subColor)
        {
            Set(status, main, Theme.Muted);
            Set(detail, sub ?? "", subColor);
        }

        public void SetNetwork(string text) => Set(network, text ?? "", Theme.Warn);

        public void TickClock() => Set(clock, DateTime.Now.ToString("HH:mm"), Theme.Text);

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Bloque Alt+F4 et toute fermeture utilisateur ; on laisse passer l'arrêt de Windows.
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }

    /// <summary>Écrans secondaires (ex. projecteur) : logo pendant le verrouillage.</summary>
    sealed class BlankForm : Form
    {
        public bool AllowClose;

        public BlankForm(Config cfg, Screen screen)
        {
            float s = Theme.ScaleFor(screen.Bounds);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen.Bounds;
            BackColor = Theme.Bg;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;

            var size = screen.Bounds.Size;
            float logoH = 300 * s;
            float top = (size.Height - logoH - 130 * s) / 2f;
            Controls.Add(new LogoBox
            {
                Bounds = Rectangle.Round(new RectangleF(0, top, size.Width, logoH))
            });
            Controls.Add(new Label
            {
                Text = cfg.StationLabel,
                Font = Theme.Font(30, s, FontStyle.Regular, "Segoe UI Light"),
                ForeColor = Theme.Muted,
                BackColor = Theme.Bg,
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false,
                Bounds = Rectangle.Round(new RectangleF(0, top + logoH + 20 * s, size.Width, 110 * s))
            });
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
