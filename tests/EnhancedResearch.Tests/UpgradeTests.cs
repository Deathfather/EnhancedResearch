using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;

internal static class UpgradeTests
{
    public static void Run(Action<bool, string> check)
    {
        Action<Action, string> rejects = (action, text) => {
            try { action(); } catch (ArgumentException) { check(true, text); return; }
            catch (InvalidOperationException) { check(true, text); return; }
            throw new Exception("Expected rejection: " + text);
        };
        var cost = new[] { Cost("Steel", 10, 2), Cost("Motor", 3, 1) };
        var refund = new[] { Cost("Steel", 4, 2), Cost("Motor", 2, 1) };
        var cargo = new[] {
            Cargo(2, 0, 6, 0, "Steel"), Cargo(1, 0, 4, 3, "Motor")
        };
        var plan = UpgradePlanner.Plan(cost, refund, cargo);
        check(plan.Withdrawals.Count == 3 && plan.Withdrawals.Where(a => a.ComponentId == "Steel").Sum(a => a.Amount) == 10 &&
            plan.Withdrawals.Where(a => a.ComponentId == "Motor").Sum(a => a.Amount) == 3, "full upgrade cost is funded across connected cargo");
        check(plan.Refunds.Sum(a => a.Amount) == 6 && plan.Refunds.Single(a => a.ComponentId == "Steel").CargoId == 2,
            "refund uses post-consumption space while respecting accepted item types");
        check(cargo.All(c => c.FreeVolume == 0) && cargo[0].Available["Steel"] == 6, "preview does not mutate inventory snapshots");
        check(UpgradePlanner.Plan(cost, refund, cargo.Reverse()).Withdrawals.Select(a => a.CargoId).SequenceEqual(plan.Withdrawals.Select(a => a.CargoId)),
            "cargo allocation order is deterministic");
        rejects(() => UpgradePlanner.Plan(cost, refund, new[] { Cargo(1, 100, 9, 3, "Steel", "Motor") }), "old refund cannot fund the replacement purchase");
        rejects(() => UpgradePlanner.Plan(cost, refund, new[] { Cargo(1, 100, 10, 3, "Motor") }), "refund restrictions are checked before any inventory mutation");
        rejects(() => UpgradePlanner.Plan(cost, new[] { Cost("Steel", 100, 2) }, cargo), "insufficient refund capacity rejects the whole plan");
        rejects(() => UpgradePlanner.Plan(cost, refund, cargo.Concat(cargo)), "duplicate cargo cannot double count upgrade materials");
        rejects(() => UpgradePlanner.Plan(cost, refund, new[] { Cargo(0, 100, 10, 3, "Steel", "Motor") }), "invalid cargo entity ID is rejected");
        rejects(() => UpgradePlanner.Plan(cost, refund, new[] { Cargo(1, 100, -1, 3, "Steel", "Motor") }), "negative component inventory is rejected");
        rejects(() => UpgradePlanner.Plan(cost, refund, new[] { Cargo(1, -1, 10, 3, "Steel", "Motor") }), "negative cargo capacity is rejected");
        check(cargo[1].Available["Motor"] == 3, "rejected plans leave original snapshots untouched");

        foreach (string type in new[] { "CubeBlock", "BatteryBlock", "OxygenTank", "Cockpit", "PistonBase", "MotorStator", "MotorRotor",
            "MotorAdvancedStator", "MotorSuspension", "ShipConnector", "LandingGear", "Refinery", "Assembler", "ShipWelder",
            "ShipGrinder", "Drill", "LargeGatlingTurret", "SmallGatlingGun", "Thrust", "JumpDrive", "SolarPanel", "WindTurbine", "CustomType" })
        {
            string root = "MyObjectBuilder_" + type + "/LargeTest";
            var installed = new HashSet<string> { root };
            for (int tier = 0; tier <= 3; tier++)
                foreach (string suffix in new[] { "", "x8v", "x8vS", "x8vH", "x8vHS" })
                    installed.Add(root + (tier == 0 ? "" : "T" + tier) + suffix);
            var enhanced = new HashSet<string>(installed.Where(id => id != root));
            var empty = new HashSet<string>();
            foreach (var target in enhanced)
            {
                var branch = ModResearchRules.Resolve(target, enhanced, installed, installed, empty);
                var sources = UpgradePaths.Sources(target, branch, installed, installed, enhanced);
                string normal = root + (branch.Tier == 0 ? "" : "T" + branch.Tier);
                check(sources.Contains(branch.Quantum ? normal : root + (branch.Tier == 1 ? "" : "T" + (branch.Tier - 1))),
                    type + ": exact physical predecessor for " + target.Substring(target.IndexOf('/') + 1));
                if (branch.Quantum && branch.Tier > 0)
                {
                    string suffix = target.Substring(normal.Length);
                    check(sources.Contains(root + (branch.Tier == 1 ? "" : "T" + (branch.Tier - 1)) + suffix),
                        type + ": Quantum upgrades preserve variant quality");
                    check(branch.Prerequisite == normal && branch.UpgradeFrom == null, type + ": physical Quantum upgrade does not change research prerequisites");
                }
            }
        }
        string sourceId = "MyObjectBuilder_Refinery/LargeRefinery";
        string retired = "MyObjectBuilder_CubeBlock/LargeRoundArmor_Slope";
        var oldInstalled = new HashSet<string> { retired, retired + "T1", retired + "x8v" };
        var publicBlocks = new HashSet<string> { retired + "T1", retired + "x8v" };
        foreach (string id in publicBlocks)
        {
            var branch = ModResearchRules.Resolve(id, publicBlocks, oldInstalled, publicBlocks, new HashSet<string>());
            check(UpgradePaths.Sources(id, branch, publicBlocks, oldInstalled, publicBlocks).Contains(retired) && branch.Prerequisite == null,
                "old saved armor may upgrade without reintroducing a hidden survival prerequisite");
        }
        check(UpgradePaths.MatchesMode(sourceId + "T1", sourceId + "T2", 1), "next-tier ship mode chooses normal next tier");
        check(!UpgradePaths.MatchesMode(sourceId + "T1", sourceId + "T1x8v", 1), "next-tier ship mode does not silently choose Quantum");
        for (int i = 0; i < 4; i++)
        {
            string suffix = new[] { "x8v", "x8vS", "x8vH", "x8vHS" }[i];
            check(UpgradePaths.MatchesMode(sourceId + "T2", sourceId + "T2" + suffix, i + 2), "ship Quantum mode selects exact quality " + suffix);
            check(!UpgradePaths.MatchesMode(sourceId + "T1", sourceId + "T2" + suffix, i + 2), "ship Quantum mode never skips a normal tier " + suffix);
        }
        check(!UpgradePaths.MatchesMode(sourceId + "T1x8vS", sourceId + "T2x8vH", 1), "Quantum next-tier mode cannot change quality");
        var request = new ResearchRequest { Action = "welder-mode", WelderId = long.MaxValue, UpgradeMode = -1 };
        var decoded = ResearchProtocol.Decode<ResearchRequest>(ResearchProtocol.Encode(request));
        check(decoded.WelderId == request.WelderId && decoded.UpgradeMode == -1, "welder commands preserve full entity IDs and server-side toggle");
    }

    private static ComponentCost Cost(string id, long amount, decimal volume) => new ComponentCost { Id = id, Amount = amount, Volume = volume };
    private static UpgradeCargo Cargo(long id, decimal free, long steel, long motor, params string[] accepts) => new UpgradeCargo {
        Id = id, FreeVolume = free, Available = new Dictionary<string, long> { { "Steel", steel }, { "Motor", motor } },
        AcceptedRefunds = new HashSet<string>(accepts)
    };
}
