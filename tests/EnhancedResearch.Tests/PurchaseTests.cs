using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using EnhancedResearch.Core;

internal static class PurchaseTests
{
    private const ulong SteamId = (1UL << 55) + 1;
    private static readonly DateTime Start = new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);
    private static ResearchEngine Engine() => new ResearchEngine(new SkillCatalog("purchase-test", new[] {
        new Skill { Id = "a", CreditCost = 100 }, new Skill { Id = "b", CreditCost = 150 },
        new Skill { Id = "c", CreditCost = 200, Prerequisites = new List<string> { "a" } } }), new ResearchPolicy());

    public static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "purchase-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            PurchaseAndRecovery(Path.Combine(root, "basic"), check);
            CrashWindows(Path.Combine(root, "crashes"), check);
            LegacyMigration(Path.Combine(root, "legacy"), check);
            FailClosed(Path.Combine(root, "failures"), check);
            Scale(Path.Combine(root, "scale"), check);
            LargeProfile(Path.Combine(root, "large"), check);
            PlayerIsolation(Path.Combine(root, "players"), check);
            CancelAndResume(Path.Combine(root, "cancel"), check);
            BuyOutActiveResearch(Path.Combine(root, "rush"), check);
            BuyoutTierRates(check);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void BuyoutTierRates(Action<bool, string> check)
    {
        var catalog = new SkillCatalog("tier-prices", Enumerable.Range(0, 4).Select(tier => new Skill {
            Id = "tier" + tier, Tier = tier, DurationSecondsOverride = 3630, CreditCost = 10 }));
        var engine = new ResearchEngine(catalog, new ResearchPolicy());
        long[] expected = { 15125, 30250, 45375, 60500 };
        for (int tier = 0; tier < expected.Length; tier++)
        {
            string skill = "tier" + tier;
            var player = engine.NewPlayer(SteamId, Start);
            engine.Enqueue(player, skill, Start, new ResearchPayment { SteamId = SteamId, SkillId = skill, Credits = 10,
                TransactionId = Guid.NewGuid().ToString("N") });
            check(engine.QuoteRush(player, skill) == expected[tier], "T" + tier + " buyout prices fractional remaining minutes at its own rate, independent of enrollment");
            engine.Advance(player, Start.AddSeconds(3629));
            check(engine.QuoteRush(player, skill) == (long)Math.Ceiling(250m * (tier + 1) / 60m),
                "T" + tier + " buyout rounds fractional credits up, not minutes");
        }
    }

    private static void BuyOutActiveResearch(string root, Action<bool, string> check)
    {
        var clock = new ResearchPresenceClock(5, 60);
        var engine = new ResearchEngine(new SkillCatalog("rush-test", new[] {
            new Skill { Id = "a", CreditCost = 100, DurationSecondsOverride = 1000 },
            new Skill { Id = "b", CreditCost = 200, DurationSecondsOverride = 1000, Prerequisites = new List<string> { "a" } },
            new Skill { Id = EngineeringCertifications.Id(1), CreditCost = 300, DurationSecondsOverride = 1000 }
        }), new ResearchPolicy(), null, clock);
        var bank = new Bank(); DateTime now = Start;
        string token = Guid.NewGuid().ToString("N"), previousDigest;
        long charged;
        using (var repo = new PlayerResearchRepository(root, engine, () => now))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => now);
            clock.Join(SteamId, now);
            service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N"));
            var player = service.Enroll(SteamId, 42, "b", Guid.NewGuid().ToString("N"));
            string version = ResearchStateVersion.For(player);
            previousDigest = PaymentCheckpoint.For(player, 2).Digest;
            bank.SaveWorld();
            now = Start.AddSeconds(80);
            check(service.QuoteFinish(SteamId, "a") == 2500, "buyout deducts already-earned boosted work from the quote");
            Reject(() => service.QuoteFinish(SteamId, "b"), check, "buyout cannot skip a queued prerequisite");
            Reject(() => service.FinishActive(SteamId, 42, "a", "stale", token, 2500, out charged), check, "stale buyout cannot charge");
            Reject(() => service.FinishActive(SteamId, 42, "a", version, token, 2499, out charged), check, "buyout cannot exceed confirmed price");
            player = service.FinishActive(SteamId, 42, "a", version, token, 2500, out charged);
            check(charged == 2500 && player.Completed.SequenceEqual(new[] { "a" }) && player.Queue.Single().StartedUtc == now &&
                player.Payments.Last().IsRush && bank.Money == 7200 && bank.WorldSaves == 1 &&
                PaymentCheckpoint.For(player, 2).Digest == previousDigest, "buyout checkpoints a real debit, advances the queue and preserves the older receipt digest without a save");
            service.FinishActive(SteamId, 42, "a", version, token, 2500, out charged);
            check(bank.Money == 7200 && bank.Debits == 3, "repeating buyout confirmation cannot charge twice");
        }
        bank.CrashToWorld();
        using (var repo = new PlayerResearchRepository(root, engine, () => now))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => now);
            var recovered = service.Read(SteamId);
            check(recovered.Completed.Contains("a") && recovered.Payments.Count == 3 && bank.Money == 7200,
                "a saved queue with a buyout recovers its debit after the native bank rolls back");
            now = Start.AddSeconds(281);
            service.Enroll(SteamId, 42, EngineeringCertifications.Id(1), Guid.NewGuid().ToString("N"));
            Reject(() => service.QuoteFinish(SteamId, EngineeringCertifications.Id(1)), check, "Engineering certifications cannot be bought out");
        }
    }

    private static void CancelAndResume(string root, Action<bool, string> check)
    {
        var engine = Engine(); var bank = new Bank(); DateTime now = Start;
        using (var repo = new PlayerResearchRepository(root, engine, () => now))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => now);
            service.Read(SteamId); bank.SaveWorld();
            var paid = service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N"));
            string digest = PaymentCheckpoint.For(paid, paid.Payments.Count).Digest;
            now = Start.AddSeconds(30);
            var saved = repo.CancelAsync(SteamId, ResearchStateVersion.For(paid), "a").GetAwaiter().GetResult();
            check(saved.Bank.ConfirmedPaymentCount == 1 && saved.SchemaVersion == 3 &&
                PaymentCheckpoint.For(saved, saved.Payments.Count).Digest == digest,
                "cancellation preserves the confirmed payment journal and bank checkpoint digest");
            bank.Money = 0;
            int calls = bank.Debits, saves = bank.WorldSaves;
            Reject(() => service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N")), check,
                "a new purchase cannot charge for canceled research");
            var resumed = repo.ResumeAsync(SteamId, ResearchStateVersion.For(saved), "a").GetAwaiter().GetResult();
            check(resumed.Queue[0].ProgressSeconds == 30 && bank.Money == 0 && bank.Debits == calls && bank.WorldSaves == saves,
                "resume works with zero credits, no bank debit and no world save");
            repo.CancelAsync(SteamId, ResearchStateVersion.For(resumed), "a").GetAwaiter().GetResult();
        }
        bank.CrashToWorld();
        using (var repo = new PlayerResearchRepository(root, engine, () => Start.AddDays(1)))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start.AddDays(1));
            var recovered = service.Read(SteamId);
            check(bank.Money == 9900 && recovered.Queue.Count == 0 && recovered.Suspended.Single().ProgressSeconds == 30,
                "bank crash recovery replays only the original rolled-back payment and retains canceled progress");
            var next = service.Enroll(SteamId, 42, "b", Guid.NewGuid().ToString("N"));
            check(next.SchemaVersion == 3 && next.Suspended.Count == 1 && next.Payments.Count == 2,
                "new purchases preserve saved research and its storage schema");
        }
    }

    private static void PurchaseAndRecovery(string root, Action<bool, string> check)
    {
        var engine = Engine(); var bank = new Bank(); var store = new ProgressStore(root, engine);
        string request = Guid.NewGuid().ToString("N");
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start);
            service.Read(SteamId);
            bank.SaveWorld();
            int saves = bank.WorldSaves;
            bank.BeforeDebit = () => {
                var intent = store.LoadOrCreate(SteamId, Start);
                check(intent.Payments.Count == 1 && intent.Bank.ConfirmedPaymentCount == 0,
                    "purchase intent is durable before any Space Credits are debited");
                Reject(() => service.Read(SteamId), check, "reentrant reads cannot expose an incomplete purchase");
                Reject(() => service.FillStatus(SteamId, new ResearchRequest { Action = "status" },
                    new ResearchReply(), null, true), check, "status polling cannot expose an incomplete purchase");
                Reject(() => repo.Read(SteamId), check, "repository will not unlock a pending unconfirmed purchase");
                bank.BeforeDebit = null;
            };
            var paid = service.Enroll(SteamId, 42, "a", request);
            check(bank.Money == 9900 && bank.Debits == 1 && bank.WorldSaves == saves,
                "research debits the native bank once and requests zero world saves");
            var json = store.LoadOrCreate(SteamId, Start);
            check(json.SchemaVersion == 2 && json.Bank.ConfirmedPaymentCount == 1 && json.Bank.LastObservedBalance == 9900 &&
                json.Bank.BalanceObservedUtc == Start && json.Payments[0].TransactionId == request,
                "player JSON durably stores the balance observation, receipt, and queued research before success");
            check(File.ReadAllText(store.PlayerPath(SteamId)).StartsWith("{") && File.ReadAllText(store.PlayerPath(SteamId)).Contains("2026-10-12T"),
                "Steam-ID folder contains readable JSON with round-trip ISO timestamps");
            service.Enroll(SteamId, 42, "a", request);
            check(bank.Debits == 1, "retrying a purchase request cannot debit twice");
            Reject(() => service.Enroll(SteamId, 42, "b", request), check, "transaction ID cannot be reused for a different block");
            Reject(() => service.Enroll(SteamId, 99, "b", Guid.NewGuid().ToString("N")), check, "a player cannot charge someone else's identity");
            bank.Money += 500;
            service.Read(SteamId);
            check(bank.Money == 10400, "JSON balance snapshots never overwrite trading or admin credit changes");
            service.Enroll(SteamId, 42, "b", Guid.NewGuid().ToString("N"));
            repo.ReorderAsync(SteamId, ResearchStateVersion.For(repo.Read(SteamId)), new[] { "b", "a" }).GetAwaiter().GetResult();
            check(store.LoadOrCreate(SteamId, Start).Bank.ConfirmedPaymentCount == 2 && bank.Money == 10250,
                "queue reordering preserves the complete purchase journal and never changes credits");
        }
        bank.CrashToWorld(); // Both purchases happened after the last ordinary checkpoint.
        using (var repo = new PlayerResearchRepository(root, engine, () => Start.AddDays(1)))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start.AddDays(1));
            var statusRequest = new ResearchRequest { Action = "status", CatalogVersion = engine.Catalog.Version };
            var reply = new ResearchReply { CatalogVersion = engine.Catalog.Version };
            service.FillStatus(SteamId, statusRequest, reply, null, true);
            check(reply.Completed.Count == 2 && bank.Money == 9750,
                "first status after restart reconciles the bank before reporting completion");
            var recovered = service.Read(SteamId);
            check(bank.Money == 9750 && recovered.Completed.Count == 2 && recovered.QueueRevision == 1,
                "restart reapplies only rolled-back debits, retains the reordered queue, and catches up offline research");
            int debits = bank.Debits;
            statusRequest.StateVersion = reply.StateVersion;
            reply = new ResearchReply { CatalogVersion = engine.Catalog.Version };
            service.FillStatus(SteamId, statusRequest, reply, null, true);
            check(reply.Unchanged && reply.Completed.Count == 0 && bank.Debits == debits,
                "matching status neither repeats completed research nor replays recovered purchases");
            bank.SaveWorld();
        }
        bank.CrashToWorld();
        using (var repo = new PlayerResearchRepository(root, engine, () => Start.AddDays(2)))
        {
            int debits = bank.Debits;
            var loaded = new ResearchPurchases(engine, repo, bank, () => Start.AddDays(2)).Read(SteamId);
            check(bank.Debits == debits && bank.Money == 9750 && loaded.Completed.Count == 2,
                "a normally checkpointed debit is not charged again after restart");
        }
    }

    private static void CrashWindows(string root, Action<bool, string> check)
    {
        foreach (bool savedDebit in new[] { false, true })
        {
            string folder = Path.Combine(root, savedDebit ? "after-debit" : "before-debit");
            var engine = Engine(); var bank = new Bank(); var store = new ProgressStore(folder, engine);
            string request = Guid.NewGuid().ToString("N");
            using (var repo = new PlayerResearchRepository(folder, engine, () => Start))
            {
                var service = new ResearchPurchases(engine, repo, bank, () => Start);
                service.Read(SteamId);
                bank.SaveWorld();
                if (savedDebit) bank.AfterDebit = () => { bank.SaveWorld(); throw new IOException("crash after bank and marker, before JSON confirmation"); };
                else bank.BeforeDebit = () => { throw new IOException("crash after JSON intent, before bank"); };
                Reject(() => service.Enroll(SteamId, 42, "a", request), check, "simulated purchase crash is reported before acknowledgment");
                check(store.LoadOrCreate(SteamId, Start).Bank.ConfirmedPaymentCount == 0,
                    "an interrupted purchase leaves a durable unconfirmed intent");
            }
            bank.BeforeDebit = null; bank.AfterDebit = null; bank.CrashToWorld();
            using (var repo = new PlayerResearchRepository(folder, engine, () => Start))
            {
                var service = new ResearchPurchases(engine, repo, bank, () => Start);
                var result = service.Enroll(SteamId, 42, "a", request);
                check(bank.Money == 9900 && bank.Debits == 1 && result.Bank.ConfirmedPaymentCount == 1 && result.Payments.Count == 1,
                    savedDebit ? "crash after saved debit repairs JSON without charging twice" : "crash before debit charges once and confirms the original request");
            }
        }

        var failureEngine = Engine(); var failureBank = new Bank();
        string failRoot = Path.Combine(root, "write-failure"); var failStore = new ProgressStore(failRoot, failureEngine);
        using (var repo = new PlayerResearchRepository(failRoot, failureEngine, () => Start))
        {
            var service = new ResearchPurchases(failureEngine, repo, failureBank, () => Start);
            service.Read(SteamId);
            using (var held = new FileStream(failStore.PlayerPath(SteamId), FileMode.Open, FileAccess.Read, FileShare.None))
                Reject(() => service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N")), check,
                    "failed write-ahead JSON write rejects purchase before debit");
            check(failureBank.Debits == 0 && service.Read(SteamId).Payments.Count == 0,
                "disk failure before charge preserves both balance and old queue");
            FileStream locked = null;
            failureBank.AfterDebit = () => locked = new FileStream(failStore.PlayerPath(SteamId), FileMode.Open, FileAccess.Read, FileShare.None);
            try
            {
                Reject(() => service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N")), check,
                    "JSON confirmation failure after debit does not acknowledge an unpersisted confirmation");
            }
            finally { locked?.Dispose(); failureBank.AfterDebit = null; }
            check(service.Read(SteamId).Payments.Count == 1 && failureBank.Debits == 1 && failureBank.Money == 9900,
                "retry repairs a post-debit disk failure without a second charge or global research pause");
        }
    }

    private static void LegacyMigration(string root, Action<bool, string> check)
    {
        var engine = Engine(); var bank = new Bank(); var store = new ProgressStore(root, engine);
        var old = engine.NewPlayer(SteamId, Start);
        foreach (string skill in new[] { "a", "b" }) engine.Enqueue(old, skill, Start, new ResearchPayment {
            SteamId = SteamId, SkillId = skill, Credits = engine.Estimate(skill).CreditCost, TransactionId = Guid.NewGuid().ToString("N") });
        bank.Legacy = ResearchProtocol.Decode<PlayerProgress>(ResearchProtocol.Encode(old));
        engine.Reorder(old, new[] { "b", "a" }, Start.AddSeconds(30));
        string legacyPath = Path.Combine(root, SteamId + ".xml");
        using (var output = File.Create(legacyPath)) new XmlSerializer(typeof(PlayerProgress)).Serialize(output, old);
        string legacyText = File.ReadAllText(legacyPath);
        using (var repo = new PlayerResearchRepository(root, engine, () => Start.AddSeconds(40)))
        {
            var result = new ResearchPurchases(engine, repo, bank, () => Start.AddSeconds(40)).Read(SteamId);
            check(result.SchemaVersion == 2 && result.Bank.LegacyPaymentCount == 2 && result.Bank.ConfirmedPaymentCount == 2 &&
                result.Queue[0].SkillId == "b" && result.Queue[1].ProgressSeconds == 30 && result.QueueRevision == 1 && bank.Debits == 0,
                "legacy XML migration preserves receipts, latest queue order, and elapsed time without charging again");
            check(File.ReadAllText(legacyPath) == legacyText && File.Exists(store.PlayerPath(SteamId)),
                "migration retains the original XML untouched and creates the Steam-ID JSON profile");
        }
        bank.Marker = null;
        using (var repo = new PlayerResearchRepository(root, engine, () => Start.AddSeconds(40)))
            check(new ResearchPurchases(engine, repo, bank, () => Start.AddSeconds(40)).Read(SteamId).Payments.Count == 2 && bank.Debits == 0,
                "restart before the first JSON-era world save uses the verified legacy payment baseline");
        File.Delete(store.PlayerPath(SteamId));
        Reject(() => store.LoadOrCreate(SteamId, Start), check, "missing JSON with backup cannot fall back to stale legacy XML");
    }

    private static void FailClosed(string root, Action<bool, string> check)
    {
        var engine = Engine(); var bank = new Bank(); var store = new ProgressStore(root, engine);
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start);
            service.Read(SteamId);
            bank.SaveWorld();
            bank.Saving = true;
            Reject(() => service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N")), check,
                "purchase waits for an already running scheduled save instead of requesting another save");
            bank.Saving = false;
            service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N"));
        }
        bank.CrashToWorld(); bank.Money = 50;
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start);
            Reject(() => service.Read(SteamId), check, "insufficient rolled-back balance fails closed instead of granting free research or creating negative credits");
            check(bank.Money == 50, "failed recovery does not partially debit the bank");
            bank.Money = 10000;
            bank.Identity = 43;
            Reject(() => service.Read(SteamId), check, "recovery does not charge a replacement game identity for the previous identity's unsaved purchase");
            bank.Identity = 42;
            service.Read(SteamId);
        }
        var valid = store.LoadOrCreate(SteamId, Start);
        var corrupted = ResearchProtocol.Decode<PlayerProgress>(ResearchProtocol.Encode(valid));
        corrupted.Payments[0].Credits++;
        store.Save(corrupted);
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
            Reject(() => new ResearchPurchases(engine, repo, bank, () => Start).Read(SteamId), check,
                "receipt amount changes are detected against the native bank checkpoint fingerprint");
        store.Save(valid);
        bank.Marker.LedgerId = Guid.NewGuid().ToString("N");
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
            Reject(() => new ResearchPurchases(engine, repo, bank, () => Start).Read(SteamId), check,
                "a mismatched server/player ledger cannot silently reconcile credits");
        check(bank.Money == 9900, "all rejected recovery paths leave native credits unchanged");
        File.WriteAllText(store.PlayerPath(SteamId), "{\"SchemaVersion\":2,\"SchemaVersion\":1}");
        Reject(() => store.LoadOrCreate(SteamId, Start), check, "JSON rejects conflicting duplicate schema fields");
    }

    private static void Scale(string root, Action<bool, string> check)
    {
        var engine = Engine(); var times = new List<double>();
        for (int i = 0; i < 10; i++)
        {
            var bank = new Bank();
            using (var repo = new PlayerResearchRepository(Path.Combine(root, i.ToString()), engine, () => Start))
            {
                var service = new ResearchPurchases(engine, repo, bank, () => Start);
                service.Read(SteamId);
                var watch = Stopwatch.StartNew();
                service.Enroll(SteamId, 42, "a", Guid.NewGuid().ToString("N"));
                watch.Stop(); times.Add(watch.Elapsed.TotalMilliseconds);
            }
        }
        check(times.Count == 10, "ten independent player purchase journals complete with no shared payment file");
        Console.WriteLine("SYNTHETIC PURCHASE JSON: 10 durable purchases; average " + times.Average().ToString("F2") +
            " ms, max " + times.Max().ToString("F2") + " ms (fake bank, real file writes; not an in-game latency measurement).");
    }

    private static void LargeProfile(string root, Action<bool, string> check)
    {
        var skills = Enumerable.Range(0, 5001).Select(i => new Skill { Id = "Block/" + i, CreditCost = 100 }).ToList();
        var engine = new ResearchEngine(new SkillCatalog("large-purchase", skills), new ResearchPolicy());
        var player = engine.NewPlayer(SteamId, Start);
        player.SchemaVersion = 2;
        player.Bank = new ResearchBankJournal { LedgerId = Guid.NewGuid().ToString("N"), IdentityId = 42,
            ConfirmedPaymentCount = 5000, LastObservedBalance = 10000, BalanceObservedUtc = Start };
        foreach (var skill in skills.Take(5000))
        {
            player.Completed.Add(skill.Id);
            player.Payments.Add(new ResearchPayment { SteamId = SteamId, SkillId = skill.Id, Credits = 100,
                BankIdentityId = 42, TransactionId = Guid.NewGuid().ToString("N") });
        }
        new ProgressStore(root, engine).Save(player);
        var bank = new Bank { Marker = PaymentCheckpoint.For(player, 5000) };
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start);
            service.Read(SteamId);
            var timer = Stopwatch.StartNew();
            var result = service.Enroll(SteamId, 42, skills.Last().Id, Guid.NewGuid().ToString("N"));
            timer.Stop();
            check(result.Payments.Count == 5001 && bank.Money == 9900 && bank.WorldSaves == 0,
                "a fully researched large catalog can purchase another skill without a world save");
            Console.WriteLine("SYNTHETIC LARGE PURCHASE: " + timer.Elapsed.TotalMilliseconds.ToString("F2") +
                " ms for 5,001 receipts, two durable JSON writes and fake bank.");
        }
    }

    private sealed class Bank : IResearchBank
    {
        public long Money = 10000, Identity = 42;
        public int Debits, WorldSaves;
        public bool Saving;
        public Action BeforeDebit, AfterDebit;
        public PaymentCheckpoint Marker;
        public PlayerProgress Legacy;
        private long savedMoney;
        private PaymentCheckpoint savedMarker;
        public void EnsureAvailable() { if (Saving) throw new InvalidOperationException("save active"); }
        public long IdentityFor(ulong steamId) => Identity;
        public long Balance(long identityId) => identityId == Identity ? Money : -1;
        public PaymentCheckpoint ReadCheckpoint(ulong steamId) => Marker;
        public PlayerProgress ReadLegacyCheckpoint(ulong steamId) => Legacy;
        public void DebitAndCheckpoint(long identityId, long credits, PaymentCheckpoint checkpoint)
        {
            EnsureAvailable();
            if (credits > 0) BeforeDebit?.Invoke();
            if (identityId != Identity || Money < credits) throw new InvalidOperationException("bank rejected");
            Money -= credits;
            if (credits > 0) Debits++;
            Marker = checkpoint;
            if (credits > 0) AfterDebit?.Invoke();
        }
        public void SaveWorld()
        {
            WorldSaves++; savedMoney = Money;
            savedMarker = Marker == null ? null : ResearchProtocol.Decode<PaymentCheckpoint>(ResearchProtocol.Encode(Marker));
        }
        public void CrashToWorld()
        {
            Money = savedMoney;
            Marker = savedMarker == null ? null : ResearchProtocol.Decode<PaymentCheckpoint>(ResearchProtocol.Encode(savedMarker));
        }
    }

    private static void PlayerIsolation(string root, Action<bool, string> check)
    {
        var engine = Engine(); var bank = new MultiBank(); var store = new ProgressStore(root, engine);
        using (var repo = new PlayerResearchRepository(root, engine, () => Start))
        {
            var service = new ResearchPurchases(engine, repo, bank, () => Start);
            for (ulong id = 1; id <= 10; id++) service.Read(id);
            using (var held = new FileStream(store.PlayerPath(1), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Reject(() => service.Enroll(1, 1, "a", Guid.NewGuid().ToString("N")), check,
                    "one player's locked JSON rejects only that player's purchase");
                for (ulong id = 2; id <= 10; id++) service.Enroll(id, (long)id, "a", Guid.NewGuid().ToString("N"));
            }
            check(bank.Balance(1) == 10000 && service.Read(1).Payments.Count == 0 &&
                Enumerable.Range(2, 9).All(id => bank.Balance(id) == 9900 && service.Read((ulong)id).Payments.Count == 1),
                "ten Steam-ID folders under one server retain isolated balances, queues, and write failures");
            check(Directory.GetDirectories(root).Length == 10 && Directory.GetFiles(root, "profile.json", SearchOption.AllDirectories).Length == 10,
                "each authenticated player gets exactly one JSON profile in their own Steam-ID folder");
        }
    }

    private sealed class MultiBank : IResearchBank
    {
        private readonly Dictionary<long, long> balances = Enumerable.Range(1, 10).ToDictionary(i => (long)i, i => 10000L);
        private readonly Dictionary<ulong, PaymentCheckpoint> checkpoints = new Dictionary<ulong, PaymentCheckpoint>();
        public void EnsureAvailable() { }
        public long IdentityFor(ulong steamId) => (long)steamId;
        public long Balance(long identityId) => balances[identityId];
        public PaymentCheckpoint ReadCheckpoint(ulong steamId) => checkpoints.TryGetValue(steamId, out var value) ? value : null;
        public PlayerProgress ReadLegacyCheckpoint(ulong steamId) => null;
        public void DebitAndCheckpoint(long identityId, long credits, PaymentCheckpoint checkpoint)
        {
            if ((ulong)identityId != checkpoint.SteamId || balances[identityId] < credits) throw new InvalidOperationException("wrong bank account");
            balances[identityId] -= credits; checkpoints[checkpoint.SteamId] = checkpoint;
        }
    }

    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try { action(); } catch (InvalidOperationException) { check(true, message); return; }
        catch (InvalidDataException) { check(true, message); return; }
        catch (IOException) { check(true, message); return; }
        check(false, message);
    }
}
