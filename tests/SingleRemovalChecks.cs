using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Qwed.Tests
{
    static class SingleRemovalChecks
    {
        static string buildRoot, workRoot, executable, source;

        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        static void CheckTestDirectory(string directory)
        {
            string resolved = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
            Check(resolved.StartsWith(buildRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "Removal must stay inside .qwed-build.");
            for (var folder = new DirectoryInfo(resolved); folder != null; folder = folder.Parent)
                Check((folder.Attributes & FileAttributes.ReparsePoint) == 0, "Test ancestors must not contain links.");
        }

        static string Quote(string value) { return "'" + value.Replace("'", "''") + "'"; }

        static Process Shell(string command)
        {
            return Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)))
            {
                WorkingDirectory = workRoot, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
        }

        static void Finish(Process helper, bool success)
        {
            if (!helper.WaitForExit(10000))
            {
                helper.Kill();
                helper.WaitForExit();
                throw new Exception("The removal helper did not finish.");
            }
            string errors = helper.StandardError.ReadToEnd();
            Check((helper.ExitCode == 0) == success, "Unexpected removal result: " + errors);
        }

        static string[] FakeCopy(string name)
        {
            string folder = Path.Combine(workRoot, name);
            string runtime = Path.Combine(folder, "Qwed-" + Guid.NewGuid().ToString("N"));
            string original = Path.Combine(folder, "Qwed's portable copy.exe");
            Directory.CreateDirectory(Path.Combine(runtime, "runtime", "models"));
            CheckTestDirectory(runtime);
            File.Copy(executable, original);
            File.WriteAllText(Path.Combine(runtime, ".qwed-private"), "Qwed private runtime v2");
            File.WriteAllText(Path.Combine(runtime, "uninstall.ps1"), source);
            File.WriteAllText(Path.Combine(runtime, "runtime", "models", "model.gguf"), "Disposable model");
            string hidden = Path.Combine(runtime, "hidden settings.txt");
            File.WriteAllText(hidden, "Disposable settings");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(folder, "neighbor.txt"), "Preserve this neighbor");
            return new[] { runtime, original, Path.Combine(folder, "neighbor.txt") };
        }

        static Process Remove(string script, string[] copy, int runnerId, bool keepExe)
        {
            CheckTestDirectory(copy[0]);
            return Shell("& { " + script + " } -RuntimeRoot " + Quote(copy[0]) + " -OriginalExe " + Quote(copy[1]) +
                " -RunnerId " + runnerId + (keepExe ? " -KeepExe" : ""));
        }

        static void Positive(bool keepExe)
        {
            string[] copy = FakeCopy(keepExe ? "normal exit" : "ghost removal");
            using (var runner = Process.Start(new ProcessStartInfo(copy[1], "--wait")
            {
                WorkingDirectory = workRoot, UseShellExecute = false, CreateNoWindow = true
            }))
            try
            {
                using (var helper = Remove(source, copy, runner.Id, keepExe))
                {
                    Thread.Sleep(1000);
                    Check(!helper.HasExited, "Removal should wait for the original runner to exit.");
                    runner.Kill();
                    runner.WaitForExit();
                    Finish(helper, true);
                }
            }
            finally
            {
                if (!runner.HasExited) { runner.Kill(); runner.WaitForExit(); }
            }
            Check(!Directory.Exists(copy[0]), "The private runtime was not removed.");
            Check(File.Exists(copy[1]) == keepExe, "The original executable was not handled as requested.");
            Check(File.ReadAllText(copy[2]) == "Preserve this neighbor", "Removal changed a neighboring file.");
        }

        static void NegativeChecks()
        {
            // Keep the real checks and turn only the final error display into a catchable failure.
            int handler = source.LastIndexOf("\ncatch {", StringComparison.Ordinal);
            Check(handler >= 0, "The removal error handler was not found.");
            string withoutDialog = source.Substring(0, handler) + "\ncatch { throw }";
            string[] mismatch = FakeCopy("mismatched process");
            using (var current = Process.GetCurrentProcess())
            using (var helper = Remove(withoutDialog, mismatch, current.Id, false)) Finish(helper, false);
            Check(Directory.Exists(mismatch[0]) && File.Exists(mismatch[1]), "A mismatched PID must preserve the copy.");

            string[] badMarker = FakeCopy("invalid marker");
            File.WriteAllText(Path.Combine(badMarker[0], ".qwed-private"), "Another application");
            using (var helper = Remove(withoutDialog, badMarker, Int32.MaxValue, false)) Finish(helper, false);
            Check(Directory.Exists(badMarker[0]) && File.Exists(badMarker[1]), "An invalid marker must preserve the copy.");

            string[] invalidName = FakeCopy("invalid runtime name");
            string renamed = Path.Combine(Path.GetDirectoryName(invalidName[0]), "Qwed-not-a-guid");
            Directory.Move(invalidName[0], renamed);
            invalidName[0] = renamed;
            using (var helper = Remove(withoutDialog, invalidName, Int32.MaxValue, false)) Finish(helper, false);
            Check(Directory.Exists(invalidName[0]) && File.Exists(invalidName[1]), "An invalid runtime name must preserve the copy.");

            string[] overlap = FakeCopy("overlapping executable");
            overlap[1] = Path.Combine(overlap[0], "Qwed.exe");
            File.Copy(executable, overlap[1]);
            using (var helper = Remove(withoutDialog, overlap, Int32.MaxValue, false)) Finish(helper, false);
            Check(Directory.Exists(overlap[0]) && File.Exists(overlap[1]), "An overlapping executable must preserve the runtime.");

            string[] linked = FakeCopy("linked runtime");
            string outside = Path.Combine(Path.GetDirectoryName(linked[0]), "outside runtime");
            Directory.CreateDirectory(outside);
            string sentinel = Path.Combine(outside, "keep.txt");
            File.WriteAllText(sentinel, "Preserve the linked target");
            string link = Path.Combine(linked[0], "linked files");
            try
            {
                using (var create = Shell("$ErrorActionPreference = 'Stop'; New-Item -ItemType Junction -Path " + Quote(link) + " -Target " + Quote(outside))) Finish(create, true);
                using (var helper = Remove(withoutDialog, linked, Int32.MaxValue, false)) Finish(helper, false);
                Check(Directory.Exists(linked[0]) && File.Exists(linked[1]), "Linked runtime removal must preserve the copy.");
                Check(File.ReadAllText(sentinel) == "Preserve the linked target", "Removal changed the linked target.");
            }
            finally
            {
                if (Directory.Exists(link))
                {
                    Check((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "Expected the test junction.");
                    Directory.Delete(link);
                }
            }
        }

        public static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--wait") { Thread.Sleep(15000); return 0; }
            executable = Assembly.GetExecutingAssembly().Location;
            buildRoot = Path.GetDirectoryName(executable);
            Check(Path.GetFileName(buildRoot) == ".qwed-build", "Build this check inside .qwed-build.");
            source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(buildRoot), "uninstall.ps1"));
            workRoot = Path.Combine(buildRoot, "single-removal-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workRoot);
            CheckTestDirectory(workRoot);
            try
            {
                Positive(false);
                Positive(true);
                string[] alreadyExited = FakeCopy("runner already exited");
                using (var helper = Remove(source, alreadyExited, Int32.MaxValue, false)) Finish(helper, true);
                Check(!Directory.Exists(alreadyExited[0]) && !File.Exists(alreadyExited[1]), "An already-exited runner must still be removable.");
                Check(File.ReadAllText(alreadyExited[2]) == "Preserve this neighbor", "Removal changed a neighboring file.");
                NegativeChecks();
            }
            finally
            {
                CheckTestDirectory(workRoot);
                Directory.Delete(workRoot, true);
            }
            Console.WriteLine("Single EXE removal, normal-exit cleanup, neighbor preservation, PID/marker checks and linked-runtime refusal passed.");
            return 0;
        }
    }
}
