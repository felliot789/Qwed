using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Qwed
{
    public sealed class SettingsDialog : Form
    {
        readonly RunnerSettings settings;
        readonly Screen[] displays = Screen.AllScreens;
        readonly ComboBox monitor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly TextBox crop = new TextBox();
        readonly NumericUpDown frames = new NumericUpDown { Minimum = 2, Maximum = 16 };
        readonly TrackBar opacity = new TrackBar { Minimum = 1, Maximum = 100, TickFrequency = 10, SmallChange = 1, LargeChange = 10, AutoSize = false, Height = 28 };
        readonly Label percent = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        readonly Dictionary<string, TextBox> shortcuts = new Dictionary<string, TextBox>();
        readonly TableLayoutPanel grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Top, Padding = new Padding(12) };

        public SettingsDialog(RunnerSettings settings)
        {
            this.settings = settings;
            Text = "Qwed settings";
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.Sizable;
            AutoScroll = true;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(grid);
            Note("Changes apply to this run only. Defaults return when Qwed starts again.");
            monitor.Items.Add("Primary display (default)");
            monitor.SelectedIndex = 0;
            foreach (Screen screen in displays)
            {
                int index = monitor.Items.Add(screen.DeviceName + "  (" + screen.Bounds.Width + " × " + screen.Bounds.Height + ")");
                if (screen.DeviceName == settings.DisplayName) monitor.SelectedIndex = index;
            }
            Row("Display", monitor);
            crop.Text = RunnerSettings.CropText(settings.Crop);
            Row("Crop in pixels", crop);
            Note("Enter x, y, width, height from the display's top-left. Leave blank for the whole display.");
            frames.Value = Math.Max(2, Math.Min(16, settings.MaxFrames));
            Row("Multi view limit", frames);
            var opacityRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            opacity.Value = Math.Max(1, Math.Min(100, settings.OpacityPercent));
            opacity.Width = 160;
            opacity.AccessibleName = "Overlay opacity";
            percent.Text = opacity.Value + "%";
            opacity.ValueChanged += delegate { percent.Text = opacity.Value + "%"; };
            opacityRow.Controls.Add(opacity);
            opacityRow.Controls.Add(percent);
            Row("Overlay opacity", opacityRow);
            Note("Type a shortcut, such as Ctrl+Alt+Q. Use Ctrl, Shift or Alt with a key. Leave blank to disable.");
            for (int i = 0; i < RunnerSettings.Actions.Length; i++)
            {
                string action = RunnerSettings.Actions[i];
                Keys chord = settings.Bindings[action];
                TextBox input = new TextBox { Text = chord == Keys.None ? "" : new KeysConverter().ConvertToInvariantString(chord) };
                shortcuts.Add(action, input);
                Row(RunnerSettings.Labels[i], input);
            }
            Note("Assign an uninstall shortcut for this run to enable Ghost Protocol. It immediately removes this Qwed copy and its extracted runtime.");
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var ok = new Button { Text = "OK", AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            int row = grid.RowCount++;
            grid.Controls.Add(buttons, 0, row);
            grid.SetColumnSpan(buttons, 2);
            ok.Click += delegate { AcceptSettings(); };
            AcceptButton = ok;
            CancelButton = cancel;
            Size target = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            ClientSize = new Size(Math.Min(470, Math.Max(240, target.Width - 32)), Math.Min(grid.PreferredSize.Height + 12, Math.Max(200, target.Height - 80)));
        }

        void Row(string title, Control input)
        {
            int row = grid.RowCount++;
            grid.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            input.AccessibleName = title;
            input.Dock = DockStyle.Fill;
            grid.Controls.Add(input, 1, row);
        }

        void Note(string text)
        {
            int row = grid.RowCount++;
            var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(3, 5, 3, 8) };
            grid.Controls.Add(label, 0, row);
            grid.SetColumnSpan(label, 2);
        }

        internal static bool TryShortcut(string text, out Keys chord)
        {
            chord = Keys.None;
            if (String.IsNullOrWhiteSpace(text)) return true;
            string[] tokens = text.Split('+');
            Keys modifiers = Keys.None;
            for (int i = 0; i < tokens.Length - 1; i++)
            {
                Keys mod;
                switch (tokens[i].Trim().ToLowerInvariant())
                {
                    case "control": case "ctrl": mod = Keys.Control; break;
                    case "alt": mod = Keys.Alt; break;
                    case "shift": mod = Keys.Shift; break;
                    default: return false;
                }
                if ((modifiers & mod) != 0) return false;
                modifiers |= mod;
            }
            string keyName = tokens[tokens.Length - 1].Trim();
            Keys key;
            if (keyName.Length == 1 && keyName[0] >= '0' && keyName[0] <= '9') key = (Keys)((int)Keys.D0 + keyName[0] - '0');
            else if (keyName.Length == 0 || !Char.IsLetter(keyName[0]) || keyName.IndexOf(',') >= 0 || !Enum.TryParse<Keys>(keyName, true, out key)) return false;
            if (key == Keys.None || (key & Keys.KeyCode) != key) return false;
            chord = modifiers | key;
            return RunnerSettings.ValidChord(chord);
        }

        void Invalid(Control field, string message)
        {
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            field.Focus();
        }

        void AcceptSettings()
        {
            Rectangle region;
            Screen display = monitor.SelectedIndex <= 0 ? Screen.PrimaryScreen : displays[monitor.SelectedIndex - 1];
            if (!RunnerSettings.TryCrop(crop.Text, out region) || !RunnerSettings.CropFits(region, display.Bounds.Size))
            { Invalid(crop, "Enter a crop inside the selected display, or clear the field for the whole display."); return; }
            var bindings = new Dictionary<string, Keys>();
            foreach (string action in RunnerSettings.Actions)
            {
                Keys chord;
                if (!TryShortcut(shortcuts[action].Text, out chord))
                { Invalid(shortcuts[action], "Enter a key name such as Q, optionally preceded by Ctrl, Shift or Alt."); return; }
                if (chord != Keys.None && bindings.ContainsValue(chord))
                { Invalid(shortcuts[action], "This shortcut is assigned to another Qwed action."); return; }
                bindings[action] = chord;
            }
            settings.DisplayName = monitor.SelectedIndex <= 0 ? "" : display.DeviceName;
            settings.Crop = region;
            settings.OpacityPercent = opacity.Value;
            settings.MaxFrames = (int)frames.Value;
            settings.Bindings = bindings;
            DialogResult = DialogResult.OK;
        }
    }

    public sealed class Indicator : Form
    {
        static readonly Color[] shades = { Color.White, Color.LightGray, Color.Gray, Color.DimGray, Color.Black };
        readonly Timer ticker = new Timer { Interval = 250 };
        readonly Stopwatch elapsed = new Stopwatch();
        readonly Font overlayFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        const TextFormatFlags TextLayout = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Right;
        string selection = "", state = "idle", detail = "", display = "", paintedText = "";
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

        public void SetDisplay(string deviceName) { display = deviceName ?? ""; UpdateLayout(); }
        public void ApplyOpacity(int percent) { Opacity = Math.Max(1, Math.Min(100, percent)) / 100.0; }
        public void CycleShade() { shade = (shade + 1) % shades.Length; Invalidate(); }
        public void CycleMode() { mode = (mode + 1) % 3; RefreshVisibility(); }
        public void RefreshVisibility()
        {
            UpdateLayout();
            if (mode == 1) Hide(); else if (!Visible) Show();
        }

        void UpdateLayout()
        {
            Screen monitor = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == display) ?? Screen.PrimaryScreen;
            Rectangle area = monitor.WorkingArea;
            paintedText = detail;
            if (state == "inference") paintedText = (detail.Length == 0 ? "Analyzing" : detail) + "  " + (int)elapsed.Elapsed.TotalSeconds + "s";
            if (state != "answer" && selection.Length > 0) paintedText = selection + (paintedText.Length == 0 ? "" : Environment.NewLine + paintedText);
            AccessibleName = paintedText;
            Size textSize = TextRenderer.MeasureText(paintedText, overlayFont, new Size(Math.Max(20, Math.Min(440, area.Width - 34)), Int32.MaxValue), TextLayout);
            int width = mode == 2 ? 3 : textSize.Width + 11;
            int height = mode == 2 ? 3 : Math.Min(Math.Max(3, textSize.Height), Math.Max(3, area.Height - 24));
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
            var textBounds = new Rectangle(0, 0, Math.Max(1, ClientSize.Width - 11), ClientSize.Height);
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
            foreach (string name in RunnerSettings.Actions)
            {
                Keys chord;
                if (!bindings.TryGetValue(name, out chord) || chord == Keys.None) continue;
                string label = name + " (" + new KeysConverter().ConvertToString(chord) + ")";
                if (!RunnerSettings.ValidChord(chord) || shared.Contains(chord)) { failures.Add(label + " is invalid or assigned twice."); continue; }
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

    public sealed class RunnerSettings
    {
        internal static readonly string[] Actions = { "capture", "send", "cancel", "format", "mode", "overlay", "shade", "purge" };
        internal static readonly string[] Labels = { "Capture", "Send batch", "Cancel work", "Answer format", "Capture mode", "Overlay visibility", "Text shade", "Uninstall Qwed" };
        public int OpacityPercent = 100;
        public int MaxFrames = 8;
        public string DisplayName = "";
        public Rectangle Crop = Rectangle.Empty;
        public Dictionary<string, Keys> Bindings = new Dictionary<string, Keys>();

        public RunnerSettings()
        {
            Keys[] keys = { Keys.Q, Keys.W, Keys.E, Keys.A, Keys.S, Keys.D, Keys.Z };
            for (int i = 0; i < keys.Length; i++) Bindings[Actions[i]] = Keys.Control | Keys.Alt | keys[i];
            Bindings["purge"] = Keys.None;
        }

        internal static bool ValidChord(Keys chord)
        {
            if (chord == Keys.None) return true;
            Keys key = chord & Keys.KeyCode;
            return (chord & ~(Keys.KeyCode | Keys.Control | Keys.Shift | Keys.Alt)) == 0 &&
                key >= Keys.Back && (int)key <= 254 && Enum.IsDefined(typeof(Keys), key) &&
                key != Keys.ControlKey && key != Keys.ShiftKey && key != Keys.Menu &&
                key != Keys.LWin && key != Keys.RWin && !(key >= Keys.LShiftKey && key <= Keys.RMenu);
        }

        internal static bool CropFits(Rectangle crop, Size display)
        {
            return crop.IsEmpty || (crop.X >= 0 && crop.Y >= 0 && crop.Width > 0 && crop.Height > 0 &&
                (long)crop.X + crop.Width <= display.Width && (long)crop.Y + crop.Height <= display.Height);
        }

        internal static string CropText(Rectangle r)
        {
            return r.IsEmpty ? "" : String.Format(CultureInfo.InvariantCulture, "{0}, {1}, {2}, {3}", r.X, r.Y, r.Width, r.Height);
        }

        internal static bool TryCrop(string text, out Rectangle crop)
        {
            crop = Rectangle.Empty;
            if (String.IsNullOrWhiteSpace(text)) return true;
            string[] values = text.Split(',');
            int[] n = new int[4];
            if (values.Length != n.Length) return false;
            for (int i = 0; i < n.Length; i++)
                if (!Int32.TryParse(values[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return false;
            if (n[0] < 0 || n[1] < 0 || n[2] <= 0 || n[3] <= 0) return false;
            crop = new Rectangle(n[0], n[1], n[2], n[3]);
            return true;
        }

    }
}
