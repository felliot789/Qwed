using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using ImageFormat = System.Drawing.Imaging.ImageFormat;

namespace Qwed
{
    static class LocalPhysics
    {
        const string Number = @"([0-9]+(?:[,.][0-9]+)?)";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly Regex Choice = new Regex(@"^\s*(?:([A-Ha-h])[.)]|(\d+)[.)]|\(([A-Ha-h])\))\s*(.+)$");

        sealed class Calculation
        {
            internal decimal Value;
            internal string Unit;
            internal decimal[] Facts;
            internal bool Assumed;

            internal Calculation(decimal value, string unit, params decimal[] facts)
            {
                Value = value;
                Unit = unit;
                Facts = facts;
            }
        }

        sealed class Reading
        {
            internal Calculation Calculation;
            internal string Answer;
            internal string[] Options;

            internal bool AgreesWith(Reading other)
            {
                return Answer == other.Answer && Calculation.Unit == other.Calculation.Unit &&
                    Calculation.Value == other.Calculation.Value && Calculation.Assumed == other.Calculation.Assumed &&
                    Options.Take(other.Options.Length).SequenceEqual(other.Options.Take(Options.Length)) &&
                    Calculation.Facts.SequenceEqual(other.Calculation.Facts);
            }
        }

        internal static async Task<string> AnswerAsync(byte[][] frames, string format, CancellationToken token,
            Func<IList<byte[]>, string, CancellationToken, Task<string>> fallback)
        {
            token.ThrowIfCancellationRequested();
            if (frames.Length == 1 && (format == "MC" || format == "Numeric"))
            {
                var readings = await Task.Run(() => ReadImagesAsync(frames[0], token), token).ConfigureAwait(false);
                string checkedAnswer = Resolve(readings, format);
                if (checkedAnswer != null) return checkedAnswer;
            }
            string answer = await fallback(frames, format, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return MarkTentative(answer);
        }

        internal static async Task<string> AnswerWithNotebookAsync(byte[][] frames, string format, CancellationToken token,
            LocalQwen model, PhysicsNotebook notebook, PhysicsNotebook.Trace trace = null)
        {
            token.ThrowIfCancellationRequested();
            if (trace != null) { trace.pack = notebook.Identity; trace.route = "model"; }
            if (frames.Length != 1 || (format != "MC" && format != "Numeric"))
                return await AnswerAsync(frames, format, token, model.AnswerAsync).ConfigureAwait(false);

            var readings = await Task.Run(() => ReadImagesAsync(frames[0], token), token).ConfigureAwait(false);
            string checkedAnswer = Resolve(readings, format);
            if (checkedAnswer != null)
            {
                if (trace != null) trace.route = "calculator";
                return checkedAnswer;
            }
            var stems = readings.Select(lines => String.Join(" ", lines.TakeWhile(line =>
            {
                var match = Choice.Match(line);
                return !match.Success || (match.Groups[2].Success && !Regex.IsMatch(match.Groups[4].Value, @"^\s*[+-]?[0-9]"));
            })));
            var rules = notebook.Retrieve(stems);
            if (trace != null) trace.retrieved = rules.Select(rule => rule.id).ToArray();
            if (rules.Length > 0)
            {
                if (trace != null) trace.route = "rule guidance";
                string[] options = format == "MC" ? AgreedOptions(readings) : null;
                return await notebook.AnswerAsync(frames, format, options, rules, model, token, trace).ConfigureAwait(false);
            }
            return MarkTentative(await model.AnswerWithoutDeadlineAsync(frames, format, token).ConfigureAwait(false));
        }

        static string MarkTentative(string answer)
        {
            return answer == "No answer" || answer.StartsWith("Uncertain", StringComparison.Ordinal)
                ? answer : "Uncertain · " + answer;
        }

        static async Task<List<string[]>> ReadImagesAsync(byte[] png, CancellationToken token)
        {
            var readings = new List<string[]>();
            try
            {
                var engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null) return readings;
                using (var input = new MemoryStream(png))
                using (var image = new Bitmap(input))
                {
                    int largestSide = Math.Max(image.Width, image.Height);
                    var sizes = new HashSet<int>();
                    foreach (double scale in largestSide > 1024 ? new[] { 1.0, 1.5, 2, 3, 4 } : new[] { 1.0, 2, 3, 4 })
                    {
                        token.ThrowIfCancellationRequested();
                        int side = (int)Math.Min(largestSide * scale, Math.Min(4096, OcrEngine.MaxImageDimension));
                        if (!sizes.Add(side)) break;
                        byte[] bytes = side == largestSide ? png : Resize(image, side / (double)largestSide);
                        using (var stream = new InMemoryRandomAccessStream())
                        {
                            using (var writer = new DataWriter(stream))
                            {
                                writer.WriteBytes(bytes);
                                await Complete(writer.StoreAsync()).ConfigureAwait(false);
                                writer.DetachStream();
                            }
                            stream.Seek(0);
                            var decoder = await Complete(BitmapDecoder.CreateAsync(stream)).ConfigureAwait(false);
                            using (var bitmap = await Complete(decoder.GetSoftwareBitmapAsync()).ConfigureAwait(false))
                            {
                                var result = await Complete(engine.RecognizeAsync(bitmap)).ConfigureAwait(false);
                                readings.Add(result.Lines.Select(line => line.Text).ToArray());
                            }
                        }
                    }
                }
                token.ThrowIfCancellationRequested();
                return readings;
            }
            catch (System.Runtime.InteropServices.ExternalException) { }
            catch (TypeLoadException) { }
            catch (NotSupportedException) { }
            catch (NotImplementedException) { }
            catch (FileNotFoundException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            return new List<string[]>();
        }

        static byte[] Resize(Bitmap original, double scale)
        {
            using (var image = new Bitmap(Math.Max(1, (int)Math.Round(original.Width * scale)),
                Math.Max(1, (int)Math.Round(original.Height * scale)), PixelFormat.Format24bppRgb))
            using (var output = new MemoryStream())
            {
                using (var graphics = Graphics.FromImage(image))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(original, 0, 0, image.Width, image.Height);
                }
                image.Save(output, ImageFormat.Png);
                return output.ToArray();
            }
        }

        static Task<T> Complete<T>(IAsyncOperation<T> operation)
        {
            var task = new TaskCompletionSource<T>();
            operation.Completed = (completed, status) =>
            {
                try { task.SetResult(completed.GetResults()); }
                catch (Exception error) { task.SetException(error); }
            };
            return task.Task;
        }

        internal static string Resolve(IEnumerable<string[]> views, string format)
        {
            Reading first = null;
            int votes = 0;
            foreach (string[] view in views)
            {
                Reading candidate = Read(view, format);
                if (candidate == null) continue;
                if (first != null && !first.AgreesWith(candidate)) return null;
                if (first != null && candidate.Options.Length < first.Options.Length) continue;
                if (first == null || candidate.Options.Length > first.Options.Length)
                {
                    first = candidate;
                    votes = 0;
                }
                votes++;
            }
            if (first == null) return null;
            return (votes < 2 || first.Calculation.Assumed ? "Uncertain · " : "") + first.Answer;
        }

        static string[] ReadOptions(string[] lines, out int choiceStart)
        {
            choiceStart = lines.Length;
            var options = new List<string>();
            bool ended = false;
            bool numbered = false;
            for (int i = 0; i < lines.Length; i++)
            {
                Match match = Choice.Match(lines[i]);
                // A numbered question stem can also start with a number and period.
                if (!match.Success || !Regex.IsMatch(match.Groups[4].Value, @"^\s*[+-]?[0-9]"))
                {
                    if (match.Success && (!match.Groups[2].Success || options.Count > 0)) return null;
                    if (options.Count > 0) ended = true;
                    continue;
                }
                if (ended) return null;
                if (options.Count == 0) numbered = match.Groups[2].Success;
                else if (numbered != match.Groups[2].Success) return null;
                string label = match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value;
                string expected = match.Groups[2].Success ? (options.Count + 1).ToString(Invariant) :
                    ((char)('A' + options.Count)).ToString();
                if (!label.Equals(expected, StringComparison.OrdinalIgnoreCase)) return null;
                if (options.Count == 0) choiceStart = i;
                options.Add(match.Groups[4].Value.Trim());
            }
            return options.Count >= 2 && options.Count <= 8 ? options.ToArray() : null;
        }

        static string[] AgreedOptions(IEnumerable<string[]> readings)
        {
            var options = readings.Select(lines => { int start; return ReadOptions(lines, out start); })
                .Where(choices => choices != null).OrderByDescending(choices => choices.Length).ToArray();
            if (options.Length < 2 || !options[0].SequenceEqual(options[1])) return null;
            return options.All(choices => choices.SequenceEqual(options[0].Take(choices.Length))) ? options[0] : null;
        }

        static Reading Read(string[] lines, string format)
        {
            int choiceStart = lines.Length;
            var options = format == "MC" ? ReadOptions(lines, out choiceStart) : new string[0];
            if (options == null) return null;
            if (choiceStart == 0) return null;
            // A captured worksheet may have numbered stems. Only solve one complete stem at a time.
            var stem = lines.Take(choiceStart).ToArray();
            if (stem.Count(line => Regex.IsMatch(line, @"^\s*[0-9]{1,2}[.)]\s*\p{L}")) > 1) return null;
            Calculation result = Solve(String.Join(" ", stem));
            if (result == null) return null;
            string answer;
            if (format == "MC")
            {
                int selected = 0;
                for (int i = 0; i < options.Length; i++)
                {
                    decimal option;
                    if (!TryOption(options[i], result.Unit, out option)) return null;
                    if (option != result.Value) continue;
                    if (selected != 0) return null;
                    selected = i + 1;
                }
                if (selected == 0) return null;
                answer = selected.ToString(Invariant);
            }
            else answer = result.Value.ToString("G29", Invariant) + " " + result.Unit;
            return new Reading { Calculation = result, Answer = answer, Options = options };
        }

        static bool TryOption(string text, string unit, out decimal value)
        {
            value = 0;
            Match match = Regex.Match(text, @"^([+-]?[0-9]+(?:[,.][0-9]+)?)\s*([a-zA-Z]*)$");
            if (!match.Success || !Decimal.TryParse(match.Groups[1].Value.Replace(',', '.'),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant, out value)) return false;
            string written = match.Groups[2].Value;
            if (written == "" || written == unit) return true;
            if (unit == "V" || unit == "A" || unit == "N" || unit == "H" || unit == "T")
            {
                if (written == "m" + unit) { value /= 1000; return true; }
                if (written == "k" + unit && Math.Abs(value) <= Decimal.MaxValue / 1000) { value *= 1000; return true; }
            }
            return false;
        }

        static decimal Quantity(string text, string pattern)
        {
            MatchCollection found = Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (found.Count != 1) throw new FormatException();
            return Decimal.Parse(found[0].Groups[1].Value.Replace(',', '.'), Invariant);
        }

        static bool Has(string text, string pattern)
        {
            return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static Calculation Solve(string input)
        {
            string text = Regex.Replace(input, @"\s+", " ").Trim().Replace("²", "2").Replace("⁻⁴", "-4");
            // shortcut: these recognizers cover the Indonesian worksheet forms; expand against unseen examples.
            if (Has(text, @"\b(?:grafik|diagram|tabel|gambar|pernyataan)\b")) return null;
            try
            {
                if (Has(text, @"\b(?:traff?o|transformator)\b"))
                {
                    if (Has(text, @"kuat arus (?:dalam|pada) kumparan primernya"))
                    {
                        decimal primary = Quantity(text, @"\b(?:tegangan|dari)\s+" + Number + @"\s+volt\s+menjadi\b");
                        decimal secondary = Quantity(text, @"\bmenjadi\s+" + Number + @"\s+volt\b");
                        decimal efficiency = Quantity(text, @"\befisiensi\b[^%0-9]{0,36}" + Number + @"\s*%") / 100;
                        if (primary <= 0 || secondary <= 0 || efficiency <= 0 || efficiency > 1) return null;
                        decimal power;
                        if (Has(text, @"\blampu\b"))
                        {
                            if (Quantity(text, @"\blampu\s+" + Number + @"\s+volt\b") != secondary) return null;
                            power = Quantity(text, @"\blampu\s+[0-9]+(?:[,.][0-9]+)?\s+volt\s+" + Number + @"\s+watt\b");
                        }
                        else power = secondary * Quantity(text, @"\bkumparan sekunder\s+" + Number + @"\s+A\b");
                        return new Calculation(power / (efficiency * primary), "A", primary, secondary, efficiency, power);
                    }
                    if (Has(text, @"kuat arus sekundernya") && !Has(text, @"\befisiensi\b|%|\btidak\b"))
                    {
                        decimal kw = Quantity(text, @"\binput primer\s+" + Number + @"\s+kW\b");
                        decimal voltage = Quantity(text, @"\bpada tegangan\s+" + Number + @"\s+volt\b");
                        if (voltage <= 0) return null;
                        return new Calculation(1000 * kw / voltage, "A", kw, voltage) { Assumed = !Has(text, @"\bideal\b") };
                    }
                    return null;
                }
                if (Has(text, @"jumlah\s*lilitan kumparan"))
                {
                    decimal area = Quantity(text, @"\bluas penampang\s+" + Number + @"\s+cm2\b") / 10000;
                    decimal rate = Quantity(text, @"\bberubah\s+" + Number + @"\s+Wb/m2\s+tiap detik\b");
                    decimal emf = Quantity(text, @"\bGGL induksi\s+" + Number + @"\s+mV\b") / 1000;
                    if (area <= 0 || rate <= 0) return null;
                    decimal turns = emf / (area * rate);
                    return Decimal.Truncate(turns) == turns ? new Calculation(turns, "lilitan", area, rate, emf) : null;
                }
                if (Has(text, @"energi yang tersimpan") && Has(text, @"induktansi dari kumparan"))
                {
                    decimal energy = Quantity(text, @"\b(?:ialah|sebesar)\s+" + Number + @"\s+joule\b");
                    decimal current = Quantity(text, @"\bmengalir\s+" + Number + @"\s+ampere\b");
                    return current > 0 ? new Calculation(2 * energy / (current * current), "H", energy, current) : null;
                }
                if (Has(text, @"\bkawat\b") && Has(text, @"gaya perlawanan|berapa besar medan magnet"))
                {
                    if (Has(text, @"\b(?:tidak|terbuka|sejajar|sudut)\b")) return null;
                    bool stated = Has(text, @"rangkaian tertutup.*saling tegak lurus");
                    decimal length = Quantity(text, @"\b(?:panjangnya|sepanjang)\s+" + Number + @"\s+cm\b") / 100;
                    decimal speed = Quantity(text, @"\b(?:kelajuan|laju)\s+" + Number + @"\s+m/s\b");
                    decimal resistance = Quantity(text, @"\bhambatan\s+(?:R\s*=\s*)?" + Number + @"\s+ohm\b");
                    if (length <= 0 || speed <= 0 || resistance <= 0) return null;
                    if (Has(text, @"gaya perlawanan"))
                    {
                        decimal field = Quantity(text, @"\bB\s*=\s*" + Number + @"\s+T\b");
                        return new Calculation(field * field * length * length * speed / resistance, "N", length, speed,
                            resistance, field) { Assumed = !stated };
                    }
                    if (!stated) return null;
                    decimal force = Quantity(text, @"\bgaya magnet yang melawan gerak adalah\s+" + Number + @"\s+mN\b") / 1000;
                    return new Calculation((decimal)Math.Sqrt((double)(force * resistance / (length * length * speed))),
                        "T", length, speed, resistance, force);
                }
                if (Has(text, @"induktansi diri") && Has(text, @"\binduktor\b"))
                {
                    decimal first = Quantity(text, @"\bberubah dari\s+" + Number + @"\s*A\b");
                    decimal last = Quantity(text, @"\bmenjadi\s+" + Number + @"\s*A\b");
                    decimal dt = Quantity(text, @"\bselang waktu\s+" + Number + @"\s+sekon\b");
                    decimal emf = Quantity(text, @"\bGGL induksi sebesar\s+" + Number + @"\s+volt\b");
                    return dt > 0 && first != last ? new Calculation(emf * dt / Math.Abs(last - first), "H", first, last, dt, emf) : null;
                }
                if (Has(text, @"\bfluks magnet\b") && Has(text, @"gaya gerak listrik induksi"))
                {
                    decimal turns = Quantity(text, @"\bterdiri atas\s+" + Number + @"\s+lilitan\b");
                    decimal first = Flux(text, "berubah dari");
                    decimal last = Flux(text, "menjadi");
                    decimal dt = Quantity(text, @"\bdalam waktu\s+" + Number + @"\s+milisekon\b") / 1000;
                    return turns > 0 && Decimal.Truncate(turns) == turns && dt > 0
                        ? new Calculation(turns * Math.Abs(last - first) / dt, "V", turns, first, last, dt) : null;
                }
            }
            catch (FormatException) { }
            catch (ArithmeticException) { }
            return null;
        }

        static decimal Flux(string text, string transition)
        {
            MatchCollection found = Regex.Matches(text, @"\b" + transition + @"\s+(?:" + Number +
                @"\s*[x×]\s*)?10\s*-\s*([0-9]{1,2})\s*Wb\b", RegexOptions.IgnoreCase);
            if (found.Count != 1) throw new FormatException();
            Match match = found[0];
            decimal coefficient = match.Groups[1].Success ? Decimal.Parse(match.Groups[1].Value.Replace(',', '.'), Invariant) : 1;
            int exponent = Int32.Parse(match.Groups[2].Value, Invariant);
            if (exponent > 20) throw new FormatException();
            return coefficient / (decimal)Math.Pow(10, exponent);
        }
    }
}
