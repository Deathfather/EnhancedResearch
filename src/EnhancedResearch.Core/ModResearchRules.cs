using System;
using System.Collections.Generic;
using System.Globalization;

namespace EnhancedResearch.Core
{
    public static class ModResearchRules
    {
        public static string SourceKey(string service, ulong publishedId, string localName)
        {
            return publishedId == 0 ? "local/" + localName :
                (string.IsNullOrEmpty(service) ? "Steam" : service) + "/" + publishedId.ToString(CultureInfo.InvariantCulture);
        }

        public static string[] DefaultEnhancedSources()
        {
            // Published IDs come from Enhanced's mod metadata, not block-name guesses.
            return new[] {
                "Steam/2929487237", "Steam/3015870533", "Steam/875707065", "Steam/2971923198",
                "Steam/3729348584", "Steam/3729371293", "Steam/3729384881", "Steam/3823732277",
                "mod.io/6125292", "mod.io/6080278", "mod.io/1577155", "mod.io/4430903",
                "mod.io/6093163", "mod.io/6071877", "mod.io/6071880",
                "local/Space Engineers [Enhanced] - Core Framework",
                "local/Space Engineers [Enhanced] - Core Framework (Alpha)",
                "local/Space Engineers [Enhanced] - Core Framework (Complete)",
                "local/Space Engineers [Enhanced] - Weapons", "local/Space Engineers [Enhanced] - Weapons (Alpha)",
                "local/Space Engineers [Enhanced] - Decorative", "local/Space Engineers [Enhanced] - Economy",
                "local/Space Engineers [Enhanced] - Production (Hard)", "local/Space Engineers [Enhanced] - Production (Normal)"
            };
        }

        public static ResearchBranch Resolve(string id, ISet<string> enhanced, ISet<string> installed,
            ISet<string> buildable, ISet<string> exempt)
        {
            var result = new ResearchBranch { BaseId = id };
            if (!enhanced.Contains(id)) return result;
            string family; int tier; bool quantum;
            TierNaming.Parse(id.Substring(id.IndexOf('/') + 1), out family, out tier, out quantum);
            if (tier == 0 && !quantum) return result;
            try
            {
                string current = id, previous = null;
                for (int depth = 0; depth < 5; depth++)
                {
                    string next = TierNaming.Predecessor(current, installed, installed);
                    if (next == null) break;
                    if (previous == null) previous = next;
                    int nextTier; bool nextQuantum;
                    TierNaming.Parse(next.Substring(next.IndexOf('/') + 1), out family, out nextTier, out nextQuantum);
                    if ((nextTier > 0 || nextQuantum) && !enhanced.Contains(next))
                        throw new InvalidOperationException("Tier predecessor belongs to unrelated content: " + next);
                    current = next;
                }
                result.Tier = tier;
                result.Quantum = quantum;
                result.BaseId = current;
                result.NormalId = quantum ? previous : null;
                // The cost baseline can be a hidden legacy definition; survival uses its public alias.
                var available = new HashSet<string>(buildable, StringComparer.Ordinal);
                available.UnionWith(exempt);
                string usablePrevious = TierNaming.Predecessor(id, available, installed);
                result.Prerequisite = usablePrevious != null && !exempt.Contains(usablePrevious) ? usablePrevious : null;
                result.UpgradeFrom = !quantum ? usablePrevious : null;
                if (previous != null && usablePrevious == null)
                    result.Warning = "Original counterpart is not available in survival: " + previous;
                return result;
            }
            catch (InvalidOperationException error)
            {
                // An incomplete optional mod must not stop research for the entire server.
                return new ResearchBranch { BaseId = id, Warning = "Using standalone research. " + error.Message };
            }
        }
    }

    public sealed class ResearchBranch
    {
        public string BaseId { get; set; }
        public int Tier { get; set; }
        public bool Quantum { get; set; }
        public string NormalId { get; set; }
        public string Prerequisite { get; set; }
        public string UpgradeFrom { get; set; }
        public string Warning { get; set; }
    }
}
