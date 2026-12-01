using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Qwed.Tests
{
    static class DesktopChecks
    {
        static int checks;

        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }

        static void FixedBindings()
        {
            var production = GlobalHotkeys.DefaultBindings(true);
            Check(production.Count == 9 && !production.ContainsKey("settings"), "Fixed shortcuts include no settings action");
            Check(production["purge"] == (Keys.Control | Keys.Alt | Keys.Shift | Keys.X), "Ghost Protocol is permanently bound");
            Check(production["exit"] == (Keys.Control | Keys.Alt | Keys.Shift | Keys.K), "Non-destructive exit has its own fixed shortcut");
            Check(!GlobalHotkeys.DefaultBindings(false).ContainsKey("purge"), "An unbundled runner has no destructive shortcut");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MouseInput { public int x, y; public uint data, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct KeyboardInput { public ushort key, scan; public uint flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputData
        {
            [FieldOffset(0)] public MouseInput mouse;
            [FieldOffset(0)] public KeyboardInput keyboard;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint type; public InputData data; }
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        static void Key(bool up)
        {
            var input = new Input { type = 1, data = new InputData { keyboard = new KeyboardInput { key = (ushort)Keys.F24, flags = up ? 2u : 0u } } };
            if (SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Input))) != 1)
                throw new Exception("SendInput failed: " + Marshal.GetLastWin32Error());
        }

        static void Pump(int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(2); } while (watch.ElapsedMilliseconds < milliseconds);
        }

        static void HotkeyReleases()
        {
            Check(GetAsyncKeyState((int)Keys.F24) >= 0, "F24 must be released before isolated hotkey check");
            int fired = 0;
            using (var hotkeys = new GlobalHotkeys(delegate(string action) { if (action == "capture") fired++; }))
            {
                string failure = hotkeys.Register(new Dictionary<string, Keys> { { "capture", Keys.F24 } });
                Check(failure.Length == 0, "Isolated F24 registration: " + failure);
                try
                {
                    Key(false);
                    Pump(40);
                    Check(fired == 0, "Shortcut waits for release");
                    Key(true);
                    var first = Stopwatch.StartNew();
                    while (fired == 0 && first.ElapsedMilliseconds < 1000) Pump(5);
                    Check(fired == 1, "One action after release");
                    Key(false);
                    Pump(20);
                    Key(true);
                    Pump(120);
                    Check(fired == 2, "Distinct releases within 200 ms both fire");
                    Pump(50);
                    Check(fired == 2, "Release is not repeated");
                }
                finally { Key(true); }
            }
        }

        static void RegisterOnly()
        {
            var bindings = GlobalHotkeys.DefaultBindings(true);
            var hotkeys = new GlobalHotkeys(delegate { });
            using (hotkeys)
            {
                string failure = hotkeys.Register(bindings);
                Check(failure.Length == 0, "Fixed shortcut registration: " + failure);
                Check(hotkeys.IsRegistered("purge"), "Ghost shortcut is registered on this desktop");
                using (var other = new GlobalHotkeys(delegate { }))
                {
                    Check(other.Register(new Dictionary<string, Keys> { { "purge", bindings["purge"] } }).Length != 0, "Occupied Ghost shortcut reports a conflict");
                    Check(!other.IsRegistered("purge"), "Occupied Ghost shortcut is not reported as registered");
                }
            }
            Check(hotkeys.Handle == IntPtr.Zero, "Registration check disposes its native window");
        }

        static void Overlay()
        {
            using (var indicator = new Indicator())
            {
                indicator.Render("Qwed", "answer", "2");
                indicator.RefreshVisibility();
                Check(indicator.Visible, "Full overlay is visible");
                Point dot = new Point(indicator.Right - 3, indicator.Top);
                long style = GetWindowLongPtr(indicator.Handle, -20).ToInt64();
                Check((style & 0x08000020) == 0x08000020, "Overlay does not activate and passes clicks through");
                Check(indicator.Opacity == 1, "Overlay uses the fixed opacity");
                indicator.CycleMode();
                Check(!indicator.Visible, "Hidden overlay is invisible");
                indicator.CycleMode();
                Check(indicator.Visible && indicator.Size == new Size(3, 3), "Dot overlay is three pixels square");
                Check(indicator.Location == dot, "Dot keeps its Full overlay position");
                indicator.CycleMode();
                Check(indicator.Visible && indicator.Width > 3, "Visibility cycle returns to Full");
                var rows = new string[128];
                for (int i = 0; i < rows.Length; i++) rows[i] = i % 2 == 0 ? "L" : "R";
                indicator.Render("Qwed", "answer", String.Join(", ", rows));
                Check(indicator.Height > 40, "Long Table answer wraps across lines");
                using (var bitmap = new Bitmap(indicator.Width, indicator.Height))
                {
                    indicator.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    Check(bitmap.GetPixel(0, 0).ToArgb() == Color.FromArgb(20, 20, 20).ToArgb(), "Light answer text has a dark backing");
                    for (int i = 0; i < 4; i++) indicator.CycleShade();
                    indicator.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    Check(bitmap.GetPixel(0, 0).ToArgb() == Color.WhiteSmoke.ToArgb(), "Dark answer text has a light backing");
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "overlay-preview.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        [STAThread]
        public static int Main()
        {
            FixedBindings();
            RegisterOnly();
            HotkeyReleases();
            Overlay();
            Console.WriteLine("Desktop fixed hotkeys and overlay checks passed (" + checks + " assertions).");
            return 0;
        }
    }
}
