using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using EnhancedResearch.Core;

internal static class CancellationTests
{
    private static readonly DateTime Start = new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);
    private static ResearchEngine Engine(int limit = 50) => new ResearchEngine(new SkillCatalog("cancel", new[] {
        new Skill { Id = "a", CreditCost = 100 }, new Skill { Id = "b", CreditCost = 100 },
        new Skill { Id = "c", CreditCost = 100, Prerequisites = new List<string> { "a" } },
        new Skill { Id = "d", CreditCost = 100, Prerequisites = new List<string> { "c" } }
    }), new ResearchPolicy { BaseSeconds = 100, BaseTimeStepSeconds = 1, MinimumSeconds = 1, QueueLimit = limit });

    private static PlayerProgress Seed(ResearchEngine engine, ulong id = 1)
    {
        var player = engine.NewPlayer(id, Start);
        foreach (string skill in new[] { "a", "b", "c", "d" })
            engine.Enqueue(player, skill, Start, new ResearchPayment { SteamId = id, SkillId = skill,
                Credits = 100, TransactionId = Guid.NewGuid().ToString("N") });
        return player;
    }

    public static void Run(Action<bool, string> check)
    {
        var engine = Engine();
        var player = Seed(engine);
        string receipts = string.Join(",", player.Payments.Select(p => p.TransactionId));
        string version = ResearchStateVersion.For(player);
        engine.Cancel(player, "a", Start.AddSeconds(30));
        check(player.Queue.Select(j => j.SkillId).SequenceEqual(new[] { "b" }) &&
            player.Suspended.Select(j => j.SkillId).SequenceEqual(new[] { "a", "c", "d" }),
            "cancel removes exactly the target and its transitive queued dependents");
        check(player.Queue[0].StartedUtc == Start.AddSeconds(30) && player.Suspended[0].ProgressSeconds == 30 &&
            player.Suspended.All(j => j.StartedUtc == default(DateTime)),
            "active cancellation banks elapsed time and starts the independent successor now");
        check(player.QueueRevision == 1 && version != ResearchStateVersion.For(player) && player.SchemaVersion == 3,
            "cancellation advances the durable version and marks the expanded storage schema");
        check(string.Join(",", player.Payments.Select(p => p.TransactionId)) == receipts,
            "cancellation retains every original receipt without modifying amounts or ordering");
        engine.Advance(player, Start.AddDays(1));
        check(player.Completed.SequenceEqual(new[] { "b" }) && player.Suspended[0].ProgressSeconds == 30,
            "canceled research earns no elapsed or offline time");
        Reject(() => engine.Resume(player, "c", Start.AddDays(1)), check, "saved dependencies still have to be completed or queued before resume");
        Reject(() => engine.Enqueue(player, "a", Start.AddDays(1), new ResearchPayment { SteamId = 1, SkillId = "a",
            Credits = 100, TransactionId = Guid.NewGuid().ToString("N") }), check, "saved research cannot be purchased again");
        engine.Resume(player, "a", Start.AddDays(1));
        engine.Resume(player, "c", Start.AddDays(1));
        engine.Resume(player, "d", Start.AddDays(1));
        check(player.Suspended.Count == 0 && player.Queue[0].ProgressSeconds == 30 && player.Payments.Count == 4,
            "resume restores the original paid job and duration without a new receipt");
        engine.Advance(player, Start.AddDays(1).AddSeconds(69));
        check(!player.Completed.Contains("a"), "resumed active research cannot complete early");
        engine.Advance(player, Start.AddDays(1).AddSeconds(70));
        check(player.Completed.Contains("a") && player.Queue[0].SkillId == "c", "resumed research completes after only its outstanding time");
        engine.Advance(player, Start.AddDays(2));
        check(player.Completed.Count == 4 && player.Queue.Count == 0, "resumed queue catches up sequentially across downtime");
        Reject(() => engine.Cancel(player, "a", Start.AddDays(2)), check, "completed research cannot be canceled");
        Reject(() => engine.Resume(player, "missing", Start.AddDays(2)), check, "unknown or unpaid research cannot be resumed");

        player = Seed(engine);
        engine.Cancel(player, "c", Start.AddSeconds(20));
        check(player.Queue.Select(j => j.SkillId).SequenceEqual(new[] { "a", "b" }) && player.Queue[0].StartedUtc == Start &&
            player.Suspended.All(j => j.ProgressSeconds == 0), "canceling a waiting branch never resets the active timer");
        engine.Cancel(player, "b", Start.AddSeconds(30));
        engine.Cancel(player, "a", Start.AddSeconds(40));
        check(player.Queue.Count == 0 && player.Suspended.Single(j => j.SkillId == "a").ProgressSeconds == 40,
            "canceling the last queue item leaves no training job");
        engine.Resume(player, "a", Start.AddSeconds(35));
        check(player.Queue[0].StartedUtc == Start.AddSeconds(40), "backward clocks cannot gain progress when resuming");
        engine.Cancel(player, "a", Start.AddSeconds(50));
        check(player.Suspended.Single(j => j.SkillId == "a").ProgressSeconds == 50, "repeated cancel/resume cycles preserve exact earned time");
        Reject(() => engine.Cancel(player, "a", Start.AddSeconds(50)), check, "duplicate cancel is rejected without losing the retained job");
        player.Suspended[0].StartedUtc = Start;
        Reject(() => engine.Validate(player), check, "saved research cannot keep a running timer");
        player.Suspended[0].StartedUtc = default(DateTime);
        player.Suspended[0].ProgressSeconds = double.NaN;
        Reject(() => engine.Validate(player), check, "nonfinite saved progress is rejected");
        player.Suspended[0].ProgressSeconds = 0;
        player.Suspended.Add(player.Suspended[0]);
        Reject(() => engine.Validate(player), check, "duplicate saved entries are rejected");

        player = Seed(engine);
        engine.Cancel(player, "b", Start.AddSeconds(100));
        check(player.Completed.SequenceEqual(new[] { "a" }) && player.Queue[0].SkillId == "c" &&
            player.Queue[0].StartedUtc == Start.AddSeconds(100), "completion at the cancellation boundary is settled before removing the next job");
        engine = Engine(4); player = Seed(engine);
        engine.Cancel(player, "d", Start.AddSeconds(10));
        var limited = Engine(3);
        Reject(() => limited.Resume(player, "d", Start.AddSeconds(10)), check, "resuming respects the configured queue capacity");
        Repository(check);
        TierChain(check);
    }

    private static void TierChain(Action<bool, string> check)
    {
        var skills = Enumerable.Range(0, 4).Select(t => new Skill { Id = "tier" + t, Tier = t, CreditCost = 100,
            Prerequisites = t == 0 ? new List<string>() : new List<string> { "tier" + (t - 1) } }).ToList();
        var engine = new ResearchEngine(new SkillCatalog("four-tiers", skills),
            new ResearchPolicy { BaseSeconds = 100, BaseTimeStepSeconds = 1, MinimumSeconds = 1 });
        var player = engine.NewPlayer(1, Start);
        foreach (var skill in skills)
            engine.Enqueue(player, skill.Id, Start, new ResearchPayment { SteamId = 1, SkillId = skill.Id,
                Credits = 100, TransactionId = Guid.NewGuid().ToString("N") });
        check(player.Queue.Count == 4 && player.Queue.Skip(1).All(j => j.StartedUtc == default(DateTime)),
            "T0 T1 T2 and T3 can all be purchased in order; only T0 trains");
        engine.Cancel(player, "tier1", Start.AddSeconds(30));
        check(player.Queue.Single().SkillId == "tier0" && player.Suspended.Count == 3 && player.Payments.Count == 4,
            "removing T1 banks T1 T2 and T3 without losing payment or disturbing T0");
        Reject(() => engine.Resume(player, "tier3", Start.AddSeconds(31)), check,
            "Purchased cannot resume paid T3 while T1 and T2 are missing");
        engine.Resume(player, "tier1", Start.AddSeconds(32));
        Reject(() => engine.Resume(player, "tier3", Start.AddSeconds(33)), check,
            "queued T1 alone cannot satisfy T3's missing T2 prerequisite");
        engine.Resume(player, "tier2", Start.AddSeconds(34));
        engine.Resume(player, "tier3", Start.AddSeconds(35));
        Reject(() => engine.Reorder(player, new[] { "tier0", "tier3", "tier1", "tier2" }, Start.AddSeconds(36)), check,
            "paid T3 cannot be reordered ahead of T1 or T2");
        engine.Cancel(player, "tier0", Start.AddSeconds(40));
        Reject(() => engine.Resume(player, "tier1", Start.AddSeconds(41)), check,
            "removing T0 also prevents any later tier from resuming first");
        foreach (var skill in skills) engine.Resume(player, skill.Id, Start.AddSeconds(42));
        engine.Advance(player, Start.AddSeconds(101));
        check(player.Completed.Count == 0, "cancel and resume do not manufacture completion time");
        engine.Advance(player, Start.AddSeconds(102));
        check(player.Completed.SequenceEqual(new[] { "tier0" }) && player.Queue[0].SkillId == "tier1" &&
            player.Queue.Skip(1).All(j => j.StartedUtc == default(DateTime)),
            "T1 starts only after server-confirmed T0 completion; T2 and T3 remain stopped");
    }

    private static void Repository(Action<bool, string> check)
    {
        var engine = Engine();
        string root = Path.Combine(AppContext.BaseDirectory, "cancel-tests-" + Guid.NewGuid().ToString("N"));
        DateTime now = Start;
        var store = new ProgressStore(root, engine);
        try
        {
            store.Save(Seed(engine)); store.Save(Seed(engine, 2));
            string stamp;
            using (var repo = new PlayerResearchRepository(root, engine, () => now))
            {
                stamp = ResearchStateVersion.For(repo.Read(1)); now = Start.AddSeconds(30);
                var saved = repo.CancelAsync(1, stamp, "a").GetAwaiter().GetResult();
                check(store.LoadOrCreate(1, now).Suspended.Count == 3 && saved.Suspended[0].ProgressSeconds == 30,
                    "cancel is durably stored in the player's JSON before confirmation");
                check(repo.Read(2).Queue.Count == 4 && repo.Read(2).Suspended.Count == 0, "cancellation is isolated by authenticated player ID");
                Reject(() => repo.ResumeAsync(1, stamp, "a").GetAwaiter().GetResult(), check, "stale resume cannot overwrite a cancellation");
                saved.Suspended[0].ProgressSeconds = 90;
                check(repo.Read(1).Suspended[0].ProgressSeconds == 30, "saved job snapshots cannot mutate repository timers");
            }
            now = Start.AddDays(1);
            using (var repo = new PlayerResearchRepository(root, engine, () => now))
            {
                var saved = repo.Read(1);
                check(saved.Suspended[0].ProgressSeconds == 30 && saved.Completed.SequenceEqual(new[] { "b" }),
                    "restart keeps canceled work frozen while independent queued work completes");
                saved = repo.ResumeAsync(1, ResearchStateVersion.For(saved), "a").GetAwaiter().GetResult();
                check(saved.Queue.Single().DurationSeconds == 100 && saved.Queue[0].ProgressSeconds == 30,
                    "durable resume reuses the paid duration and retained progress");
            }
            using (var entered = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var repo = new PlayerResearchRepository(root, engine, () => now, value => {
                entered.Set(); release.Wait(); throw new IOException("simulated disk failure");
            }))
            {
                var original = repo.Read(1); stamp = ResearchStateVersion.For(original);
                var operation = repo.CancelAsync(1, stamp, "a");
                try
                {
                    check(entered.Wait(TimeSpan.FromSeconds(5)), "cancel writes run on the storage worker");
                    check(ResearchStateVersion.For(repo.Read(1)) == stamp, "failed or pending cancellation is never published before durable save");
                    Reject(() => repo.CancelAsync(1, stamp, "a"), check, "overlapping queue edits are serialized per player");
                    check(repo.Read(2).SteamId == 2, "other players remain readable during a cancellation write");
                }
                finally { release.Set(); }
                Reject(() => operation.GetAwaiter().GetResult(), check, "cancellation write failures reach the caller");
                check(ResearchStateVersion.For(repo.Read(1)) == stamp && ResearchStateVersion.For(store.LoadOrCreate(1, now)) == stamp,
                    "disk failure retains the previous queue in memory and on disk");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { check(true, message); return; }
        catch (ArgumentException) { check(true, message); return; }
        catch (IOException) { check(true, message); return; }
        check(false, message);
    }
}
