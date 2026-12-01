using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Qwed
{
    public sealed class Indicator : Form
    {
        static readonly Color[] shades = { Color.White, Color.LightGray, Color.Gray, Color.DimGray, Color.Black };
        readonly Timer ticker = new Timer { Interval = 250 };
        readonly Stopwatch elapsed = new Stopwatch();
        readonly Font overlayFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        const int TextInset = 4;
        const TextFormatFlags TextLayout = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Right;
        string selection = "", state = "idle", detail = "", paintedText = "";
        int mode, shade;

        public Indicator()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            BackColor = Color.FromArgb(1, 2, 3);
            TransparencyKey = BackColor;
            DoubleBuffered = true;
            ticker.Tick += delegate { UpdateLayout(); };
            UpdateLayout();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x80000; // No activation, tool window, click-through layered window.
                return cp;
            }
        }

        public void Render(string selection, string state, string detail)
        {
            this.selection = selection ?? "";
            this.detail = detail ?? "";
            if (state == "inference") { if (this.state != state) elapsed.Restart(); ticker.Start(); }
            else { ticker.Stop(); elapsed.Reset(); }
            this.state = state ?? "idle";
            UpdateLayout();
        }

        public void CycleShade() { shade = (shade + 1) % shades.Length; Invalidate(); }
        public void CycleMode()
        {
            if (mode != 0 || Visible) mode = (mode + 1) % 3;
            RefreshVisibility();
        }
        public void RefreshVisibility()
        {
            UpdateLayout();
            if (mode == 1) Hide(); else if (!Visible) Show();
        }

        void UpdateLayout()
        {
            Screen monitor = Screen.PrimaryScreen;
            Rectangle area = monitor.WorkingArea;
            paintedText = detail;
            if (state == "inference") paintedText = (detail.Length == 0 ? "Analyzing" : detail) + "  " + (int)elapsed.Elapsed.TotalSeconds + "s";
            if (state != "answer" && selection.Length > 0) paintedText = selection + (paintedText.Length == 0 ? "" : Environment.NewLine + paintedText);
            AccessibleName = paintedText;
            Size textSize = TextRenderer.MeasureText(paintedText, overlayFont, new Size(Math.Max(20, Math.Min(440, area.Width - 34)), Int32.MaxValue), TextLayout);
            int width = mode == 2 ? 3 : textSize.Width + 11 + 2 * TextInset;
            int height = mode == 2 ? 3 : Math.Min(Math.Max(3, textSize.Height + 2 * TextInset), Math.Max(3, area.Height - 24));
            Bounds = new Rectangle(area.Right - 12 - width, area.Top + 12, width, height);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Color dot = state == "error" ? Color.Tomato : state == "uncertain" ? Color.Gold :
                (state == "inference" || state == "capture") ? Color.DeepSkyBlue : state == "answer" ? Color.LimeGreen : Color.Silver;
            using (var brush = new SolidBrush(dot)) e.Graphics.FillRectangle(brush, ClientSize.Width - 3, 0, 3, 3);
            if (mode != 0) return;
            using (var background = new SolidBrush(shade <= 2 ? Color.FromArgb(20, 20, 20) : Color.WhiteSmoke))
                e.Graphics.FillRectangle(background, 0, 0, Math.Max(1, ClientSize.Width - 5), ClientSize.Height);
            var textBounds = new Rectangle(TextInset, TextInset, Math.Max(1, ClientSize.Width - 11 - 2 * TextInset),
                Math.Max(1, ClientSize.Height - 2 * TextInset));
            TextRenderer.DrawText(e.Graphics, paintedText, overlayFont, textBounds, shades[shade], TextLayout);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ticker.Dispose(); overlayFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public sealed class GlobalHotkeys : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr handle, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr handle, int id);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        readonly Action<string> action;
        readonly Timer timer = new Timer { Interval = 15 };
        readonly Dictionary<int, Keys> registered = new Dictionary<int, Keys>();
        readonly Dictionary<int, string> actions = new Dictionary<int, string>();
        readonly HashSet<int> pending = new HashSet<int>();
        int nextId;

        internal static Dictionary<string, Keys> DefaultBindings(bool canPurge)
        {
            const Keys common = Keys.Control | Keys.Alt;
            var bindings = new Dictionary<string, Keys> {
                { "capture", common | Keys.Q }, { "send", common | Keys.W }, { "cancel", common | Keys.E },
                { "format", common | Keys.A }, { "mode", common | Keys.S }, { "overlay", common | Keys.D },
                { "shade", common | Keys.Z }, { "exit", common | Keys.Shift | Keys.K }
            };
            if (canPurge) bindings.Add("purge", common | Keys.Shift | Keys.X);
            return bindings;
        }

        public GlobalHotkeys(Action<string> action)
        {
            this.action = action;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE keeps shortcuts independent of visible forms.
            timer.Tick += delegate { CheckReleases(); };
        }

        void Clear()
        {
            timer.Stop();
            pending.Clear();
            foreach (int id in registered.Keys) UnregisterHotKey(Handle, id);
            registered.Clear();
            actions.Clear();
        }

        public string Register(Dictionary<string, Keys> bindings)
        {
            Clear();
            var failures = new List<string>();
            var shared = new HashSet<Keys>(bindings.Values.Where(k => k != Keys.None).GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key));
            foreach (var binding in bindings)
            {
                string name = binding.Key;
                Keys chord = binding.Value;
                if (chord == Keys.None) continue;
                string label = name + " (" + new KeysConverter().ConvertToString(chord) + ")";
                if (shared.Contains(chord)) { failures.Add(label + " is assigned twice."); continue; }
                uint mods = 0x4000;
                if ((chord & Keys.Control) != 0) mods |= 2;
                if ((chord & Keys.Shift) != 0) mods |= 4;
                if ((chord & Keys.Alt) != 0) mods |= 1;
                int id = nextId = nextId % 0xbfff + 1;
                if (RegisterHotKey(Handle, id, mods, (uint)(chord & Keys.KeyCode)))
                {
                    registered.Add(id, chord);
                    actions.Add(id, name);
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    failures.Add(label + (error == 1409 ? " is already in use." : " is unavailable (Windows error " + error + ")."));
                }
            }
            return String.Join(Environment.NewLine, failures.ToArray());
        }

        public bool IsRegistered(string name) { return actions.ContainsValue(name); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && registered.ContainsKey(m.WParam.ToInt32()))
            {
                pending.Add(m.WParam.ToInt32());
                timer.Start();
            }
            base.WndProc(ref m);
        }

        void CheckReleases()
        {
            foreach (int id in pending.ToArray())
            {
                Keys chord;
                if (!pending.Contains(id) || !registered.TryGetValue(id, out chord)) continue;
                if (GetAsyncKeyState((int)(chord & Keys.KeyCode)) < 0) continue;
                pending.Remove(id);
                string name = actions[id];
                action(name);
            }
            if (pending.Count == 0 && Handle != IntPtr.Zero) timer.Stop();
        }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero) return;
            Clear();
            timer.Dispose();
            DestroyHandle();
        }
    }

}
