using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

namespace EnhancedResearch.Torch
{
    internal sealed class PublishedCatalogHistory
    {
        private readonly string directory;
        private readonly Dictionary<string, ResearchEngine> loaded =
            new Dictionary<string, ResearchEngine>(StringComparer.Ordinal);

        public PublishedCatalogHistory(string root, string currentVersion)
        {
            directory = Path.Combine(root, "PublishedCatalogs");
            // Read the prior published version before the world rotates its live snapshot.
            foreach (var name in new[] { "CatalogSnapshot.xml", "CatalogSnapshot.xml.bak",
                "CatalogBeforeGroups.xml", "CatalogBeforeGroups.xml.bak" })
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                var snapshot = StateFiles.Read<CatalogSnapshot>(path);
                if (!IsVersion(snapshot.Version) || snapshot.Version == currentVersion) continue;
                string destination = ArchivePath(snapshot.Version);
                if (!File.Exists(destination)) StateFiles.Write(destination, snapshot);
            }
        }

        public ResearchEngine Find(string version)
        {
            if (!IsVersion(version)) return null;
            ResearchEngine previous;
            if (loaded.TryGetValue(version, out previous)) return previous;
            string path = ArchivePath(version);
            if (!File.Exists(path)) return null;
            var snapshot = StateFiles.Read<CatalogSnapshot>(path);
            if (snapshot.Version != version) throw new InvalidDataException("Published research catalog version mismatch.");
            previous = new ResearchEngine(new SkillCatalog(snapshot.Version, snapshot.Skills), snapshot.Timing);
            loaded.Add(version, previous);
            return previous;
        }

        private string ArchivePath(string version) { return Path.Combine(directory, version + ".xml"); }
        private static bool IsVersion(string version) { return version != null && version.Length == 64 && version.All(Uri.IsHexDigit); }
    }
}
