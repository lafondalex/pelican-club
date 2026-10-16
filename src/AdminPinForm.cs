using System;
using System.Drawing;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Fenêtre « Accès administrateur » ouverte par Ctrl+Alt+Q.
    /// Le bon NIP ferme PellicanLock (pour un dépannage à distance avec AnyDesk / TeamViewer).
    /// 3 erreurs → blocage 5 min. Se referme seule après 30 s sans activité.
    /// Même look que l'ancien écran de code : cases, pavé numérique crème et bleu.
    /// </summary>
    sealed class AdminPinForm : Form
    {
        public event Action Accepted;
        public bool AllowClose;

        const int MaxFailures = 3;
        const int LockoutMs = 5 * 60 * 1000;
        const int IdleMs = 30 * 1000;

        readonly string pin;
        readonly float s;
        readonly CodeDisplay code;
        readonly Label message;
        readonly Timer timer = new Timer { Interval = 250 };
        string entry = "";
        int failures;
        long lockoutUntil, lastActivity, openedAt;

        public AdminPinForm(Screen screen, string pin)
        {
            this.pin = pin;
            s = Theme.ScaleFor(screen.Bounds);

            Text = "Accès administrateur";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Bg;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;

            float W = 400 * s;
            Size = new Size((int)(W + 80 * s), (int)(640 * s));
            Location = new Point(screen.Bounds.Left + (screen.Bounds.Width - Width) / 2,
                                 screen.Bounds.Top + (screen.Bounds.Height - Height) / 2);
            float x = 40 * s, y = 28 * s;

            AddLabel("ACCÈS ADMINISTRATEUR", 15, FontStyle.Bold, Theme.Accent, new RectangleF(0, y, Width, 26 * s));
            AddLabel("Entrez le NIP pour fermer PellicanLock", 17, FontStyle.Regular, Theme.Muted,
                new RectangleF(0, y + 30 * s, Width, 28 * s));

            code = new CodeDisplay(s)
            {
                Slots = Math.Max(4, pin.Length),
                Mask = true,
                Bounds = Rectangle.Round(new RectangleF(x - 20 * s, y + 72 * s, W + 40 * s, 76 * s))
            };
            Controls.Add(code);

            message = AddLabel("", 16, FontStyle.Regular, Theme.Muted, new RectangleF(0, y + 156 * s, Width, 28 * s));

            string[] labels = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "⌫", "0", "OK" };
            float bw = 120 * s, bh = 72 * s, gx = 20 * s, gy = 14 * s, ky = y + 194 * s;
            for (int i = 0; i < 12; i++)
            {
                int row = i / 3, col = i % 3;
                string t = labels[i];
                var b = new RoundButton
                {
                    Text = t,
                    Radius = 16 * s,
                    Font = Theme.Font(t == "OK" ? 26 : 32, s, FontStyle.Regular, "Segoe UI Semibold"),
                    Bounds = Rectangle.Round(new RectangleF(x + col * (bw + gx), ky + row * (bh + gy), bw, bh))
                };
                if (t == "OK")
                {
                    b.Fill = Theme.Accent; b.FillHover = Theme.AccentHover; b.FillDown = Theme.AccentDown;
                    b.ForeColor = Theme.Bg;
                    b.Click += (o, e) => Submit();
                }
                else if (t == "⌫") { b.ForeColor = Theme.Muted; b.Click += (o, e) => Backspace(); }
                else { char d = t[0]; b.Click += (o, e) => Press(d); }
                Controls.Add(b);
            }

            // Écran tactile : pas de touche Échap, donc « Annuler » se touche aussi.
            var cancel = AddLabel("Annuler", 16, FontStyle.Regular, Theme.Muted,
                new RectangleF(Width / 2f - 90 * s, Height - 52 * s, 180 * s, 40 * s));
            cancel.Cursor = Cursors.Hand;
            cancel.Click += (o, e) => Cancel();

            timer.Tick += (o, e) => TickTimer();
        }

        Label AddLabel(string text, float px, FontStyle style, Color color, RectangleF r)
        {
            // Reste à l'intérieur de la bordure : un Label peint son fond et couperait le contour.
            float m = 8 * s;
            r = RectangleF.Intersect(r, new RectangleF(m, m, Width - 2 * m, Height - 2 * m));
            var l = new Label
            {
                Text = text, Font = Theme.Font(px, s, style), ForeColor = color, BackColor = Theme.Bg,
                TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, UseMnemonic = false,
                Bounds = Rectangle.Round(r)
            };
            Controls.Add(l);
            return l;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (var path = Theme.Rounded(new RectangleF(0, 0, Width, Height), 24 * s))
                Region = new Region(path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            // Contour entièrement à l'intérieur de la Region arrondie (sinon les coins sont rognés).
            float pw = Math.Max(2f, 2 * s), i = pw / 2f + 1;
            using (var pen = new Pen(Theme.Accent, pw))
            using (var path = Theme.Rounded(new RectangleF(i, i, Width - 1 - 2 * i, Height - 1 - 2 * i), 24 * s - i))
                e.Graphics.DrawPath(pen, path);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            // Toucher l'écran derrière ferme la fenêtre ; sinon elle reviendrait au premier plan à chaque seconde.
            // Petit délai : l'ouverture elle-même peut faire passer le focus brièvement ailleurs.
            if (Visible && Clock.NowMs - openedAt > 500) Cancel();
            base.OnDeactivate(e);
        }

        /// <summary>Ouvre la fenêtre (vide) par-dessus tout.</summary>
        public void Open()
        {
            entry = "";
            code.SetValue("");
            code.SetError(false);
            SetMessage(Locked ? LockoutText() : "", Locked ? Theme.Error : Theme.Muted);
            lastActivity = openedAt = Clock.NowMs;
            Show();
            Native.KeepOnTop(Handle);
            Native.ForceForeground(Handle);
            timer.Start();
        }

        public void Cancel()
        {
            timer.Stop();
            entry = "";
            code.SetValue("");
            Hide();
        }

        bool Locked => lockoutUntil != 0 && Clock.NowMs < lockoutUntil;

        string LockoutText()
        {
            long secs = Math.Max(1, (lockoutUntil - Clock.NowMs + 999) / 1000);
            return $"Trop d'essais. Réessayez dans {secs / 60}:{secs % 60:00}.";
        }

        void SetMessage(string text, Color color)
        {
            if (message.Text != text) message.Text = text;
            message.ForeColor = color;
        }

        void Press(char d)
        {
            lastActivity = Clock.NowMs;
            if (Locked || entry.Length >= code.Slots) return;
            if (code.HasError) { code.SetError(false); SetMessage("", Theme.Muted); }
            entry += d;
            code.SetValue(entry);
        }

        void Backspace()
        {
            lastActivity = Clock.NowMs;
            if (entry.Length == 0) return;
            entry = entry.Substring(0, entry.Length - 1);
            code.SetValue(entry);
        }

        void Submit()
        {
            lastActivity = Clock.NowMs;
            if (Locked || entry.Length == 0) return;
            if (FixedTimeEquals(entry, pin))
            {
                failures = 0;
                Cancel();
                Accepted?.Invoke();
                return;
            }
            entry = "";
            code.SetValue("");
            code.SetError(true);
            if (++failures >= MaxFailures)
            {
                failures = 0;
                lockoutUntil = Clock.NowMs + LockoutMs;
                SetMessage(LockoutText(), Theme.Error);
            }
            else
            {
                int left = MaxFailures - failures;
                SetMessage($"NIP invalide. {left} essai{(left > 1 ? "s" : "")} restant{(left > 1 ? "s" : "")}.", Theme.Error);
            }
        }

        static bool FixedTimeEquals(string a, string b)
        {
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        void TickTimer()
        {
            if (Clock.NowMs - lastActivity > IdleMs) { Cancel(); return; }
            if (Locked) SetMessage(LockoutText(), Theme.Error);
            else if (lockoutUntil != 0) { lockoutUntil = 0; SetMessage("Vous pouvez réessayer.", Theme.Muted); }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            char c = e.KeyChar;
            if (c >= '0' && c <= '9') Press(c);
            else if (c == '\b') Backspace();
            else if (c == '\r') Submit();
            else if (c == (char)27) Cancel();
            e.Handled = true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Cancel(); }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
