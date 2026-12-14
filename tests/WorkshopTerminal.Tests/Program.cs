using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using EnhancedResearch.ShipTools;

internal static class Program
{
    private static int checks;

    private static int Main(string[] args)
    {
        string root = Path.GetFullPath(args.Length == 0 ? Environment.GetEnvironmentVariable("TorchRoot") : args[0]);
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
        {
            string name = new AssemblyName(request.Name).Name + ".dll";
            foreach (string directory in new[] { root, Path.Combine(root, "DedicatedServer64") })
            {
                string path = Path.Combine(directory, name);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try
        {
            Run();
            Console.WriteLine("PASS: " + checks + " Workshop terminal and protocol checks");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        SelectionAndEdits(); LimitsAndRefresh(); SnapshotIdentity();
        SessionChecks.Run(Check);
        ContractChecks.Run(Check);
    }

    private static void SelectionAndEdits()
    {
        var selection = new TerminalSelection();
        for (long id = 10; id > 0; id--) selection.Observe(id, ToolKind.Welder, 100);
        Check(selection.IsPending && !selection.Valid, "native enumeration waits until the next update before querying");
        Check(!selection.Commit(100) && selection.IsPending, "same-tick selection never commits halfway through native dispatch");
        Check(selection.Commit(101) && selection.Valid && selection.Ids.Count == 10 && selection.Kind == ToolKind.Welder,
            "ten selected welders form one committed selection");
        Check(selection.Ids[0] == 1 && selection.Ids[9] == 10, "selection uses stable sorted member identity");
        var edit = new TerminalEdit();
        for (long id = 10; id > 0; id--) edit.Collect(id, "move", "target-a", -1, 200, 101);
        Check(!edit.Ready(101) && edit.Ready(102), "button dispatch waits for all selected-block callbacks");
        ToolRequest request = edit.Take(selection.Ids, 200);
        Check(request != null && request.Action == "move" && request.TargetKey == "target-a" && request.Direction == -1 &&
            request.Revision == 200 && request.ToolId == 1 && request.ToolIds.Count == 10,
            "one group move carries all ten tools and the displayed target revision");
        Check(!edit.Ready(103), "group dispatch is consumed once without individual follow-up edits");
        for (long id = 1; id <= 9; id++) edit.Collect(id, "ignore", "target-a", 0, 200, 110);
        Check(edit.Take(selection.Ids, 200) == null, "lost permission or omitted native callback rejects the whole selection");
        for (long id = 1; id <= 10; id++) edit.Collect(id, "color", "target-a", 1, 200, 120);
        Check(edit.Take(selection.Ids, 201) == null, "changed server revision rejects a queued group edit");
        edit.Collect(1, "reset", "", 0, 200, 130);
        Check(edit.Take(selection.Ids, 200) == null, "one per-block callback cannot masquerade as a ten-tool edit");
        for (long id = 1; id <= 10; id++) edit.Collect(id, "allow", "target-a", 0, 200, 140);
        var changed = new List<long>(selection.Ids); changed[9] = 11;
        Check(edit.Take(changed, 200) == null, "same-sized selection replacement cannot inherit an edit");
        for (long id = 1; id <= 10; id++) edit.Collect(id, "color", "", 0, 200, 150);
        Check(edit.Take(selection.Ids, 200)?.ToolIds.Count == 10, "clearing paint filters is also one group operation");
        selection.Clear();
        Check(!selection.IsPending && !selection.Valid && selection.Ids.Count == 0, "closing the terminal releases cached selection");
    }

    private static void LimitsAndRefresh()
    {
        var selection = new TerminalSelection();
        for (long id = 1; id <= 32; id++) selection.Observe(id, ToolKind.Grinder, 1);
        selection.Commit(2);
        Check(selection.Valid && selection.Kind == ToolKind.Grinder && selection.Ids.Count == 32, "thirty-two grinders are supported");
        for (long id = 1; id <= 1000; id++) selection.Observe(id, ToolKind.Welder, 3);
        selection.Commit(4);
        Check(!selection.Valid && selection.Ids.Count == 33, "oversized selections fail closed with bounded local storage");
        selection.Observe(1, ToolKind.Welder, 5); selection.Observe(2, ToolKind.Grinder, 5); selection.Commit(6);
        Check(!selection.Valid, "mixed welders and grinders cannot share an accidental edit");
        selection.Observe(1, ToolKind.Welder, 7); selection.Observe(2, ToolKind.Other, 7); selection.Commit(8);
        Check(!selection.Valid, "non-tool selections invalidate the whole group");
        selection.Observe(3, ToolKind.Welder, 10); selection.Observe(4, ToolKind.Welder, 10);
        selection.Observe(3, ToolKind.Welder, 10); selection.Commit(11);
        Check(selection.Valid && selection.Ids.Count == 1 && selection.Ids[0] == 3,
            "a later native enumeration in the same update replaces the earlier pass");
        selection.Observe(9, ToolKind.Grinder, 12); selection.Commit(13);
        Check(selection.Valid && selection.Ids.Count == 1 && selection.Ids[0] == 9 && selection.Kind == ToolKind.Grinder,
            "a new terminal selection replaces old members");
        selection.Observe(9, ToolKind.Grinder, 14);
        Check(!selection.Commit(15) && !selection.IsPending, "unchanged selection refresh does not discard its target list");
        var edit = new TerminalEdit();
        edit.Collect(9, "reset", "", 0, 50, 16);
        ToolRequest single = edit.Take(selection.Ids, 50);
        Check(single != null && single.ToolId == 9 && single.ToolIds.Count == 0,
            "one tool keeps the protocol's ordinary single-tool request form");
    }

    private static void SnapshotIdentity()
    {
        var ids = new List<long> { 1, 2, 3 };
        var snapshot = new ToolSnapshot { ToolId = 1 };
        snapshot.ToolIds.AddRange(ids);
        Check(TerminalSelection.Matches(snapshot, ids), "shared target list matches exact group identity");
        Check(!TerminalSelection.Matches(snapshot, new List<long> { 1, 2, 4 }), "another group cannot supply this group's targets");
        snapshot.ToolId = 99;
        Check(!TerminalSelection.Matches(snapshot, ids), "reply anchor must belong to selection");
        snapshot.ToolId = 1; snapshot.ToolIds.Clear();
        Check(!TerminalSelection.Matches(snapshot, ids), "single-tool snapshot cannot supply a shared group queue");
        Check(TerminalSelection.Matches(snapshot, new List<long> { 1 }), "ordinary single-tool reply matches one selected tool");
        Check(!TerminalSelection.Matches(snapshot, new List<long>()), "empty selection has no actionable snapshot");
        Check(!TerminalSelection.Matches(null, ids), "missing server state has no actionable snapshot");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++; Console.WriteLine("PASS " + message);
    }
}
