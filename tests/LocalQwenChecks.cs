using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qwed.Tests
{
    static class LocalQwenChecks
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static string Completion(object answer, string finish = "stop")
        {
            return Json.Serialize(new { choices = new[] { new {
                finish_reason = finish, message = new { content = Json.Serialize(answer) }
            } } });
        }

        static void Check(bool passed, string message) { if (!passed) throw new Exception(message); }
        static void Throws<T>(Action check) where T : Exception
        {
            try { check(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        static void Decisions()
        {
            Func<string, double, string, string> parse = (format, score, keys) =>
                LocalQwen.ReadCompletion(Completion(new { status = "answer", confidence = score, answer = keys }), format);
            Check(parse("MC", .85, "2") == "2", "MC and confidence boundary");
            Check(parse("MCMA", 1, "N, Y, N, Y, N, N, N, N, N, Y") == "2, 4, 10", "MCMA flags map to ascending option positions");
            Check(parse("MCMA", 1, "y, n, y") == "1, 3", "MCMA flag normalization");
            Check(parse("MCMA", 1, "N, N, N") == "Uncertain", "MCMA without selected rows is uncertain");
            Check(parse("MCMA", .84, "Y, N, Y") == "Uncertain · 1, 3", "Low-confidence MCMA keys stay visible");
            Check(parse("Table", 1, "r, L, R") == "R, L, R", "row order");
            Check(parse("Numeric", .85, "0.04 H") == "0.04 H", "Numeric value and unit");
            Check(parse("Numeric", .80, "0,4 T") == "Uncertain · 0,4 T", "Numeric uncertainty keeps the value");
            Throws<InvalidDataException>(() => parse("Numeric", 1, "one volt"));
            Check(parse("MC", .84, "1") == "Uncertain · 1", "Low-confidence MC key stays visible");
            Check(parse("Table", .84, "L, R") == "Uncertain · L, R", "Low-confidence table keys stay visible");
            Check(parse("MC", .99, "") == "Uncertain", "no keys");
            Check(LocalQwen.ReadCompletion(Completion(new { status = "no_action", confidence = 1, answer = "" }), "MC") == "No answer", "no question");
            Check(LocalQwen.ReadCompletion(Completion(new { status = "no_action", confidence = .84, answer = "" }), "MC") == "Uncertain", "low-confidence no question");
            Check(LocalQwen.ReadCompletion(Completion(new { status = "uncertain", confidence = 1, answer = "" }), "MC") == "Uncertain", "uncertain");
            Throws<InvalidDataException>(() => LocalQwen.ReadCompletion(Completion(new { status = "no_action", confidence = 1, answer = "2" }), "MC"));
            Check(LocalQwen.ReadCompletion(Completion(new { status = "uncertain", confidence = 1, answer = "L, R" }), "Table") == "Uncertain · L, R", "Explicit uncertainty keeps valid keys");
            Throws<InvalidDataException>(() => parse("Table", .84, "L, 3"));
            Throws<InvalidDataException>(() => LocalQwen.ReadCompletion(Completion(new { status = "no_action" }), "MC"));
            Throws<InvalidDataException>(() => parse("MC", 1, "1, 2"));
            Throws<InvalidDataException>(() => parse("MCMA", 1, "Y, 3"));
            Throws<InvalidDataException>(() => parse("MCMA", 1, "Y, , N"));
            Throws<InvalidDataException>(() => parse("Table", 1, "L, 3"));
            Throws<InvalidDataException>(() => LocalQwen.ReadCompletion(Completion(new { status = "answer" }, "length"), "MC"));
        }

        static void RequestContract()
        {
            var build = typeof(LocalQwen).GetMethod("BuildRequest", BindingFlags.Instance | BindingFlags.NonPublic);
            using (var qwen = new LocalQwen(AppDomain.CurrentDomain.BaseDirectory))
            foreach (string format in new[] { "MC", "MCMA", "Table", "Numeric" })
            {
                byte[] bytes = (byte[])build.Invoke(qwen, new object[] { new[] { new byte[] { 1 } }, format, CancellationToken.None });
                var request = (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(bytes));
                var template = (Dictionary<string, object>)request["chat_template_kwargs"];
                Check(Equals(template["enable_thinking"], format == "Table"), "Single-image MC and MCMA use direct answers");
                Check(Convert.ToInt32(request["max_tokens"]) == (format == "Table" ? 512 : 128), "Bounded reasoning and answer keys");
                Check(Equals(request["cache_prompt"], false), "Every question starts with fresh prompt state");
                var messages = (object[])request["messages"];
                Check(messages.Length == 1 && Equals(((Dictionary<string, object>)messages[0])["role"], "user"), "One current question without conversation history");
                var response = (Dictionary<string, object>)request["response_format"];
                var schema = (Dictionary<string, object>)response["schema"];
                var properties = (Dictionary<string, object>)schema["properties"];
                var answer = (Dictionary<string, object>)properties["answer"];
                string pattern = (string)answer["pattern"];
                Func<string, bool> matches = value => System.Text.RegularExpressions.Regex.IsMatch(value, pattern);
                Check(matches(""), "Missing keys are represented by an empty answer");
                Check(matches(format == "Table" ? "L, R" : format == "MC" ? "2" : format == "Numeric" ? "0.008 N" : "Y, N, Y"), "Expected keys match schema");
                Check(!matches(format == "Numeric" ? "1, 2" : format == "Table" ? "True, False" : "0"), "Invalid keys rejected by schema");
                Check(format != "MC" || !matches("1, 3"), "MC schema only allows one key");
                Check(Encoding.UTF8.GetString(bytes).Contains("Read every view and solve the complete question"), "Ordered complete question instruction");
                Check(!properties.ContainsKey("reason"), "No duplicate public explanation in the response");
                var keyedStatuses = (Dictionary<string, object>)properties["status"];
                Check(((object[])keyedStatuses["enum"]).Contains("uncertain"), "Explicit uncertainty can contain formatted keys");
                bytes = (byte[])build.Invoke(qwen, new object[] { new[] { new byte[] { 1 }, new byte[] { 2 } }, format, CancellationToken.None });
                request = (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(bytes));
                Check(Equals(((Dictionary<string, object>)request["chat_template_kwargs"])["enable_thinking"], true), "Multi-view requests use the same bounded reasoning");
                messages = (object[])request["messages"];
                var content = (object[])((Dictionary<string, object>)messages[0])["content"];
                Check(content.Length == 3 && Equals(((Dictionary<string, object>)content[0])["type"], "text"), "The task precedes the ordered images");
            }
        }

        // The test executable doubles as a loopback-only server with the same command-line contract.
        static void Serve(string[] args)
        {
            Check(args[Array.IndexOf(args, "--ctx-size") + 1] == "12288", "Context fits sixteen bounded images and the answer");
            Check(args[Array.IndexOf(args, "--image-max-tokens") + 1] == "448", "Bounded visual input");
            Check(args[Array.IndexOf(args, "--reasoning-budget") + 1] == "384", "Bounded Qwen reasoning");
            Check(args[Array.IndexOf(args, "--cache-ram") + 1] == "0", "No accumulating RAM prompt cache");
            Check(args[Array.IndexOf(args, "--lazy-mode") + 1] == "on" && args.Contains("--no-repack"), "Lookup embeddings stay lazy without duplicate weight buffers");
            string alias = args[Array.IndexOf(args, "--alias") + 1];
            string auth = "Authorization: Bearer " + args[Array.IndexOf(args, "--api-key") + 1];
            int port = Int32.Parse(args[Array.IndexOf(args, "--port") + 1], CultureInfo.InvariantCulture);
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            while (true)
            using (TcpClient client = listener.AcceptTcpClient())
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
            {
                string method = reader.ReadLine(), header;
                bool authorized = false, expectContinue = false;
                int length = 0;
                while (!String.IsNullOrEmpty(header = reader.ReadLine()))
                {
                    if (header.Equals(auth, StringComparison.OrdinalIgnoreCase)) authorized = true;
                    if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        length = Int32.Parse(header.Substring(15).Trim(), CultureInfo.InvariantCulture);
                    if (header.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0) expectContinue = true;
                }
                Check(authorized, "Missing per-instance bearer key");
                if (expectContinue)
                {
                    byte[] ack = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(ack, 0, ack.Length);
                }
                string result;
                if (method.StartsWith("GET /v1/models "))
                    result = Json.Serialize(new { data = new[] { new { id = alias } } });
                else
                {
                    Check(method.StartsWith("POST /v1/chat/completions "), "Unexpected endpoint");
                    var chars = new char[length];
                    Check(reader.ReadBlock(chars, 0, length) == length, "Incomplete request");
                    string body = new string(chars);
                    if (body.Contains("data:image/png;base64,/w==")) Thread.Sleep(30000);
                    string answer = Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
                    if (body.Contains("MCMA:"))
                    {
                        int first = body.IndexOf("data:image/png;base64,AQ==", StringComparison.Ordinal);
                        int second = body.IndexOf("data:image/png;base64,Ag==", StringComparison.Ordinal);
                        Check(first >= 0 && first < second, "Multi image order or encoding");
                        answer = "Y, N, Y";
                    }
                    else Check(!body.Contains("data:image/png;base64,Ag=="), "Previous question images are not carried into the next request");
                    result = Completion(new { status = "answer", confidence = .99, answer = answer });
                }
                byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: " +
                    Encoding.ASCII.GetByteCount(result) + "\r\n\r\n" + result);
                stream.Write(response, 0, response.Length);
            }
        }

        static void Lifecycle()
        {
            string executable = Assembly.GetExecutingAssembly().Location;
            string dir = Path.Combine(Path.GetDirectoryName(executable), "local-qwen-test-" + Guid.NewGuid().ToString("N"));
            string runtime = Path.Combine(dir, "runtime"), llama = Path.Combine(runtime, "llama"), models = Path.Combine(runtime, "models");
            string child = Path.Combine(llama, "llama-server.exe"), model = Path.Combine(models, "model.gguf"), projector = Path.Combine(models, "mmproj.gguf");
            var one = new[] { new byte[] { 1 } };
            Directory.CreateDirectory(llama);
            Directory.CreateDirectory(models);
            try
            {
                using (var qwen = new LocalQwen(dir))
                {
                    Throws<FileNotFoundException>(() => qwen.AnswerAsync(one, "MC", CancellationToken.None).GetAwaiter().GetResult());
                    File.Copy(executable, child);
                    File.WriteAllBytes(model, new byte[0]);
                    File.WriteAllBytes(projector, new byte[0]);
                    Func<string> pid = () => qwen.AnswerAsync(one, "MC", CancellationToken.None).GetAwaiter().GetResult();
                    string firstPid = pid();
                    var ordered = new[] { new byte[] { 1 }, new byte[] { 2 } };
                    Check(qwen.AnswerAsync(ordered, "MCMA", CancellationToken.None).GetAwaiter().GetResult() == "1, 3", "one ordered request");
                    Check(pid() == firstPid, "server reused");
                    using (var stop = new CancellationTokenSource())
                    {
                        var pending = qwen.AnswerAsync(new[] { new byte[] { 255 } }, "MC", stop.Token);
                        Throws<InvalidOperationException>(() => pid());
                        stop.CancelAfter(250);
                        Throws<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
                        Check(pid() != firstPid, "cancelled worker released");
                    }
                    var shutdown = qwen.AnswerAsync(new[] { new byte[] { 255 } }, "MC", CancellationToken.None);
                    qwen.Dispose();
                    Throws<OperationCanceledException>(() => shutdown.GetAwaiter().GetResult());
                    Throws<ObjectDisposedException>(() => pid());
                }
            }
            finally
            {
                foreach (string file in new[] { child, model, projector }) File.Delete(file);
                foreach (string folder in new[] { llama, models, runtime, dir }) Directory.Delete(folder);
            }
        }

        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--model") { Serve(args); return 0; }
            Decisions();
            RequestContract();
            Lifecycle();
            Console.WriteLine("Local Qwen response, request, cancellation, reuse and shutdown checks passed.");
            return 0;
        }
    }
}
