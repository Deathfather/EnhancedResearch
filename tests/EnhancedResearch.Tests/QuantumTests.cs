using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;

internal static class QuantumTests
{
    public static void Run(DateTime start, Action<bool, string> check)
    {
        var skills = new List<Skill>();
        for (int tier = 0; tier <= 3; tier++)
        {
            var normal = new Skill { Id = "normal" + tier, Tier = tier, PcuWeight = 100, BuildSeconds = 100, ComponentValue = 40000,
                CreditCost = 1000, Unlocks = new List<string> { "block" + tier } };
            var quantum = new Skill { Id = "quantum" + tier, Tier = tier, Quantum = true,
                PcuWeight = 9999, NormalCounterpartId = normal.Id, BuildSeconds = normal.BuildSeconds, ComponentValue = normal.ComponentValue,
                CreditCost = 2000, Prerequisites = new List<string> { normal.Id } };
            skills.Add(normal); skills.Add(quantum);
        }
        var policy = new ResearchPolicy { BaseTimeStepSeconds = 1 };
        var catalog = new SkillCatalog("quantum-tests", skills);
        var engine = new ResearchEngine(catalog, policy);
        for (int tier = 0; tier <= 3; tier++)
            check(engine.Estimate("quantum" + tier).DurationSeconds == 8 * engine.Estimate("normal" + tier).DurationSeconds,
                "Quantum T" + tier + " uses the exact same-tier normal quote, not Quantum PCU");
        check(engine.Estimate("quantum1").CreditCost == 2000, "Quantum timing does not multiply credit price");

        policy.MaximumSeconds = 100; policy.MinimumSeconds = 100;
        engine = new ResearchEngine(catalog, policy);
        double normalTime = 100 * Math.Pow(1.5, 3);
        double quantumTime = normalTime * 8;
        check(engine.Estimate("quantum3").DurationSeconds == quantumTime, "Quantum remains exactly 8x after baseline floor/ceiling and tier scaling");
        var player = engine.NewPlayer(123, start);
        foreach (string id in new[] { "normal3", "quantum3" })
            engine.Enqueue(player, id, start, new ResearchPayment { SteamId = player.SteamId, SkillId = id,
                Credits = engine.Estimate(id).CreditCost, TransactionId = Guid.NewGuid().ToString("N") });
        engine.Validate(player);
        check(player.Queue.Last().DurationSeconds == quantumTime, "Quantum queue accepts a duration above the baseline ceiling");
        player = ResearchProtocol.Decode<PlayerProgress>(ResearchProtocol.Encode(player));
        engine.Advance(player, start.AddSeconds(normalTime + quantumTime - 1));
        check(player.Completed.SequenceEqual(new[] { "normal3" }) && player.Queue.Count == 1,
            "persisted Quantum timer does not complete early during offline catch-up");
        engine.Advance(player, start.AddSeconds(normalTime + quantumTime));
        check(player.Completed.Contains("quantum3") && player.Queue.Count == 0, "Quantum finishes after its full eight-times duration");
        var mutated = catalog.Get("quantum1"); mutated.BuildSeconds = 9999;
        check(catalog.Get("quantum1").BuildSeconds == 100, "normal timing metadata is copied defensively");
        foreach (Action<Skill> corrupt in new Action<Skill>[] {
            s => s.NormalCounterpartId = null, s => s.BuildSeconds = 9999,
            s => s.NormalCounterpartId = "quantum0", s => s.NormalCounterpartId = "normal0" })
        {
            var copy = catalog.Skills.ToList(); corrupt(copy.Single(s => s.Id == "quantum1"));
            bool rejected = false;
            try { new SkillCatalog("invalid", copy); } catch (ArgumentException) { rejected = true; }
            check(rejected, "missing, inconsistent or wrong-tier Quantum counterpart rejected");
        }

        foreach (int tier in Enumerable.Range(0, 4))
        foreach (string suffix in new[] { "x8v", "x8vS", "x8vH", "x8vHS" })
        {
            string normal = "LargeRefineryIndustrial" + (tier == 0 ? "" : "T" + tier);
            string subtype = normal + suffix;
            string family; int parsedTier; bool isQuantum;
            TierNaming.Parse(subtype, out family, out parsedTier, out isQuantum);
            check(family == "LargeRefineryIndustrial" && parsedTier == tier && isQuantum,
                subtype + " belongs in the correct Quantum tier");
            var ids = new HashSet<string> { "MyObjectBuilder_Refinery/" + normal };
            check(TierNaming.Predecessor("MyObjectBuilder_Refinery/" + subtype, ids, ids) == ids.Single(),
                subtype + " requires its exact normal counterpart");
        }
        string untouched; int originalTier; bool originalQuantum;
        TierNaming.Parse("SomeBlockx8vOther", out untouched, out originalTier, out originalQuantum);
        check(!originalQuantum && untouched == "SomeBlockx8vOther", "unknown suffixes are not guessed as Quantum variants");

        policy = new ResearchPolicy { BaseTimeStepSeconds = 1 };
        engine = new ResearchEngine(catalog, policy);
        check(engine.Estimate("normal0").DurationSeconds == 700, "normal time combines base, welding seconds and square-root material value");
        var differentPcu = catalog.Skills.ToList();
        differentPcu.Single(s => s.Id == "normal0").PcuWeight = 987654;
        var noPcuEngine = new ResearchEngine(new SkillCatalog("pcu-does-not-matter", differentPcu), policy);
        check(engine.Estimate("normal0").DurationSeconds == noPcuEngine.Estimate("normal0").DurationSeconds,
            "PCU no longer affects research duration");
        var pricing = new ResearchPricing();
        check(pricing.Quote(0, 100, 40000, false) == 1600, "SC combines base, construction time and component value");
        check(pricing.Quote(0, 100, 40000, true) == 12800, "Quantum SC is exactly eight times its rounded normal price");
        check(pricing.Quote(0, 100, 80000, false) > pricing.Quote(0, 100, 40000, false), "costlier materials raise SC");
        check(pricing.Quote(0, 200, 40000, false) > pricing.Quote(0, 100, 40000, false), "longer construction raises SC");
        check(StarterBlocks.Contains("MyObjectBuilder_Assembler/BasicAssembler") &&
            StarterBlocks.Contains("MyObjectBuilder_Refinery/Blast Furnace") &&
            StarterBlocks.Contains("MyObjectBuilder_SurvivalKit/SurvivalKit") &&
            StarterBlocks.Contains("MyObjectBuilder_SurvivalKit/SurvivalKitLarge"), "agreed starter production is unrestricted");
        check(!StarterBlocks.Contains("MyObjectBuilder_Assembler/BasicAssemblerT1") &&
            !StarterBlocks.Contains("MyObjectBuilder_Assembler/BasicAssemblerx8v"), "starter exceptions never unlock tiered or Quantum descendants");
        var paid = engine.NewPlayer(456, start);
        engine.Enqueue(paid, "normal0", start, new ResearchPayment { SteamId = paid.SteamId, SkillId = "normal0",
            Credits = 1000, TransactionId = Guid.NewGuid().ToString("N") });
        var repriced = catalog.Skills.ToList(); repriced.Single(s => s.Id == "normal0").CreditCost = 5200;
        var updatedEngine = new ResearchEngine(new SkillCatalog("new-balance", repriced), policy);
        paid.CatalogVersion = "new-balance"; // Explicit administrator migration, never client input.
        updatedEngine.Validate(paid);
        check(paid.Payments.Single().Credits == 1000 && paid.Queue.Single().DurationSeconds == 700,
            "explicit migration preserves historical paid prices and frozen timers");

        policy = new ResearchPolicy();
        engine = new ResearchEngine(catalog, policy);
        for (int tier = 1; tier <= 3; tier++)
        {
            check(engine.Estimate("normal" + tier).DurationSeconds == 1.5 * engine.Estimate("normal" + (tier - 1)).DurationSeconds,
                "normal T" + tier + " time is exactly 1.5x the previous tier");
            check(pricing.Quote(tier, 101, 43217, false) == 1.5m * pricing.Quote(tier - 1, 101, 43217, false),
                "normal T" + tier + " SC is exactly 1.5x the previous tier, including odd baseline inputs");
            check(pricing.Quote(tier, 101, 43217, true) == 8 * pricing.Quote(tier, 101, 43217, false),
                "Quantum T" + tier + " SC is exactly 8x the equivalent normal tier");
        }
        var customPolicy = new ResearchPolicy { TierMultiplier = 2, QuantumMultiplier = 10 };
        var customEngine = new ResearchEngine(catalog, customPolicy);
        check(customEngine.Estimate("normal3").DurationSeconds == customEngine.Estimate("normal0").DurationSeconds * 8 &&
            customEngine.Estimate("quantum3").DurationSeconds == customEngine.Estimate("normal3").DurationSeconds * 10,
            "server timing multipliers are configurable");
        var customPricing = new ResearchPricing { TierMultiplier = 2, QuantumMultiplier = 10 };
        check(customPricing.Quote(3, 100, 40000, true) == customPricing.Quote(0, 100, 40000, false) * 80,
            "server credit multipliers are configurable");
        var overrideSkills = catalog.Skills.ToList();
        foreach (var skill in overrideSkills) skill.BaseSecondsOverride = 160;
        var overrideEngine = new ResearchEngine(new SkillCatalog("overrides", overrideSkills), policy);
        check(overrideEngine.Estimate("normal3").DurationSeconds == 540 && overrideEngine.Estimate("quantum3").DurationSeconds == 4320,
            "family baseline override retains exact tier and Quantum ratios");
        check(pricing.Quote(3, 999, 999999, true, 160) == 4320,
            "family credit override retains exact tier and Quantum ratios");
        var chain = new HashSet<string> { "MyObjectBuilder_Refinery/LargeRefinery", "MyObjectBuilder_Refinery/LargeRefineryT1",
            "MyObjectBuilder_Refinery/LargeRefineryT2", "MyObjectBuilder_Refinery/LargeRefineryT3" };
        check(TierNaming.BaseCounterpart("MyObjectBuilder_Refinery/LargeRefineryT3x8vHS", chain) == "MyObjectBuilder_Refinery/LargeRefinery",
            "all tiers and Quantum qualities resolve to the exact T0 construction baseline");
        check(TierNaming.Predecessor("MyObjectBuilder_Refinery/LargeRefineryT2", chain, chain,
            new HashSet<string> { "MyObjectBuilder_Refinery/LargeRefineryT1" }) == null,
            "configured free definitions do not become paid prerequisites");
    }
}
