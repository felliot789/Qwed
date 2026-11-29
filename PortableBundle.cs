using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Qwed
{
    internal static class PortableBundle
    {
        const long MaximumFileSize = UInt32.MaxValue;
        const int MaximumManifestSize = 1024 * 1024;
        const int FooterSize = 68;
        const string PrivateMarker = "Qwed private runtime v2";
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("QWED-BUNDLE-V2!!");

        sealed class Manifest
        {
            public int Version { get; set; }
            public Entry[] Files { get; set; }
        }

        sealed class Entry
        {
            public string Path { get; set; }
            public long Offset { get; set; }
            public long Length { get; set; }
            public string Hash { get; set; }
        }

        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaximumManifestSize, RecursionLimit = 16 };
        }

        internal static bool IsBundled(string exe)
        {
            if (!File.Exists(exe)) return false;
            try
            {
                using (var input = File.OpenRead(exe)) ReadManifest(input);
                return true;
            }
            catch (InvalidDataException) { return false; }
        }

        internal static void Pack(string stub, string destination, string assetDirectory)
        {
            string source = Path.GetFullPath(stub);
            string target = Path.GetFullPath(destination);
            string assets = Path.GetFullPath(assetDirectory);
            string assetPrefix = assets.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (String.Equals(source, target, StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(assetPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The bundle destination must be separate from its inputs.");
            CheckDirectory(assets);
            var names = new List<string>();
            var pending = new Stack<string>();
            pending.Push(assets);
            while (pending.Count != 0)
            {
                string directory = pending.Pop();
                CheckDirectory(directory);
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Bundle inputs must not contain linked files or folders.");
                    if ((attributes & FileAttributes.Directory) != 0) { pending.Push(path); continue; }
                    string name = path.Substring(assetPrefix.Length).Replace('\\', '/');
                    string filename = Path.GetFileName(path);
                    if (name.Equals("settings.xml", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Qwed.exe", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals(".qwed-portable", StringComparison.OrdinalIgnoreCase) ||
                        filename.Equals(".qwed-private", StringComparison.OrdinalIgnoreCase) ||
                        filename.Equals(".qwed-owner", StringComparison.OrdinalIgnoreCase)) continue;
                    ValidateName(name);
                    names.Add(name);
                }
            }
            names.Sort(StringComparer.Ordinal);
            if (names.Count == 0 || names.Count > 4096) throw new InvalidDataException("Invalid number of bundled files.");
            string draft = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (input.Length == 0 || input.Length > MaximumFileSize - FooterSize)
                        throw new InvalidDataException("The executable stub is too large or empty.");
                    input.CopyTo(output);
                    long payloadStart = output.Position;
                    var entries = new List<Entry>();
                    foreach (string name in names)
                    {
                        string path = Path.Combine(assets, name.Replace('/', Path.DirectorySeparatorChar));
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("A bundle input changed into a link.");
                        using (var file = File.OpenRead(path))
                        {
                            if (file.Length > MaximumFileSize - FooterSize - output.Position)
                                throw new InvalidDataException("The single executable must stay below 4 GiB.");
                            var entry = new Entry { Path = name, Offset = output.Position, Length = file.Length };
                            entry.Hash = Copy(file, output, file.Length, CancellationToken.None, null);
                            entries.Add(entry);
                        }
                    }
                    long manifestOffset = output.Position;
                    byte[] bytes = Encoding.UTF8.GetBytes(Serializer().Serialize(new Manifest { Version = 2, Files = entries.ToArray() }));
                    if (bytes.Length > MaximumManifestSize || bytes.Length + FooterSize > MaximumFileSize - output.Position)
                        throw new InvalidDataException("The bundle is too large.");
                    output.Write(bytes, 0, bytes.Length);
                    using (var writer = new BinaryWriter(output, Encoding.UTF8, true))
                    using (var sha = SHA256.Create())
                    {
                        writer.Write(manifestOffset);
                        writer.Write(bytes.Length);
                        writer.Write(payloadStart);
                        writer.Write(sha.ComputeHash(bytes));
                        writer.Write(Magic);
                    }
                }
                using (var verify = File.OpenRead(draft)) ReadManifest(verify);
                if (File.Exists(target)) File.Replace(draft, target, null);
                else File.Move(draft, target);
            }
            finally { if (File.Exists(draft)) File.Delete(draft); }
        }

        internal static string Extract(string exe, string tempParent, CancellationToken cancel, Action<long, long> progress)
        {
            cancel.ThrowIfCancellationRequested();
            string parent = Path.GetFullPath(tempParent);
            CheckDirectory(parent);
            using (var input = File.OpenRead(exe))
            {
                Manifest manifest = ReadManifest(input);
                long total = manifest.Files.Sum(entry => entry.Length), completed = 0;
                string root = Path.Combine(parent, "Qwed-" + Guid.NewGuid().ToString("N"));
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                using (var user = WindowsIdentity.GetCurrent())
                    security.AddAccessRule(new FileSystemAccessRule(user.User, FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                if (Directory.Exists(root) || File.Exists(root)) throw new IOException("The private runtime path already exists.");
                Directory.CreateDirectory(root, security);
                try
                {
                    File.WriteAllText(Path.Combine(root, ".qwed-private"), PrivateMarker, Encoding.ASCII);
                    using (var process = Process.GetCurrentProcess())
                        File.WriteAllText(Path.Combine(root, ".qwed-owner"),
                            process.Id.ToString(CultureInfo.InvariantCulture) + "\n" +
                            process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);
                    if (progress != null) progress(0, total);
                    foreach (Entry entry in manifest.Files)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string path = Path.GetFullPath(Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
                        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("A bundled path escapes its runtime folder.");
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        CheckDirectory(Path.GetDirectoryName(path));
                        input.Position = entry.Offset;
                        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            string hash = Copy(input, output, entry.Length, cancel, count =>
                            {
                                completed += count;
                                if (progress != null) progress(completed, total);
                            });
                            if (!String.Equals(hash, entry.Hash, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("A bundled file failed verification: " + entry.Path);
                        }
                    }
                    cancel.ThrowIfCancellationRequested();
                    return root;
                }
                catch
                {
                    RemoveCreatedFolder(root, parent);
                    throw;
                }
            }
        }

        internal static void RemoveExtracted(string root)
        {
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            string name = Path.GetFileName(full);
            Guid identity;
            if (!name.StartsWith("Qwed-", StringComparison.Ordinal) || !Guid.TryParseExact(name.Substring(5), "N", out identity))
                throw new InvalidDataException("The folder is not a private Qwed runtime.");
            CheckDirectory(full);
            if (!String.Equals(new DirectoryInfo(full).FullName.TrimEnd(Path.DirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The private runtime path is not canonical.");
            var pending = new Stack<string>();
            pending.Push(full);
            while (pending.Count != 0)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("The private runtime contains a linked item.");
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                }
            }
            string marker = Path.Combine(full, ".qwed-private");
            if (!File.Exists(marker) || new FileInfo(marker).Length > 128 || File.ReadAllText(marker) != PrivateMarker)
                throw new InvalidDataException("The private runtime marker could not be verified.");
            RemoveCreatedFolder(full, Path.GetDirectoryName(full));
        }

        static string Copy(Stream input, Stream output, long remaining, CancellationToken cancel, Action<int> progress)
        {
            var buffer = new byte[81920];
            using (var sha = SHA256.Create())
            {
                while (remaining != 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                    if (count == 0) throw new InvalidDataException("A bundled file is truncated.");
                    output.Write(buffer, 0, count);
                    sha.TransformBlock(buffer, 0, count, buffer, 0);
                    remaining -= count;
                    if (progress != null) progress(count);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        static Manifest ReadManifest(FileStream input)
        {
            if (input.Length < FooterSize || input.Length > MaximumFileSize)
                throw new InvalidDataException("This file has no supported Qwed bundle.");
            input.Position = input.Length - FooterSize;
            long offset, payloadStart;
            int length;
            byte[] hash;
            using (var reader = new BinaryReader(input, Encoding.UTF8, true))
            {
                offset = reader.ReadInt64();
                length = reader.ReadInt32();
                payloadStart = reader.ReadInt64();
                hash = reader.ReadBytes(32);
                if (!reader.ReadBytes(Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException("Missing Qwed bundle footer.");
            }
            if (length <= 0 || length > MaximumManifestSize || payloadStart <= 0 || offset < payloadStart ||
                offset > input.Length - FooterSize || input.Length - FooterSize - offset != length)
                throw new InvalidDataException("Invalid Qwed bundle bounds.");
            input.Position = offset;
            byte[] bytes = new byte[length];
            int read = 0;
            while (read < bytes.Length)
            {
                int count = input.Read(bytes, read, bytes.Length - read);
                if (count == 0) throw new InvalidDataException("The bundle manifest is truncated.");
                read += count;
            }
            using (var sha = SHA256.Create())
                if (!sha.ComputeHash(bytes).SequenceEqual(hash)) throw new InvalidDataException("The bundle manifest failed verification.");
            Manifest manifest;
            try { manifest = Serializer().Deserialize<Manifest>(new UTF8Encoding(false, true).GetString(bytes)); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid bundle manifest.", error); }
            catch (InvalidOperationException error) { throw new InvalidDataException("Invalid bundle manifest.", error); }
            catch (OverflowException error) { throw new InvalidDataException("Invalid bundle manifest.", error); }
            if (manifest == null || manifest.Version != 2 || manifest.Files == null || manifest.Files.Length == 0 || manifest.Files.Length > 4096)
                throw new InvalidDataException("Unsupported Qwed bundle manifest.");
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long cursor = payloadStart;
            foreach (Entry entry in manifest.Files)
            {
                if (entry == null) throw new InvalidDataException("An entry is missing.");
                ValidateName(entry.Path);
                if (!files.Add(entry.Path) || directories.Contains(entry.Path)) throw new InvalidDataException("Duplicate bundled path.");
                string parent = entry.Path;
                while (parent.LastIndexOf('/') >= 0)
                {
                    parent = parent.Substring(0, parent.LastIndexOf('/'));
                    if (files.Contains(parent)) throw new InvalidDataException("Bundled file and folder paths overlap.");
                    directories.Add(parent);
                }
                if (entry.Offset != cursor || entry.Length < 0 || entry.Length > offset - cursor ||
                    entry.Hash == null || entry.Hash.Length != 64 || entry.Hash.Any(c => !Uri.IsHexDigit(c)))
                    throw new InvalidDataException("Invalid bundled file bounds or hash.");
                cursor += entry.Length;
            }
            if (cursor != offset) throw new InvalidDataException("Unexpected data before the bundle manifest.");
            return manifest;
        }

        static void ValidateName(string path)
        {
            if (String.IsNullOrEmpty(path) || path.IndexOf('\\') >= 0)
                throw new InvalidDataException("Invalid bundled path.");
            foreach (string segment in path.Split('/'))
            {
                if (segment.Length == 0 || segment == "." || segment == ".." || segment.EndsWith(".") || segment.EndsWith(" ") ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    segment.Equals(".qwed-private", StringComparison.OrdinalIgnoreCase) || segment.Equals(".qwed-owner", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid bundled filename.");
                string device = segment.Split('.')[0].ToUpperInvariant();
                if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" || device == "CONIN$" || device == "CONOUT$" ||
                    (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && "123456789¹²³".IndexOf(device[3]) >= 0))
                    throw new InvalidDataException("A bundled filename names a Windows device.");
            }
        }

        static void CheckDirectory(string path)
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists) throw new DirectoryNotFoundException("The bundle directory does not exist: " + path);
            for (; directory != null; directory = directory.Parent)
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Bundle directories must not use linked folders.");
        }

        static void RemoveCreatedFolder(string root, string parent)
        {
            string full = Path.GetFullPath(root);
            if (!full.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(full).StartsWith("Qwed-", StringComparison.Ordinal))
                throw new InvalidDataException("The private runtime cleanup path is invalid.");
            RemoveEntry(full);
        }

        static void RemoveEntry(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0) { File.Delete(path); return; }
            if ((attributes & FileAttributes.ReparsePoint) == 0)
                foreach (string child in Directory.EnumerateFileSystemEntries(path)) RemoveEntry(child);
            Directory.Delete(path, false);
        }
    }
}
