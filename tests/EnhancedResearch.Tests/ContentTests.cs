using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Serialization;
using EnhancedResearch.Core;

internal static class ContentTests
{
    public static void Run(Action<bool, string> check)
    {
        Action<Action, string> rejects = (action, message) => {
            bool rejected = false;
            try { action(); } catch (Exception) { rejected = true; }
            check(rejected, message);
        };
        string root = Path.Combine(AppContext.BaseDirectory, "test-bundle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Modules", "core", "Data"));
        try
        {
            string relative = "Modules/core/Data/test.sbc";
            string path = ContentBundle.Resolve(root, relative);
            File.WriteAllText(path, "<Definitions />");
            var manifest = new BundleManifest();
            manifest.Modules.Add(new BundleModule { Id = "core", Name = "Local Enhanced" });
            using (var hash = SHA256.Create())
                manifest.Files.Add(new BundleFile { Path = relative, Length = new FileInfo(path).Length,
                    Sha256 = ContentBundle.Hex(hash.ComputeHash(File.ReadAllBytes(path))) });
            manifest.Id = ContentBundle.ComputeId(manifest);
            Write(root, manifest);
            var bundle = new ContentBundle(root);
            string token = bundle.Token(manifest.Modules[0]);
            check(bundle.Matches(new[] { token }), "identical local bundle accepted without Workshop IDs");
            string resolved;
            check(bundle.TryResolve(token, out resolved) && resolved == Path.Combine(root, "Modules", "core"),
                "bundle token resolves only to packaged assets");
            check(!bundle.TryResolve("OtherLocalMod", out resolved), "unrelated local mods are not redirected");
            check(!bundle.Matches(new[] { token, token }), "duplicate bundle modules rejected");
            check(!bundle.Matches(new[] { token.Replace(manifest.Id, new string('0', 64)) }), "different client content version rejected");
            check(!bundle.Matches(new string[0]), "incomplete bundle rejected");
            foreach (string unsafePath in new[] { "../outside", "/root", Path.GetFullPath(root), "a\\b", "Modules/core/../evil", "Modules/core/file:stream", "Modules/core/file." })
                rejects(() => ContentBundle.Resolve(root, unsafePath), "unsafe bundle path rejected");
            File.WriteAllText(path, "<Definitions/ >");
            rejects(() => new ContentBundle(root), "changed packaged content rejected");
            File.WriteAllText(path, "<Definitions />");
            string extra = Path.Combine(root, "Modules", "core", "Data", "extra.sbc");
            File.WriteAllText(extra, "<Definitions />");
            rejects(() => new ContentBundle(root), "unlisted definitions cannot enter a verified bundle");
            File.Delete(extra);
            manifest.Files.Add(manifest.Files[0]); Write(root, manifest);
            rejects(() => new ContentBundle(root), "duplicate manifest paths rejected");
            manifest.Files.RemoveAt(1);
            manifest.Id = new string('0', 64); Write(root, manifest);
            rejects(() => new ContentBundle(root), "forged bundle ID rejected");
            File.WriteAllText(Path.Combine(root, "Bundle.xml"), "<!DOCTYPE BundleManifest [<!ENTITY x SYSTEM 'file:///not-read'>]><BundleManifest>&x;</BundleManifest>");
            rejects(() => new ContentBundle(root), "content manifest cannot load external entities");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Write(string root, BundleManifest manifest)
    {
        using (var stream = File.Create(Path.Combine(root, "Bundle.xml")))
            new XmlSerializer(typeof(BundleManifest)).Serialize(stream, manifest);
    }
}
