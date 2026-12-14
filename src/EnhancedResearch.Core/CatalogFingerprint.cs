using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public static class CatalogFingerprint
    {
        public static string Raw(IEnumerable<Skill> skills, ResearchPolicy timing)
        {
            // Explicit invariant fields keep server (.NET Framework) and audit (.NET)
            // fingerprints identical regardless of XML serializer namespace ordering.
            string policy = string.Join("|", new[] { timing.BaseSeconds, timing.SecondsPerBuildSecond, timing.SecondsPerMaterialRoot,
                timing.TierMultiplier, timing.QuantumMultiplier, timing.BaseTimeStepSeconds, timing.MinimumSeconds, timing.MaximumSeconds }
                .Select(value => value.ToString("R", CultureInfo.InvariantCulture))) + "|" + timing.QueueLimit.ToString(CultureInfo.InvariantCulture);
            string signature = "t0-baseline-geometric-v2\n" + policy + "\n" + string.Join("\n", skills.OrderBy(s => s.Id, StringComparer.Ordinal).Select(s =>
                s.Id + "|" + s.CreditCost.ToString(CultureInfo.InvariantCulture) + "|" +
                s.PcuWeight.ToString(CultureInfo.InvariantCulture) + "|" + s.Tier + "|" + s.Quantum + "|" +
                s.NormalCounterpartId + "|" + s.BuildSeconds.ToString("R", CultureInfo.InvariantCulture) + "|" +
                s.ComponentValue.ToString("R", CultureInfo.InvariantCulture) + "|" + s.BaseDefinitionId + "|" +
                s.BaseSecondsOverride?.ToString("R", CultureInfo.InvariantCulture) + "|" + string.Join(",", s.Prerequisites)));
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", "");
        }
    }
}
