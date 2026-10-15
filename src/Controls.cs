using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>Bouton arrondi peint à la main, non focusable (les touches vont au formulaire).</summary>
    sealed class RoundButton : Control
    {
        public Color Fill = Theme.Surface, FillHover = Theme.SurfaceHover, FillDown = Theme.SurfaceDown;
        public float Radius = 16;
        bool hover, down;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = !Enabled ? Theme.Surface : down ? FillDown : hover ? FillHover : Fill;
            using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            using (var b = new SolidBrush(fill))
                g.FillPath(b, path);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Theme.Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>
    /// Geste caché pour l'administration à distance sans clavier (ex. Splashtop) :
    /// 5 clics en moins de 3 secondes au même endroit.
    /// </summary>
    sealed class TapGesture
    {
        readonly long[] taps = new long[5];
        int count;
        public event Action Triggered;

        public void Tap()
        {
            long now = Clock.NowMs;
            if (count > 0 && now - taps[count - 1] > 3000) count = 0;
            taps[count++] = now;
            if (count == taps.Length)
            {
                count = 0;
                if (now - taps[0] <= 3000) Triggered?.Invoke();
            }
        }
    }

    /// <summary>Logo intégré à l'exe (ressource logo.png, crème sur transparent), centré et redimensionné proprement.</summary>
    sealed class LogoBox : Control
    {
        static Image cached;

        public static Image Logo
        {
            get
            {
                if (cached == null)
                {
                    var asm = typeof(LogoBox).Assembly;
                    using (var st = asm.GetManifestResourceStream("PellicanLock.logo.png"))
                        if (st != null) cached = new Bitmap(st);
                }
                return cached;
            }
        }

        public LogoBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var img = Logo;
            if (img == null) return;
            float k = Math.Min((float)Width / img.Width, (float)Height / img.Height);
            float w = img.Width * k, h = img.Height * k;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, (Width - w) / 2f, (Height - h) / 2f, w, h);
        }
    }

    /// <summary>Cases du code, avec animation de secousse en cas d'erreur.</summary>
    sealed class CodeDisplay : Control
    {
        readonly float s;
        readonly Font digitFont;
        readonly Timer shake = new Timer { Interval = 16 };
        int frame;
        string value = "";
        bool error;
        public int Slots = 4;
        public bool Mask;          // affiche « • » au lieu des chiffres (NIP)

        public CodeDisplay(float scale)
        {
            s = scale;
            digitFont = Theme.Font(42, s, FontStyle.Regular, "Segoe UI Semibold");
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            shake.Tick += (o, e) => { if (++frame > 24) { shake.Stop(); frame = 0; } Invalidate(); };
        }

        public bool HasError => error;
        public void SetValue(string v) { value = v ?? ""; Invalidate(); }
        public void SetError(bool on)
        {
            error = on;
            if (on) { frame = 0; shake.Start(); }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float gap = 14 * s;
            float w = Math.Min(76 * s, (Width - gap * (Slots - 1)) / Slots);
            float h = Height - 4;
            float total = w * Slots + gap * (Slots - 1);
            float x0 = (Width - total) / 2f;
            if (shake.Enabled) x0 += (float)(Math.Sin(frame * 0.9) * 12 * s * (1 - frame / 24.0));

            using (var pen = new Pen(Theme.Line, Math.Max(1.5f, 2 * s)))
            using (var fill = new SolidBrush(Theme.Surface))
            {
                for (int i = 0; i < Slots; i++)
                {
                    var r = new RectangleF(x0 + i * (w + gap), 2, w, h);
                    using (var path = Theme.Rounded(r, 14 * s))
                    {
                        g.FillPath(fill, path);
                        pen.Color = error ? Theme.Error
                                  : i < value.Length ? Theme.Accent
                                  : i == value.Length ? Theme.Muted
                                  : Theme.Line;
                        g.DrawPath(pen, path);
                    }
                    if (i < value.Length)
                        TextRenderer.DrawText(g, Mask ? "•" : value[i].ToString(), digitFont, Rectangle.Round(r), Theme.Text,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { shake.Dispose(); digitFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
