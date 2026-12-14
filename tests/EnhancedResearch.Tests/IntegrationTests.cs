using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using EnhancedResearch.Core;

internal static class IntegrationTests
{
    public static void Run(ResearchEngine engine, DateTime start, Action<bool, string> check)
    {
        Action<Action, string> rejects = (action, message) => {
            bool rejected = false;
            try { action(); } catch (Exception) { rejected = true; }
            check(rejected, message);
        };
        string family; int tier; bool quantum;
        TierNaming.Parse(null, out family, out tier, out quantum);
        check(family == "" && tier == 0 && !quantum, "vanilla TypeId-only definitions are supported");
        TierNaming.Parse("LargeRefineryT1x8v", out family, out tier, out quantum);
        check(family == "LargeRefinery" && tier == 1 && quantum, "quantum T1 parses independently of normal T2");
        TierNaming.Parse("LargeRefineryx8v", out family, out tier, out quantum);
        check(family == "LargeRefinery" && tier == 0 && quantum, "quantum T0 parses");
        TierNaming.Parse("LargeRefineryT3", out family, out tier, out quantum);
        check(family == "LargeRefinery" && tier == 3 && !quantum, "normal T3 parses");
        TierNaming.Parse("BatteryBank", out family, out tier, out quantum);
        check(family == "BatteryBank" && tier == 0 && !quantum, "vanilla family names remain unchanged");
        var buildable = new HashSet<string> { "MyObjectBuilder_LargeGatlingTurret/", "MyObjectBuilder_OxygenGenerator/",
            "MyObjectBuilder_Refinery/LargeRefineryT1", "MyObjectBuilder_ExtendedPistonBase/LargePistonBase" };
        var installed = new HashSet<string>(buildable) { "MyObjectBuilder_CubeBlock/Monolith" };
        foreach (string kind in new[] { "AirVent", "AirtightHangarDoor", "Passage", "Door", "GravityGenerator", "GravityGeneratorSphere", "Ladder2" })
        {
            string defaultId = "MyObjectBuilder_" + kind + "/";
            var blocks = new HashSet<string> { defaultId, defaultId + kind + "T1", defaultId + kind + "T2", defaultId + kind + "T3" };
            check(TierNaming.BaseCounterpart(defaultId + kind + "T3", blocks) == defaultId,
                "new named tiers resolve the exact vanilla default: " + kind);
            check(TierNaming.Predecessor(defaultId + kind + "x8v", blocks, blocks) == defaultId,
                "Quantum T0 keeps the exact vanilla prerequisite: " + kind);
        }
        check(ModResearchRules.DefaultEnhancedSources().Contains("Steam/3823732277") &&
            ModResearchRules.DefaultEnhancedSources().Contains("local/Space Engineers [Enhanced] - Weapons (Alpha)"),
            "published and local Weapons Alpha tiers are recognized without guessing from names");
        check(TierNaming.Predecessor("MyObjectBuilder_LargeGatlingTurret/LargeGatlingTurretT1", buildable, installed) ==
            "MyObjectBuilder_LargeGatlingTurret/", "tiered weapon maps to exact empty-subtype vanilla weapon");
        check(TierNaming.Predecessor("MyObjectBuilder_OxygenGenerator/OxygenGeneratorLargex8v", buildable, installed) ==
            "MyObjectBuilder_OxygenGenerator/", "quantum generator maps to original vanilla generator, not lab variant");
        check(TierNaming.Predecessor("MyObjectBuilder_Refinery/LargeRefineryT2", buildable, installed) ==
            "MyObjectBuilder_Refinery/LargeRefineryT1", "normal T2 requires normal T1");
        check(TierNaming.Predecessor("MyObjectBuilder_Refinery/LargeRefineryT1x8v", buildable, installed) ==
            "MyObjectBuilder_Refinery/LargeRefineryT1", "quantum T1 is a side branch of normal T1");
        check(TierNaming.Predecessor("MyObjectBuilder_PistonBase/LargePistonBaseT1", buildable, installed) ==
            "MyObjectBuilder_ExtendedPistonBase/LargePistonBase", "legacy piston maps only to its explicit modern counterpart");
        check(TierNaming.Predecessor("MyObjectBuilder_CubeBlock/MonolithT1", buildable, installed) == null,
            "unbuildable legacy base does not create an impossible prerequisite");
        rejects(() => TierNaming.Predecessor("MyObjectBuilder_Refinery/OtherRefineryT1", buildable, installed),
            "unrecognized missing predecessor fails instead of guessing by TypeId");
        var request = new ResearchRequest { Action = "enroll", RequestId = Guid.NewGuid().ToString("N"),
            SkillId = "MyObjectBuilder_Refinery/LargeRefineryT1", GridId = long.MaxValue, X = -30, StateVersion = "version" };
        var decoded = ResearchProtocol.Decode<ResearchRequest>(ResearchProtocol.Encode(request));
        check(decoded.RequestId == request.RequestId && decoded.GridId == request.GridId && decoded.X == -30 && decoded.StateVersion == "version",
            "wire format preserves exact IDs and state cursor");
        rejects(() => ResearchProtocol.Decode<ResearchRequest>(new byte[0]), "empty packets rejected");
        rejects(() => ResearchProtocol.Decode<ResearchRequest>(new byte[60001]), "oversized incoming packets rejected");
        rejects(() => ResearchProtocol.Encode(new ResearchReply { Message = new string('x', 60000) }), "oversized outgoing packets rejected");
        rejects(() => ResearchProtocol.Decode<ResearchRequest>(Encoding.UTF8.GetBytes(
            "<!DOCTYPE ResearchRequest [<!ENTITY x SYSTEM 'file:///not-read'>]><ResearchRequest><Action>&x;</Action></ResearchRequest>")),
            "network XML cannot read external entities");
        var costs = new[] { Cost("Steel", 5, 3), Cost("Steel", 2, 3), Cost("Motor", 4, 1) };
        var aggregate = UpgradePlanner.Aggregate(costs);
        check(aggregate.Single(c => c.Id == "Steel").Amount == 7, "repeated component stages aggregate correctly");
        check(costs[0].Amount == 5, "aggregation does not mutate source definitions");
        rejects(() => UpgradePlanner.Aggregate(new[] { Cost("Steel", 1, 1), Cost("Steel", 1, 2) }), "conflicting component volumes rejected");
        rejects(() => UpgradePlanner.Aggregate(new[] { Cost("Steel", -1, 1) }), "negative costs rejected");
        rejects(() => UpgradePlanner.Aggregate(new[] { Cost("Steel", long.MaxValue, 1), Cost("Steel", 1, 1) }), "component sum overflow rejected");
        var cargo = new[] { Cargo(1, 13, "Steel", "Motor"), Cargo(2, 12, "Steel", "Motor") };
        var allocation = UpgradePlanner.Allocate(costs, cargo);
        check(allocation.Where(c => c.ComponentId == "Steel").Sum(c => c.Amount) == 7 &&
            allocation.Where(c => c.ComponentId == "Motor").Sum(c => c.Amount) == 4, "refund allocates every component across cargo");
        check(cargo[0].FreeVolume == 13, "refund preview does not reserve real cargo or mutate inputs");
        rejects(() => UpgradePlanner.Allocate(costs, new[] { Cargo(1, 24, "Steel", "Motor") }), "combined refund volume checked across component types");
        rejects(() => UpgradePlanner.Allocate(costs, new[] { Cargo(1, 100, "Steel") }), "cargo type restrictions respected");
        rejects(() => UpgradePlanner.Allocate(costs, new[] { Cargo(1, 100, "Steel", "Motor"), Cargo(1, 100, "Steel", "Motor") }), "duplicate cargo cannot double-count capacity");

        string root = Path.Combine(AppContext.BaseDirectory, "enhanced-reconcile-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            DateTime now = start;
            using (var repository = new PlayerResearchRepository(root, engine, () => now))
            {
                const ulong owner = (1UL << 55) + 1;
                var world = engine.NewPlayer(owner, start);
                engine.Enqueue(world, "refinery.0", start, new ResearchPayment { SteamId = world.SteamId,
                    SkillId = "refinery.0", Credits = engine.Estimate("refinery.0").CreditCost, TransactionId = Guid.NewGuid().ToString("N") });
                repository.ReconcileCommitted(world);
                check(repository.Read(world.SteamId).Payments.Count == 1, "committed world payment restores local mirror");
                repository.ReconcileCommitted(world);
                check(repository.Read(world.SteamId).Payments.Count == 1, "world payment replay is idempotent");
                now = start.AddDays(2);
                repository.ReconcileCommitted(world);
                check(repository.Read(world.SteamId).Completed.Contains("refinery.0"), "world reconciliation includes server downtime");
                rejects(() => repository.ReconcileCommitted(engine.NewPlayer(world.SteamId, start)), "older world cannot silently erase paid research");
                check(repository.Read(world.SteamId).Completed.Contains("refinery.0"), "rejected world rollback leaves unlocks intact");
                check(repository.Read(owner + 1).Payments.Count == 0, "world reconciliation cannot leak progress to another Steam ID");
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    private static ComponentCost Cost(string id, long amount, decimal volume) { return new ComponentCost { Id = id, Amount = amount, Volume = volume }; }
    private static RefundCargo Cargo(long id, decimal volume, params string[] accepted) {
        return new RefundCargo { Id = id, FreeVolume = volume, Accepted = new HashSet<string>(accepted) };
    }
}
