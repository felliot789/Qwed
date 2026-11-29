using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qwed
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware();
            }
            catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string exe;
            using (var current = Process.GetCurrentProcess()) exe = current.MainModule.FileName;
            byte[] identity;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                identity = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(exe.ToUpperInvariant()));
            bool first;
            using (var instance = new Mutex(true, @"Local\Qwed-" + Convert.ToBase64String(identity).Replace('/', '_'), out first))
            {
                try
                {
                    if (first)
                    {
                        string runtime = null;
                        bool purging = false;
                        try
                        {
                            if (!PortableBundle.IsBundled(exe))
                                throw new InvalidDataException("Use the complete single-file build at dist\\Qwed.exe.");
                            string temp = Path.GetTempPath();
                            PortableRemoval.CleanupStale(temp);
                            runtime = Prepare(exe, temp);
                            if (runtime == null) return;
                            using (var runner = new Runner(runtime, delegate
                            {
                                PortableRemoval.Start(runtime, exe, false);
                                purging = true;
                            })) Application.Run(runner);
                        }
                        catch (Exception error)
                        {
                            MessageBox.Show(error.Message, "Qwed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        finally
                        {
                            if (runtime != null && !purging && !PortableRemoval.HasOtherOwner(runtime))
                            {
                                try { PortableRemoval.Start(runtime, exe, true); }
                                catch (Exception error)
                                {
                                    MessageBox.Show("Temporary runtime cleanup failed: " + error.Message, "Qwed");
                                }
                            }
                        }
                    }
                    else
                        MessageBox.Show("This copy is already starting or running. Open its icon in the Windows notification area.", "Qwed");
                }
                finally { if (first) instance.ReleaseMutex(); }
            }
        }

        static string Prepare(string exe, string temp)
        {
            string runtime = null;
            Exception failure = null;
            bool complete = false;
            int lastPercent = -1;
            using (var cancel = new CancellationTokenSource())
            using (var window = new Form { Text = "Qwed", ClientSize = new Size(380, 130), StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var label = new Label { Text = "Preparing Qwed…", AutoSize = true, Location = new Point(16, 16) };
                var progress = new ProgressBar { Location = new Point(16, 44), Size = new Size(348, 20), AccessibleName = "Preparation progress" };
                var stop = new Button { Text = "Cancel", Location = new Point(284, 86), Size = new Size(80, 28) };
                window.Controls.AddRange(new Control[] { label, progress, stop });
                window.CancelButton = stop;
                stop.Click += delegate { cancel.Cancel(); label.Text = "Cancelling…"; stop.Enabled = false; };
                window.FormClosing += delegate(object sender, FormClosingEventArgs args)
                {
                    if (!complete) { args.Cancel = true; cancel.Cancel(); label.Text = "Cancelling…"; }
                };
                window.Shown += async delegate
                {
                    try
                    {
                        runtime = await Task.Run(() => PortableBundle.Extract(exe, temp, cancel.Token, (done, total) =>
                        {
                            int percent = total == 0 ? 0 : (int)(done * 100 / total);
                            if (percent == lastPercent) return;
                            lastPercent = percent;
                            window.BeginInvoke((Action)(() => progress.Value = Math.Max(0, Math.Min(100, percent))));
                        }));
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { failure = error; }
                    finally { complete = true; window.Close(); }
                };
                window.ShowDialog();
            }
            if (failure != null) throw new InvalidOperationException("Could not prepare Qwed: " + failure.Message, failure);
            return runtime;
        }
    }

    sealed class Runner : ApplicationContext
    {
        const int ImageLimit = 64 * 1024 * 1024;
        static readonly string[] Formats = { "MC", "MCMA", "Table" };

        readonly Action purge;
        readonly LocalQwen model;
        readonly Indicator indicator = new Indicator();
        readonly NotifyIcon tray;
        readonly GlobalHotkeys hotkeys;
        readonly List<byte[]> batch = new List<byte[]>();
        readonly ToolStripMenuItem sendItem;
        readonly ToolStripMenuItem settingsItem;
        readonly RunnerSettings settings = new RunnerSettings();
        Rectangle batchArea;
        CancellationTokenSource active;
        int formatIndex = 2;
        bool multi;
        bool exiting;
        bool editing;
        string state = "idle";
        string detail = "Ready";

        public Runner(string directory, Action purge = null)
        {
            this.purge = purge;
            model = new LocalQwen(directory);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Capture", null, delegate { Defer("capture"); });
            sendItem = (ToolStripMenuItem)menu.Items.Add("Send batch", null, delegate { Defer("send"); });
            menu.Items.Add("Cancel", null, delegate { Handle("cancel"); });
            menu.Items.Add(new ToolStripSeparator());
            settingsItem = (ToolStripMenuItem)menu.Items.Add("Settings…", null, delegate { EditSettings(); });
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
            menu.Opening += delegate
            {
                sendItem.Enabled = active == null && batch.Count != 0;
                settingsItem.Enabled = active == null && batch.Count == 0;
            };
            tray = new NotifyIcon { Icon = SystemIcons.Application, ContextMenuStrip = menu, Text = "Qwed", Visible = true };
            tray.DoubleClick += delegate { EditSettings(); };
            hotkeys = new GlobalHotkeys(Defer);
            ApplySettings();
        }

        void Defer(string action)
        {
            if (!exiting) indicator.BeginInvoke((Action)(() => Handle(action)));
        }

        void ApplySettings()
        {
            indicator.SetDisplay(settings.DisplayName);
            indicator.ApplyOpacity(settings.OpacityPercent);
            indicator.RefreshVisibility();
            // Keep a dispatch handle even when the user switches the indicator to Hidden.
            var handle = indicator.Handle;
            var bindings = Bindings();
            string conflicts = hotkeys.Register(bindings);
            if (!String.IsNullOrWhiteSpace(conflicts))
                SetStatus("error", conflicts);
            else
                SetStatus(state, detail);
        }

        Dictionary<string, Keys> Bindings()
        {
            var bindings = new Dictionary<string, Keys>(settings.Bindings);
            if (purge == null) bindings["purge"] = Keys.None;
            return bindings;
        }

        void EditSettings()
        {
            if (editing || active != null || batch.Count != 0) return;
            editing = true;
            hotkeys.Register(new Dictionary<string, Keys>());
            try
            {
                using (var dialog = new SettingsDialog(settings)) dialog.ShowDialog();
            }
            catch (Exception error)
            {
                SetStatus("error", "Settings: " + error.Message);
            }
            finally
            {
                editing = false;
                ApplySettings();
            }
        }

        void SetStatus(string next, string message)
        {
            if (exiting) return;
            state = next;
            detail = message;
            indicator.Render("Qwed · " + Formats[formatIndex] + " · " + (multi ? "Multi" : "Single"), next, message);
        }

        async void Handle(string action)
        {
            if (exiting || editing) return;
            switch (action)
            {
                case "overlay": indicator.CycleMode(); return;
                case "shade": indicator.CycleShade(); return;
                case "cancel":
                    if (active != null)
                    {
                        batch.Clear();
                        active.Cancel();
                        SetStatus("cancelled", "Cancelling");
                    }
                    else if (batch.Count != 0)
                    {
                        batch.Clear();
                        SetStatus("idle", "Batch discarded");
                    }
                    return;
                case "purge":
                    try
                    {
                        if (purge != null) { purge(); ExitThread(); }
                    }
                    catch (Exception error)
                    {
                        MessageBox.Show(error.Message, "Qwed removal", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    return;
            }

            if (active != null) return;
            if (action == "format" || action == "mode")
            {
                if (batch.Count != 0) return;
                if (action == "format") formatIndex = (formatIndex + 1) % Formats.Length;
                else multi = !multi;
                SetStatus("idle", "Ready");
                return;
            }
            if (action == "send" && batch.Count == 0) return;
            if (action != "capture" && action != "send") return;
            if (action == "capture" && multi && batch.Count >= settings.MaxFrames)
            {
                SetStatus("collecting", "Limit reached · " + batch.Count + " views · Send or Cancel");
                return;
            }

            var job = new CancellationTokenSource();
            active = job;
            try
            {
                byte[][] frames;
                if (action == "send")
                {
                    frames = batch.ToArray();
                    batch.Clear();
                }
                else
                {
                    SetStatus("capture", "Capturing");
                    Rectangle area = CaptureArea();
                    if (multi && batch.Count != 0 && area != batchArea)
                        throw new InvalidOperationException("The capture area changed. Cancel the current batch.");
                    using (Bitmap bitmap = ReadScreen(area))
                    {
                        byte[] image = await Task.Run(delegate
                        {
                            using (var stream = new MemoryStream())
                            {
                                bitmap.Save(stream, ImageFormat.Png);
                                return stream.ToArray();
                            }
                        });
                        job.Token.ThrowIfCancellationRequested();
                        if (image.Length + batch.Sum(view => (long)view.Length) > ImageLimit)
                            throw new InvalidDataException("Captured views exceed 64 MB. Use a smaller crop.");
                        if (multi)
                        {
                            batchArea = area;
                            batch.Add(image);
                            SetStatus("collecting", batch.Count + " captured · Send or Cancel");
                            return;
                        }
                        frames = new[] { image };
                    }
                }
                SetStatus("inference", "Waiting");
                string answer = await model.AnswerAsync(frames, Formats[formatIndex], job.Token);
                job.Token.ThrowIfCancellationRequested();
                string resultState = answer == "Uncertain" ? "uncertain" : answer == "No answer" ? "idle" : "answer";
                SetStatus(resultState, answer);
            }
            catch (OperationCanceledException)
            {
                SetStatus("idle", "Cancelled");
            }
            catch (Exception error)
            {
                if (job.IsCancellationRequested) SetStatus("idle", "Cancelled");
                else SetStatus("error", error.Message);
            }
            finally
            {
                active = null;
                job.Dispose();
            }
        }

        Rectangle CaptureArea()
        {
            Screen display = String.IsNullOrEmpty(settings.DisplayName) ? Screen.PrimaryScreen :
                Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == settings.DisplayName);
            if (display == null) throw new InvalidOperationException("Choose an available monitor in Settings.");
            Rectangle bounds = display.Bounds;
            if (!RunnerSettings.CropFits(settings.Crop, bounds.Size))
                throw new InvalidOperationException("The crop no longer fits. Update it in Settings.");
            if (settings.Crop.IsEmpty) return bounds;
            Rectangle crop = settings.Crop;
            crop.Offset(bounds.Location);
            return crop;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();

        Bitmap ReadScreen(Rectangle area)
        {
            var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
            bool visible = indicator.Visible;
            try
            {
                if (visible) { indicator.Hide(); DwmFlush(); }
                using (Graphics graphics = Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
            finally { if (visible) indicator.RefreshVisibility(); }
        }

        protected override void ExitThreadCore()
        {
            if (exiting) return;
            exiting = true;
            if (active != null) active.Cancel();
            batch.Clear();
            hotkeys.Dispose();
            model.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            indicator.Dispose();
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !exiting) ExitThreadCore();
            base.Dispose(disposing);
        }
    }

    static class PortableRemoval
    {
        internal static void Start(string directory, string originalExe, bool keepExe)
        {
            string script = Path.Combine(directory, "uninstall.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException("The packaged removal script is missing.", script);
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            int id;
            using (var current = Process.GetCurrentProcess()) id = current.Id;
            string command = "& { " + File.ReadAllText(script) + " } -RuntimeRoot '" + directory.Replace("'", "''") +
                "' -OriginalExe '" + originalExe.Replace("'", "''") + "' -RunnerId " + id + (keepExe ? " -KeepExe" : "");
            var start = new System.Diagnostics.ProcessStartInfo(shell,
                "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command)))
            {
                WorkingDirectory = Path.GetDirectoryName(directory), UseShellExecute = false, CreateNoWindow = true
            };
            using (var child = System.Diagnostics.Process.Start(start))
            {
                if (child == null) throw new InvalidOperationException("The removal process could not start.");
                try
                {
                    File.WriteAllLines(Path.Combine(directory, ".qwed-owner"), new[] {
                        child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        child.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                }
                catch (IOException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }

        static bool OwnerAlive(string directory, out int owner)
        {
            owner = 0;
            string path = Path.Combine(directory, ".qwed-owner");
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 256 || (info.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            string[] lines = File.ReadAllLines(path);
            long ticks;
            if (lines.Length != 2 || !Int32.TryParse(lines[0], out owner) || owner < 1 || !Int64.TryParse(lines[1], out ticks)) return true;
            try
            {
                using (var process = Process.GetProcessById(owner)) return process.StartTime.ToUniversalTime().Ticks == ticks;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return true; }
        }

        internal static bool HasOtherOwner(string directory)
        {
            int owner;
            using (var current = Process.GetCurrentProcess()) return OwnerAlive(directory, out owner) && owner != 0 && owner != current.Id;
        }

        internal static void CleanupStale(string temp)
        {
            if (!Directory.Exists(temp)) return;
            foreach (string directory in Directory.GetDirectories(temp, "Qwed-*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    Guid tag;
                    if (!Guid.TryParseExact(Path.GetFileName(directory).Substring(5), "N", out tag) ||
                        (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                    string marker = Path.Combine(directory, ".qwed-private");
                    if (!File.Exists(marker) || new FileInfo(marker).Length > 128 || File.ReadAllText(marker) != "Qwed private runtime v2") continue;
                    int owner;
                    if (OwnerAlive(directory, out owner)) continue;
                    string server = Path.Combine(directory, "runtime", "llama", "llama-server.exe");
                    bool linked = false;
                    for (var parent = new FileInfo(server).Directory; parent != null; parent = parent.Parent)
                        if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) { linked = true; break; }
                    if (linked) continue;
                    foreach (var process in Process.GetProcessesByName("llama-server"))
                    using (process)
                    {
                        if (!process.HasExited && String.Equals(process.MainModule.FileName, server, StringComparison.OrdinalIgnoreCase))
                        { process.Kill(); process.WaitForExit(3000); }
                    }
                    PortableBundle.RemoveExtracted(directory);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
    }
}
