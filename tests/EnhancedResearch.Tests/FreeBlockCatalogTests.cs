using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class FreeBlockCatalogTests
{
    public static void Run(Action<bool, string> check)
    {
        CheckStarterInfrastructure(check);

        var policy = new ResearchPolicy();
        var armor = new Skill { Id = "armor", CreditCost = 100, DurationSecondsOverride = 1000,
            Unlocks = new List<string> { "VanillaLight", "VanillaHeavy" } };
        var enhanced = new Skill { Id = "enhanced", Tier = 1, CreditCost = 100, DurationSecondsOverride = 1500,
            Unlocks = new List<string> { "EnhancedLight" }, Prerequisites = new List<string> { armor.Id } };
        var mixed = new Skill { Id = "mixed", CreditCost = 100, Unlocks = new List<string> { "VanillaSlope", "ModdedSlope" } };
        var old = new SkillCatalog("armor-test", new[] { armor, enhanced, mixed });
        var previous = new ResearchEngine(old, policy);
        var catalog = FreeBlockCatalog.Apply(old, new HashSet<string> { "VanillaLight", "VanillaHeavy", "VanillaSlope" });
        var engine = new ResearchEngine(catalog, policy, previous);
        DateTime now = new DateTime(2026, 11, 22, 0, 0, 0, DateTimeKind.Utc);
        var fresh = engine.NewPlayer(42, now);
        check(catalog.Version != old.Version && catalog.Get("armor").LegacyRecord &&
            engine.CanUseBlock(fresh, "VanillaLight") && engine.CanUseBlock(fresh, "VanillaHeavy") &&
            engine.CanUseBlock(fresh, "VanillaSlope") && !engine.CanUseBlock(fresh, "EnhancedLight") &&
            !engine.CanUseBlock(fresh, "ModdedSlope"), "exact vanilla armor is free even in a mixed group; tiered and modded armor remain gated");
        engine.CheckEnrollment(fresh, "enhanced", now);

        string dir = Path.Combine(Path.GetTempPath(), "enhanced-free-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var oldPlayer = previous.NewPlayer(42, now);
            foreach (var id in new[] { "armor", "enhanced" })
                previous.Enqueue(oldPlayer, id, now, new ResearchPayment { SkillId = id, SteamId = 42,
                    Credits = 100, TransactionId = Guid.NewGuid().ToString("N") });
            oldPlayer.Queue[1].DurationSeconds = 1550;
            new ProgressStore(dir, previous).Save(oldPlayer);
            var migrated = new ProgressStore(dir, engine).LoadOrCreate(42, now.AddSeconds(50));
            check(migrated.CatalogVersion == catalog.Version && migrated.Completed.SequenceEqual(new[] { "armor" }) &&
                migrated.Payments.Select(p => p.TransactionId).SequenceEqual(oldPlayer.Payments.Select(p => p.TransactionId)) &&
                migrated.Queue.Single().SkillId == "enhanced" && migrated.Queue[0].DurationSeconds == 1550 &&
                Directory.GetFiles(Path.Combine(dir, "MigrationBackups"), "42-*.json").Length == 1,
                "free armor migration preserves old receipts, starts the next purchase, and backs up the original profile");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static void CheckStarterInfrastructure(Action<bool, string> check)
    {
        var starters = StarterBlocks.InfrastructureDefaults();
        var cargoContainers = StarterBlocks.CargoContainerDefaults();
        const string wind = "MyObjectBuilder_WindTurbine/LargeBlockWindTurbine";
        const string windTierOne = "MyObjectBuilder_WindTurbine/LargeBlockWindTurbineT1";
        const string algaeQuantum = "MyObjectBuilder_FunctionalBlock/LargeBlockAlgaeFarmx8v";
        const string magneticPlate = "MyObjectBuilder_LandingGear/LargeBlockMagneticPlate";
        const string cargo = "MyObjectBuilder_CargoContainer/LargeBlockSmallContainer";
        const string cargoTierOne = "MyObjectBuilder_CargoContainer/LargeBlockSmallContainerT1";
        const string cargoQuantum = "MyObjectBuilder_CargoContainer/LargeBlockSmallContainerx8v";
        const string cargoTerminal = "MyObjectBuilder_CargoContainer/LargeBlockCargoTerminal";
        var paid = new[] { windTierOne, algaeQuantum, magneticPlate, cargoTierOne, cargoQuantum, cargoTerminal };
        var skills = starters.Concat(cargoContainers).Concat(paid).Select(id => new Skill {
            Id = id, CreditCost = 100, Unlocks = new List<string> { id }
        }).ToList();
        var tierOneSkill = skills.Single(s => s.Id == windTierOne);
        tierOneSkill.Tier = 1;
        tierOneSkill.Prerequisites.Add(wind);
        var quantumSkill = skills.Single(s => s.Id == algaeQuantum);
        quantumSkill.Quantum = true;
        quantumSkill.NormalCounterpartId = "MyObjectBuilder_FunctionalBlock/LargeBlockAlgaeFarm";
        quantumSkill.Prerequisites.Add(quantumSkill.NormalCounterpartId);
        var cargoUpgrade = skills.Single(s => s.Id == cargoTierOne);
        cargoUpgrade.Tier = 1;
        cargoUpgrade.Prerequisites.Add(cargo);
        var quantumCargo = skills.Single(s => s.Id == cargoQuantum);
        quantumCargo.Quantum = true;
        quantumCargo.NormalCounterpartId = cargo;
        quantumCargo.Prerequisites.Add(cargo);

        var originalCatalog = new SkillCatalog("starter-infrastructure-test", skills);
        var earlierCatalog = FreeBlockCatalog.Apply(originalCatalog, starters);
        var catalog = FreeBlockCatalog.Apply(earlierCatalog, cargoContainers);
        var policy = new ResearchPolicy();
        var previous = new ResearchEngine(earlierCatalog, policy);
        var engine = new ResearchEngine(catalog, policy, previous);
        DateTime now = new DateTime(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc);
        var fresh = engine.NewPlayer(43, now);

        check(starters.Count == 33 && cargoContainers.Count == 10 &&
            starters.Concat(cargoContainers).All(id => engine.CanUseBlock(fresh, id)) &&
            paid.All(id => !engine.CanUseBlock(fresh, id)), "starter infrastructure and cargo boxes are available while related paid blocks stay gated");
        engine.CheckEnrollment(fresh, windTierOne, now);
        engine.CheckEnrollment(fresh, algaeQuantum, now);
        engine.CheckEnrollment(fresh, cargoTierOne, now);
        engine.CheckEnrollment(fresh, cargoQuantum, now);

        var returning = previous.NewPlayer(44, now);
        string paymentId = Guid.NewGuid().ToString("N");
        previous.Enqueue(returning, cargo, now, new ResearchPayment { SkillId = cargo, SteamId = 44,
            Credits = 100, TransactionId = paymentId });
        GroupedResearch.Migrate(previous, engine, returning, now);
        check(returning.CatalogVersion == catalog.Version && returning.Completed.Contains(cargo) &&
            returning.Payments.Single().TransactionId == paymentId && returning.Queue.Count == 0,
            "free cargo migration preserves the receipt and closes the newly free purchase");
    }
}
