using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class Program
{
    private static int passed;
    private static readonly DateTime Start = new DateTime(2026, 10, 11, 0, 0, 0, DateTimeKind.Utc);

    private static void Main()
    {
        UpgradeTests.Run(Check);
        GroupedResearchTests.Run(Check);
        GroupNameTests.Run(Check);
        FallbackGroupTests.Run(Check);
        VanillaResearchTests.Run(Check);
        ArmorResearchTests.Run(Check);
        CertificationTests.Run(Check);
        PresenceTimingTests.Run(Check);
        FreeBlockCatalogTests.Run(Check);
        var policy = new ResearchPolicy { BaseSeconds = 100, SecondsPerBuildSecond = 1,
            SecondsPerMaterialRoot = 0, BaseTimeStepSeconds = 1, MinimumSeconds = 1 };
        var catalog = Catalog();
        var engine = new ResearchEngine(catalog, policy);
        var player = engine.NewPlayer(1, Start);
        Check(engine.Estimate("refinery.1").DurationSeconds == 300, "construction effort weights research time");
        Check(engine.Estimate("refinery.q1").DurationSeconds == 2400, "Quantum uses eight times its normal counterpart despite different PCU");
        Check(engine.Estimate("power.0").DurationSeconds == 100, "zero PCU does not mean free time");
        Check(engine.Estimate("refinery.1").CreditCost == 1000, "research quotes include Space Credits");
        Expect(() => engine.Enqueue(player, "refinery.0", Start, null), "time alone cannot bypass payment");
        var receipt = Payment(engine, player, "refinery.0"); receipt.Credits--;
        Expect(() => engine.Enqueue(player, "refinery.0", Start, receipt), "incorrect charge rejected");
        receipt = Payment(engine, player, "refinery.0"); receipt.SteamId = 2;
        Expect(() => engine.Enqueue(player, "refinery.0", Start, receipt), "another player's payment rejected");
        receipt = Payment(engine, player, "refinery.0"); receipt.SkillId = "power.0";
        Expect(() => engine.Enqueue(player, "refinery.0", Start, receipt), "another skill's payment rejected");
        Enroll(engine, player, "refinery.0", Start);
        Check(player.Queue.Count == 1, "paid research begins without construction");
        Check(!engine.CanUseBlock(player, "Refinery/LargeRefinery"), "payment does not instantly unlock block");
        engine.Advance(player, Start.AddSeconds(199));
        Check(player.Completed.Count == 0, "research does not finish early");
        engine.Advance(player, Start.AddSeconds(200));
        Check(player.Completed.Contains("refinery.0") && engine.CanUseBlock(player, "Refinery/LargeRefinery"),
            "paid elapsed research unlocks its block");
        Check(engine.Estimate("refinery.1").DurationSeconds == 300, "prior unlocks never shorten the fixed timer");
        receipt = Payment(engine, player, "refinery.1"); receipt.TransactionId = player.Payments[0].TransactionId;
        Expect(() => engine.Enqueue(player, "refinery.1", Start.AddSeconds(200), receipt), "payment transaction cannot be replayed");
        Check(typeof(ResearchEngine).GetMethod("CreditConstruction") == null, "construction bonus mechanism removed entirely");
        player = engine.NewPlayer(2, Start);
        Expect(() => Enroll(engine, player, "refinery.1", Start), "research prerequisites enforced");
        Enroll(engine, player, "refinery.0", Start);
        Enroll(engine, player, "refinery.1", Start);
        Enroll(engine, player, "refinery.2", Start);
        Check(player.Queue.Count == 3 && player.Payments.Count == 3, "each queued skill has its own payment");
        Expect(() => Enroll(engine, player, "refinery.1", Start), "duplicate skill enrollment rejected");
        var offline = engine.Advance(player, Start.AddSeconds(1000));
        Check(offline.Count == 3 && player.Queue.Count == 0, "offline and server-downtime queue completes without building");
        Check(engine.NewPlayer(3, Start).Completed.Count == 0, "progress is personal");
        Check(engine.CanUseBlock(player, "Unknown/VanillaBootstrap"), "unmanaged definitions unaffected");
        Expect(() => Enroll(engine, player, "refinery.0", Start.AddDays(30)), "completed skill cannot be bought twice");
        player = engine.NewPlayer(4, Start);
        Enroll(engine, player, "refinery.0", Start);
        engine.Advance(player, Start.AddSeconds(100));
        engine.Advance(player, Start);
        Check(player.LastEvaluatedUtc == Start.AddSeconds(100), "backward clock cannot duplicate elapsed time");
        var folder = Path.Combine(AppContext.BaseDirectory, "test-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new ProgressStore(folder, engine);
            store.Save(player);
            var loaded = store.LoadOrCreate(4, Start.AddDays(2));
            Check(loaded.Queue[0].StartedUtc == player.Queue[0].StartedUtc && loaded.Payments.Count == 1,
                "timers and payment receipts survive persistence");
            engine.Advance(loaded, Start.AddDays(2));
            Check(loaded.Completed.Contains("refinery.0"), "paid queued skill completes after restart");
            store.Save(loaded);
            Check(File.Exists(store.PlayerPath(4) + ".bak"), "atomic saves preserve prior-state backup");
            File.WriteAllText(store.PlayerPath(4), "not json");
            Expect(() => store.LoadOrCreate(4, Start), "corrupt save reported, never silently reset");
        }
        finally { Directory.Delete(folder, true); }
        var mutated = catalog.Get("refinery.0"); mutated.Prerequisites.Add("bogus");
        Check(catalog.Get("refinery.0").Prerequisites.Count == 0, "catalog uses independent copies");
        Expect(() => new SkillCatalog("test", new[] { S("a", 0, "b"), S("b", 0, "a") }), "cycles rejected");
        Expect(() => new SkillCatalog("test", new[] { S("a", 0, "missing") }), "unknown prerequisite rejected");
        Expect(() => new SkillCatalog("test", new[] { S("a", 0), S("a", 0) }), "duplicate skills rejected");
        var quantum = S("quantum", 1); quantum.Quantum = true;
        Expect(() => new SkillCatalog("test", new[] { quantum, S("a", 2, "quantum") }), "quantum remains optional terminal branch");
        var huge = S("huge", 3); huge.BuildSeconds = 1000000;
        var largeEngine = new ResearchEngine(new SkillCatalog("huge", new[] { huge }), new ResearchPolicy());
        Check(largeEngine.Estimate("huge").DurationSeconds == 604800 * 3.375, "baseline ceiling applied before tier scaling");
        var free = S("free", 0); free.CreditCost = 0;
        Expect(() => new SkillCatalog("test", new[] { free }), "unpriced skills rejected");
        player = engine.NewPlayer(6, Start); player.CatalogVersion = "old";
        Expect(() => engine.Advance(player, Start), "catalog changes require explicit migration");
        player = engine.NewPlayer(7, Start); player.Completed.Add("refinery.0");
        Expect(() => engine.Advance(player, Start), "unpaid completed skill rejected");
        PersistenceTests.Run(engine, Start, Check);
        PublishedCatalogTests.Run(Start, Check);
        ConstructionResearchTimingTests.Run(Start, Check);
        PurchaseTests.Run(Check);
        IntegrationTests.Run(engine, Start, Check);
        QuantumTests.Run(Start, Check);
        ContentTests.Run(Check);
        ModAndQueueTests.Run(Check);
        QueueStorageTests.Run(Check);
        CancellationTests.Run(Check);
        CompanionTests.Run(Check);
        Console.WriteLine("PASSED: " + passed + " tests");
    }
    private static ResearchPayment Payment(ResearchEngine engine, PlayerProgress player, string id)
    {
        return new ResearchPayment { SteamId = player.SteamId, SkillId = id,
            Credits = engine.Estimate(id).CreditCost, TransactionId = Guid.NewGuid().ToString("N") };
    }
    private static void Enroll(ResearchEngine engine, PlayerProgress player, string id, DateTime time)
    {
        engine.Enqueue(player, id, time, Payment(engine, player, id));
    }
    private static SkillCatalog Catalog()
    {
        var t0 = S("refinery.0", 0); t0.BuildSeconds = 100; t0.Unlocks.Add("Refinery/LargeRefinery");
        var t1 = S("refinery.1", 1, "refinery.0"); t1.BuildSeconds = 100; t1.Unlocks.Add("Refinery/LargeRefineryT1");
        var t2 = S("refinery.2", 2, "refinery.1"); t2.BuildSeconds = 100;
        var qt = S("refinery.q1", 1, "refinery.1"); qt.Quantum = true; qt.Unlocks.Add("Refinery/QuantumRefinery");
        qt.NormalCounterpartId = t1.Id; qt.BuildSeconds = t1.BuildSeconds;
        return new SkillCatalog("test-1", new[] { t0, t1, t2, qt, S("power.0", 0) });
    }
    private static Skill S(string id, int tier, params string[] prerequisites)
    {
        return new Skill { Id = id, Name = id, Tier = tier, CreditCost = 1000, Prerequisites = prerequisites.ToList() };
    }
    private static void Check(bool condition, string text)
    {
        if (!condition) throw new Exception("FAIL: " + text);
        passed++; Console.WriteLine("PASS: " + text);
    }
    private static void Expect(Action action, string text)
    {
        bool threw = false;
        try { action(); } catch (ArgumentException) { threw = true; }
        catch (InvalidOperationException) { threw = true; }
        catch (InvalidDataException) { threw = true; }
        Check(threw, text);
    }
}
