using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Qwed.Tests
{
    static class BundleChecks
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static int checks;

        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }

        static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        static void ChangeManifest(string path, Action<Dictionary<string, object>> change)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            using (var reader = new BinaryReader(file, Encoding.UTF8, true))
            using (var writer = new BinaryWriter(file, Encoding.UTF8, true))
            {
                file.Position = file.Length - 68;
                long offset = reader.ReadInt64();
                int length = reader.ReadInt32();
                long payload = reader.ReadInt64();
                file.Position = offset;
                var manifest = (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(reader.ReadBytes(length)));
                change(manifest);
                byte[] bytes = Encoding.UTF8.GetBytes(Json.Serialize(manifest));
                file.SetLength(offset);
                file.Position = offset;
                writer.Write(bytes);
                writer.Write(offset);
                writer.Write(bytes.Length);
                writer.Write(payload);
                using (var sha = SHA256.Create()) writer.Write(sha.ComputeHash(bytes));
                writer.Write(Encoding.ASCII.GetBytes("QWED-BUNDLE-V2!!"));
            }
        }

        static Dictionary<string, object> Entry(Dictionary<string, object> manifest, int index)
        {
            return (Dictionary<string, object>)((object[])manifest["Files"])[index];
        }

        static void DeleteTestTree(string path, string build)
        {
            string full = Path.GetFullPath(path);
            Check(full.StartsWith(build + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Cleanup stays inside .qwed-build");
            Check((File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0, "Cleanup root is not linked");
            foreach (string item in Directory.EnumerateFileSystemEntries(full, "*", SearchOption.AllDirectories))
                Check((File.GetAttributes(item) & FileAttributes.ReparsePoint) == 0, "Cleanup entries are not linked");
            Directory.Delete(full, true);
        }

        public static int Main()
        {
            string build = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (Path.GetFileName(build) != ".qwed-build") throw new Exception("Build this check inside .qwed-build.");
            string work = Path.Combine(build, "bundle-check-" + Guid.NewGuid().ToString("N"));
            string assets = Path.Combine(work, "assets"), temp = Path.Combine(work, "temp");
            Directory.CreateDirectory(Path.Combine(assets, "runtime"));
            Directory.CreateDirectory(temp);
            string stub = Path.Combine(work, "stub.exe"), bundle = Path.Combine(work, "single.exe");
            File.WriteAllBytes(stub, Encoding.ASCII.GetBytes("MZ test stub"));
            File.WriteAllBytes(Path.Combine(assets, "runtime", "model.gguf"), Enumerable.Range(0, 200000).Select(n => (byte)n).ToArray());
            File.WriteAllText(Path.Combine(assets, "runtime", "Unicode Ω.txt"), "Portable model contents Ω");
            File.WriteAllText(Path.Combine(assets, "uninstall.ps1"), "# test helper");
            foreach (string name in new[] { "Qwed.exe", "settings.xml", ".qwed-portable", ".qwed-private", ".qwed-owner" })
                File.WriteAllText(Path.Combine(assets, name), "Must not be bundled");
            string sentinel = Path.Combine(work, "keep.txt");
            File.WriteAllText(sentinel, "Preserve sibling");
            try
            {
                Check(!PortableBundle.IsBundled(stub), "Plain executable is not bundled");
                Throws<ArgumentException>(() => PortableBundle.Pack(stub, Path.Combine(assets, "inside.exe"), assets));
                PortableBundle.Pack(stub, bundle, assets);
                Check(PortableBundle.IsBundled(bundle), "Packed executable recognized");
                PortableBundle.Pack(stub, bundle, assets);
                Check(PortableBundle.IsBundled(bundle), "Existing bundle replaced atomically");
                long last = -1, expected = -1;
                string runtime = PortableBundle.Extract(bundle, temp, CancellationToken.None, (done, total) =>
                {
                    Check(done >= last && done <= total, "Monotonic bounded extraction progress");
                    last = done; expected = total;
                });
                Check(last == expected && last > 200000, "Progress reaches complete payload length");
                Check(File.ReadAllBytes(Path.Combine(runtime, "runtime", "model.gguf")).SequenceEqual(File.ReadAllBytes(Path.Combine(assets, "runtime", "model.gguf"))), "Streamed payload matches");
                Check(File.ReadAllText(Path.Combine(runtime, "runtime", "Unicode Ω.txt")) == "Portable model contents Ω", "Unicode paths and bytes preserved");
                Check(File.ReadAllText(Path.Combine(runtime, ".qwed-private")) == "Qwed private runtime v2", "Private marker is exact");
                string[] owner = File.ReadAllLines(Path.Combine(runtime, ".qwed-owner"));
                using (var process = Process.GetCurrentProcess())
                    Check(owner.Length == 2 && owner[0] == process.Id.ToString() && owner[1] == process.StartTime.ToUniversalTime().Ticks.ToString(), "Owner lease identifies current process start");
                Check(Directory.GetAccessControl(runtime).AreAccessRulesProtected, "Runtime ACL does not inherit shared-parent access");
                Check(!File.Exists(Path.Combine(runtime, "settings.xml")) && !File.Exists(Path.Combine(runtime, "Qwed.exe")) && !File.Exists(Path.Combine(runtime, ".qwed-portable")), "Mutable settings and managed runner are excluded");
                File.WriteAllText(Path.Combine(runtime, ".qwed-private"), "Wrong marker");
                Throws<InvalidDataException>(() => PortableBundle.RemoveExtracted(runtime));
                Check(Directory.Exists(runtime), "Invalid removal marker preserves runtime");
                File.WriteAllText(Path.Combine(runtime, ".qwed-private"), "Qwed private runtime v2");
                PortableBundle.RemoveExtracted(runtime);
                Check(!Directory.Exists(runtime), "Validated runtime removal succeeds");
                Throws<InvalidDataException>(() => PortableBundle.RemoveExtracted(work));

                string bad = Path.Combine(work, "bad.exe");
                Action<Action<Dictionary<string, object>>> reject = mutation =>
                {
                    File.Copy(bundle, bad, true);
                    ChangeManifest(bad, mutation);
                    Check(!PortableBundle.IsBundled(bad), "Invalid manifest rejected during detection");
                    Throws<InvalidDataException>(() => PortableBundle.Extract(bad, temp, CancellationToken.None, null));
                    Check(Directory.GetDirectories(temp).Length == 0, "Invalid metadata creates no runtime folder");
                };
                reject(manifest => manifest["Version"] = 99);
                reject(manifest => Entry(manifest, 0)["Length"] = Int64.MaxValue);
                reject(manifest => Entry(manifest, 0)["Offset"] = -1);
                reject(manifest => Entry(manifest, 1)["Path"] = Entry(manifest, 0)["Path"]);
                foreach (string invalid in new[] { "../escape.txt", "C:/escape.txt", "a/../escape.txt", "NUL.txt", "name ", ".qwed-private", ".qwed-owner", "runtime\\bad.txt" })
                {
                    string name = invalid;
                    reject(manifest => Entry(manifest, 0)["Path"] = name);
                }
                File.Copy(bundle, bad, true);
                using (var file = new FileStream(bad, FileMode.Open, FileAccess.Write)) file.SetLength(file.Length - 1);
                Check(!PortableBundle.IsBundled(bad), "Truncated footer rejected");
                Throws<InvalidDataException>(() => PortableBundle.Extract(bad, temp, CancellationToken.None, null));

                File.Copy(bundle, bad, true);
                using (var file = new FileStream(bad, FileMode.Open, FileAccess.ReadWrite))
                {
                    file.Position = new FileInfo(stub).Length;
                    int value = file.ReadByte();
                    file.Position--;
                    file.WriteByte((byte)(value ^ 1));
                }
                Check(PortableBundle.IsBundled(bad), "Detection checks manifest without rereading multi-GB payload");
                Throws<InvalidDataException>(() => PortableBundle.Extract(bad, temp, CancellationToken.None, null));
                Check(Directory.GetDirectories(temp).Length == 0, "Corrupt payload extraction is cleaned");
                using (var stop = new CancellationTokenSource())
                {
                    Throws<OperationCanceledException>(() => PortableBundle.Extract(bundle, temp, stop.Token, (done, total) => { if (done > 0) stop.Cancel(); }));
                    Check(Directory.GetDirectories(temp).Length == 0, "Cancelled extraction is cleaned");
                }
                Throws<InvalidOperationException>(() => PortableBundle.Extract(bundle, temp, CancellationToken.None, (done, total) => { throw new InvalidOperationException("Progress callback closed"); }));
                Check(Directory.GetDirectories(temp).Length == 0, "Failed progress callback is cleaned");
                Check(File.ReadAllText(sentinel) == "Preserve sibling", "Extraction failures preserve unrelated files");
                Console.WriteLine("Bundle streaming, paths, bounds, integrity, ownership and cancellation checks passed ({0} assertions).", checks);
            }
            finally { DeleteTestTree(work, build); }
            return 0;
        }
    }
}
