using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace EnhancedResearch.Core
{
    public sealed class BundleModule
    {
        public string Id;
        public string Name;
    }

    public sealed class BundleFile
    {
        public string Path;
        public long Length;
        public string Sha256;
    }

    public sealed class BundleManifest
    {
        public int Version = 1;
        public string Id;
        public List<BundleModule> Modules = new List<BundleModule>();
        public List<BundleFile> Files = new List<BundleFile>();
    }

    public sealed class ContentBundle
    {
        public const string Prefix = "EnhancedLocal_";
        public readonly BundleManifest Manifest;
        public readonly string Root;

        public ContentBundle(string root)
        {
            Root = System.IO.Path.GetFullPath(root);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 32 * 1024 * 1024 };
            using (var reader = XmlReader.Create(System.IO.Path.Combine(Root, "Bundle.xml"), settings))
                Manifest = (BundleManifest)new XmlSerializer(typeof(BundleManifest)).Deserialize(reader);
            Validate();
        }

        public static string ComputeId(BundleManifest manifest)
        {
            var canonical = new StringBuilder("EnhancedLocal.v1\n");
            foreach (var module in manifest.Modules) canonical.Append(module.Id).Append('|').Append(module.Name).Append('\n');
            foreach (var file in manifest.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
                canonical.Append(file.Path).Append('|').Append(file.Length.ToString(CultureInfo.InvariantCulture))
                    .Append('|').Append(file.Sha256).Append('\n');
            using (var hash = SHA256.Create()) return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(canonical.ToString())));
        }

        public string Token(BundleModule module) { return Prefix + Manifest.Id + "_" + module.Id; }
        public string ModulePath(BundleModule module) { return Resolve(Root, "Modules/" + module.Id); }
        public bool Matches(IEnumerable<string> names)
        {
            return names.SequenceEqual(Manifest.Modules.Select(Token), StringComparer.Ordinal);
        }
        public bool TryResolve(string name, out string path)
        {
            var module = Manifest.Modules.SingleOrDefault(m => Token(m) == name);
            path = module == null ? null : ModulePath(module);
            return module != null;
        }

        public static string Resolve(string root, string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.Contains(':') ||
                relative.Split('/').Any(s => s.Length == 0 || s == "." || s == ".." || s.EndsWith(".") || s.EndsWith(" ")) ||
                relative.IndexOfAny(new[] { '\r', '\n', '|', '\0' }) >= 0 || System.IO.Path.IsPathRooted(relative))
                throw new InvalidDataException("Unsafe content path.");
            string fullRoot = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullRoot, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
            if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Content path escaped bundle.");
            return full;
        }

        private void Validate()
        {
            if (Manifest == null || Manifest.Version != 1 || Manifest.Modules == null || Manifest.Files == null ||
                Manifest.Modules.Count == 0 || Manifest.Modules.Count > 64 || Manifest.Files.Count == 0 || Manifest.Files.Count > 100000)
                throw new InvalidDataException("Invalid content manifest.");
            var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var module in Manifest.Modules)
            {
                if (module == null || string.IsNullOrEmpty(module.Id) || module.Id.Length > 40 ||
                    module.Id.Any(c => !((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')) ||
                    string.IsNullOrWhiteSpace(module.Name) || module.Name.IndexOfAny(new[] { '\n', '\r', '|' }) >= 0 || !modules.Add(module.Id))
                    throw new InvalidDataException("Invalid or duplicate content module.");
            }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Manifest.Files)
            {
                if (file == null || file.Length < 0 || file.Sha256 == null || file.Sha256.Length != 64 ||
                    file.Sha256.Any(c => !((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))) || !paths.Add(file.Path))
                    throw new InvalidDataException("Invalid or duplicate content file.");
                string path = Resolve(Root, file.Path);
                var parts = file.Path.Split('/');
                if (parts.Length < 3 || parts[0] != "Modules" || !modules.Contains(parts[1]))
                    throw new InvalidDataException("File is outside a declared module.");
                if (!File.Exists(path) || new FileInfo(path).Length != file.Length)
                    throw new InvalidDataException("Missing or changed bundle file: " + file.Path);
                RejectLinks(path);
                using (var stream = File.OpenRead(path))
                using (var hash = SHA256.Create())
                    if (Hex(hash.ComputeHash(stream)) != file.Sha256) throw new InvalidDataException("Bundle checksum mismatch: " + file.Path);
            }
            if (Manifest.Id != ComputeId(Manifest)) throw new InvalidDataException("Content version does not match manifest.");
            // Unlisted definitions or scripts must not enter the engine outside the verified manifest.
            foreach (var module in Manifest.Modules)
            {
                string path = ModulePath(module);
                if (!Directory.Exists(System.IO.Path.Combine(path, "Data"))) throw new InvalidDataException("Module has no Data folder.");
                VerifyTree(path, paths);
            }
        }

        private void VerifyTree(string directory, HashSet<string> paths)
        {
            RejectLinks(directory);
            foreach (string file in Directory.GetFiles(directory))
            {
                RejectLinks(file);
                string relative = file.Substring(Root.TrimEnd(System.IO.Path.DirectorySeparatorChar).Length + 1).Replace('\\', '/');
                if (!paths.Contains(relative)) throw new InvalidDataException("Unlisted bundle file: " + relative);
            }
            foreach (string child in Directory.GetDirectories(directory)) VerifyTree(child, paths);
        }

        private void RejectLinks(string path)
        {
            string current = path;
            while (current != null && current.Length >= Root.Length)
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked paths are not accepted in a content bundle.");
                current = System.IO.Path.GetDirectoryName(current);
            }
        }

        public static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", ""); }
    }
}
