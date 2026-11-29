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

        static void Parsing()
        {
            Keys chord;
            Check(SettingsDialog.TryShortcut("Ctrl+Alt+Q", out chord) && chord == (Keys.Control | Keys.Alt | Keys.Q), "Default shortcut parsing");
            Check(SettingsDialog.TryShortcut("ctrl + alt + 3", out chord) && chord == (Keys.Control | Keys.Alt | Keys.D3), "Case, spacing and digit shortcut");
            Check(SettingsDialog.TryShortcut("", out chord) && chord == Keys.None, "Disabled shortcut");
            Check(SettingsDialog.TryShortcut("F24", out chord) && chord == Keys.F24, "Function key shortcut");
            foreach (string invalid in new[] { "Ctrl+Ctrl+F2", "Ctrl+", "Ctrl+Shift", "LWin", "Ctrl+not-a-key", "1,2" })
                Check(!SettingsDialog.TryShortcut(invalid, out chord), "Reject invalid shortcut " + invalid);

            Rectangle crop;
            Check(RunnerSettings.TryCrop("", out crop) && crop.IsEmpty, "Whole display crop");
            Check(RunnerSettings.TryCrop("10, 20, 300, 400", out crop) && crop == new Rectangle(10, 20, 300, 400), "Crop parsing");
            Check(RunnerSettings.CropFits(crop, new Size(310, 420)), "Crop boundary fits");
            Check(!RunnerSettings.CropFits(crop, new Size(309, 420)), "Crop outside display");
            Check(!RunnerSettings.CropFits(new Rectangle(Int32.MaxValue, 0, Int32.MaxValue, 1), new Size(1920, 1080)), "Crop addition cannot overflow");
            foreach (string invalid in new[] { "0,0,0,10", "-1,0,10,10", "1,2,3", "0,0,2147483648,1", "x,0,10,10" })
                Check(!RunnerSettings.TryCrop(invalid, out crop), "Reject invalid crop " + invalid);
        }

        static void SessionSettings()
        {
            var settings = new RunnerSettings();
            Check(settings.MaxFrames == 8 && settings.OpacityPercent == 100 && settings.Crop.IsEmpty && settings.DisplayName == "", "Fresh settings defaults");
            Keys[] defaults = { Keys.Q, Keys.W, Keys.E, Keys.A, Keys.S, Keys.D, Keys.Z };
            for (int i = 0; i < defaults.Length; i++)
                Check(settings.Bindings[RunnerSettings.Actions[i]] == (Keys.Control | Keys.Alt | defaults[i]), "Default shortcut " + RunnerSettings.Actions[i]);
            Check(settings.Bindings["purge"] == Keys.None, "Removal starts disabled");
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            using (var dialog = new SettingsDialog(settings))
            {
                ((TrackBar)typeof(SettingsDialog).GetField("opacity", fields).GetValue(dialog)).Value = 37;
                Check(settings.OpacityPercent == 100, "Editing leaves current settings untouched");
                dialog.DialogResult = DialogResult.Cancel;
            }
            Check(settings.OpacityPercent == 100, "Cancel leaves current settings untouched");
            using (var dialog = new SettingsDialog(settings))
            {
                ((TrackBar)typeof(SettingsDialog).GetField("opacity", fields).GetValue(dialog)).Value = 37;
                var shortcuts = (Dictionary<string, TextBox>)typeof(SettingsDialog).GetField("shortcuts", fields).GetValue(dialog);
                shortcuts["capture"].Text = "Alt+F24";
                shortcuts["purge"].Text = "Ctrl+Alt+Shift+X";
                typeof(SettingsDialog).GetMethod("AcceptSettings", fields).Invoke(dialog, null);
                Check(dialog.DialogResult == DialogResult.OK && settings.OpacityPercent == 37, "OK applies current run opacity");
                Check(settings.Bindings["capture"] == (Keys.Alt | Keys.F24) && settings.Bindings["purge"] == (Keys.Control | Keys.Alt | Keys.Shift | Keys.X), "OK applies current run shortcuts");
            }
            var nextRun = new RunnerSettings();
            Check(nextRun.OpacityPercent == 100 && nextRun.Bindings["capture"] == (Keys.Control | Keys.Alt | Keys.Q), "Next run restores defaults");
            Check(nextRun.Bindings["purge"] == Keys.None, "Next run leaves Ghost Protocol unassigned");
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
            var bindings = new Dictionary<string, Keys>(new RunnerSettings().Bindings);
            bindings["purge"] = Keys.Control | Keys.Alt | Keys.Shift | Keys.X;
            var hotkeys = new GlobalHotkeys(delegate { });
            using (hotkeys)
            {
                string failure = hotkeys.Register(bindings);
                Check(failure.Length == 0, "Default and suggested uninstall shortcut registration: " + failure);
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
                indicator.ApplyOpacity(37);
                Check(Math.Abs(indicator.Opacity - .37) < .0001, "Overlay opacity applies");
                indicator.CycleMode();
                Check(!indicator.Visible, "Hidden overlay is invisible");
                indicator.CycleMode();
                Check(indicator.Visible && indicator.Size == new Size(3, 3), "Dot overlay is three pixels square");
                Check(indicator.Location == dot, "Dot keeps its Full overlay position");
                indicator.CycleMode();
                Check(indicator.Visible && indicator.Width > 3, "Visibility cycle returns to Full");
                var rows = new string[128];
                for (int i = 0; i < rows.Length; i++) rows[i] = i % 2 == 0 ? "L" : "R";
                indicator.ApplyOpacity(100);
                indicator.Render("Qwed", "answer", String.Join(", ", rows));
                Check(indicator.Height > 40, "Long Table answer wraps across lines");
                using (var bitmap = new Bitmap(indicator.Width, indicator.Height))
                {
                    indicator.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "overlay-preview.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        [STAThread]
        public static int Main()
        {
            Parsing();
            SessionSettings();
            RegisterOnly();
            HotkeyReleases();
            Overlay();
            Console.WriteLine("Desktop defaults, parsing, session settings, hotkeys and overlay checks passed (" + checks + " assertions).");
            return 0;
        }
    }
}
