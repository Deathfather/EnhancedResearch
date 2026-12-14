using System;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class PresenceTimingTests
{
    private static readonly DateTime Start = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
    private const ulong Id = 42;

    public static void Run(Action<bool, string> check)
    {
        var clock = new ResearchPresenceClock(5, 60);
        var engine = Engine(clock);
        var player = engine.NewPlayer(Id, Start);
        engine.Enqueue(player, "a", Start, Receipt("a"));
        engine.Enqueue(player, "b", Start, Receipt("b"));
        string version = ResearchStateVersion.For(player);

        clock.Join(Id, At(10));
        clock.Leave(Id, At(70));
        clock.Leave(Id, At(100));
        check(Near(clock.BonusSeconds(Id, Start, At(180)), 480),
            "grace ends 60 seconds after the first disconnect; offline gaps and duplicate leaves never extend it");
        check(Near(clock.BonusSeconds(Id + 1, Start, At(180)), 0), "an online bonus stays with its authenticated player");
        check(clock.RateAt(Id, At(9)) == 1 && clock.RateAt(Id, At(70)) == 5 && clock.RateAt(Id, At(129)) == 5 &&
            clock.RateAt(Id, At(130)) == 1 && clock.RateAt(Id + 1, At(70)) == 1,
            "the displayed boost follows observed presence, includes disconnect grace, and ends at the exact boundary");
        check(engine.PreviewRush(player, At(180)) == 1417 && player.LastEvaluatedUtc == Start && player.Payments.Count == 2,
            "the displayed buyout price includes unsaved boosted work without touching the queue or journal");
        engine.Advance(player, At(180));
        check(Near(player.Queue[0].ProgressSeconds, 480) && player.Queue[0].DurationSeconds == 1000 &&
            ResearchStateVersion.For(player) == version && player.Payments.Count == 2,
            "banking online bonus leaves the paid quote, receipts and queue edit token unchanged");

        clock.Join(Id, At(180));
        var projected = engine.ProjectQueue(player, At(180));
        check(projected[0].StartedUtc == At(180) && Near(projected[0].DurationSeconds - projected[0].ProgressSeconds, 68) &&
            projected[1].StartedUtc == default(DateTime) && Near(projected[1].DurationSeconds - projected[1].ProgressSeconds, 200),
            "existing client timers show the correct online wall-clock ETA for the active and queued jobs");
        engine.Advance(player, At(247));
        check(player.Completed.Count == 0, "no early unlock just before the completion boundary");
        engine.Advance(player, At(248));
        check(player.Completed.SequenceEqual(new[] { "a" }) && player.Queue[0].StartedUtc == At(248),
            "switching rates finishes at the exact real time and starts the next job once");
        engine.Advance(player, At(447));
        check(player.Completed.Count == 1, "only the head earns online progress");
        engine.Advance(player, At(448));
        check(player.Completed.SequenceEqual(new[] { "a", "b" }), "online progress spills to the next queue head after completion");
        check(engine.PreviewRush(player, At(448)) == 0, "no finish price is advertised for an empty queue");

        var reconnect = new ResearchPresenceClock(5, 60);
        reconnect.Join(Id, Start);
        reconnect.Leave(Id, At(70));
        reconnect.Join(Id, At(100));
        reconnect.Leave(Id, At(110));
        check(Near(reconnect.BonusSeconds(Id, Start, At(180)), 680), "reconnecting during grace keeps one continuous interval at 5x");

        var cancelClock = new ResearchPresenceClock(5, 0);
        var cancelEngine = Engine(cancelClock);
        var cancel = cancelEngine.NewPlayer(Id, Start);
        cancelEngine.Enqueue(cancel, "a", Start, Receipt("a"));
        cancelClock.Join(Id, Start);
        cancelEngine.Cancel(cancel, "a", At(30));
        check(Near(cancel.Suspended[0].ProgressSeconds, 150), "cancelling banks normal and boosted time exactly once");
        cancelClock.Leave(Id, At(30));
        cancelEngine.Resume(cancel, "a", At(230));
        cancelEngine.Advance(cancel, At(1080));
        check(cancel.Completed.SequenceEqual(new[] { "a" }) && cancel.Payments.Count == 1,
            "resuming offline preserves boosted work and the original payment");

        var dir = Path.Combine(Path.GetTempPath(), "enhanced-presence-" + Guid.NewGuid().ToString("N"));
        try
        {
            DateTime now = Start;
            var live = new ResearchPresenceClock(5, 60);
            using (var repository = new PlayerResearchRepository(dir, Engine(live), () => now))
            {
                repository.EnqueuePaid(Id, "a", Receipt("a"));
                live.Join(Id, Start);
                now = At(59);
                check(repository.CheckpointTrainingAsync() == null, "online clock does not write to disk each poll");
                now = At(60);
                repository.CheckpointTrainingAsync().GetAwaiter().GetResult();
                check(Near(repository.Read(Id).Queue[0].ProgressSeconds, 240), "online bonus is checkpointed without a world save");
                now = At(61);
                check(repository.CheckpointTrainingAsync() == null, "checkpoints are limited per active player");
            }
            var afterRestart = new ResearchPresenceClock(5, 60);
            using (var repository = new PlayerResearchRepository(dir, Engine(afterRestart), () => now))
            {
                now = At(755);
                check(repository.Read(Id).Completed.Count == 0, "server downtime and unobserved status accrue at 1x");
                now = At(756);
                check(repository.Read(Id).Completed.Count == 1, "clean shutdown preserves the last uncheckpointed online bonus");
                check(repository.CheckpointTrainingAsync() == null, "an idle completed queue schedules no checkpoint");
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static ResearchEngine Engine(ResearchPresenceClock clock)
    {
        return new ResearchEngine(new SkillCatalog("presence-tests", new[] {
            new Skill { Id = "a", Name = "A", CreditCost = 100, DurationSecondsOverride = 1000 },
            new Skill { Id = "b", Name = "B", CreditCost = 100, DurationSecondsOverride = 1000 }
        }), new ResearchPolicy(), null, clock);
    }

    private static ResearchPayment Receipt(string skill)
    {
        return new ResearchPayment { SteamId = Id, SkillId = skill, Credits = 100, TransactionId = Guid.NewGuid().ToString("N") };
    }

    private static DateTime At(int seconds) { return Start.AddSeconds(seconds); }
    private static bool Near(double a, double b) { return Math.Abs(a - b) < 0.00001; }
}
