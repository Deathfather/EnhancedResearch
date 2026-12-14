using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EnhancedResearch.Core;

internal static class FallbackGroupTests
{
    internal static void Run(Action<bool, string> check)
    {
        var roots = new[] { "MyObjectBuilder_BatteryBlock/LargeBlockPrototechBattery", "MyObjectBuilder_BatteryBlock/SmallBlockPrototechBattery",
            "MyObjectBuilder_Gyro/LargeBlockPrototechGyro", "MyObjectBuilder_Gyro/SmallBlockPrototechGyro",
            "MyObjectBuilder_ButtonPanel/LargeBlockAccessPanel3", "MyObjectBuilder_TerminalBlock/SmallBlockAccessPanel3" };
        var baseline = new Dictionary<string, string>(StringComparer.Ordinal);
        var skills = new List<Skill>();
        foreach (string root in roots)
            for (int tier = 0; tier < 4; tier++)
                foreach (bool quantum in new[] { false, true })
                {
                    string normal = root + (tier == 0 ? "" : "T" + tier);
                    string id = normal + (quantum ? "x8v" : "");
                    baseline.Add(id, root);
                    var skill = new Skill { Id = id, BaseDefinitionId = root, Name = root, Tier = tier, Quantum = quantum,
                        CreditCost = (long)(8000 * Math.Pow(1.5, tier) * (quantum ? 8 : 1)),
                        NormalCounterpartId = quantum ? normal : null, Unlocks = new List<string> { id } };
                    if (quantum) skill.Prerequisites.Add(normal);
                    else if (tier > 0) skill.Prerequisites.Add(root + (tier == 1 ? "" : "T" + (tier - 1)));
                    skills.Add(skill);
                }
        var policy = new ResearchPolicy { BaseSeconds = 100, BaseTimeStepSeconds = 1, MinimumSeconds = 1,
            SecondsPerBuildSecond = 0, SecondsPerMaterialRoot = 0 };
        var variants = new[] { new ResearchGroupSpec { Id = "PrototechGroup", Members = roots.Take(4).ToList() },
            new ResearchGroupSpec { Id = "AccessPanelGroup", Members = roots.Skip(4).ToList() } };
        var pairs = roots.ToDictionary(id => id, id => "SharedDisplayNameIsNotEnough", StringComparer.Ordinal);
        var fallbacks = ResearchFallbackGroups.Create(variants, baseline, pairs);
        var source = new ResearchEngine(new SkillCatalog("fallback-input", skills), policy);
        var catalog = GroupedResearch.Build(source, new ResearchGroupSpec[0], null, fallbacks);
        var active = catalog.Skills.Where(s => !s.LegacyRecord).ToList();
        check(active.Count == 24 && active.All(s => s.Unlocks.Count == 2),
            "ungrouped native variants share a purchase by function, tier and Quantum without one giant Prototech group");
        check(active.Count(s => s.Name.Contains("Prototech Batteries")) == 8 && active.Count(s => s.Name.Contains("Prototech Gyroscopes")) == 8 &&
            active.Count(s => s.Name.Contains("Access Panels")) == 8, "fallback labels describe functional families including cross-builder access-panel variants");
        check(active.All(s => s.Unlocks.Select(id => skills.Single(x => x.Id == id)).All(x => x.Tier == s.Tier && x.Quantum == s.Quantum)),
            "native navigation metadata cannot mix research tiers or Quantum variants");
        var protectedGroup = new ResearchGroupSpec { Id = "Authored", Name = "Authored batteries", Members = roots.Take(2).ToList() };
        var old = GroupedResearch.Build(source, new[] { protectedGroup });
        var updated = GroupedResearch.Build(source, new[] { protectedGroup }, null, fallbacks);
        check(old.Skills.Where(s => !s.LegacyRecord && s.Id.StartsWith("ResearchGroup/Authored/")).All(s =>
            updated.Get(s.Id).Unlocks.SequenceEqual(s.Unlocks) && updated.Get(s.Id).CreditCost == s.CreditCost && updated.Get(s.Id).Name == s.Name),
            "native variant fallbacks never replace, absorb or reprice an existing authored research group");
        var partial = new ResearchGroupSpec { Id = "OneSize", Members = new List<string> { roots[0] } };
        var separated = GroupedResearch.Build(source, new[] { partial }, null, fallbacks);
        check(separated.Skills.Where(s => !s.LegacyRecord && s.Id.StartsWith("ResearchGroup/OneSize/")).All(s => s.Unlocks.Count == 1),
            "fallback grouping cannot pull an already assigned block out of its research group");
        string hash = CatalogFingerprint.Raw(skills, policy);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            check(CatalogFingerprint.Raw(skills.AsEnumerable().Reverse(), policy) == hash,
                "catalog fingerprints ignore enumeration order and regional numeric formatting");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Console.WriteLine("FINGERPRINT: " + hash);
    }
}
