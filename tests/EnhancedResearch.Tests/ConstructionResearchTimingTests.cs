using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class ConstructionResearchTimingTests
{
    internal static void Run(DateTime now, Action<bool, string> check)
    {
        const string plain = "MyObjectBuilder_CubeBlock/Plain";
        const string computer = "MyObjectBuilder_CubeBlock/ComputerEquipped";
        const string prototech = "MyObjectBuilder_Thrust/PrototechThruster";
        const string mixed = "ResearchGroup/Mixed/T0/standard";
        const string unchanged = "ResearchGroup/Unchanged/T0/standard";
        var timing = new ResearchPolicy { BaseSeconds = 200 };
        var skills = new[]
        {
            new Skill { Id = plain, CreditCost = 15, LegacyRecord = true },
            new Skill { Id = computer, CreditCost = 15, LegacyRecord = true },
            new Skill { Id = mixed, CreditCost = 15, DurationSecondsOverride = 250, Unlocks = { plain } },
            new Skill { Id = unchanged, CreditCost = 15, DurationSecondsOverride = 450, Unlocks = { computer } },
            new Skill { Id = prototech, CreditCost = 15, Unlocks = { prototech } },
        };
        var before = new ResearchEngine(new SkillCatalog(new string('A', 64), skills), timing);
        var factors = new Dictionary<string, double> {
            [plain] = ConstructionResearchTiming.Factor(false, true, false),
            [computer] = ConstructionResearchTiming.Factor(false, true, true),
            [prototech] = ConstructionResearchTiming.Factor(true, true, false),
        };
        var adjusted = ConstructionResearchTiming.Apply(before, factors);
        var after = new ResearchEngine(adjusted, timing, before);
        check(ConstructionResearchTiming.Factor(false, false, false) == 1 &&
            after.Estimate(mixed).DurationSeconds == 150 && after.Estimate(plain).DurationSeconds == 100,
            "construction timing adjusts the actual member and retains any published group time outside its members");
        check(after.Estimate(unchanged).DurationSeconds == 450 && after.Estimate(prototech).DurationSeconds == 300 &&
            after.Estimate(mixed).CreditCost == before.Estimate(mixed).CreditCost,
            "Computer-equipped research keeps its published quote and Prototech takes precedence without changing credits");
        var reversed = new ResearchEngine(new SkillCatalog(before.Catalog.Version, skills.Reverse()), timing);
        check(ConstructionResearchTiming.Apply(reversed, factors).Version == adjusted.Version &&
            adjusted.Version != before.Catalog.Version, "construction timing has a deterministic, distinct catalog fingerprint");

        const ulong steamId = (1UL << 55) + 5;
        var player = before.NewPlayer(steamId, now);
        before.Enqueue(player, mixed, now, new ResearchPayment {
            SteamId = steamId, SkillId = mixed, Credits = 15, TransactionId = Guid.NewGuid().ToString("N")
        });
        string temp = Path.Combine(Path.GetTempPath(), "research-retiming-" + Guid.NewGuid().ToString("N"));
        try
        {
            new ProgressStore(temp, before).Save(player);
            var migrated = new ProgressStore(temp, after).LoadOrCreate(steamId, now.AddSeconds(10));
            check(migrated.CatalogVersion == adjusted.Version, "paid profile migrates to the new timing catalog");
            var persisted = new ProgressStore(temp, new ResearchEngine(adjusted, timing)).LoadOrCreate(steamId, now.AddSeconds(10));
            persisted.CatalogVersion = player.CatalogVersion;
            check(JsonFiles.Encode(player).SequenceEqual(JsonFiles.Encode(persisted)),
                "timing migration and reload preserve the paid duration, earned work, order, and receipts");
        }
        finally
        {
            if (Directory.Exists(temp) && Path.GetDirectoryName(Path.GetFullPath(temp)) ==
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar))
                Directory.Delete(temp, true);
        }
    }
}
