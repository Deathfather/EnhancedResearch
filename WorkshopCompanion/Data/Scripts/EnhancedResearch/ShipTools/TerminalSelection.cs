using System;
using System.Collections.Generic;

namespace EnhancedResearch.ShipTools
{
    internal enum ToolKind { Other, Welder, Grinder }

    // The native terminal enumerates controls once for every selected block in
    // one synchronous pass. Wait until the following session update before
    // treating those callbacks as a selection. Never send one edit per block.
    internal sealed class TerminalSelection
    {
        private readonly List<long> pending = new List<long>();
        private ToolKind pendingKind;
        private long pendingTick;
        private bool pendingInvalid;
        internal readonly List<long> Ids = new List<long>();
        internal ToolKind Kind;
        internal bool Valid;
        internal bool IsPending { get; private set; }

        internal void Observe(long id, ToolKind kind, long tick)
        {
            // A repeated block begins a later native enumeration in the same
            // frame. The final complete pass replaces the earlier pass.
            if (!IsPending || pendingTick != tick || pending.Contains(id))
            {
                pending.Clear(); pendingKind = kind; pendingInvalid = false;
            }
            pendingTick = tick; IsPending = true;
            if (id == 0 || kind == ToolKind.Other || pendingKind != kind) pendingInvalid = true;
            if (pending.Count <= ToolProtocol.MaximumGroupTools) pending.Add(id);
            else pendingInvalid = true;
        }

        internal bool Commit(long tick)
        {
            if (!IsPending || tick <= pendingTick) return false;
            pending.Sort();
            bool valid = !pendingInvalid && pending.Count > 0 && pending.Count <= ToolProtocol.MaximumGroupTools;
            bool changed = Valid != valid || Kind != pendingKind || !Same(Ids, pending);
            Ids.Clear(); Ids.AddRange(pending); Kind = pendingKind; Valid = valid;
            IsPending = false; pending.Clear();
            return changed;
        }

        internal bool Contains(long id) => Valid && Ids.Contains(id);
        internal void Clear()
        {
            pending.Clear(); Ids.Clear(); Kind = ToolKind.Other;
            IsPending = Valid = pendingInvalid = false;
        }

        internal static bool Same(List<long> left, List<long> right)
        {
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++) if (left[i] != right[i]) return false;
            return true;
        }

        internal static bool Matches(ToolSnapshot state, List<long> ids)
        {
            if (state == null || ids.Count == 0 || !ids.Contains(state.ToolId)) return false;
            if (ids.Count == 1) return state.ToolId == ids[0] && state.ToolIds.Count == 0;
            return Same(state.ToolIds, ids);
        }
    }

    // A native button invokes Action once for each authorized selected block.
    // Gather the whole dispatch and require it to match the displayed group.
    // If access/selection changed, fail closed instead of editing a subset.
    internal sealed class TerminalEdit
    {
        internal readonly List<long> Ids = new List<long>();
        internal string Action, Key;
        internal int Direction;
        internal long Revision, Tick;

        internal void Collect(long id, string action, string key, int direction, long revision, long tick)
        {
            if (Tick != tick || Action != action || Key != key || Direction != direction || Revision != revision)
            {
                Ids.Clear(); Action = action; Key = key;
                Direction = direction; Revision = revision; Tick = tick;
            }
            if (!Ids.Contains(id) && Ids.Count <= ToolProtocol.MaximumGroupTools) Ids.Add(id);
        }

        internal bool Ready(long tick) => Action != null && tick > Tick;

        internal ToolRequest Take(List<long> selection, long revision)
        {
            Ids.Sort();
            ToolRequest request = null;
            if (Revision == revision && TerminalSelection.Same(Ids, selection) && selection.Count > 0 &&
                selection.Count <= ToolProtocol.MaximumGroupTools)
            {
                request = new ToolRequest { ToolId = selection[0], Action = Action, TargetKey = Key ?? "",
                    Direction = Direction, Revision = Revision };
                if (selection.Count > 1) request.ToolIds.AddRange(selection);
            }
            Clear();
            return request;
        }

        internal void Clear() { Ids.Clear(); Action = Key = null; }
    }
}
