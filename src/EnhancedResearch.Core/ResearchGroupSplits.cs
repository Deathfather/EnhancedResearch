using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public static class ResearchGroupSplits
    {
        public static SkillCatalog Apply(SkillCatalog source, ResearchEngine raw)
        {
            return Apply(source, raw, ResearchGroupFamilies.For, ResearchGroupFamilies.CanCombine, "functional-research-v3");
        }

        internal static SkillCatalog Apply(SkillCatalog source, ResearchEngine raw,
            Func<string, string, string> classify, Func<string, bool> canCombine, string revision, bool consolidatePurchases = false)
        {
            var skills = source.Skills.ToList();
            var oldOwners = skills.SelectMany(s => s.Unlocks.Select(b => new { Block = b, Skill = s.Id }))
                .ToDictionary(x => x.Block, x => x.Skill, StringComparer.Ordinal);
            var owners = new Dictionary<string, string>(oldOwners, StringComparer.Ordinal);
            var blocks = raw.Catalog.Skills.ToDictionary(s => s.Id, StringComparer.Ordinal);
            var splits = new Dictionary<string, List<Skill>>(StringComparer.Ordinal);
            var children = new Dictionary<string, Skill>(StringComparer.Ordinal);
            var renamed = new List<Skill>();
            var audited = skills.Where(s => !s.LegacyRecord && s.Unlocks.Count > 0 && s.Id.StartsWith("ResearchGroup/", StringComparison.Ordinal))
                .Select(skill => {
                    var parts = skill.Id.Split('/');
                    var sourceId = string.Join("/", parts.Skip(1).Take(parts.Length - 3));
                    return new { Skill = skill, Source = sourceId, Suffix = "/" + parts[parts.Length - 2] + "/" + parts[parts.Length - 1],
                        Variant = parts[parts.Length - 1], Members = skill.Unlocks.Select(id => blocks[id])
                            .Select(b => new { Block = b, Role = classify(sourceId, b.BaseDefinitionId ?? b.Id) }).ToList() };
                }).Where(entry => entry.Members.Any(m => m.Role != null)).ToList();
            var combine = new HashSet<string>(audited.SelectMany(entry => entry.Members
                .Where(m => canCombine(m.Role)).Select(m => new {
                    Key = CombinedId(m.Role, entry.Suffix), Old = entry.Skill.Id
                })).GroupBy(m => m.Key).Where(g => g.Select(m => m.Old).Distinct().Count() > 1).Select(g => g.Key), StringComparer.Ordinal);
            foreach (var entry in audited)
            {
                var skill = entry.Skill;
                // A new or unfamiliar member cannot pull an audited bundle back together.
                var groups = entry.Members.GroupBy(m => m.Role ?? "\0" + (m.Block.BaseDefinitionId ?? m.Block.Id))
                    .OrderBy(g => Priority(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
                if (groups.Count == 1 && !combine.Contains(CombinedId(groups[0].Key, entry.Suffix)))
                {
                    var label = Label(groups[0].Key, skill, entry.Variant);
                    if (skill.Name != label)
                    {
                        skill.Name = label;
                        renamed.Add(skill);
                    }
                    continue;
                }
                var replacements = new List<Skill>();
                foreach (var group in groups)
                {
                    bool unknown = group.Key[0] == '\0';
                    var contributions = group.Select(m => m.Block).ToList();
                    string role = unknown ? "unclassified:" + Uri.EscapeDataString(group.Key.Substring(1)) :
                        Uri.EscapeDataString(group.Key.Replace(' ', '-').ToLowerInvariant());
                    var mergedId = CombinedId(group.Key, entry.Suffix);
                    var id = combine.Contains(mergedId) ? mergedId : "ResearchGroup/" + entry.Source + ":" + role + entry.Suffix;
                    Skill child;
                    if (!children.TryGetValue(id, out child))
                    {
                        var name = unknown ? contributions[0].Name ?? contributions[0].Id : Label(group.Key, skill, entry.Variant);
                        children.Add(id, child = new Skill { Id = id, Name = name, Tier = skill.Tier, Quantum = skill.Quantum,
                            BaseDefinitionId = id, NormalCounterpartId = skill.NormalCounterpartId, DurationSecondsOverride = 0,
                            ConsolidatesResearch = consolidatePurchases && combine.Contains(mergedId) });
                    }
                    child.PcuWeight = Math.Min(1000000, child.PcuWeight + contributions.Sum(b => b.PcuWeight));
                    child.CreditCost += contributions.Sum(b => b.CreditCost);
                    child.DurationSecondsOverride += contributions.Sum(b => raw.Estimate(b.Id).DurationSeconds);
                    child.Prerequisites.AddRange(skill.Prerequisites.Where(p => !child.Prerequisites.Contains(p)));
                    foreach (var block in contributions)
                    {
                        child.Unlocks.Add(block.Id);
                        owners[block.Id] = child.Id;
                    }
                    replacements.Add(child);
                }
                splits.Add(skill.Id, replacements);
                skill.LegacyRecord = true;
                skill.Unlocks.Clear();
                skill.Prerequisites.Clear();
                skill.SplitSkillIds = replacements.Select(s => s.Id).ToList();
            }
            if (splits.Count == 0 && renamed.Count == 0) return source;

            // Receipts can still name a group retired by an earlier catalog. Keep its targets
            // directly on active skills so both historical group and block receipts still resolve.
            foreach (var skill in skills.Where(s => s.LegacyRecord && s.SplitSkillIds.Any(splits.ContainsKey)))
                skill.SplitSkillIds = skill.SplitSkillIds.SelectMany(id => splits.TryGetValue(id, out var targets)
                    ? targets.Select(s => s.Id) : new[] { id }).Distinct(StringComparer.Ordinal).ToList();

            foreach (var skill in skills.Concat(children.Values).Where(s => !s.LegacyRecord))
            {
                if (!skill.Prerequisites.Any(splits.ContainsKey) &&
                    (skill.NormalCounterpartId == null || !splits.ContainsKey(skill.NormalCounterpartId))) continue;
                // Narrow a tier/Quantum edge to the new group(s) its actual member blocks require.
                // Broad prerequisites such as Engineering certifications must still cover the entire old group.
                var requiredBlocks = skill.Unlocks.SelectMany(id => blocks[id].Prerequisites).Distinct(StringComparer.Ordinal).ToList();
                skill.Prerequisites = skill.Prerequisites.SelectMany(id => Resolve(id, skill.Id, requiredBlocks, splits, oldOwners, owners))
                    .Where(id => id != skill.Id).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
                if (skill.NormalCounterpartId != null && splits.ContainsKey(skill.NormalCounterpartId))
                {
                    var normalBlocks = skill.Unlocks.Select(id => blocks[id].NormalCounterpartId).Where(id => id != null);
                    skill.NormalCounterpartId = Resolve(skill.NormalCounterpartId, skill.Id, normalBlocks, splits, oldOwners, owners).First();
                }
            }
            skills.AddRange(children.Values);
            string signature = source.Version + "|" + revision + "|" + string.Join("\n", renamed.Select(s => s.Id + "|" + s.Name)) +
                "\n" + string.Join("\n", children.Values.OrderBy(s => s.Id, StringComparer.Ordinal).Select(s =>
                s.Id + "|" + s.Name + "|" + s.CreditCost.ToString(CultureInfo.InvariantCulture) + "|" +
                s.DurationSecondsOverride.Value.ToString("R", CultureInfo.InvariantCulture) + "|" +
                string.Join(",", s.Unlocks) + "|" + string.Join(",", s.Prerequisites)));
            using (var sha = SHA256.Create())
                return new SkillCatalog(BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", ""), skills);
        }

        private static string CombinedId(string role, string suffix)
        {
            return "ResearchGroup/combined:" + Uri.EscapeDataString(role.Replace(' ', '-').ToLowerInvariant()) + suffix;
        }

        private static IEnumerable<string> Resolve(string id, string dependent, IEnumerable<string> members,
            Dictionary<string, List<Skill>> splits, Dictionary<string, string> oldOwners, Dictionary<string, string> owners)
        {
            List<Skill> split;
            if (!splits.TryGetValue(id, out split)) return new[] { id };
            var exact = members.Where(b => oldOwners.ContainsKey(b) && oldOwners[b] == id)
                .Select(b => owners[b]).Distinct(StringComparer.Ordinal).ToList();
            if (exact.Count > 0) return exact;
            var lane = dependent.Split('/')[1];
            var sameLane = split.FirstOrDefault(s => s.Id.Split('/')[1] == lane);
            return sameLane != null ? new[] { sameLane.Id } : split.Select(s => s.Id);
        }

        private static string Label(string name, Skill skill, string variant)
        {
            string suffix = variant == "quantum-hybrid-speed" ? " (Hybrid Speed)" :
                variant == "quantum-hybrid" ? " (Hybrid)" : variant == "quantum-speed" ? " (Speed)" : "";
            return new[] { "", "Enhanced ", "Proficient ", "Elite " }[skill.Tier] +
                (skill.Quantum ? "Quantum " : "") + name + suffix;
        }

        private static int Priority(string name)
        {
            if (name != null && (name.StartsWith("Small-grid", StringComparison.Ordinal) || name == "Cockpits and Control Seats"))
                return 0;
            return name == "Large-grid Atmospheric Thrusters" ? 1 : 2;
        }

        internal static PlayerProgress Migrate(ResearchEngine previous, ResearchEngine current, PlayerProgress player, DateTime now)
        {
            if (player.Completed.Concat(player.Queue.Concat(player.Suspended).Select(j => j.SkillId))
                .Any(id => current.Catalog.PaidTargets(id).Any(target =>
                    target != id && target.StartsWith("ResearchGroup/combined:", StringComparison.Ordinal) &&
                    !current.Catalog.Get(target).ConsolidatesResearch)))
                throw new InvalidOperationException("Purchased research now belongs to a combined group. Administrator migration required.");
            previous.Advance(player, now);
            var completed = new HashSet<string>(player.Completed.SelectMany(id => current.Catalog.PaidTargets(id)), StringComparer.Ordinal);
            var queued = new List<ResearchJob>();
            var saved = new List<ResearchJob>();
            var pendingConsolidations = new Dictionary<string, ResearchJob>(StringComparer.Ordinal);
            foreach (var job in player.Queue.Concat(player.Suspended))
            {
                bool wasQueued = player.Queue.Contains(job);
                var replacements = current.Catalog.PaidTargets(job.SkillId);
                double work = job.ProgressSeconds + (job.StartedUtc == default(DateTime) ? 0 :
                    Math.Max(0, (player.LastEvaluatedUtc - job.StartedUtc).TotalSeconds));
                double remainingDuration = job.DurationSeconds;
                double weight = replacements.Sum(id => current.Estimate(id).DurationSeconds);
                for (int i = 0; i < replacements.Count; i++)
                {
                    var id = replacements[i];
                    double duration = i == replacements.Count - 1 ? remainingDuration :
                        job.DurationSeconds * current.Estimate(id).DurationSeconds / weight;
                    remainingDuration -= duration;
                    if (work >= duration) { completed.Add(id); work -= duration; continue; }
                    var migrated = new ResearchJob { SkillId = id, DurationSeconds = duration, ProgressSeconds = work };
                    work = 0;
                    if (current.Catalog.Get(id).ConsolidatesResearch)
                    {
                        // A completed purchase keeps access to its consolidated family. Otherwise
                        // retain the full duration and earned work of each previously paid job.
                        if (completed.Contains(id)) continue;
                        ResearchJob pending;
                        if (pendingConsolidations.TryGetValue(id, out pending))
                        {
                            pending.DurationSeconds += migrated.DurationSeconds;
                            pending.ProgressSeconds += migrated.ProgressSeconds;
                            continue;
                        }
                        pendingConsolidations.Add(id, migrated);
                    }
                    if (wasQueued && queued.Count < current.QueueLimit) queued.Add(migrated);
                    else saved.Add(migrated);
                }
            }
            queued.RemoveAll(job => completed.Contains(job.SkillId));
            saved.RemoveAll(job => completed.Contains(job.SkillId));
            player.Completed = completed.OrderBy(id => id, StringComparer.Ordinal).ToList();
            player.Queue = queued;
            player.Suspended = saved;
            if (queued.Count > 0) queued[0].StartedUtc = player.LastEvaluatedUtc;
            player.CatalogVersion = current.Catalog.Version;
            player.SchemaVersion = 3;
            player.QueueRevision = checked(player.QueueRevision + 1);
            current.Validate(player);
            return player;
        }
    }
}
