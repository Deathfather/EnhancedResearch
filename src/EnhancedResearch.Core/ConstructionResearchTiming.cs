using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public static class ConstructionResearchTiming
    {
        public const string ComputerId = "MyObjectBuilder_Component/Computer";

        public static double Factor(bool prototech, bool hasRecipe, bool usesComputer)
        {
            return prototech ? 1.5 : hasRecipe && !usesComputer ? 0.5 : 1;
        }

        public static SkillCatalog Apply(ResearchEngine baseline, IReadOnlyDictionary<string, double> factors)
        {
            var changes = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var factor in factors)
            {
                if (factor.Value != 1)
                    changes.Add(factor.Key, baseline.Estimate(factor.Key).DurationSeconds * (factor.Value - 1));
            }
            if (changes.Count == 0) return baseline.Catalog;

            var skills = baseline.Catalog.Skills.ToList();
            foreach (var skill in skills)
            {
                double change = 0;
                if (skill.LegacyRecord)
                    changes.TryGetValue(skill.Id, out change);
                else
                    foreach (string id in skill.Unlocks)
                        if (changes.TryGetValue(id, out var memberChange)) change += memberChange;

                // A previously published group can retain time for a member that later
                // became free. Adjust each current member against the published quote.
                if (change != 0)
                    skill.DurationSecondsOverride = baseline.Estimate(skill.Id).DurationSeconds + change;
            }
            return new SkillCatalog(Fingerprint(baseline.Catalog.Version, skills), skills);
        }

        internal static bool IsSuccessor(SkillCatalog previous, SkillCatalog current)
        {
            return current.Version == Fingerprint(previous.Version, current.Skills);
        }

        private static string Fingerprint(string baseline, IEnumerable<Skill> skills)
        {
            var signature = new StringBuilder(baseline).Append("|construction-research-timing-v1");
            foreach (var skill in skills.Where(s => s.DurationSecondsOverride.HasValue).OrderBy(s => s.Id, StringComparer.Ordinal))
                signature.Append('\n').Append(skill.Id).Append('|')
                    .Append(skill.DurationSecondsOverride.Value.ToString("R", CultureInfo.InvariantCulture));
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(signature.ToString()))).Replace("-", "");
        }
    }
}
