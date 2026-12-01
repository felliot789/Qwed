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
                            runtime = PortableBundle.Extract(exe, temp, CancellationToken.None, null);
                            using (var runner = new Runner(runtime, delegate
                            {
                                PortableRemoval.Start(runtime, exe, false);
                                purging = true;
                            }, PhysicsNotebook.Load(exe))) Application.Run(runner);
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
                }
                finally { if (first) instance.ReleaseMutex(); }
            }
        }

    }

    sealed class Runner : ApplicationContext
    {
        const int ImageLimit = 64 * 1024 * 1024;
        static readonly string[] Formats = { "MC", "MCMA", "Table", "Numeric" };

        readonly Action purge;
        readonly LocalQwen model;
        readonly PhysicsNotebook notebook;
        readonly Indicator indicator = new Indicator();
        readonly GlobalHotkeys hotkeys;
        readonly List<byte[]> batch = new List<byte[]>();
        Rectangle batchArea;
        CancellationTokenSource active;
        int formatIndex = 2;
        bool multi;
        bool exiting;

        public Runner(string directory, Action purge = null, PhysicsNotebook notebook = null)
        {
            this.purge = purge;
            this.notebook = notebook ?? PhysicsNotebook.Load(null);
            model = new LocalQwen(directory);

            indicator.Render(CurrentSelection(), "idle", this.notebook.StartupNote.Length == 0 ?
                "Ready" : "Ready · " + this.notebook.StartupNote);
            hotkeys = new GlobalHotkeys(Defer);
            var handle = indicator.Handle;
            string conflicts = hotkeys.Register(GlobalHotkeys.DefaultBindings(purge != null));
            if (conflicts.Length != 0) SetStatus("error", conflicts);
        }

        void Defer(string action)
        {
            if (!exiting) indicator.BeginInvoke((Action)(() => Handle(action)));
        }

        void SetStatus(string next, string message)
        {
            if (exiting) return;
            indicator.Render(CurrentSelection(), next, message);
            indicator.RefreshVisibility();
        }

        string CurrentSelection() { return "Qwed · " + Formats[formatIndex] + " · " + (multi ? "Multi" : "Single"); }

        async void Handle(string action)
        {
            if (exiting) return;
            switch (action)
            {
                case "exit": ExitThread(); return;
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
            if (action == "capture" && multi && batch.Count >= 8)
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
                            throw new InvalidDataException("Captured views exceed 64 MB. Use fewer views.");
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
                string answer = await LocalPhysics.AnswerWithNotebookAsync(frames, Formats[formatIndex], job.Token, model, notebook);
                job.Token.ThrowIfCancellationRequested();
                string resultState = answer.StartsWith("Uncertain", StringComparison.Ordinal) ? "uncertain" : answer == "No answer" ? "idle" : "answer";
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
            Screen display = Screen.PrimaryScreen;
            if (display == null) throw new InvalidOperationException("The primary display is unavailable.");
            return display.Bounds;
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
