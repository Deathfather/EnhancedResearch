using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnhancedResearch.Core;

internal static class QueueStorageTests
{
    public static void Run(Action<bool, string> check)
    {
        var skills = new[] { new Skill { Id = "a", CreditCost = 100 }, new Skill { Id = "b", CreditCost = 100 },
            new Skill { Id = "c", CreditCost = 100 } };
        var engine = new ResearchEngine(new SkillCatalog("storage", skills), new ResearchPolicy {
            BaseSeconds = 100, SecondsPerBuildSecond = 0, SecondsPerMaterialRoot = 0, BaseTimeStepSeconds = 1 });
        DateTime start = new DateTime(2026, 10, 11, 0, 0, 0, DateTimeKind.Utc), now = start;
        string root = Path.Combine(AppContext.BaseDirectory, "queue-storage-" + Guid.NewGuid().ToString("N"));
        var store = new ProgressStore(root, engine);
        var world = engine.NewPlayer(71, now);
        foreach (string id in new[] { "a", "b" }) engine.Enqueue(world, id, now, Receipt(world.SteamId, id));
        PlayerProgress reordered;
        try
        {
            using (var repository = new PlayerResearchRepository(root, engine, () => now))
            {
                repository.ReconcileCommitted(world);
                string stamp = ResearchStateVersion.For(repository.Read(71));
                now = start.AddSeconds(25);
                reordered = repository.ReorderAsync(71, stamp, new[] { "b", "a" }).GetAwaiter().GetResult();
                check(reordered.QueueRevision == 1 && reordered.Queue[1].ProgressSeconds == 25,
                    "queue edits atomically persist a revision and saved time in the separate player record");
                check(world.QueueRevision == 0 && world.Queue[0].SkillId == "a" && world.Queue[0].ProgressSeconds == 0,
                    "reordering does not modify the world payment checkpoint");
                Reject(() => repository.ReorderAsync(71, stamp, new[] { "a", "b" }), check, "stale reorder cannot overwrite a newer durable queue");
                var file = Path.Combine(root, "71", "profile.json");
                string saved = File.ReadAllText(file);
                repository.ReorderAsync(71, ResearchStateVersion.For(reordered), new[] { "b", "a" }).GetAwaiter().GetResult();
                check(File.ReadAllText(file) == saved, "no-op reorder does not write the player record");
            }
            now = start.AddSeconds(50);
            using (var repository = new PlayerResearchRepository(root, engine, () => now))
            {
                repository.ReconcileCommitted(world);
                var loaded = repository.Read(71);
                check(loaded.QueueRevision == 1 && loaded.Queue[0].SkillId == "b" && loaded.Queue[1].ProgressSeconds == 25,
                    "restart keeps the newer local queue instead of restoring the older world order");
                check(loaded.Queue[0].StartedUtc == start.AddSeconds(25) && loaded.Payments.Count == 2,
                    "restart does not restart the active timer or duplicate payment receipts");
                var corruptPayment = store.LoadOrCreate(71, now);
                corruptPayment.Payments[0].Credits++;
                Reject(() => repository.ReconcileCommitted(corruptPayment), check, "same transaction ID with a different amount cannot replace a valid local receipt");
                check(repository.Read(71).Payments[0].Credits == 100, "payment mismatch leaves the local record untouched");
                var newWorld = repository.Read(71);
                engine.Enqueue(newWorld, "c", now, Receipt(71, "c"));
                repository.ReconcileCommitted(newWorld);
                check(repository.Read(71).Queue.Select(j => j.SkillId).SequenceEqual(new[] { "b", "a", "c" }),
                    "a later paid enrollment carries the independently reordered queue forward");
                now = start.AddSeconds(126);
                var current = repository.Read(71);
                check(current.Completed.SequenceEqual(new[] { "b" }) && current.Queue[0].SkillId == "a" && current.Queue[0].ProgressSeconds == 25,
                    "active-only completion follows the reordered saved schedule");
                now = start.AddSeconds(100);
                repository.ReconcileCommitted(newWorld);
                check(repository.Read(71).Completed.Contains("b"), "older checkpoint and backward clock cannot revoke locally completed research");
            }

            BackgroundWrites(engine, start, Path.Combine(root, "background"), check);
            FailedWrite(engine, start, Path.Combine(root, "failure"), check);
            MultiPlayerWrites(start, Path.Combine(root, "multi-player"), check);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void BackgroundWrites(ResearchEngine engine, DateTime now, string root, Action<bool, string> check)
    {
        var store = new ProgressStore(root, engine);
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            int callerThread = Thread.CurrentThread.ManagedThreadId, writerThread = callerThread;
            var repository = new PlayerResearchRepository(root, engine, () => now, state => {
                writerThread = Thread.CurrentThread.ManagedThreadId;
                if (state.SteamId == 81) { entered.Set(); if (!release.Wait(5000)) throw new TimeoutException("Test writer was not released."); }
                store.Save(state);
            });
            try
            {
                foreach (ulong player in new[] { 81UL, 82UL })
                    foreach (string id in new[] { "a", "b" }) repository.EnqueuePaid(player, id, Receipt(player, id));
                string stamp = ResearchStateVersion.For(repository.Read(81));
                var save = repository.ReorderAsync(81, stamp, new[] { "b", "a" });
                check(entered.Wait(2000) && !save.IsCompleted && writerThread != callerThread,
                    "queue persistence runs off the caller/game thread and acknowledges only after durable storage");
                var read = Task.Run(() => repository.Read(81));
                check(read.Wait(2000) && read.Result.Queue[0].SkillId == "a", "in-flight queue writes do not block cached reads or publish unsaved edits");
                var reply = new ResearchReply { CatalogVersion = engine.Catalog.Version };
                var request = new ResearchRequest { Action = "status", CatalogVersion = reply.CatalogVersion, StateVersion = stamp };
                var status = Task.Run(() => repository.FillStatus(81, request, reply, null, true));
                check(status.Wait(2000) && reply.Unchanged && reply.Queue[0].SkillId == "a",
                    "status exposes only committed queue data during an async save");
                reply.Queue[0].SkillId = "changed by caller";
                check(repository.Read(81).Queue[0].SkillId == "a", "1x status replies do not expose mutable repository jobs");
                var other = repository.ReorderAsync(82, ResearchStateVersion.For(repository.Read(82)), new[] { "b", "a" });
                check(other.Wait(2000) && other.Result.Queue[0].SkillId == "b", "one slow player write does not block another player's queue edit");
                Reject(() => repository.ReorderAsync(81, stamp, new[] { "b", "a" }), check, "same-player overlapping edits are serialized");
                Reject(() => repository.CheckEnrollment(81, "c"), check, "new payments cannot race an in-flight queue edit");
                Reject(() => repository.Evict(81), check, "an in-flight player record cannot be evicted and reloaded from stale storage");
                var shutdown = Task.Run(() => repository.Dispose());
                check(!shutdown.Wait(100), "shutdown drains pending queue writes before releasing the storage lock");
                release.Set();
                check(shutdown.Wait(3000) && save.IsCompleted && store.LoadOrCreate(81, now).Queue[0].SkillId == "b",
                    "shutdown retains an acknowledged queue order without a world save");
            }
            finally { release.Set(); repository.Dispose(); }
        }
    }

    private static void FailedWrite(ResearchEngine engine, DateTime now, string root, Action<bool, string> check)
    {
        using (var repository = new PlayerResearchRepository(root, engine, () => now))
        {
            foreach (string id in new[] { "a", "b" }) repository.EnqueuePaid(91, id, Receipt(91, id));
            string path = Path.Combine(root, "91", "profile.json"), saved = File.ReadAllText(path);
            string stamp = ResearchStateVersion.For(repository.Read(91));
            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                bool failed = false;
                try { repository.ReorderAsync(91, stamp, new[] { "b", "a" }).GetAwaiter().GetResult(); }
                catch (IOException) { failed = true; }
                check(failed, "atomic queue write failure is returned to the requester");
                check(repository.Read(91).Queue[0].SkillId == "a" && repository.Read(91).QueueRevision == 0,
                    "failed queue writes leave cached order and revision unchanged");
            }
            check(File.ReadAllText(path) == saved && !Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Any(),
                "failed atomic queue writes retain the previous file and clean temporary data");
            check(repository.ReorderAsync(91, stamp, new[] { "b", "a" }).GetAwaiter().GetResult().QueueRevision == 1,
                "a failed player write can be retried without pausing everyone else's research");
        }
    }

    private static ResearchPayment Receipt(ulong player, string id) => new ResearchPayment {
        SteamId = player, SkillId = id, Credits = 100, TransactionId = Guid.NewGuid().ToString("N") };

    private static void MultiPlayerWrites(DateTime now, string root, Action<bool, string> check)
    {
        var ids = Enumerable.Range(0, 50).Select(i => "block-" + i).ToArray();
        var engine = new ResearchEngine(new SkillCatalog("scale", ids.Select(id => new Skill { Id = id, CreditCost = 100 })), new ResearchPolicy());
        var store = new ProgressStore(root, engine);
        using (var repository = new PlayerResearchRepository(root, engine, () => now))
        {
            for (ulong id = 1000; id < 1100; id++)
            {
                var player = engine.NewPlayer(id, now);
                player.Queue.AddRange(ids.Select(skill => new ResearchJob { SkillId = skill, DurationSeconds = 1000 }));
                player.Payments.AddRange(ids.Select(skill => Receipt(id, skill)));
                engine.Advance(player, now);
                store.Save(player);
                repository.Read(id);
            }
            var total = Stopwatch.StartNew();
            long callerTicks = 0;
            for (ulong batch = 1000; batch < 1100; batch += 10)
            {
                var tasks = new List<Task<PlayerProgress>>();
                long start = Stopwatch.GetTimestamp();
                for (ulong id = batch; id < batch + 10; id++)
                    tasks.Add(repository.ReorderAsync(id, ResearchStateVersion.For(repository.Read(id)), ids.Reverse().ToArray()));
                callerTicks += Stopwatch.GetTimestamp() - start;
                Task.WaitAll(tasks.ToArray());
            }
            total.Stop();
            check(Enumerable.Range(1000, 100).All(id => {
                var state = store.LoadOrCreate((ulong)id, now);
                return state.SteamId == (ulong)id && state.QueueRevision == 1 &&
                    state.Queue.Select(j => j.SkillId).SequenceEqual(ids.Reverse()) &&
                    state.Queue.Count(j => j.StartedUtc != default(DateTime)) == 1;
            }), "100 separate 50-entry profiles retain independent orders with ten concurrent queue writes");
            Console.WriteLine("SYNTHETIC QUEUE STORAGE: 100 edits / ten concurrent, " + total.ElapsedMilliseconds +
                " ms total, " + (1000.0 * callerTicks / Stopwatch.Frequency).ToString("F1") +
                " ms caller work (no game, network or world save).");
        }
    }

    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try { action(); } catch (InvalidOperationException) { check(true, message); return; }
        check(false, message);
    }
}
