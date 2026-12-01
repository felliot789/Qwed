using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Threading;

namespace Qwed.Tests
{
    static class LiveQwenChecks
    {
        static byte[] Screenshot(string text)
        {
            using (var image = new Bitmap(900, 500))
            using (var graphics = Graphics.FromImage(image))
            using (var font = new Font("Segoe UI", 24))
            using (var stream = new MemoryStream())
            {
                graphics.Clear(Color.White);
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString(text, font, Brushes.Black, new RectangleF(35, 30, 830, 440));
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }

        static byte[] TableScreenshot()
        {
            using (var image = new Bitmap(1000, 480))
            using (var graphics = Graphics.FromImage(image))
            using (var font = new Font("Segoe UI", 22))
            using (var stream = new MemoryStream())
            {
                graphics.Clear(Color.White);
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString("For each statement, choose True or False.", font, Brushes.Black, 30, 25);
                int[] columns = { 30, 590, 770, 950 };
                for (int row = 0; row < 4; row++) graphics.DrawLine(Pens.Black, 30, 120 + row * 85, 950, 120 + row * 85);
                foreach (int column in columns) graphics.DrawLine(Pens.Black, column, 120, column, 375);
                graphics.DrawString("Statement", font, Brushes.Black, 45, 140);
                graphics.DrawString("True", font, Brushes.Black, 620, 140);
                graphics.DrawString("False", font, Brushes.Black, 795, 140);
                graphics.DrawString("2 is an even number.", font, Brushes.Black, 45, 225);
                graphics.DrawString("3 is an even number.", font, Brushes.Black, 45, 310);
                for (int row = 0; row < 2; row++)
                    foreach (int x in new[] { 665, 845 }) graphics.DrawEllipse(Pens.Black, x, 230 + row * 85, 25, 25);
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }

        static byte[] DiagramScreenshot()
        {
            using (var image = new Bitmap(900, 500))
            using (var graphics = Graphics.FromImage(image))
            using (var font = new Font("Segoe UI", 20))
            using (var stream = new MemoryStream())
            {
                graphics.Clear(Color.White);
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString("Which shape is immediately to the left of the green triangle?", font, Brushes.Black, new RectangleF(30, 25, 840, 100));
                graphics.FillRectangle(Brushes.Red, 90, 200, 120, 120);
                graphics.FillEllipse(Brushes.Blue, 370, 200, 120, 120);
                graphics.FillPolygon(Brushes.Green, new[] { new Point(710, 200), new Point(650, 320), new Point(770, 320) });
                graphics.DrawString("1. Red square", font, Brushes.Black, 30, 400);
                graphics.DrawString("2. Blue circle", font, Brushes.Black, 310, 400);
                graphics.DrawString("3. Green triangle", font, Brushes.Black, 590, 400);
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }

        static int Check(LocalQwen model, string label, string format, string expected, params byte[][] frames)
        {
            var elapsed = Stopwatch.StartNew();
            try
            {
                string answer = model.AnswerAsync(frames, format, CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine("{0}: {1} (expected {2}, {3:F1}s)", label, answer, expected, elapsed.Elapsed.TotalSeconds);
                return answer == expected ? 0 : 1;
            }
            catch (Exception error)
            {
                Console.WriteLine("{0}: {1}: {2} ({3:F1}s)", label, error.GetType().Name, error.Message, elapsed.Elapsed.TotalSeconds);
                return 1;
            }
        }

        public static int Main(string[] args)
        {
            if (args.Length != 1 || !Directory.Exists(args[0]))
            {
                Console.Error.WriteLine("Usage: LiveQwenChecks.exe <portable Qwed folder>");
                return 2;
            }
            int failures = 0;
            using (var model = new LocalQwen(args[0]))
            {
                failures += Check(model, "MC", "MC", "2", Screenshot("What is 2 + 2?\n\n1. 3\n2. 4\n3. 5"));
                failures += Check(model, "MCMA", "MCMA", "1, 3", Screenshot("Select all even numbers.\n\n1. 2\n2. 3\n3. 4"));
                failures += Check(model, "Table", "Table", "L, R", TableScreenshot());
                failures += Check(model, "Multi", "MC", "2",
                    Screenshot("What is 7 minus 3?\n\nThe answer choices are in the next view."),
                    Screenshot("Choices for the same question:\n\n1. 2\n2. 4\n3. 6"));
                failures += Check(model, "Bahasa Indonesia vocabulary", "MC", "2",
                    Screenshot("Bacalah kalimat berikut.\nRina rajin membaca sehingga wawasannya luas.\n\nApa makna kata 'wawasan'?\n\n1. Penglihatan\n2. Pengetahuan\n3. Perjalanan"));
                failures += Check(model, "Bahasa Indonesia main idea", "MC", "3",
                    Screenshot("Sampah plastik sulit terurai.\nPenggunaannya perlu dikurangi.\n\nApa gagasan utama paragraf tersebut?\n\n1. Plastik mudah terurai.\n2. Penggunaan plastik harus ditambah.\n3. Penggunaan plastik perlu dikurangi."));
                failures += Check(model, "Bahasa Indonesia MCMA", "MCMA", "1, 3",
                    Screenshot("Pilih semua kalimat tanya.\n\n1. Siapa namamu?\n2. Rina sedang membaca.\n3. Kapan kamu datang?"));
                failures += Check(model, "Diagram spatial reasoning", "MC", "2", DiagramScreenshot());
                failures += Check(model, "Blank capture", "MC", "No answer", Screenshot(""));
            }
            Console.WriteLine("Live model checks: {0}/9 passed.", 9 - failures);
            return failures == 0 ? 0 : 1;
        }
    }
}
