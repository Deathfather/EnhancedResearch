using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    public static class UpgradePaths
    {
        private static readonly string[] QuantumSuffixes = { "x8v", "x8vS", "x8vH", "x8vHS" };

        public static List<string> Sources(string target, ResearchBranch branch, ISet<string> available,
            ISet<string> installed, ISet<string> enhanced)
        {
            var sources = new List<string>();
            if (branch.UpgradeFrom != null) sources.Add(branch.UpgradeFrom);
            // Retired vanilla definitions can still exist on old grids. They may be upgraded
            // without exposing them as new buildable blocks or changing research prerequisites.
            if (!branch.Quantum && branch.Tier > 0 && sources.Count == 0)
            {
                string legacy = TierNaming.Predecessor(target, installed, installed);
                if (legacy != null) sources.Add(legacy);
            }
            if (!branch.Quantum) return sources;
            string normal = TierNaming.Predecessor(target, available, installed) ?? TierNaming.Predecessor(target, installed, installed);
            if (normal != null) sources.Add(normal);
            if (branch.Tier == 0) return sources;
            string family; int tier; bool quantum;
            int separator = target.IndexOf('/') + 1;
            TierNaming.Parse(target.Substring(separator), out family, out tier, out quantum);
            string suffix = QuantumSuffixes.First(s => target.EndsWith(s, StringComparison.OrdinalIgnoreCase));
            string previous = target.Substring(0, separator) + family + (tier == 1 ? "" : "T" + (tier - 1)) + suffix;
            // Physical replacement paths are separate from research prerequisites. Quantum research remains a side branch.
            if (available.Contains(previous) && enhanced.Contains(previous)) sources.Add(previous);
            return sources.Distinct(StringComparer.Ordinal).ToList();
        }

        public static bool MatchesMode(string source, string target, int mode)
        {
            if (mode < 1 || mode > 5) return false;
            string family; int tier; bool quantum;
            TierNaming.Parse(source.Substring(source.IndexOf('/') + 1), out family, out tier, out quantum);
            string targetFamily; int targetTier; bool targetQuantum;
            TierNaming.Parse(target.Substring(target.IndexOf('/') + 1), out targetFamily, out targetTier, out targetQuantum);
            if (mode == 1) return targetTier == tier + 1 && quantum == targetQuantum &&
                (!quantum || QuantumSuffixes.Any(s => source.EndsWith(s, StringComparison.OrdinalIgnoreCase) && target.EndsWith(s, StringComparison.OrdinalIgnoreCase)));
            return !quantum && targetQuantum && targetTier == tier &&
                target.EndsWith(QuantumSuffixes[mode - 2], StringComparison.OrdinalIgnoreCase);
        }
    }
}
