using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace EnhancedResearch.Core
{
    public sealed class ProgressStore
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(PlayerProgress));
        private readonly string directory;
        private readonly ResearchEngine engine;
        private readonly Func<string, ResearchEngine> findPublishedCatalog;

        public ProgressStore(string directory, ResearchEngine engine)
            : this(directory, engine, null) { }

        public ProgressStore(string directory, ResearchEngine engine, Func<string, ResearchEngine> findPublishedCatalog)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Research storage directory required.");
            this.directory = Path.GetFullPath(directory);
            this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
            this.findPublishedCatalog = findPublishedCatalog;
            Directory.CreateDirectory(this.directory);
        }

        public PlayerProgress LoadOrCreate(ulong steamId, DateTime nowUtc)
        {
            string path = PlayerPath(steamId);
            if (File.Exists(path))
            {
                var json = JsonFiles.Read<PlayerProgress>(path);
                ValidateIdentity(json, steamId, nowUtc);
                return json;
            }
            if (File.Exists(path + ".bak"))
                throw new InvalidDataException("Research JSON is missing but a backup exists. Administrator recovery required.");
            // Legacy XML is read-only migration input. A JSON backup always prevents fallback to stale XML.
            path = Path.Combine(directory, steamId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".xml");
            if (!File.Exists(path))
            {
                if (File.Exists(path + ".bak"))
                    throw new InvalidDataException("Research save is missing but a backup exists. Administrator recovery required.");
                return engine.NewPlayer(steamId, nowUtc);
            }
            if (new FileInfo(path).Length > JsonFiles.MaximumBytes)
                throw new InvalidDataException("Research save exceeds the storage limit.");
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = JsonFiles.MaximumBytes };
            using (var reader = XmlReader.Create(path, settings))
            {
                var result = (PlayerProgress)Serializer.Deserialize(reader);
                ValidateIdentity(result, steamId, nowUtc);
                return result;
            }
        }

        public void Save(PlayerProgress player)
        {
            engine.Validate(player);
            JsonFiles.Write(PlayerPath(player.SteamId), player);
        }

        public string PlayerPath(ulong steamId)
        {
            if (steamId == 0) throw new ArgumentException("Player Steam ID required.");
            return Path.Combine(directory, steamId.ToString(System.Globalization.CultureInfo.InvariantCulture), "profile.json");
        }

        private void ValidateIdentity(PlayerProgress result, ulong steamId, DateTime nowUtc)
        {
            if (result.SteamId != steamId) throw new InvalidDataException("Player identity mismatch in research save.");
            if (result.CatalogVersion != engine.Catalog.Version)
            {
                var steps = new System.Collections.Generic.Stack<ResearchEngine>();
                var previous = engine;
                while (previous != null && previous.Catalog.Version != result.CatalogVersion)
                {
                    steps.Push(previous);
                    previous = previous.PreviousEngine;
                }
                if (previous != null)
                {
                    previous.Validate(result);
                    Backup(result);
                    while (steps.Count > 0)
                    {
                        var current = steps.Pop();
                        if (ConstructionResearchTiming.IsSuccessor(previous.Catalog, current.Catalog))
                        {
                            result.CatalogVersion = current.Catalog.Version;
                            current.Validate(result);
                        }
                        else
                            GroupedResearch.Migrate(previous, current, result, nowUtc);
                        previous = current;
                    }
                    Save(result);
                }
                else
                {
                    var published = findPublishedCatalog?.Invoke(result.CatalogVersion);
                    if (published != null && published.Catalog.Version != result.CatalogVersion)
                        throw new InvalidDataException("Archived research catalog does not match this profile.");
                    if (published != null) published.Validate(result);
                    if (published != null ? CanRebindPublishedResearch(result, published) : CanRebindIndependentResearch(result))
                    {
                        var oldVersion = result.CatalogVersion;
                        result.CatalogVersion = engine.Catalog.Version;
                        try { engine.Validate(result); }
                        finally { result.CatalogVersion = oldVersion; }
                        Backup(result);
                        result.CatalogVersion = engine.Catalog.Version;
                        Save(result);
                    }
                    else if (published != null)
                        MigratePublishedResearch(result, published);
                }
            }
            engine.Validate(result);
        }

        private bool CanRebindPublishedResearch(PlayerProgress player, ResearchEngine published)
        {
            var before = published.Catalog;
            var after = engine.Catalog;
            // Existing paid IDs must keep their meaning. New blocks may extend the
            // same group, but must not move an old unlock to a different purchase.
            var earned = player.Completed.Concat(player.Queue.Concat(player.Suspended).Select(job => job.SkillId));
            foreach (string id in earned)
            {
                if (!after.Contains(id)) return false;
                var oldSkill = before.Get(id);
                var newSkill = after.Get(id);
                if (oldSkill.Tier != newSkill.Tier || oldSkill.Quantum != newSkill.Quantum ||
                    oldSkill.LegacyRecord != newSkill.LegacyRecord ||
                    oldSkill.ConsolidatesResearch != newSkill.ConsolidatesResearch ||
                    !new HashSet<string>(oldSkill.Unlocks, StringComparer.Ordinal).IsSubsetOf(newSkill.Unlocks))
                    return false;
            }
            return player.Payments.All(payment => after.Contains(payment.SkillId) &&
                new HashSet<string>(before.PaidTargets(payment.SkillId), StringComparer.Ordinal)
                    .SetEquals(after.PaidTargets(payment.SkillId)));
        }

        private void MigratePublishedResearch(PlayerProgress player, ResearchEngine published)
        {
            var original = PlayerResearchRepository.Copy(player);
            var oldJobs = original.Queue.Concat(original.Suspended).Select(job => job.SkillId).ToArray();
            foreach (string id in original.Completed.Concat(oldJobs))
            {
                if (!engine.Catalog.Contains(id))
                    throw new InvalidOperationException("An archived research purchase has no current migration mapping.");
                var oldSkill = published.Catalog.Get(id);
                foreach (string block in oldSkill.Unlocks)
                {
                    string mappedId;
                    if (!engine.Catalog.TryGetSkillForBlock(block, out mappedId))
                        throw new InvalidOperationException("An archived research block is missing from the current catalog.");
                    var mapped = engine.Catalog.Get(mappedId);
                    if (oldSkill.Tier != mapped.Tier || oldSkill.Quantum != mapped.Quantum)
                        throw new InvalidOperationException("An archived research block changed tier or quality.");
                }
            }
            // Keep offline catch-up out of the migration itself. Normal loading
            // applies elapsed time once after the migrated state is durable.
            GroupedResearch.Migrate(published, engine, player, original.LastEvaluatedUtc);
            var earned = Blocks(engine.Catalog, player.Completed);
            var retained = Blocks(engine.Catalog, player.Queue.Concat(player.Suspended).Select(job => job.SkillId));
            retained.UnionWith(earned);
            if (!Blocks(published.Catalog, original.Completed).IsSubsetOf(earned) ||
                !Blocks(published.Catalog, oldJobs).IsSubsetOf(retained) ||
                !JsonFiles.Encode(original.Payments).SequenceEqual(JsonFiles.Encode(player.Payments)) ||
                !JsonFiles.Encode(original.Bank).SequenceEqual(JsonFiles.Encode(player.Bank)) ||
                !JsonFiles.Encode(original.Certifications).SequenceEqual(JsonFiles.Encode(player.Certifications)))
                throw new InvalidOperationException("Archived research migration would change receipts or lose purchased access.");
            Backup(original);
            Save(player);
        }

        private static HashSet<string> Blocks(SkillCatalog catalog, IEnumerable<string> skillIds)
        {
            return new HashSet<string>(skillIds.SelectMany(id => catalog.Get(id).Unlocks), StringComparer.Ordinal);
        }

        private bool CanRebindIndependentResearch(PlayerProgress player)
        {
            if (player.CatalogVersion == null || player.CatalogVersion.Length != 64 ||
                !player.CatalogVersion.All(Uri.IsHexDigit) || player.Completed == null || player.Payments == null ||
                player.Queue == null || player.Suspended == null ||
                (player.Certifications != null && player.Certifications.Count != 0)) return false;
            var refs = player.Completed.Concat(player.Payments.Select(p => p?.SkillId))
                .Concat(player.Queue.Concat(player.Suspended).Select(j => j?.SkillId));
            // The canonical T0 singleton ID encodes the actual block, unlike old shared bundle IDs.
            return refs.All(id => {
                if (!engine.Catalog.Contains(id)) return false;
                var skill = engine.Catalog.Get(id);
                return !skill.LegacyRecord && skill.Tier == 0 && !skill.Quantum && skill.Prerequisites.Count == 0 &&
                    skill.Unlocks.Count == 1 && id == "ResearchGroup/block:" + skill.Unlocks[0] + "/T0/standard";
            });
        }

        private void Backup(PlayerProgress player)
        {
            // Keep paths short enough for .NET Framework, including the atomic-write suffix.
            string backup = Path.Combine(directory, "MigrationBackups",
                player.SteamId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 16) + ".json");
            JsonFiles.Write(backup, player);
        }
    }
}
