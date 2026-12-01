using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Qwed.Tests
{
    static class StandaloneChecks
    {
        static string buildRoot, workRoot, scratch, original, sentinel;
        static int checks;

        sealed class Ready
        {
            public string Runtime;
            public uint Thread;
        }

        delegate bool WindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(uint thread, uint message, IntPtr first, IntPtr second);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLink(string link, string existing, IntPtr security);

        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }

        static void ValidateDirectory(string directory)
        {
            string full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
            if (!full.StartsWith(buildRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Test paths must stay inside .qwed-build.");
            for (var folder = new DirectoryInfo(full); folder != null; folder = folder.Parent)
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new Exception("Test paths must not follow linked directories.");
        }

        static void ValidateTree(string directory)
        {
            ValidateDirectory(directory);
            var pending = new Stack<string>();
            pending.Push(directory);
            while (pending.Count != 0)
                foreach (string path in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new Exception("Test cleanup must not follow linked files or directories.");
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(path);
                }
        }

        static uint IndicatorThread(int processId)
        {
            uint result = 0;
            EnumWindows(delegate(IntPtr window, IntPtr parameter)
            {
                uint owner;
                uint thread = GetWindowThreadProcessId(window, out owner);
                if (owner == (uint)processId &&
                    (GetWindowLongPtr(window, -20).ToInt64() & 0x08000000) != 0)
                {
                    result = thread;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        static Ready WaitReady(Process child)
        {
            var watch = Stopwatch.StartNew();
            string expectedPid = child.Id.ToString(CultureInfo.InvariantCulture);
            string expectedStart = child.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
            while (watch.Elapsed < TimeSpan.FromMinutes(5))
            {
                if (child.HasExited) throw new Exception("Standalone Qwed exited during startup: " + child.ExitCode);
                foreach (string root in Directory.GetDirectories(scratch, "Qwed-*"))
                {
                    string[] owner;
                    try { owner = File.ReadAllLines(Path.Combine(root, ".qwed-owner")); }
                    catch (IOException) { continue; }
                    if (owner.Length != 2 || owner[0] != expectedPid || owner[1] != expectedStart) continue;
                    uint thread = IndicatorThread(child.Id);
                    if (thread == 0) continue;
                    bool visible = false;
                    EnumWindows(delegate(IntPtr window, IntPtr parameter)
                    {
                        uint pid;
                        GetWindowThreadProcessId(window, out pid);
                        visible |= pid == (uint)child.Id && IsWindowVisible(window);
                        return !visible;
                    }, IntPtr.Zero);
                    Check(!visible, "Standalone Qwed starts in the background");
                    ValidateTree(root);
                    Check(File.ReadAllText(Path.Combine(root, ".qwed-private")) == "Qwed private runtime v2", "Extracted runtime marker");
                    Check(File.Exists(Path.Combine(root, "runtime", "llama", "llama-server.exe")), "Native engine was extracted");
                    Check(File.Exists(Path.Combine(root, "runtime", "models", "model.gguf")) &&
                        File.Exists(Path.Combine(root, "runtime", "models", "mmproj.gguf")), "Model and projector were extracted");
                    return new Ready { Runtime = root, Thread = thread };
                }
                Thread.Sleep(100);
            }
            throw new Exception("No matching private runtime and background window within five minutes.");
        }

        static Process Launch()
        {
            var start = new ProcessStartInfo(original)
            {
                WorkingDirectory = Path.GetDirectoryName(buildRoot), UseShellExecute = false, CreateNoWindow = true
            };
            start.EnvironmentVariables["TEMP"] = scratch;
            start.EnvironmentVariables["TMP"] = scratch;
            return Process.Start(start);
        }

        static void Quit(Process child, Ready ready)
        {
            Check(PostThreadMessage(ready.Thread, 0x0012, IntPtr.Zero, IntPtr.Zero), "WM_QUIT was posted to the indicator's GUI thread");
            Check(child.WaitForExit(60000), "Standalone Qwed exited after WM_QUIT");
            Check(child.ExitCode == 0, "Standalone Qwed exited successfully");
        }

        static void Stop(Process child)
        {
            if (child == null || child.HasExited) return;
            uint thread = IndicatorThread(child.Id);
            if (thread != 0) PostThreadMessage(thread, 0x0012, IntPtr.Zero, IntPtr.Zero);
            if (!child.WaitForExit(5000)) { child.Kill(); child.WaitForExit(); }
        }

        static void NoSettings(string runtime)
        {
            ValidateTree(workRoot);
            Check(Directory.GetFiles(workRoot, "settings.xml", SearchOption.AllDirectories).Length == 0, "No settings XML was created");
            string host = Path.GetDirectoryName(original);
            Check(Directory.GetFileSystemEntries(host).Length == 2 && File.Exists(original) && File.Exists(sentinel), "The host folder contains one executable and its neighboring file");
            Check(runtime.StartsWith(scratch + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Extraction uses the private scratch parent");
        }

        static void Neighbors()
        {
            Check(File.ReadAllText(sentinel) == "Preserve the neighboring file", "Neighboring file is preserved");
        }

        static void WaitRemoved(string runtime)
        {
            var watch = Stopwatch.StartNew();
            while (Directory.Exists(runtime) && watch.ElapsedMilliseconds < 60000) Thread.Sleep(100);
            Check(!Directory.Exists(runtime), "Normal exit removes the private runtime");
        }

        static void WaitHelperLease(Process helper, string runtime)
        {
            string pid = helper.Id.ToString(CultureInfo.InvariantCulture);
            string start = helper.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 10000)
            {
                if (helper.HasExited) throw new Exception("Ghost helper exited before taking runtime ownership: " + helper.ExitCode);
                try
                {
                    string[] owner = File.ReadAllLines(Path.Combine(runtime, ".qwed-owner"));
                    if (owner.Length == 2 && owner[0] == pid && owner[1] == start)
                    {
                        Check(true, "Ghost helper acquired the real runtime owner lease");
                        return;
                    }
                }
                catch (IOException) { }
                Thread.Sleep(50);
            }
            throw new Exception("Ghost helper did not acquire runtime ownership within ten seconds.");
        }

        static void Live(string runtime)
        {
            using (var bitmap = new Bitmap(900, 450))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var font = new Font("Segoe UI", 24))
            using (var stream = new MemoryStream())
            using (var model = new LocalQwen(runtime))
            {
                graphics.Clear(Color.White);
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString("What is 2 + 2?\n\n1. 3\n2. 4\n3. 5", font, Brushes.Black, 35, 30);
                bitmap.Save(stream, ImageFormat.Png);
                var watch = Stopwatch.StartNew();
                string answer = model.AnswerAsync(new[] { stream.ToArray() }, "MC", CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine("Extracted model MC: {0} ({1:F1}s)", answer, watch.Elapsed.TotalSeconds);
                Check(answer == "2" || answer == "Uncertain · 2", "The real extracted model returns the right key for the generated MC image");
                AuditNativeModules(runtime);
            }
        }

        static void AuditNativeModules(string runtime)
        {
            string privatePrefix = Path.GetFullPath(runtime).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string windowsPrefix = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            int servers = 0, privateModules = 0, windowsModules = 0, runtimeModules = 0;
            var unexpected = new List<string>();
            foreach (var process in Process.GetProcessesByName("llama-server"))
            using (process)
            {
                string executable;
                try { executable = process.MainModule.FileName; }
                catch (System.ComponentModel.Win32Exception) { continue; }
                catch (InvalidOperationException) { continue; }
                if (!executable.StartsWith(privatePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                servers++;
                foreach (ProcessModule module in process.Modules)
                {
                    string path = Path.GetFullPath(module.FileName);
                    string name = Path.GetFileName(path).ToLowerInvariant();
                    bool isPrivate = path.StartsWith(privatePrefix, StringComparison.OrdinalIgnoreCase);
                    bool nativeRuntime = name.StartsWith("vcruntime") || name.StartsWith("msvcp") ||
                        name.StartsWith("concrt") || name.StartsWith("libomp") || name.StartsWith("llama") ||
                        name.StartsWith("ggml") || name.StartsWith("mtmd");
                    if (nativeRuntime)
                    {
                        runtimeModules++;
                        if (!isPrivate) unexpected.Add("Native runtime outside the extracted folder: " + path);
                    }
                    if (isPrivate) privateModules++;
                    else if (path.StartsWith(windowsPrefix, StringComparison.OrdinalIgnoreCase)) windowsModules++;
                    else unexpected.Add("Unexpected dependency outside Windows and private runtime: " + path);
                }
            }
            Check(servers == 1 && runtimeModules > 0, "The live extracted native engine was available for its loaded-module audit");
            Check(unexpected.Count == 0, String.Join(Environment.NewLine, unexpected));
            Console.WriteLine("Native dependency audit: {0} private modules ({1} engine/runtime), {2} Windows modules; no external dependencies.",
                privateModules, runtimeModules, windowsModules);
        }

        static void Normal(bool live)
        {
            using (var child = Launch())
            try
            {
                Ready ready = WaitReady(child);
                NoSettings(ready.Runtime);
                if (live) Live(ready.Runtime);
                Quit(child, ready);
                WaitRemoved(ready.Runtime);
                Check(File.Exists(original), "Normal exit preserves the standalone executable");
                Neighbors();
            }
            finally { Stop(child); }
        }

        static string Quote(string value) { return "'" + value.Replace("'", "''") + "'"; }

        static void Ghost()
        {
            using (var child = Launch())
            try
            {
                Ready ready = WaitReady(child);
                NoSettings(ready.Runtime);
                string script = File.ReadAllText(Path.Combine(ready.Runtime, "uninstall.ps1"));
                string command = "& { " + script + " } -RuntimeRoot " + Quote(ready.Runtime) +
                    " -OriginalExe " + Quote(original) + " -RunnerId " + child.Id;
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)))
                { WorkingDirectory = workRoot, UseShellExecute = false, CreateNoWindow = true };
                using (var helper = Process.Start(start))
                try
                {
                    WaitHelperLease(helper, ready.Runtime);
                    Quit(child, ready);
                    Check(helper.WaitForExit(60000), "Ghost helper finishes after runner exit");
                    Check(helper.ExitCode == 0, "Ghost helper exits successfully");
                    Check(!File.Exists(original) && !Directory.Exists(ready.Runtime), "Ghost removes executable and private runtime");
                    Check(Directory.GetFileSystemEntries(Path.GetDirectoryName(original)).Length == 1 && File.Exists(sentinel), "Ghost preserves the file beside the executable");
                    Neighbors();
                }
                finally { Stop(helper); }
            }
            finally { Stop(child); }
        }

        public static int Main(string[] args)
        {
            if (args.Length < 1 || args.Length > 2 || (args.Length == 2 && args[1] != "--live"))
            {
                Console.Error.WriteLine("Usage: StandaloneChecks.exe <standalone Qwed.exe> [--live]");
                return 2;
            }
            buildRoot = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            Check(Path.GetFileName(buildRoot) == ".qwed-build", "Compile this check inside .qwed-build");
            string bundle = Path.GetFullPath(args[0]);
            Check(File.Exists(bundle), "The standalone executable exists");
            workRoot = Path.Combine(buildRoot, "standalone-check-" + Guid.NewGuid().ToString("N"));
            string host = Path.Combine(workRoot, "New host folder \u03a9");
            scratch = Path.Combine(workRoot, "private scratch");
            original = Path.Combine(host, "Qwed standalone.exe");
            sentinel = Path.Combine(host, "keep.txt");
            Directory.CreateDirectory(host);
            Directory.CreateDirectory(scratch);
            ValidateTree(workRoot);
            try
            {
                File.WriteAllText(sentinel, "Preserve the neighboring file");
                if (!CreateHardLink(original, bundle, IntPtr.Zero)) File.Copy(bundle, original);
                Check(Directory.GetFileSystemEntries(host).Length == 2 && Directory.GetFiles(host, "*.exe").Length == 1 &&
                    Directory.GetDirectories(host).Length == 0 && File.Exists(sentinel), "The host starts with one executable and its neighboring file");
                Normal(args.Length == 2);
                Ghost();
                Check(File.Exists(bundle), "The source distribution survives copied-executable removal");
                Check(Directory.GetFiles(workRoot, "settings.xml", SearchOption.AllDirectories).Length == 0, "No settings survive either run");
                Check(Directory.GetFileSystemEntries(scratch).Length == 0, "No private extraction survives either run");
                Console.WriteLine("Standalone extraction, window startup, normal exit and Ghost checks passed ({0} assertions).", checks);
                return 0;
            }
            finally
            {
                ValidateTree(workRoot);
                Directory.Delete(workRoot, true);
            }
        }
    }
}
