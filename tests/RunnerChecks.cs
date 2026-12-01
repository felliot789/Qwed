using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Qwed.Tests
{
    static class RunnerChecks
    {
        static readonly string[] NumericStem = {
            "Energi yang tersimpan di dalam sebuah elektromagnet ialah 3200 joule.",
            "Jika arus listrik yang mengalir 40 Ampere, maka induktansi dari kumparan adalah ..."
        };
        static readonly string[] Options = { "A. 2000 mH", "B. 8000 mH", "C. 4000 mH", "D. 400 mH" };

        static void Check(bool passed, string message)
        {
            if (!passed) throw new Exception(message);
        }

        static void Notebook()
        {
            var notebook = PhysicsNotebook.Load(null);
            var rules = notebook.Retrieve(new[] { "Grafik B (T). Hitung GGL rata-rata pada medan tegak lurus." });
            Check(rules.Length > 0 && rules.Length <= 3 && rules.Any(rule => rule.id == "faraday-field"), "Retrieve the field rule");
            Check(notebook.Retrieve(new[] { "Berapa ibu kota Indonesia?" }).Length == 0, "Skip unrelated questions");
            var response = new Dictionary<string, object> {
                { "rule", "faraday-field" }, { "answer", "A" }, { "options", new object[] { "A. 2 V", "B. 3 V", "C. 4 V" } },
                { "facts", new object[] { "120 lilitan", "100 cm2", "B1=−0,25 T", "B2: 0.5 T", "0.2 s", "0.5 s" } }
            };
            var trace = new PhysicsNotebook.Trace();
            Check(PhysicsNotebook.Resolve(response, "MC", new[] { "2 V", "3000 mV", "4 V" }, rules, trace) == "Uncertain · 2" &&
                trace.route == "rule calculation", "Compute with signed graph endpoints, keeping the model reading tentative");
            Check(PhysicsNotebook.Resolve(response, "MC", new[] { "3 V", "3000 mV", "4 V" }, rules, null) == "Uncertain · 1",
                "Duplicate equivalent options leave only the model's tentative choice");
            Check(PhysicsNotebook.Resolve(response, "MC", null, rules, null) == "Uncertain · 2",
                "Model-transcribed choice labels are handled in order");
            response["facts"] = new object[] { "120 lilitan", "100 m", "-0.25 T", "0.5 T", "0.2 s", "0.5 s" };
            Check(PhysicsNotebook.Resolve(response, "MC", null, rules, trace) == "Uncertain · 1" &&
                trace.route == "rule guidance", "Reject an input with the wrong dimension");

            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notebook-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string sidecar = Path.Combine(dir, PhysicsNotebook.FileName), executable = Path.Combine(dir, "Qwed.exe");
            try
            {
                Check(PhysicsNotebook.Load(executable).Identity == notebook.Identity, "A portable copy uses embedded defaults");
                File.WriteAllText(sidecar, "{\"schema\":1,\"name\":\"Test notes\",\"version\":\"2\",\"rules\":[{" +
                    "\"id\":\"custom-lenz\",\"solver\":\"\",\"aliases\":[\"arah arus\"]," +
                    "\"source\":\"https://openstax.org/books/university-physics-volume-2/pages/13-2-lenzs-law\"," +
                    "\"note\":\"An increasing inward field induces an outward field.\"}]}");
                var custom = PhysicsNotebook.Load(executable);
                Check(custom.Identity == "Test notes 2" && custom.Retrieve(new[] { "arah arus" })[0].id == "custom-lenz" &&
                    custom.Retrieve(new[] { "GGL rata-rata" }).Length == 0, "The sibling file replaces the embedded pack");
                File.WriteAllText(sidecar, "{\"schema\":0}");
                var rejected = PhysicsNotebook.Load(executable);
                Check(rejected.Identity == notebook.Identity && rejected.StartupNote.Contains("rejected"),
                    "Invalid sidecar uses embedded defaults and gives a status");
            }
            finally
            {
                File.Delete(sidecar);
                Directory.Delete(dir);
            }
        }

        static void Physics()
        {
            var mc = new List<string>(NumericStem);
            mc.AddRange(Options);
            Check(LocalPhysics.Resolve(new[] { NumericStem, NumericStem }, "Numeric") == "4 H", "Energy and current produce numeric inductance");
            Check(LocalPhysics.Resolve(new[] { mc.ToArray(), mc.ToArray() }, "MC") == "3", "MC preserves the position of a converted option");
            Check(LocalPhysics.Resolve(new[] { mc.Take(5).ToArray(), mc.ToArray(), mc.ToArray() }, "MC") == "3",
                "An OCR read missing the last choice does not overrule two complete reads");
            Check(LocalPhysics.Resolve(new[] { mc.ToArray() }, "MC") == "Uncertain · 3", "A single OCR reading keeps the tentative key");
            mc[5] = "D. 4 H";
            Check(LocalPhysics.Resolve(new[] { mc.ToArray() }, "MC") == null, "Equivalent duplicate choices require fallback");
            mc[4] = "D. 4000 mH";
            Check(LocalPhysics.Resolve(new[] { mc.ToArray() }, "MC") == null, "A missing choice label requires fallback");
            string[] contradictory = { NumericStem[0].Replace("3200", "1600"), NumericStem[1] };
            Check(LocalPhysics.Resolve(new[] { NumericStem, contradictory }, "Numeric") == null, "Conflicting quantities require fallback");
            string[] diagram = { NumericStem[0], NumericStem[1] + " Lihat grafik." };
            Check(LocalPhysics.Resolve(new[] { diagram }, "Numeric") == null, "A graph needs independent facts");
            int calls = 0;
            Func<IList<byte[]>, string, CancellationToken, Task<string>> fallback = (frames, format, cancel) =>
            {
                calls++;
                return Task.FromResult(format == "Table" ? "L, R" : "No answer");
            };
            var framesToUse = new[] { new byte[] { 1 } };
            Check(LocalPhysics.AnswerAsync(framesToUse, "Table", CancellationToken.None, fallback)
                .GetAwaiter().GetResult() == "Uncertain · L, R", "Unchecked model keys keep their positions and show uncertainty");
            Check(LocalPhysics.AnswerAsync(new[] { framesToUse[0], framesToUse[0] }, "MC", CancellationToken.None, fallback)
                .GetAwaiter().GetResult() == "No answer" && calls == 2, "Batch fallback keeps the blank result");
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                try { LocalPhysics.AnswerAsync(framesToUse, "Numeric", cancel.Token, fallback).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { return; }
                throw new Exception("Cancellation must skip OCR and the model");
            }
        }

        static void ScreenOcr(string path)
        {
            Func<IList<byte[]>, string, CancellationToken, Task<string>> fallback = (frames, format, cancel) =>
            {
                throw new Exception("A supported screenshot reached the model");
            };
            using (var picture = new Bitmap(1920, 1080))
            using (var graphics = Graphics.FromImage(picture))
            using (var font = new Font("Segoe UI", 29, GraphicsUnit.Pixel))
            using (var png = new MemoryStream())
            {
                var lines = new List<string>(NumericStem);
                lines.AddRange(Options);
                graphics.Clear(Color.White);
                for (int i = 0; i < lines.Count; i++)
                    graphics.DrawString(lines[i], font, Brushes.Black, 165, 140 + i * 54);
                picture.Save(png, ImageFormat.Png);
                string answer = LocalPhysics.AnswerAsync(new[] { png.ToArray() }, "MC", CancellationToken.None, fallback)
                    .GetAwaiter().GetResult();
                Check(answer == "3", "Full-screen OCR expected option 3 but returned " + answer);
            }
            string numeric = LocalPhysics.AnswerAsync(new[] { File.ReadAllBytes(path) }, "Numeric", CancellationToken.None, fallback)
                .GetAwaiter().GetResult();
            Check(numeric == "0.4 T", "Inverse moving-wire OCR expected 0.4 T but returned " + numeric);
            Console.WriteLine("Windows OCR resolved a 1920×1080 MC screenshot and the worksheet's inverse moving-wire screenshot.");
        }

        static void BackgroundAndExit(bool ghost)
        {
            bool pumped = false, purging = false;
            bool opened = false;
            using (var runner = new Runner(AppDomain.CurrentDomain.BaseDirectory, () => purging = true))
            using (var timer = new Timer { Interval = 100 })
            {
                const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Instance;
                var indicator = (Indicator)typeof(Runner).GetField("indicator", members).GetValue(runner);
                var hotkeys = (GlobalHotkeys)typeof(Runner).GetField("hotkeys", members).GetValue(runner);
                if (indicator.Visible || Application.OpenForms.Count != 0 || !hotkeys.IsRegistered("purge") || !hotkeys.IsRegistered("exit"))
                    throw new Exception("The runner must start hidden with fixed exit shortcuts.");
                timer.Tick += delegate
                {
                    if (!opened)
                    {
                        opened = true;
                        typeof(Runner).GetMethod("Defer", members).Invoke(runner, new object[] { "overlay" });
                        return;
                    }
                    timer.Stop();
                    pumped = Application.MessageLoop;
                    if (!indicator.Visible || !indicator.AccessibleName.Contains("Ready"))
                        throw new Exception("The first overlay shortcut must reveal the Ready text.");
                    typeof(Runner).GetMethod("Handle", members).Invoke(runner, new object[] { ghost ? "purge" : "exit" });
                };
                timer.Start();
                Application.Run(runner);
            }
            if (!pumped || purging != ghost || Application.OpenForms.Count != 0)
                throw new Exception("Background exit, Ghost dispatch or window cleanup failed.");
        }

        [STAThread]
        public static void Main(string[] args)
        {
            Notebook();
            Physics();
            if (args.Length == 1)
            {
                ScreenOcr(args[0]);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            BackgroundAndExit(false);
            BackgroundAndExit(true);
            Console.WriteLine("Background startup, fixed exit and Ghost dispatch checks passed.");
        }
    }
}
