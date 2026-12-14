using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;

internal static class ModAndQueueTests
{
    public static void Run(Action<bool, string> check)
    {
        var known = new HashSet<string>(ModResearchRules.DefaultEnhancedSources(), StringComparer.OrdinalIgnoreCase);
        check(known.Contains(ModResearchRules.SourceKey("Steam", 875707065, "ignored")), "Enhanced workshop source recognized by published ID");
        check(known.Contains(ModResearchRules.SourceKey("mod.io", 1577155, null)), "mod.io IDs use a separate namespace");
        check(!known.Contains(ModResearchRules.SourceKey("mod.io", 875707065, null)), "foreign services cannot collide with Steam IDs");
        check(known.Contains(ModResearchRules.SourceKey(null, 0, "Space Engineers [Enhanced] - Core Framework (Alpha)")), "local Enhanced source can be recognized explicitly");
        string root = "MyObjectBuilder_Refinery/Refinery";
        var installed = new HashSet<string> { root, root + "T1", root + "T2", root + "T3", root + "T1x8vHS" };
        var buildable = new HashSet<string>(installed);
        var exempt = new HashSet<string>();
        var enhanced = new HashSet<string>(installed.Where(id => id != root));
        foreach (var id in installed)
        {
            var generic = ModResearchRules.Resolve(id, new HashSet<string>(), installed, buildable, exempt);
            check(generic.BaseId == id && generic.Tier == 0 && !generic.Quantum && generic.Prerequisite == null && generic.Warning == null,
                "unrelated block names never trigger Enhanced rules: " + id);
        }
        var tier = ModResearchRules.Resolve(root + "T2", enhanced, installed, buildable, exempt);
        check(tier.Tier == 2 && tier.BaseId == root && tier.Prerequisite == root + "T1" && tier.UpgradeFrom == root + "T1", "recognized tiers preserve exact predecessor and T0 baseline");
        var quantum = ModResearchRules.Resolve(root + "T1x8vHS", enhanced, installed, buildable, exempt);
        check(quantum.Tier == 1 && quantum.Quantum && quantum.NormalId == root + "T1" && quantum.BaseId == root && quantum.UpgradeFrom == null,
            "recognized quantum remains a same-tier terminal branch");
        exempt.Add(root); buildable.Remove(root);
        check(ModResearchRules.Resolve(root + "T1", enhanced, installed, buildable, exempt).Prerequisite == null, "free starters are never paid prerequisites");
        enhanced.Remove(root + "T1");
        var unrelated = ModResearchRules.Resolve(root + "T2", enhanced, installed, buildable, exempt);
        check(unrelated.Tier == 0 && unrelated.Warning != null && unrelated.BaseId == root + "T2", "missing Enhanced predecessor never attaches to another mod's lookalike");
        enhanced.Add(root + "T1"); installed.Remove(root + "T1");
        var orphan = ModResearchRules.Resolve(root + "T2", enhanced, installed, buildable, exempt);
        check(orphan.Warning != null && orphan.Tier == 0 && orphan.Prerequisite == null, "incomplete Enhanced content falls back without stopping all research");

        string piston = "MyObjectBuilder_PistonBase/LargePistonBase";
        string pistonAlias = "MyObjectBuilder_ExtendedPistonBase/LargePistonBase";
        installed = new HashSet<string> { piston, pistonAlias, piston + "T1", piston + "x8v" };
        buildable = new HashSet<string>(installed.Where(id => id != piston));
        enhanced = new HashSet<string> { piston + "T1", piston + "x8v" };
        exempt.Clear();
        var pistonTier = ModResearchRules.Resolve(piston + "T1", enhanced, installed, buildable, exempt);
        check(pistonTier.BaseId == piston && pistonTier.Prerequisite == pistonAlias && pistonTier.UpgradeFrom == pistonAlias && pistonTier.Warning == null,
            "hidden legacy piston retains its baseline but uses the survival alias for research and upgrades");
        var pistonQuantum = ModResearchRules.Resolve(piston + "x8v", enhanced, installed, buildable, exempt);
        check(pistonQuantum.BaseId == piston && pistonQuantum.NormalId == piston && pistonQuantum.Prerequisite == pistonAlias && pistonQuantum.Warning == null,
            "quantum piston uses the survival alias without changing its normal cost baseline");
        buildable.Remove(pistonAlias); exempt.Add(pistonAlias);
        pistonTier = ModResearchRules.Resolve(piston + "T1", enhanced, installed, buildable, exempt);
        check(pistonTier.Prerequisite == null && pistonTier.UpgradeFrom == pistonAlias && pistonTier.Warning == null,
            "free survival aliases remain upgradeable without becoming paid prerequisites");

        var skills = new[] { new Skill { Id = "a", CreditCost = 100 }, new Skill { Id = "b", CreditCost = 100 },
            new Skill { Id = "c", CreditCost = 100, Prerequisites = new List<string> { "a" } } };
        var engine = new ResearchEngine(new SkillCatalog("queue", skills), new ResearchPolicy {
            BaseSeconds = 100, SecondsPerBuildSecond = 0, SecondsPerMaterialRoot = 0, BaseTimeStepSeconds = 1 });
        var now = new DateTime(2026, 10, 11, 0, 0, 0, DateTimeKind.Utc);
        var player = engine.NewPlayer(9001, now);
        foreach (var skill in skills) engine.Enqueue(player, skill.Id, now, new ResearchPayment {
            SteamId = player.SteamId, SkillId = skill.Id, Credits = 100, TransactionId = Guid.NewGuid().ToString("N") });
        string stamp = ResearchStateVersion.For(player);
        engine.Reorder(player, new[] { "b", "a", "c" }, now.AddSeconds(30));
        check(player.Queue[0].SkillId == "b" && player.Queue[0].StartedUtc == now.AddSeconds(30) &&
            player.Queue[1].ProgressSeconds == 30 && player.Queue[1].StartedUtc == default(DateTime), "moving the active skill banks elapsed time and activates only its successor");
        check(player.Payments.Count == 3 && player.Queue.All(j => j.DurationSeconds == 100), "reordering never changes paid duration or charges again");
        check(ResearchStateVersion.For(player) != stamp, "queue order invalidates stale client state tokens");
        engine.Reorder(player, new[] { "a", "b", "c" }, now.AddSeconds(50));
        check(player.Queue[0].ProgressSeconds == 30 && player.Queue[1].ProgressSeconds == 20, "multiple switches retain each skill's earned time");
        engine.Advance(player, now.AddSeconds(119));
        check(player.Completed.Count == 0 && player.Queue[1].ProgressSeconds == 20, "paused skills earn no time while another trains");
        engine.Advance(player, now.AddSeconds(120));
        check(player.Completed.SequenceEqual(new[] { "a" }) && player.Queue[0].SkillId == "b" && player.Queue[0].StartedUtc == now.AddSeconds(120), "resumed skill finishes after its remaining duration only");
        engine.Advance(player, now.AddSeconds(300));
        check(player.Completed.SequenceEqual(new[] { "a", "b", "c" }) && player.Queue.Count == 0, "offline elapsed time runs the reordered queue sequentially");

        player = engine.NewPlayer(9002, now);
        foreach (var skill in skills) engine.Enqueue(player, skill.Id, now, new ResearchPayment {
            SteamId = player.SteamId, SkillId = skill.Id, Credits = 100, TransactionId = Guid.NewGuid().ToString("N") });
        Reject(() => engine.Reorder(player, new[] { "c", "a", "b" }, now), check, "cannot move dependent research above its prerequisite");
        Reject(() => engine.Reorder(player, new[] { "a", "a", "b" }, now), check, "duplicate queue IDs rejected");
        Reject(() => engine.Reorder(player, new[] { "a", "b" }, now), check, "reorder cannot delete paid skills");
        Reject(() => engine.Reorder(player, new[] { "a", "b", "foreign" }, now), check, "reorder cannot inject unpaid skills");
        check(player.Queue.Select(j => j.SkillId).SequenceEqual(new[] { "a", "b", "c" }), "invalid reorder leaves queue order unchanged");
        engine.Reorder(player, new[] { "b", "a", "c" }, now.AddSeconds(25));
        var folder = Path.Combine(AppContext.BaseDirectory, "queue-state-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProgressStore(folder, engine);
            store.Save(player);
            var loaded = store.LoadOrCreate(9002, now.AddSeconds(40));
            check(loaded.Queue[1].ProgressSeconds == 25, "paused research time survives an XML save and reload");
            using (var repository = new PlayerResearchRepository(folder, engine, () => now.AddSeconds(50)))
            {
                var detached = repository.Read(9002);
                check(detached.Queue[1].ProgressSeconds == 25, "repository snapshots retain banked time");
                detached.Queue[1].ProgressSeconds = 90;
                check(repository.Read(9002).Queue[1].ProgressSeconds == 25, "clients cannot mutate repository timers through snapshots");
            }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        player.Queue[1].ProgressSeconds = double.NaN;
        Reject(() => engine.Validate(player), check, "non-finite saved progress is rejected");
        player.Queue[1].ProgressSeconds = -1;
        Reject(() => engine.Validate(player), check, "negative saved progress is rejected");
    }
    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try { action(); } catch (InvalidOperationException) { check(true, message); return; }
        check(false, message);
    }
}
