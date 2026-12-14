using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public sealed class EngineeringPolicy
    {
        public bool Enabled { get; set; }
        public double BaseSeconds { get; set; } = 14400;
        public long BaseCredits { get; set; } = 1000000;

        public void Validate(ResearchPolicy timing, ResearchPricing pricing)
        {
            if (!ResearchPolicy.Finite(BaseSeconds) || BaseSeconds <= 0 ||
                BaseSeconds * Math.Pow(timing.TierMultiplier, 2) > ResearchPolicy.MaximumJobSeconds ||
                BaseCredits <= 0 || BaseCredits * pricing.TierMultiplier * pricing.TierMultiplier * pricing.TierMultiplier > long.MaxValue)
                throw new ArgumentException("Invalid engineering certification policy.");
        }
    }

    public static class EngineeringCertifications
    {
        public static string Id(int tier) { return "EngineeringCertification/T" + tier; }
        public static bool IsCertification(string id) { return id == Id(1) || id == Id(2) || id == Id(3); }
        public static string Name(int tier) { return "Engineering " + (tier == 1 ? "I" : tier == 2 ? "II" : "III"); }

        public static SkillCatalog RemoveDlcOnlyPrerequisites(SkillCatalog source, ISet<string> dlcBlocks)
        {
            var skills = source.Skills.ToList();
            var dlcOnly = new HashSet<string>(skills.Where(s => !s.LegacyRecord && s.Unlocks.Count > 0 &&
                s.Unlocks.All(dlcBlocks.Contains)).Select(s => s.Id), StringComparer.Ordinal);
            var changed = new List<Skill>();
            foreach (var skill in skills.Where(s => !s.LegacyRecord && !dlcOnly.Contains(s.Id)))
            {
                // A Quantum technology still branches from its designated normal counterpart.
                if (skill.Prerequisites.RemoveAll(id => dlcOnly.Contains(id) &&
                    (!skill.Quantum || id != skill.NormalCounterpartId)) > 0) changed.Add(skill);
            }
            if (changed.Count == 0) return source;
            string signature = source.Version + "|optional-dlc-v1|" + string.Join("\n", changed
                .OrderBy(s => s.Id, StringComparer.Ordinal).Select(s => s.Id + "|" + string.Join(",", s.Prerequisites)));
            using (var hash = SHA256.Create())
                return new SkillCatalog(BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", ""), skills);
        }

        public static SkillCatalog Build(SkillCatalog source, ResearchPolicy timing, ResearchPricing pricing, EngineeringPolicy policy)
        {
            policy.Validate(timing, pricing);
            if (!policy.Enabled) return source;
            var skills = source.Skills.ToList();
            if (skills.Any(s => IsCertification(s.Id))) throw new ArgumentException("Catalog already has engineering certifications.");
            var technologies = skills.Where(s => !s.LegacyRecord && s.Unlocks.Count > 0).ToArray();
            int top = technologies.Length == 0 ? 0 : technologies.Max(s => s.Tier);
            if (top == 0) return source;
            for (int tier = 1; tier <= top; tier++)
            {
                decimal price = policy.BaseCredits;
                for (int step = 0; step < tier; step++) price *= pricing.TierMultiplier;
                var certification = new Skill { Id = Id(tier), Name = Name(tier), Tier = tier,
                    CreditCost = (long)Math.Ceiling(price),
                    DurationSecondsOverride = policy.BaseSeconds * Math.Pow(timing.TierMultiplier, tier - 1) };
                certification.Prerequisites.AddRange(technologies.Where(s => s.Tier == tier - 1 && !s.Quantum)
                    .Select(s => s.Id).OrderBy(id => id, StringComparer.Ordinal));
                if (tier > 1) certification.Prerequisites.Add(Id(tier - 1));
                skills.Add(certification);
            }
            foreach (var technology in technologies.Where(s => s.Tier > 0 && !s.Quantum))
                technology.Prerequisites.Add(Id(technology.Tier));
            string signature = source.Version + "|engineering-v1|" + policy.BaseSeconds.ToString("R", CultureInfo.InvariantCulture) +
                "|" + policy.BaseCredits.ToString(CultureInfo.InvariantCulture) + "|" + CatalogFingerprint.Raw(skills, timing);
            using (var hash = SHA256.Create())
                return new SkillCatalog(BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", ""), skills);
        }
    }
}
