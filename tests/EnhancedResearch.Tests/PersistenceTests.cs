using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnhancedResearch.Core;

internal static class PersistenceTests
{
    public static void Run(ResearchEngine engine, DateTime start, Action<bool, string> check)
    {
        // Synthetic adjacent IDs above the exact-integer range of a double.
        const ulong first = (1UL << 55) + 1;
        const ulong second = first + 1;
        DateTime now = start;
        string folder = Path.Combine(AppContext.BaseDirectory, "repository-tests-" + Guid.NewGuid().ToString("N"));
        string firstPath = Path.Combine(folder, first.ToString(), "profile.json");
        string secondPath = Path.Combine(folder, second.ToString(), "profile.json");
        Directory.CreateDirectory(folder);
        try
        {
            using (var repository = new PlayerResearchRepository(folder, engine, () => now))
            {
                check(repository.Read(first).SteamId == first && File.Exists(firstPath),
                    "full 64-bit Steam ID is persisted without precision loss");
                check(repository.Read(second).SteamId == second && File.Exists(secondPath),
                    "different Steam IDs have separate records");
                Throws<IOException>(() => {
                    using (new PlayerResearchRepository(folder, engine, () => now)) { }
                }, check, "second repository cannot concurrently own the same storage profile");

                var snapshot = repository.Read(first);
                snapshot.Completed.Add("refinery.0");
                snapshot.Queue.Add(new ResearchJob { SkillId = "power.0" });
                check(repository.Read(first).Completed.Count == 0 && repository.Read(first).Queue.Count == 0,
                    "editing a returned snapshot cannot change authoritative progress");
                var quote = repository.CheckEnrollment(first, "refinery.0");
                check(quote.CreditCost == 1000 && repository.Read(first).Queue.Count == 0,
                    "quoting does not enroll or unlock research");

                var receipt = Receipt(first, "refinery.0");
                var enrolled = repository.EnqueuePaid(first, "refinery.0", receipt);
                receipt.Credits = 1;
                enrolled.Payments[0].Credits = 2;
                enrolled.Queue[0].DurationSeconds = 1;
                check(repository.Read(first).Payments[0].Credits == 1000 &&
                    repository.Read(first).Queue[0].DurationSeconds == 200,
                    "receipt and enrollment return values cannot mutate stored progress");
                check(repository.Read(second).Payments.Count == 0 && repository.Read(second).Queue.Count == 0,
                    "one player's payment and queue do not affect another player");
                var diskTime = File.GetLastWriteTimeUtc(firstPath);
                string persisted = File.ReadAllText(firstPath);
                now = start.AddSeconds(50);
                for (int i = 0; i < 100; i++) repository.Read(first);
                check(File.GetLastWriteTimeUtc(firstPath) == diskTime && File.ReadAllText(firstPath) == persisted,
                    "ordinary menu polling does not rewrite progress files");
                using (var held = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    check(repository.Read(first).Queue.Count == 1,
                        "cached reads do not require access to the player's file");
                    Throws<IOException>(() => repository.EnqueuePaid(first, "refinery.1", Receipt(first, "refinery.1")),
                        check, "queue save failure is reported to the host");
                }
                check(repository.Read(first).Queue.Count == 1 && repository.Read(first).Payments.Count == 1,
                    "failed save never publishes an unpersisted payment or queue change");
                check(!repository.CanUseBlock(first, "Refinery/LargeRefinery"),
                    "paid research stays locked until time elapses");
                now = start.AddSeconds(200);
                using (var held = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Throws<IOException>(() => repository.CanUseBlock(first, "Refinery/LargeRefinery"),
                        check, "completion save failure does not grant an unpersisted unlock");
                }
                check(repository.CanUseBlock(first, "Refinery/LargeRefinery"),
                    "completion succeeds after a temporary storage failure is resolved");
                check(new ProgressStore(folder, engine).LoadOrCreate(first, now).Completed.Contains("refinery.0"),
                    "completion is durable before being reported as unlocked");
                check(!repository.CanUseBlock(second, "Refinery/LargeRefinery"),
                    "another player cannot use the first player's unlock");
                now = start;
                check(repository.CanUseBlock(first, "Refinery/LargeRefinery"),
                    "server clock rollback cannot revoke a completed unlock");
                now = start.AddSeconds(200);
                repository.EnqueuePaid(first, "refinery.1", Receipt(first, "refinery.1"));
                repository.EnqueuePaid(first, "refinery.2", Receipt(first, "refinery.2"));
                repository.Evict(first);
                check(repository.Read(first).Queue.Count == 2,
                    "disconnect eviction preserves paid queues on disk");
            }

            now = start.AddDays(2);
            using (var repository = new PlayerResearchRepository(folder, engine, () => now))
            {
                var restored = repository.Read(first);
                check(restored.Completed.Count == 3 && restored.Payments.Count == 3 && restored.Queue.Count == 0,
                    "restart catches up queued research using elapsed real time");
                check(repository.Read(second).Completed.Count == 0,
                    "player isolation survives repository restart");
                int accepted = 0;
                int rejected = 0;
                Action enroll = () => {
                    try
                    {
                        repository.EnqueuePaid(second, "refinery.0", Receipt(second, "refinery.0"));
                        Interlocked.Increment(ref accepted);
                    }
                    catch (InvalidOperationException) { Interlocked.Increment(ref rejected); }
                };
                Task.WaitAll(Task.Run(enroll), Task.Run(enroll));
                check(accepted == 1 && rejected == 1 && repository.Read(second).Payments.Count == 1,
                    "concurrent duplicate enrollment commits exactly one receipt");
            }

            using (var otherProfile = new PlayerResearchRepository(Path.Combine(folder, "other-server"), engine, () => now))
                check(otherProfile.Read(first).Completed.Count == 0,
                    "separate server profiles do not share Steam-ID progress implicitly");

            using (var closed = new PlayerResearchRepository(folder, engine, () => now))
            {
                closed.Dispose();
                Throws<ObjectDisposedException>(() => closed.Read(first), check, "disposed repository cannot serve stale progress");
            }
            using (var invalidClock = new PlayerResearchRepository(folder, engine, () => DateTime.SpecifyKind(now, DateTimeKind.Local)))
                Throws<InvalidOperationException>(() => invalidClock.Read(first), check, "repository rejects non-UTC clock input");

            var store = new ProgressStore(folder, engine);
            string latest = File.ReadAllText(firstPath);
            File.Copy(firstPath, secondPath, true);
            Throws<InvalidDataException>(() => store.LoadOrCreate(second, now), check,
                "renaming a player file cannot transfer its progression to another Steam ID");
            File.Delete(firstPath);
            Throws<InvalidDataException>(() => store.LoadOrCreate(first, now), check,
                "missing primary with existing backup cannot silently reset player progress");
            File.WriteAllText(firstPath, "{\"SchemaVersion\":");
            Throws<InvalidDataException>(() => store.LoadOrCreate(first, now), check,
                "truncated primary save fails closed instead of rolling back payments automatically");
            check(File.ReadAllText(firstPath) == "{\"SchemaVersion\":" && File.Exists(firstPath + ".bak"),
                "failed load preserves both damaged save and backup for explicit recovery");
            File.WriteAllText(firstPath, "<!DOCTYPE PlayerProgress [<!ENTITY x 'x'>]><PlayerProgress>&x;</PlayerProgress>");
            Throws<InvalidDataException>(() => store.LoadOrCreate(first, now), check,
                "save files cannot introduce XML entities or external resources");
            check(!Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any(), "atomic save attempts leave no temporary files");

            var manySkills = Enumerable.Range(0, 5000).Select(i => new Skill {
                Id = "CubeBlock/" + new string('x', 128) + i, Name = "Large catalog test", CreditCost = 1000 }).ToList();
            var largeEngine = new ResearchEngine(new SkillCatalog("large-test", manySkills), new ResearchPolicy());
            var complete = largeEngine.NewPlayer(first, now);
            complete.Completed.AddRange(manySkills.Select(skill => skill.Id));
            complete.Payments.AddRange(manySkills.Select(skill => Receipt(first, skill.Id)));
            var largeStore = new ProgressStore(Path.Combine(folder, "large-catalog"), largeEngine);
            largeStore.Save(complete);
            check(new FileInfo(largeStore.PlayerPath(first)).Length > 2097152 &&
                largeStore.LoadOrCreate(first, now).Completed.Count == 5000,
                "fully researched large mod catalogs round-trip beyond the old 2 MiB limit");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static ResearchPayment Receipt(ulong steamId, string skill)
    {
        return new ResearchPayment { SteamId = steamId, SkillId = skill, Credits = 1000,
            TransactionId = Guid.NewGuid().ToString("N") };
    }

    private static void Throws<T>(Action action, Action<bool, string> check, string description) where T : Exception
    {
        bool threw = false;
        try { action(); } catch (T) { threw = true; }
        check(threw, description);
    }
}
