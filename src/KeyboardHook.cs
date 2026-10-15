using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PellicanLock
{
    /// <summary>
    /// Hook clavier bas niveau (global).
    /// - Toujours actif : raccourcis de test Ctrl+Alt+Q (quitter, désactivable avec allow-quit=0) et Ctrl+Alt+Maj+D (relire l'horaire / relancer la démo).
    /// - Pendant le verrouillage : bloque Windows, Alt+Tab, Alt+F4, Alt+Échap, Ctrl+Échap, Ctrl+Maj+Échap, menu contextuel.
    /// Ctrl+Alt+Suppr ne peut PAS être bloqué par une application (géré par stratégie de groupe en production).
    /// </summary>
    sealed class KeyboardHook : IDisposable
    {
        delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
        const uint LLKHF_ALTDOWN = 0x20;

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc cb, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        readonly LowLevelKeyboardProc proc; // garder une référence, sinon le GC le ramasse
        readonly Control invoker;
        IntPtr hook;

        public Func<bool> ShouldBlock;
        public event Action RefreshHotkey;
        public event Action QuitHotkey;

        public KeyboardHook(Control invoker)
        {
            this.invoker = invoker;
            proc = Callback;
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var key = (Keys)k.vkCode;
                bool keyDown = wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN;
                bool ctrl = Down(0x11);
                bool alt = (k.flags & LLKHF_ALTDOWN) != 0 || Down(0x12);
                bool shift = Down(0x10);

                if (ctrl && alt && key == Keys.Q)                 // Ctrl+Alt+Q : quitter (tests)
                {
                    if (keyDown) Raise(QuitHotkey);
                    return (IntPtr)1;
                }
                if (ctrl && alt && shift && key == Keys.D)        // Ctrl+Alt+Maj+D : relire l'horaire / relancer la démo
                {
                    if (keyDown) Raise(RefreshHotkey);
                    return (IntPtr)1;
                }

                if (ShouldBlock != null && ShouldBlock() && IsBlocked(key, ctrl, alt))
                    return (IntPtr)1;
            }
            return CallNextHookEx(hook, nCode, wParam, lParam);
        }

        static bool IsBlocked(Keys key, bool ctrl, bool alt)
        {
            switch (key)
            {
                case Keys.LWin:
                case Keys.RWin:
                case Keys.Apps:
                    return true;
                case Keys.Tab:
                case Keys.F4:
                case Keys.Space:
                    return alt;
                case Keys.Escape:
                    return alt || ctrl;
                default:
                    return false;
            }
        }

        void Raise(Action a)
        {
            if (a == null || !invoker.IsHandleCreated) return;
            invoker.BeginInvoke(a); // sortir du hook rapidement
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }
}
