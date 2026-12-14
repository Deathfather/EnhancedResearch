using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;

internal static class ArmorResearchTests
{
    internal static void Run(Action<bool, string> check)
    {
        var roots = new[] { "LargeBlockArmorBlock", "SmallBlockArmorBlock", "LargeArmorPanelLight",
            "LargeHeavyBlockArmorBlock", "SmallHeavyBlockArmorBlock", "LargeArmorPanelHeavy" }
            .Select(s => "MyObjectBuilder_CubeBlock/" + s).ToArray();
        var light = new ResearchGroupSpec { Id = "Armor:Light", Name = "Light Armor", Members = roots.Take(3).ToList() };
        var heavy = new ResearchGroupSpec { Id = "Armor:Heavy", Name = "Heavy Armor", Members = roots.Skip(3).ToList() };
        var skills = new List<Skill>();
        for (int tier = 1; tier <= 3; tier++)
            foreach (string root in roots)
                foreach (string suffix in new[] { "", "x8v", "x8vS", "x8vH", "x8vHS" })
                {
                    string id = root + "T" + tier + suffix;
                    var skill = new Skill { Id = id, Name = "Individual shape", BaseDefinitionId = root,
                        Tier = tier, Quantum = suffix.Length > 0,
                        NormalCounterpartId = suffix.Length > 0 ? root + "T" + tier : null,
                        CreditCost = (long)(8000 * Math.Pow(1.5, tier) * (suffix.Length > 0 ? 8 : 1)),
                        Unlocks = new List<string> { id } };
                    if (skill.Quantum) skill.Prerequisites.Add(skill.NormalCounterpartId);
                    else if (tier > 1) skill.Prerequisites.Add(root + "T" + (tier - 1));
                    skills.Add(skill);
                }
        var policy = new ResearchPolicy { BaseSeconds = 100, SecondsPerBuildSecond = 0,
            SecondsPerMaterialRoot = 0, BaseTimeStepSeconds = 1, MinimumSeconds = 1 };
        var source = new ResearchEngine(new SkillCatalog("armor-input", skills), policy);
        var native = new[] { new ResearchGroupSpec { Id = "SmallNativeShapeGroup", Members = roots.Take(1).ToList() },
            new ResearchGroupSpec { Id = "MixedNativeGroup", Members = roots.ToList() } };
        var common = roots.Select(id => new ResearchBlockSpec { Id = id, UnlockedByGroups = new List<string> { "MixedNativeGroup" } });
        var catalog = GroupedResearch.Build(source, native, common, native, new[] { light, heavy });
        var engine = new ResearchEngine(catalog, policy, source);
        var active = catalog.Skills.Where(s => !s.LegacyRecord).ToArray();
        check(active.Length == 30 && active.All(s => s.Unlocks.Count == 3),
            "all armor shapes, panels and grid sizes share exactly one light/heavy purchase per tier and Quantum quality");
        check(active.All(s => s.Id.StartsWith("ResearchGroup/Armor:", StringComparison.Ordinal) && s.Tier > 0) &&
            roots.All(id => engine.CanUseBlock(engine.NewPlayer(1, DateTime.UtcNow), id)),
            "native armor shape groups cannot split combined bundles and no T0 armor purchase is introduced");
        foreach (var skill in active)
        {
            var members = skill.Unlocks.Select(id => skills.Single(s => s.Id == id)).ToList();
            check(skill.CreditCost == members.Sum(s => s.CreditCost) &&
                engine.Estimate(skill.Id).DurationSeconds == members.Sum(s => source.Estimate(s.Id).DurationSeconds),
                "armor bundle charges the exact combined member time and SC: " + skill.Id);
            check(members.All(s => s.Tier == skill.Tier && s.Quantum == skill.Quantum) &&
                (skill.Id.Contains("Armor:Light/") ? skill.Unlocks.All(id => roots.Take(3).Any(id.StartsWith)) :
                    skill.Unlocks.All(id => roots.Skip(3).Any(id.StartsWith))),
                "light, heavy, normal and Quantum armor never merge: " + skill.Id);
            string expected = (skill.Quantum ? "Quantum " : "") + (skill.Id.Contains("Armor:Light/") ? "Light Armor" : "Heavy Armor");
            check(skill.Name.Contains(expected), "armor research has a concise family label: " + skill.Name);
            if (skill.Quantum)
            {
                var normal = catalog.Get(skill.NormalCounterpartId);
                check(skill.Prerequisites.SequenceEqual(new[] { normal.Id }) &&
                    engine.Estimate(skill.Id).DurationSeconds == engine.Estimate(normal.Id).DurationSeconds * 8 &&
                    skill.CreditCost == normal.CreditCost * 8, "Quantum armor costs 8x and requires its equivalent normal bundle");
            }
            else if (skill.Tier > 1)
            {
                string previous = skill.Id.Replace("/T" + skill.Tier + "/", "/T" + (skill.Tier - 1) + "/");
                check(skill.Prerequisites.SequenceEqual(new[] { previous }) &&
                    skill.CreditCost == catalog.Get(previous).CreditCost * 1.5m &&
                    engine.Estimate(skill.Id).DurationSeconds == engine.Estimate(previous).DurationSeconds * 1.5,
                    "tiered armor requires the prior bundle and scales time and SC by 1.5x");
            }
            else check(skill.Prerequisites.Count == 0, "T1 armor does not require researching free T0 armor");
        }
        check(native[0].Members.Count == 1 && native[1].Members.Count == roots.Length,
            "combined bundles leave caller-owned native research metadata unchanged");
        var now = new DateTime(2026, 10, 18, 12, 0, 0, DateTimeKind.Utc);
        var player = engine.NewPlayer(2, now);
        string t1 = "ResearchGroup/Armor:Light/T1/standard";
        string t2 = "ResearchGroup/Armor:Light/T2/standard";
        string t3 = "ResearchGroup/Armor:Light/T3/standard";
        Reject(() => engine.CheckEnrollment(player, t3, now), check, "players cannot skip straight to Elite armor");
        foreach (string id in new[] { t1, t2, t3 })
            engine.Enqueue(player, id, now, new ResearchPayment { SteamId = player.SteamId, SkillId = id,
                Credits = engine.Estimate(id).CreditCost, TransactionId = Guid.NewGuid().ToString("N") });
        engine.Cancel(player, t1, now.AddSeconds(20));
        Reject(() => engine.Resume(player, t3, now.AddSeconds(20)), check,
            "paid Elite armor cannot resume when its earlier armor research was canceled");
        engine.Resume(player, t1, now.AddSeconds(20));
        engine.Advance(player, now.AddSeconds(engine.Estimate(t1).DurationSeconds));
        check(light.Members.All(id => engine.CanUseBlock(player, id + "T1")) &&
            heavy.Members.All(id => !engine.CanUseBlock(player, id + "T1")) &&
            light.Members.All(id => !engine.CanUseBlock(player, id + "T1x8v")),
            "one light armor completion unlocks all sizes and shapes without granting heavy or Quantum armor");
        Reject(() => GroupedResearch.Build(source, native, null, null, new[] { light, light }), check,
            "overlapping combined armor bundles fail clearly instead of assigning arbitrary purchases");
        foreach (string root in roots)
            foreach (string suffix in new[] { "", "x8v", "x8vS", "x8vH", "x8vHS" })
            {
                string id = root + suffix;
                skills.Add(new Skill { Id = id, Name = "Base armor shape", BaseDefinitionId = root,
                    Quantum = suffix.Length > 0, NormalCounterpartId = suffix.Length > 0 ? root : null,
                    CreditCost = suffix.Length > 0 ? 64000 : 8000, Unlocks = new List<string> { id },
                    Prerequisites = suffix.Length > 0 ? new List<string> { root } : new List<string>() });
            }
        foreach (var skill in skills.Where(s => s.Tier == 1 && !s.Quantum)) skill.Prerequisites.Add(skill.BaseDefinitionId);
        var allSource = new ResearchEngine(new SkillCatalog("all-armor-input", skills), policy);
        var allCatalog = GroupedResearch.Build(allSource, native, common, native, new[] { light, heavy });
        var allEngine = new ResearchEngine(allCatalog, policy, allSource);
        var newcomer = allEngine.NewPlayer(3, now);
        check(allCatalog.Skills.Count(s => !s.LegacyRecord) == 40 && roots.All(id => !allEngine.CanUseBlock(newcomer, id)),
            "restored T0 armor uses two base bundles with separate Quantum qualities, not individual-shape purchases");
        foreach (var family in new[] { light, heavy })
        {
            string baseId = "ResearchGroup/" + family.Id + "/T0/standard";
            var first = allCatalog.Get(baseId);
            check(first.Unlocks.Count == 3 && first.Prerequisites.Count == 0 &&
                first.CreditCost == 24000 && allEngine.Estimate(baseId).DurationSeconds == 300,
                "T0 armor charges the exact combined member time and SC: " + family.Name);
            var next = allCatalog.Get(baseId.Replace("/T0/", "/T1/"));
            check(next.Prerequisites.SequenceEqual(new[] { baseId }) && next.CreditCost == first.CreditCost * 1.5m &&
                allEngine.Estimate(next.Id).DurationSeconds == allEngine.Estimate(baseId).DurationSeconds * 1.5,
                "T1 armor now requires T0 and preserves exact tier scaling: " + family.Name);
        }
        Reject(() => allEngine.CheckEnrollment(newcomer, t1, now), check,
            "restoring T0 armor prevents a fresh player from skipping its base research");
    }

    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try { action(); check(false, message); }
        catch (InvalidOperationException) { check(true, message); }
        catch (ArgumentException) { check(true, message); }
    }
}
