using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    public static class ResearchFallbackGroups
    {
        public static List<ResearchGroupSpec> Create(IEnumerable<ResearchGroupSpec> variants,
            IDictionary<string, string> baselines, IDictionary<string, string> pairs)
        {
            var result = new List<ResearchGroupSpec>();
            foreach (var variant in variants.OrderBy(g => g.Id, StringComparer.Ordinal))
                foreach (var family in variant.Members.Where(baselines.ContainsKey).Select(id => baselines[id])
                    .Distinct(StringComparer.Ordinal).GroupBy(Partition))
                    result.Add(new ResearchGroupSpec { Id = "Variants:" + variant.Id + ":" + family.Key, Members = family.ToList() });
            foreach (var pair in pairs.Where(p => !string.IsNullOrWhiteSpace(p.Value) && baselines.ContainsKey(p.Key))
                .GroupBy(p => p.Value, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
                foreach (var family in pair.Select(p => baselines[p.Key]).Distinct(StringComparer.Ordinal).GroupBy(Partition))
                    result.Add(new ResearchGroupSpec { Id = "Pairs:" + pair.Key + ":" + family.Key, Members = family.ToList() });
            return result;
        }

        private static string Partition(string id)
        {
            string type = id.Split('/')[0];
            if ((type == "MyObjectBuilder_CubeBlock" || type == "MyObjectBuilder_TerminalBlock") &&
                id.IndexOf("ServerRack", StringComparison.OrdinalIgnoreCase) >= 0) return "ServerRacks";
            // Access panels share a native variant group despite one size using
            // ButtonPanel and the other using TerminalBlock.
            if ((type == "MyObjectBuilder_TerminalBlock" || type == "MyObjectBuilder_ButtonPanel") &&
                id.IndexOf("AccessPanel", StringComparison.OrdinalIgnoreCase) >= 0) return "AccessPanels";
            return type;
        }
    }
}
