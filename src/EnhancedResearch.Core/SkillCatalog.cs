using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    public sealed class SkillCatalog
    {
        private readonly Dictionary<string, Skill> skills;
        private readonly Dictionary<string, string> blocks;
        public string Version { get; private set; }

        public SkillCatalog(string version, IEnumerable<Skill> definitions)
        {
            if (string.IsNullOrWhiteSpace(version)) throw new ArgumentException("Catalog version required.");
            Version = version;
            skills = new Dictionary<string, Skill>(StringComparer.Ordinal);
            blocks = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var source in definitions)
            {
                if (source == null || string.IsNullOrWhiteSpace(source.Id) || source.Tier < 0 ||
                    source.Tier > 3 || source.PcuWeight < 0 || source.PcuWeight > 1000000 || source.CreditCost <= 0 ||
                    !ResearchPolicy.Finite(source.BuildSeconds) || source.BuildSeconds < 0 ||
                    !ResearchPolicy.Finite(source.ComponentValue) || source.ComponentValue < 0 ||
                    (source.BaseSecondsOverride.HasValue && (!ResearchPolicy.Finite(source.BaseSecondsOverride.Value) || source.BaseSecondsOverride <= 0)) ||
                    (source.DurationSecondsOverride.HasValue && (!ResearchPolicy.Finite(source.DurationSecondsOverride.Value) || source.DurationSecondsOverride <= 0 || source.DurationSecondsOverride > ResearchPolicy.MaximumJobSeconds)) ||
                    source.Prerequisites == null || source.Unlocks == null)
                    throw new ArgumentException("Invalid skill definition.");
                var skill = new Skill { Id = source.Id, Name = source.Name, Tier = source.Tier,
                    Quantum = source.Quantum, PcuWeight = source.PcuWeight, CreditCost = source.CreditCost,
                    NormalCounterpartId = source.NormalCounterpartId, BuildSeconds = source.BuildSeconds, ComponentValue = source.ComponentValue,
                    BaseDefinitionId = source.BaseDefinitionId, BaseSecondsOverride = source.BaseSecondsOverride,
                    DurationSecondsOverride = source.DurationSecondsOverride, LegacyRecord = source.LegacyRecord, ReplacementSkillId = source.ReplacementSkillId,
                    ConsolidatesResearch = source.ConsolidatesResearch,
                    SplitSkillIds = Unique(source.SplitSkillIds ?? Enumerable.Empty<string>()),
                    Prerequisites = Unique(source.Prerequisites),
                    Unlocks = Unique(source.Unlocks) };
                skills.Add(skill.Id, skill);
                foreach (string block in skill.Unlocks) blocks.Add(block, skill.Id);
            }
            if (skills.Count == 0) throw new ArgumentException("Empty skill catalog.");
            foreach (var skill in skills.Values)
            {
                if (skill.LegacyRecord)
                {
                    if (skill.SplitSkillIds.Count > 0 && (skill.ReplacementSkillId != null ||
                        skill.SplitSkillIds.Any(id => !skills.ContainsKey(id) || skills[id].LegacyRecord)))
                        throw new ArgumentException("Invalid historical split research record.");
                    if (skill.Unlocks.Count != 0 || (skill.ReplacementSkillId != null &&
                        (!skills.ContainsKey(skill.ReplacementSkillId) || skills[skill.ReplacementSkillId].ReplacementSkillId != null)))
                        throw new ArgumentException("Invalid historical research record.");
                    continue;
                }
                if (skill.SplitSkillIds.Count > 0)
                    throw new ArgumentException("Active research cannot have split replacements.");
                foreach (string reference in skill.Prerequisites)
                    if (!skills.ContainsKey(reference) || reference == skill.Id)
                        throw new ArgumentException("Unknown or self-referencing skill: " + reference);
                if (skill.Prerequisites.Any(id => skills[id].Quantum))
                    throw new ArgumentException("Quantum skills are optional terminal branches.");
                if (skill.Quantum)
                {
                    if (string.IsNullOrWhiteSpace(skill.NormalCounterpartId))
                        throw new ArgumentException("Quantum research requires an exact normal timing counterpart.");
                    Skill normal;
                    if (skills.TryGetValue(skill.NormalCounterpartId, out normal) && !normal.LegacyRecord &&
                        (normal.Quantum || normal.Tier != skill.Tier || (!skill.DurationSecondsOverride.HasValue && (normal.BuildSeconds != skill.BuildSeconds ||
                        normal.ComponentValue != skill.ComponentValue ||
                        normal.BaseDefinitionId != skill.BaseDefinitionId || normal.BaseSecondsOverride != skill.BaseSecondsOverride ||
                        skill.Prerequisites.Count != 1)) || !skill.Prerequisites.Contains(normal.Id)))
                        throw new ArgumentException("Quantum research must branch from its same-tier normal counterpart.");
                }
            }
            var visiting = new HashSet<string>();
            var visited = new HashSet<string>();
            foreach (string id in skills.Keys) Visit(id, visiting, visited);
        }

        public IEnumerable<Skill> Skills { get { return skills.Values.Select(Copy); } }
        public Skill Get(string id) { return Copy(skills[id]); }
        public bool Contains(string id) { return id != null && skills.ContainsKey(id); }
        internal IReadOnlyList<string> PaidTargets(string id)
        {
            var skill = skills[id];
            if (skill.ReplacementSkillId != null) skill = skills[skill.ReplacementSkillId];
            if (skill.SplitSkillIds.Count > 0) return skill.SplitSkillIds;
            return new[] { skill.Id };
        }
        public bool TryGetSkillForBlock(string definitionId, out string skillId)
        {
            return blocks.TryGetValue(definitionId, out skillId);
        }

        private static List<string> Unique(IEnumerable<string> values)
        {
            var result = values.ToList();
            if (result.Any(string.IsNullOrWhiteSpace) || result.Distinct(StringComparer.Ordinal).Count() != result.Count)
                throw new ArgumentException("Blank or duplicate catalog reference.");
            return result;
        }

        private static Skill Copy(Skill value)
        {
            return new Skill { Id = value.Id, Name = value.Name, Tier = value.Tier, Quantum = value.Quantum,
                PcuWeight = value.PcuWeight, CreditCost = value.CreditCost,
                NormalCounterpartId = value.NormalCounterpartId, BuildSeconds = value.BuildSeconds, ComponentValue = value.ComponentValue,
                BaseDefinitionId = value.BaseDefinitionId, BaseSecondsOverride = value.BaseSecondsOverride,
                DurationSecondsOverride = value.DurationSecondsOverride, LegacyRecord = value.LegacyRecord, ReplacementSkillId = value.ReplacementSkillId,
                ConsolidatesResearch = value.ConsolidatesResearch, SplitSkillIds = new List<string>(value.SplitSkillIds),
                Prerequisites = new List<string>(value.Prerequisites), Unlocks = new List<string>(value.Unlocks) };
        }

        private void Visit(string id, HashSet<string> visiting, HashSet<string> visited)
        {
            if (visited.Contains(id)) return;
            if (!visiting.Add(id)) throw new ArgumentException("Research prerequisite cycle: " + id);
            foreach (string prerequisite in skills[id].Prerequisites) Visit(prerequisite, visiting, visited);
            visiting.Remove(id);
            visited.Add(id);
        }
    }
}
