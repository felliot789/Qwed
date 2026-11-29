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
            Check(parse("MCMA", 1, "10, 2, 4") == "2, 4, 10", "canonical MCMA");
            Check(parse("Table", 1, "r, L, R") == "R, L, R", "row order");
            Check(parse("MC", .84, "1") == "Uncertain", "low confidence");
            Check(parse("MC", .99, "") == "Uncertain", "no keys");
            Check(LocalQwen.ReadCompletion(Completion(new { status = "no_action", confidence = 1, answer = "" }), "MC") == "No answer", "no question");
            Check(LocalQwen.ReadCompletion(Completion(new { status = "no_action", confidence = .84, answer = "" }), "MC") == "Uncertain", "low-confidence no question");
            Check(LocalQwen.ReadCompletion(Completion(new { status = "uncertain", confidence = 1, answer = "" }), "MC") == "Uncertain", "uncertain");
            Throws<InvalidDataException>(() => LocalQwen.ReadCompletion(Completion(new { status = "no_action" }), "MC"));
            Throws<InvalidDataException>(() => parse("MC", 1, "1, 2"));
            Throws<InvalidDataException>(() => parse("MCMA", 1, "3, 3"));
            Throws<InvalidDataException>(() => parse("Table", 1, "L, 3"));
            Throws<InvalidDataException>(() => LocalQwen.ReadCompletion(Completion(new { status = "answer" }, "length"), "MC"));
        }

        static void RequestContract()
        {
            var build = typeof(LocalQwen).GetMethod("BuildRequest", BindingFlags.Instance | BindingFlags.NonPublic);
            using (var qwen = new LocalQwen(AppDomain.CurrentDomain.BaseDirectory))
            foreach (string format in new[] { "MC", "MCMA", "Table" })
            {
                byte[] bytes = (byte[])build.Invoke(qwen, new object[] { new[] { new byte[] { 1 } }, format, CancellationToken.None });
                var request = (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(bytes));
                var template = (Dictionary<string, object>)request["chat_template_kwargs"];
                Check(Equals(template["enable_thinking"], true), "Requests allow reasoning before answer keys");
                Check(Convert.ToInt32(request["max_tokens"]) >= 1024, "Reasoning leaves room for the final answer");
                var response = (Dictionary<string, object>)request["response_format"];
                var schema = (Dictionary<string, object>)response["schema"];
                var properties = (Dictionary<string, object>)schema["properties"];
                var answer = (Dictionary<string, object>)properties["answer"];
                string pattern = (string)answer["pattern"];
                Func<string, bool> matches = value => System.Text.RegularExpressions.Regex.IsMatch(value, pattern);
                Check(matches(""), "Non-answer can be empty");
                Check(matches(format == "Table" ? "L, R" : format == "MC" ? "2" : "1, 3"), "Expected keys match schema");
                Check(!matches(format == "Table" ? "True, False" : "0"), "Invalid keys rejected by schema");
                Check(format != "MC" || !matches("1, 3"), "MC schema only allows one key");
                Check(Encoding.UTF8.GetString(bytes).Contains("Read every view and solve the complete question"), "Ordered complete question instruction");
            }
        }

        // The test executable doubles as a loopback-only server with the same command-line contract.
        static void Serve(string[] args)
        {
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
                        answer = "3, 1";
                    }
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
