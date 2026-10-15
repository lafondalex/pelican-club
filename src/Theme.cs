using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PellicanLock
{
    static class Theme
    {
        public static readonly Color Bg = ColorTranslator.FromHtml("#0D1C3D");
        public static readonly Color Surface = ColorTranslator.FromHtml("#162A55");
        public static readonly Color SurfaceHover = ColorTranslator.FromHtml("#1E3566");
        public static readonly Color SurfaceDown = ColorTranslator.FromHtml("#28427A");
        public static readonly Color Line = ColorTranslator.FromHtml("#2C426E");
        public static readonly Color Text = ColorTranslator.FromHtml("#F2F5FA");
        public static readonly Color Muted = ColorTranslator.FromHtml("#97A6C4");
        public static readonly Color Dim = ColorTranslator.FromHtml("#506085");
        public static readonly Color Accent = ColorTranslator.FromHtml("#F8E9D6");
        public static readonly Color AccentHover = ColorTranslator.FromHtml("#FFF5E9");
        public static readonly Color AccentDown = ColorTranslator.FromHtml("#E4D0B6");
        public static readonly Color Warn = Color.FromArgb(245, 184, 65);
        public static readonly Color Error = Color.FromArgb(255, 107, 107);

        /// <summary>Police en pixels, multipliée par l'échelle de l'écran (1.0 = 1080p).</summary>
        public static Font Font(float px, float scale, FontStyle style = FontStyle.Regular, string family = "Segoe UI")
            => new Font(family, Math.Max(6f, px * scale), style, GraphicsUnit.Pixel);

        public static float ScaleFor(Rectangle screenBounds)
            => Math.Max(0.7f, Math.Min(2.5f, screenBounds.Height / 1080f));

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>Horloge monotone en ms : insensible aux changements d'heure de Windows.</summary>
    static class Clock
    {
        public static long NowMs => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
    }

    static class Native
    {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        /// <summary>Texte net sur écrans 4K / mise à l'échelle Windows (Per-Monitor V2, repli System-aware).</summary>
        public static void EnableDpiAwareness()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch (EntryPointNotFoundException) { }
            try { SetProcessDPIAware(); } catch (EntryPointNotFoundException) { }
        }

        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);

        public static void KeepOnTop(IntPtr h)
            => SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);

        /// <summary>Reprend le focus clavier même si une autre application l'a (ex. Trackman).</summary>
        public static void ForceForeground(IntPtr h)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == h) return;
            uint fgThread = GetWindowThreadProcessId(fg, IntPtr.Zero);
            uint me = GetCurrentThreadId();
            if (fg != IntPtr.Zero && fgThread != me)
            {
                AttachThreadInput(me, fgThread, true);
                BringWindowToTop(h);
                SetForegroundWindow(h);
                AttachThreadInput(me, fgThread, false);
            }
            else
            {
                SetForegroundWindow(h);
            }
        }
    }
}
