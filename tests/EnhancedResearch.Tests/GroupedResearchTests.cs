using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class GroupedResearchTests
{
    internal static void Run(Action<bool, string> check)
    {
        CommonShipTools(check);
        var now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);
        var policy = new ResearchPolicy { BaseSeconds = 100, SecondsPerBuildSecond = 0,
            SecondsPerMaterialRoot = 0, BaseTimeStepSeconds = 1, MinimumSeconds = 1 };
        var skills = new List<Skill>();
        for (int tier = 0; tier < 4; tier++)
            foreach (string variant in new[] { "LargeRefinery", "LargeRefineryIndustrial" })
                foreach (bool quantum in new[] { false, true })
                {
                    string normal = Id(variant, tier, false);
                    var skill = new Skill { Id = Id(variant, tier, quantum), Name = variant, Tier = tier, Quantum = quantum,
                        BaseDefinitionId = Id(variant, 0, false), NormalCounterpartId = quantum ? normal : null,
                        CreditCost = (long)(1000 * Math.Pow(1.5, tier) * (quantum ? 8 : 1)),
                        Unlocks = new List<string> { Id(variant, tier, quantum) } };
                    if (quantum) skill.Prerequisites.Add(normal);
                    else if (tier > 0) skill.Prerequisites.Add(Id(variant, tier - 1, false));
                    skills.Add(skill);
                }
        var previous = new ResearchEngine(new SkillCatalog("old", skills), policy);
        var spec = new ResearchGroupSpec { Id = "Refineries", Members = new List<string> { Id("LargeRefinery", 0, false), Id("LargeRefineryIndustrial", 0, false) } };
        var catalog = GroupedResearch.Build(previous, new[] { spec });
        var current = new ResearchEngine(catalog, policy, previous);
        var live = catalog.Skills.Where(s => !s.LegacyRecord).ToList();
        check(live.Count == 8 && live.All(s => s.Unlocks.Count == 2), "research groups partition all tiers and Quantum");
        foreach (var skill in live)
        {
            check(current.Estimate(skill.Id).DurationSeconds == 200 * Math.Pow(1.5, skill.Tier) * (skill.Quantum ? 8 : 1), "group timer sums exact member durations");
            check(skill.CreditCost == (long)(2000 * Math.Pow(1.5, skill.Tier) * (skill.Quantum ? 8 : 1)), "group SC sums member prices");
            check(skill.Prerequisites.All(p => !catalog.Get(p).Quantum), "grouped Quantum remains a terminal branch");
        }
        check(GroupedResearch.Build(previous, new[] { spec }).Version == catalog.Version, "grouping is deterministic");
        var named = GroupedResearch.Build(previous, new[] { new ResearchGroupSpec {
            Id = spec.Id, Name = "Industrial Processing", Members = spec.Members } });
        check(named.Skills.Single(s => !s.LegacyRecord && s.Tier == 0 && !s.Quantum).Name == "Industrial Processing" &&
            named.Version != catalog.Version, "authored group names are preserved and name updates invalidate the client catalog cache");
        var broad = new ResearchGroupSpec { Id = "Everything", Members = spec.Members.Concat(new[] { "Extra/Block" }).ToList() };
        check(GroupedResearch.Build(previous, new[] { broad, spec }).Version == catalog.Version, "specific native group wins overlapping membership");
        check(GroupedResearch.Excluded("MyObjectBuilder_Refinery/ChristmasRefineryT3x8v") &&
            GroupedResearch.Excluded("MyObjectBuilder_UpgradeModule/KnowledgeOfClang") &&
            GroupedResearch.Excluded("MyObjectBuilder_CubeBlock/Wreath") &&
            GroupedResearch.Excluded("MyObjectBuilder_CubeBlock/ChristmasWreathT3x8v") &&
            !GroupedResearch.Excluded("MyObjectBuilder_CubeBlock/Santa") &&
            !GroupedResearch.Excluded("MyObjectBuilder_CubeBlock/OtherWreath"), "only requested novelty families are excluded, including the event wreath's actual subtype");
        string t0 = live.Single(s => s.Tier == 0 && !s.Quantum).Id;
        var fresh = current.NewPlayer(10, now);
        Pay(current, fresh, t0, now);
        current.Advance(fresh, now.AddSeconds(200));
        check(spec.Members.All(id => current.CanUseBlock(fresh, id)), "one purchase unlocks every group member");
        Reject(() => current.CheckEnrollment(current.NewPlayer(11, now), skills[0].Id, now), check, "historical block IDs cannot buy discounted group unlocks");

        var player = previous.NewPlayer(12, now);
        Pay(previous, player, Id("LargeRefinery", 0, false), now);
        Pay(previous, player, Id("LargeRefineryIndustrial", 0, false), now);
        Pay(previous, player, Id("LargeRefinery", 1, false), now);
        previous.Cancel(player, Id("LargeRefinery", 1, false), now.AddSeconds(25));
        player.Bank = new ResearchBankJournal { LedgerId = Guid.NewGuid().ToString("N"), IdentityId = 1,
            ConfirmedPaymentCount = player.Payments.Count, BalanceObservedUtc = now, LastObservedBalance = 12345 };
        string digest = PaymentCheckpoint.For(player, player.Payments.Count).Digest;
        GroupedResearch.Migrate(previous, current, player, now.AddSeconds(50));
        check(player.Queue.Count == 1 && player.Queue[0].SkillId == t0 && player.Queue[0].ProgressSeconds == 50,
            "migration collapses duplicate purchases and preserves earned seconds");
        check(player.Suspended.Count == 1 && player.Payments.Count == 3 && player.Bank.LastObservedBalance == 12345 &&
            PaymentCheckpoint.For(player, player.Payments.Count).Digest == digest, "migration leaves every bank receipt and checkpoint byte-equivalent");
        current.Cancel(player, t0, now.AddSeconds(50));
        Reject(() => current.Resume(player, live.Single(s => s.Tier == 1 && !s.Quantum).Id, now.AddSeconds(50)), check,
            "paid group cannot resume after prerequisite cancellation");
        current.Resume(player, t0, now.AddSeconds(50));
        current.Advance(player, now.AddSeconds(200));
        check(player.Completed.Contains(t0), "migrated paid group resumes without another payment");
        var done = previous.NewPlayer(13, now);
        Pay(previous, done, Id("LargeRefinery", 0, false), now);
        GroupedResearch.Migrate(previous, current, done, now.AddSeconds(100));
        check(done.Completed.Contains(t0) && spec.Members.All(id => current.CanUseBlock(done, id)), "completed legacy research grandfathers its shared group");

        string folder = Path.Combine(AppContext.BaseDirectory, "grouped-research-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProgressStore(folder, previous);
            var oldPlayer = previous.NewPlayer(14, now);
            Pay(previous, oldPlayer, Id("LargeRefinery", 0, false), now);
            store.Save(oldPlayer);
            var newStore = new ProgressStore(folder, current);
            var migrated = newStore.LoadOrCreate(14, now.AddSeconds(25));
            check(migrated.Queue[0].ProgressSeconds == 25 && Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Length >= 2,
                "storage migration creates a separate rollback profile before atomic replacement");
            check(newStore.LoadOrCreate(14, now.AddSeconds(30)).Queue[0].ProgressSeconds == 25, "group migration is idempotent on reload");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        var large = new ResearchItem { Id = "ResearchGroup/Large/T0/standard", Name = "Large Group", Seconds = 100, Credits = 100,
            Blocks = Enumerable.Range(0, 3000).Select(i => new ResearchBlock { Id = "MyObjectBuilder_CubeBlock/LongDecorativeBlock" + i }).ToList() };
        var pages = ResearchCatalogPages.Build(new[] { large });
        check(pages.Count > 1 && pages.SelectMany(p => p).SelectMany(i => i.Blocks).Select(b => b.Id).SequenceEqual(large.Blocks.Select(b => b.Id)),
            "large group catalog fragments retain every block in order");
        check(pages.All(p => ResearchProtocol.Encode(new ResearchReply { Items = p }).Length <= 48000), "group catalog pages remain below native secure-message limits");
    }
    private static void CommonShipTools(Action<bool, string> check)
    {
        var policy = new ResearchPolicy { BaseSeconds = 100, SecondsPerBuildSecond = 0, SecondsPerMaterialRoot = 0,
            BaseTimeStepSeconds = 1, MinimumSeconds = 1 };
        var roots = new[] { "MyObjectBuilder_ShipWelder/LargeShipWelder", "MyObjectBuilder_ShipWelder/SmallShipWelder",
            "MyObjectBuilder_ShipWelder/LargeShipWelderReskin", "MyObjectBuilder_ShipWelder/SmallShipWelderReskin",
            "MyObjectBuilder_ShipGrinder/LargeShipGrinder", "MyObjectBuilder_ShipGrinder/SmallShipGrinder",
            "MyObjectBuilder_ShipGrinder/LargeShipGrinderReskin", "MyObjectBuilder_ShipGrinder/SmallShipGrinderReskin",
            "MyObjectBuilder_Drill/LargeDrill", "MyObjectBuilder_Drill/SmallDrill" };
        string Id(string root, int tier, bool quantum) => root + (tier == 0 ? "" : "T" + tier) + (quantum ? "x8v" : "");
        var skills = new List<Skill>();
        foreach (string root in roots)
            for (int tier = 0; tier < 4; tier++)
                foreach (bool quantum in new[] { false, true })
                {
                    var skill = new Skill { Id = Id(root, tier, quantum), Name = root, BaseDefinitionId = root, Tier = tier, Quantum = quantum,
                        NormalCounterpartId = quantum ? Id(root, tier, false) : null,
                        CreditCost = (long)(1000 * Math.Pow(1.5, tier) * (quantum ? 8 : 1)), Unlocks = new List<string> { Id(root, tier, quantum) } };
                    if (quantum || tier > 0) skill.Prerequisites.Add(Id(root, quantum ? tier : tier - 1, false));
                    skills.Add(skill);
                }
        var specs = new[] {
            new ResearchGroupSpec { Id = "16", Members = new List<string> { "MyObjectBuilder_Cockpit/ControlSeat" } },
            new ResearchGroupSpec { Id = "Drills", Members = roots.Where(r => r.StartsWith("MyObjectBuilder_Drill/")).ToList() },
            new ResearchGroupSpec { Id = "Empty", Members = new List<string>() }
        };
        var blocks = roots.Select(r => new ResearchBlockSpec { Id = r, UnlockedByGroups = new List<string> { "Missing", "16" } }).ToList();
        blocks.Add(new ResearchBlockSpec { Id = roots[0], UnlockedByGroups = new List<string> { "16" } });
        var source = new ResearchEngine(new SkillCatalog("tool-blocks", skills), policy);
        var catalog = GroupedResearch.Build(source, specs, blocks);
        var engine = new ResearchEngine(catalog, policy, source);
        var groups = catalog.Skills.Where(s => !s.LegacyRecord).ToList();
        check(groups.Count == 24 && groups.SelectMany(s => s.Unlocks).Distinct().Count() == skills.Count,
            "common branches group ship tools once per tier/Quantum variant without losing any blocks");
        check(groups.Where(s => s.Id.StartsWith("ResearchGroup/Drills/")).Count() == 8 &&
            groups.Where(s => s.Id.StartsWith("ResearchGroup/Drills/")).All(s => s.Unlocks.Count == 2),
            "drills with an explicit group stay separate despite sharing the ship tools' unlock trigger");
        foreach (var group in groups.Where(s => s.Id.StartsWith("ResearchGroup/Common_16:")))
        {
            string name = group.Unlocks[0].StartsWith("MyObjectBuilder_ShipWelder/") ? "Ship Welders" : "Ship Grinders";
            check(group.Unlocks.Count == 4 && group.Name == new[] { "", "Enhanced ", "Proficient ", "Elite " }[group.Tier] + (group.Quantum ? "Quantum " : "") + name &&
                group.Unlocks.Select(id => id.Split('/')[0]).Distinct().Count() == 1,
                "welder and grinder sizes/reskins are grouped by function, never only by shared unlock trigger");
            check(group.CreditCost == (long)(4000 * Math.Pow(1.5, group.Tier) * (group.Quantum ? 8 : 1)) &&
                engine.Estimate(group.Id).DurationSeconds == 400 * Math.Pow(1.5, group.Tier) * (group.Quantum ? 8 : 1),
                "tool bundle charges full member cost and time with exact tier and Quantum multipliers");
        }
        check(groups.Sum(s => s.CreditCost) == skills.Sum(s => s.CreditCost) &&
            groups.Sum(s => engine.Estimate(s.Id).DurationSeconds) == skills.Sum(s => source.Estimate(s.Id).DurationSeconds),
            "explicit and common groups conserve the complete catalog price and duration totals");
        check(GroupedResearch.Build(source, specs.Reverse(), blocks.AsEnumerable().Reverse()).Version == catalog.Version,
            "common grouping is deterministic even when definitions or input order change");
        var missing = GroupedResearch.Build(source, specs, roots.Select(r => new ResearchBlockSpec {
            Id = r, UnlockedByGroups = new List<string> { "Missing", "Empty" } }));
        check(missing.Skills.Where(s => !s.LegacyRecord && s.Unlocks.Any(id => id.Contains("ShipWelder/"))).All(s => s.Unlocks.Count == 1),
            "missing or zeroed-out native groups do not invent shared unlocks");
    }
    private static string Id(string name, int tier, bool quantum)
    {
        return "MyObjectBuilder_Refinery/" + name + (tier == 0 ? "" : "T" + tier) + (quantum ? "x8v" : "");
    }
    private static void Pay(ResearchEngine engine, PlayerProgress player, string skill, DateTime now)
    {
        engine.Enqueue(player, skill, now, new ResearchPayment { SkillId = skill, SteamId = player.SteamId,
            Credits = engine.Estimate(skill).CreditCost, BankIdentityId = 1, TransactionId = Guid.NewGuid().ToString("N") });
    }
    private static void Reject(Action action, Action<bool, string> check, string label)
    {
        try { action(); } catch (InvalidOperationException) { check(true, label); return; }
        check(false, label);
    }
}
