using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class PublishedCatalogTests
{
    public static void Run(DateTime start, Action<bool, string> check)
    {
        const ulong player = (1UL << 55) + 3;
        string root = Path.Combine(Path.GetTempPath(), "research-history-" + Guid.NewGuid().ToString("N"));
        var old = Engine(new string('A', 64), "A", "B");
        var updated = Engine(new string('B', 64), "A", "B", "A-extra");
        var incompatible = Engine(new string('C', 64), "A", "different-B");
        var original = old.NewPlayer(player, start);
        original.Completed.Add("group-a");
        original.Queue.Add(new ResearchJob { SkillId = "group-b", DurationSeconds = 70, StartedUtc = start, ProgressSeconds = 10 });
        foreach (string skill in new[] { "group-a", "group-b" })
            original.Payments.Add(new ResearchPayment { SkillId = skill, Credits = 100, SteamId = player,
                TransactionId = Guid.NewGuid().ToString("N") });
        try
        {
            var oldStore = new ProgressStore(root, old);
            oldStore.Save(original);
            string path = oldStore.PlayerPath(player);
            byte[] before = File.ReadAllBytes(path);
            Func<string, ResearchEngine> history = version => version == old.Catalog.Version ? old : null;
            check(Rejects(new ProgressStore(root, updated), player, start),
                "grouped paid progress cannot jump catalogs without a matching saved catalog");
            check(Rejects(new ProgressStore(root, incompatible, history), player, start) &&
                before.SequenceEqual(File.ReadAllBytes(path)),
                "a replacement that drops a paid block is refused without changing the original profile");
            var saved = new ProgressStore(root, updated, history).LoadOrCreate(player, start.AddSeconds(3));
            var savedVersion = saved.CatalogVersion;
            saved.CatalogVersion = original.CatalogVersion;
            check(savedVersion == updated.Catalog.Version && before.SequenceEqual(JsonFiles.Encode(saved)),
                "verified additive migration preserves every payment, unlock and queued timer exactly");
            string backup = Directory.GetFiles(Path.Combine(root, "MigrationBackups"), "*.json", SearchOption.AllDirectories).Single();
            check(File.ReadAllBytes(backup).SequenceEqual(before) &&
                new ProgressStore(root, updated).LoadOrCreate(player, start).CatalogVersion == savedVersion,
                "the original profile is backed up and the rebind survives restart");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static bool Rejects(ProgressStore store, ulong player, DateTime now)
    {
        try { store.LoadOrCreate(player, now); return false; }
        catch (InvalidOperationException) { return true; }
    }

    private static ResearchEngine Engine(string version, string a, string b, string extra = null)
    {
        var first = new Skill { Id = "group-a", CreditCost = 100, Unlocks = new List<string> { a } };
        if (extra != null) first.Unlocks.Add(extra);
        return new ResearchEngine(new SkillCatalog(version, new[] { first,
            new Skill { Id = "group-b", CreditCost = 100, Unlocks = new List<string> { b } }
        }), new ResearchPolicy());
    }
}
