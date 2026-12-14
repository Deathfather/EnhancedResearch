using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public sealed class ResearchGroupSpec
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<string> Members { get; set; } = new List<string>();
    }

    public sealed class ResearchBlockSpec
    {
        public string Id { get; set; }
        public List<string> UnlockedByGroups { get; set; } = new List<string>();
    }

    public static class GroupedResearch
    {
        public static bool Excluded(string id)
        {
            if (id == null || !id.Contains("/")) return false;
            string family; int tier; bool quantum;
            TierNaming.Parse(id.Substring(id.IndexOf('/') + 1), out family, out tier, out quantum);
            return family == "ChristmasRefinery" || family == "KnowledgeOfClang" ||
                (id.StartsWith("MyObjectBuilder_CubeBlock/", StringComparison.Ordinal) &&
                    (family == "Wreath" || family == "ChristmasWreath"));
        }

        public static SkillCatalog Build(ResearchEngine source, IEnumerable<ResearchGroupSpec> definitions,
            IEnumerable<ResearchBlockSpec> researchBlocks = null, IEnumerable<ResearchGroupSpec> fallbackGroups = null,
            IEnumerable<ResearchGroupSpec> combinedGroups = null)
        {
            var raw = source.Catalog.Skills.ToDictionary(s => s.Id, StringComparer.Ordinal);
            if (raw.Values.Any(s => s.LegacyRecord || s.DurationSecondsOverride.HasValue))
                throw new ArgumentException("Group research requires an ungrouped source catalog.");
            var combined = (combinedGroups ?? Enumerable.Empty<ResearchGroupSpec>()).ToList();
            var combinedMembers = new HashSet<string>(StringComparer.Ordinal);
            var combinedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in combined)
            {
                if (group == null || string.IsNullOrEmpty(group.Id) || group.Members == null || group.Members.Count == 0 ||
                    !combinedIds.Add(group.Id) || group.Members.Any(id => string.IsNullOrEmpty(id) || !combinedMembers.Add(id)))
                    throw new ArgumentException("Combined research groups need unique IDs and non-overlapping baseline members.");
            }
            // Explicit bundles (such as all light armor) take precedence over native shape groups.
            var specs = definitions.Where(g => !string.IsNullOrEmpty(g.Id) && g.Members != null && g.Members.Count > 0)
                .Select(g => new ResearchGroupSpec { Id = g.Id, Name = g.Name,
                    Members = g.Members.Where(id => !combinedMembers.Contains(id)).ToList() })
                .Where(g => g.Members.Count > 0).ToList();
            if (specs.Any(g => combinedIds.Contains(g.Id))) throw new ArgumentException("Combined research group ID is already in use.");
            specs.AddRange(combined);
            var assigned = new HashSet<string>(specs.SelectMany(g => g.Members), StringComparer.Ordinal);
            var known = new HashSet<string>(specs.Select(g => g.Id), StringComparer.Ordinal);
            var common = new Dictionary<string, ResearchGroupSpec>(StringComparer.Ordinal);
            // Keen adds otherwise ungrouped ResearchBlocks to Common_<unlock group> nodes. They
            // are not members of that group's trigger list (ship tools are the main example).
            foreach (var block in (researchBlocks ?? Enumerable.Empty<ResearchBlockSpec>()).OrderBy(b => b.Id, StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(block.Id) || assigned.Contains(block.Id)) continue;
                string parent = (block.UnlockedByGroups ?? new List<string>()).Where(known.Contains)
                    .OrderBy(id => id, StringComparer.Ordinal).FirstOrDefault();
                if (parent == null) continue;
                // A common parent is only an unlock trigger, not proof of equivalent functionality.
                // Keep welders, grinders and weapons separate even if the same cockpit unlocks them.
                string groupId = "Common_" + parent + ":" + block.Id.Split('/')[0];
                ResearchGroupSpec group;
                if (!common.TryGetValue(groupId, out group)) common.Add(groupId, group = new ResearchGroupSpec { Id = groupId });
                group.Members.Add(block.Id);
                assigned.Add(block.Id);
            }
            specs.AddRange(common.Values);
            foreach (var fallback in (fallbackGroups ?? Enumerable.Empty<ResearchGroupSpec>())
                .OrderBy(g => g.Id.StartsWith("Variants:", StringComparison.Ordinal) ? 0 : 1).ThenBy(g => g.Id, StringComparer.Ordinal))
            {
                var members = fallback.Members.Where(id => !assigned.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
                if (members.Count < 2) continue;
                specs.Add(new ResearchGroupSpec { Id = fallback.Id, Members = members });
                assigned.UnionWith(members);
            }
            specs = specs.OrderBy(g => g.Members.Distinct().Count()).ThenBy(g => g.Id, StringComparer.Ordinal).ToList();
            var baseGroups = raw.Values.Select(s => s.BaseDefinitionId ?? s.Id).Distinct(StringComparer.Ordinal)
                .ToDictionary(id => id, id => specs.FirstOrDefault(g => g.Members.Contains(id)), StringComparer.Ordinal);
            Func<Skill, string> key = s => {
                var group = baseGroups[s.BaseDefinitionId ?? s.Id];
                string variant = !s.Quantum ? "standard" : s.Id.EndsWith("x8vHS", StringComparison.OrdinalIgnoreCase) ? "quantum-hybrid-speed" :
                    s.Id.EndsWith("x8vH", StringComparison.OrdinalIgnoreCase) ? "quantum-hybrid" :
                    s.Id.EndsWith("x8vS", StringComparison.OrdinalIgnoreCase) ? "quantum-speed" : "quantum";
                return "ResearchGroup/" + (group == null ? "block:" + (s.BaseDefinitionId ?? s.Id) : group.Id) + "/T" + s.Tier + "/" + variant;
            };
            var replacement = raw.Values.Where(s => !Excluded(s.Id)).ToDictionary(s => s.Id, key, StringComparer.Ordinal);
            var groups = raw.Values.Where(s => !Excluded(s.Id)).GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => {
                var members = g.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
                var first = members[0];
                var spec = baseGroups[first.BaseDefinitionId ?? first.Id];
                var normal = first.NormalCounterpartId != null && replacement.ContainsKey(first.NormalCounterpartId)
                    ? replacement[first.NormalCounterpartId] : first.NormalCounterpartId;
                return new Skill { Id = g.Key, Name = ResearchGroupNames.For(spec, members), Tier = first.Tier, Quantum = first.Quantum,
                    PcuWeight = Math.Min(1000000, members.Sum(s => s.PcuWeight)), CreditCost = members.Aggregate(0L, (sum, s) => checked(sum + s.CreditCost)),
                    DurationSecondsOverride = members.Sum(s => source.Estimate(s.Id).DurationSeconds),
                    BaseDefinitionId = g.Key, NormalCounterpartId = normal,
                    Prerequisites = members.SelectMany(s => s.Prerequisites).Select(p => replacement.ContainsKey(p) ? replacement[p] : p)
                        .Where(p => p != g.Key).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList(),
                    Unlocks = members.SelectMany(s => s.Unlocks).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList() };
            }).ToList();
            // Historical receipts keep their original IDs and amounts, preserving the bank checkpoint digest.
            foreach (var old in raw.Values)
            {
                old.LegacyRecord = true; old.Unlocks.Clear(); old.Prerequisites.Clear();
                string target; old.ReplacementSkillId = replacement.TryGetValue(old.Id, out target) ? target : null;
                groups.Add(old);
            }
            string signature = "shared-research-v1\n" + source.Catalog.Version + "\n" + string.Join("\n", groups.Where(s => !s.LegacyRecord)
                .Select(s => s.Id + "|" + s.Name + "|" + s.CreditCost + "|" + s.DurationSecondsOverride.Value.ToString("R", CultureInfo.InvariantCulture) +
                    "|" + string.Join(",", s.Unlocks) + "|" + string.Join(",", s.Prerequisites)));
            using (var sha = SHA256.Create())
                return new SkillCatalog(BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", ""), groups);
        }

        public static PlayerProgress Migrate(ResearchEngine previous, ResearchEngine current, PlayerProgress player, DateTime now)
        {
            if (player.Completed.Concat(player.Queue.Concat(player.Suspended).Select(j => j.SkillId))
                .Any(id => current.Catalog.Get(id).SplitSkillIds.Count > 0))
                return ResearchGroupSplits.Migrate(previous, current, player, now);
            previous.Advance(player, now);
            Func<string, string> map = id => current.Catalog.Get(id).ReplacementSkillId ?? id;
            var completed = new HashSet<string>(player.Completed.Select(map), StringComparer.Ordinal);
            var queued = new List<ResearchJob>();
            var saved = new List<ResearchJob>();
            var oldQueue = new HashSet<string>(player.Queue.Select(j => j.SkillId), StringComparer.Ordinal);
            foreach (var group in player.Queue.Concat(player.Suspended).GroupBy(j => map(j.SkillId)))
            {
                if (completed.Contains(group.Key)) continue;
                if (current.Catalog.Get(group.Key).LegacyRecord) { completed.Add(group.Key); continue; }
                double progress = group.Sum(j => j.ProgressSeconds + (j.StartedUtc == default(DateTime) ? 0 : Math.Max(0, (player.LastEvaluatedUtc - j.StartedUtc).TotalSeconds)));
                double duration = current.Estimate(group.Key).DurationSeconds;
                if (group.Count() == 1 && group.First().SkillId == group.Key &&
                    duration == previous.Estimate(group.Key).DurationSeconds)
                    duration = group.First().DurationSeconds;
                if (progress >= duration) { completed.Add(group.Key); continue; }
                var job = new ResearchJob { SkillId = group.Key, DurationSeconds = duration, ProgressSeconds = progress };
                if (group.Any(j => oldQueue.Contains(j.SkillId))) queued.Add(job); else saved.Add(job);
            }
            player.Completed = completed.OrderBy(id => id, StringComparer.Ordinal).ToList();
            player.Queue = queued; player.Suspended = saved;
            if (queued.Count > 0) queued[0].StartedUtc = player.LastEvaluatedUtc;
            player.CatalogVersion = current.Catalog.Version; player.SchemaVersion = 3;
            player.QueueRevision = checked(player.QueueRevision + 1);
            current.Validate(player);
            return player;
        }
    }
}
