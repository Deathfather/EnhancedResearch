using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox.Game.Weapons;
using SpaceEngineers.Game.Entities.Blocks;

namespace EnhancedWeldersGrinders
{
    internal sealed partial class ToolRuntime
    {
        private sealed class GroupView
        {
            public string Signature;
            public long Revision;
            public DateTime LastUsed;
            public readonly List<ToolTarget> Rows = new List<ToolTarget>();
            public readonly Dictionary<string, uint> Paint = new Dictionary<string, uint>(StringComparer.Ordinal);
        }

        // Values only: group views never retain game entities, inventories or players.
        private readonly Dictionary<string, GroupView> groupViews = new Dictionary<string, GroupView>(StringComparer.Ordinal);
        private long nextGroupRevision;

        private MyShipToolBase[] ValidateGroup(IReadOnlyList<MyShipToolBase> tools)
        {
            if (tools == null || tools.Count < 2 || tools.Count > QueueProfiles.MaximumGroupTools)
                throw new InvalidOperationException("Select between 2 and 32 ship tools for shared controls.");
            var ids = new HashSet<long>();
            bool welders = tools[0] is MyShipWelder;
            foreach (var tool in tools)
            {
                if (tool == null || tool.Closed || tool.MarkedForClose || !Handles(tool) || tool.EntityId == 0 || !ids.Add(tool.EntityId))
                    throw new InvalidOperationException("The selected ship-tool group is no longer available. Select it again.");
                if ((tool is MyShipWelder) != welders)
                    throw new InvalidOperationException("Select welders together or grinders together for shared controls.");
            }
            return tools.OrderBy(t => t.EntityId).ToArray();
        }

        private static string GroupKey(IEnumerable<MyShipToolBase> tools) =>
            string.Join(",", tools.Select(t => t.EntityId.ToString(CultureInfo.InvariantCulture)));

        internal static string GroupSignature(IEnumerable<ToolSnapshot> snapshots) => string.Join(";", snapshots.Select(s =>
            s.ToolId.ToString(CultureInfo.InvariantCulture) + ":" + s.Revision.ToString(CultureInfo.InvariantCulture) + ":" + s.Managed + ":" + s.Targets.Count));

        public ToolSnapshot GetGroupSnapshot(IReadOnlyList<MyShipToolBase> tools)
        {
            var ordered = ValidateGroup(tools);
            var snapshots = ordered.Select(GetSnapshot).ToArray();
            string key = GroupKey(ordered), signature = GroupSignature(snapshots);
            GroupView view;
            if (!groupViews.TryGetValue(key, out view))
            {
                if (groupViews.Count >= 128)
                    groupViews.Remove(groupViews.OrderBy(p => p.Value.LastUsed).First().Key);
                view = new GroupView(); groupViews.Add(key, view);
            }
            if (view.Signature != signature)
            {
                view.Signature = signature;
                view.Revision = ++nextGroupRevision;
                view.Rows.Clear(); view.Paint.Clear();
            }
            view.LastUsed = DateTime.UtcNow;
            // Refresh labels/status without changing the order revision for ordinary work progress.
            var rows = MergeGroupRows(snapshots);
            view.Rows.Clear(); view.Rows.AddRange(rows);
            foreach (var tool in ordered)
            {
                var state = states.GetOrCreateValue(tool);
                foreach (var row in view.Rows)
                {
                    uint color;
                    if (!view.Paint.ContainsKey(row.Key) && state.Paint.TryGetValue(row.Key, out color)) view.Paint[row.Key] = color;
                }
            }
            int working = snapshots.Count(s => s.Working);
            bool welder = ordered[0] is MyShipWelder;
            var result = new ToolSnapshot {
                ToolId = ordered[0].EntityId, Name = ordered.Length + (welder ? " selected welders" : " selected grinders"),
                Revision = view.Revision, Managed = snapshots.All(s => s.Managed) && SuspendedReason == null,
                Working = working != 0,
                Status = working + " working · " + (ordered.Length - working) + " idle / waiting",
                Waiting = GroupWaiting(snapshots),
                PolicySummary = snapshots.Select(s => s.PolicySummary).Distinct(StringComparer.Ordinal).Count() == 1
                    ? snapshots[0].PolicySummary : "Mixed paint or skip rules — changes apply to every selected tool",
                // Group reach is intentionally not represented as one fictitious area.
                Radius = 0
            };
            result.ToolIds.AddRange(ordered.Select(t => t.EntityId));
            foreach (var row in view.Rows) result.Targets.Add(CloneRow(row));
            return result;
        }

        internal static ToolTarget[] MergeGroupRows(IReadOnlyList<ToolSnapshot> snapshots)
        {
            var targets = new Dictionary<string, ToolTarget>(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var snapshot in snapshots)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in snapshot.Targets)
                {
                    if (!seen.Add(row.Key)) continue;
                    ToolTarget merged;
                    if (!targets.TryGetValue(row.Key, out merged))
                    { merged = CloneRow(row); targets.Add(row.Key, merged); counts.Add(row.Key, 0); skipped.Add(row.Key, 0); }
                    else if (row.Priority > 0 && (merged.Priority == 0 || row.Priority < merged.Priority)) merged.Priority = row.Priority;
                    counts[row.Key]++;
                    if (row.Detail.StartsWith("Skipped", StringComparison.Ordinal)) skipped[row.Key]++;
                }
            }
            foreach (var pair in targets)
            {
                int hidden = skipped[pair.Key];
                pair.Value.Detail = "Detected by " + counts[pair.Key] + " of " + snapshots.Count + " tools" +
                    (hidden == 0 ? "" : " · skipped by " + hidden);
            }
            return targets.Values.OrderBy(r => r.Priority == 0 ? int.MaxValue : r.Priority)
                .ThenBy(r => r.Key, StringComparer.Ordinal).Take(ToolProtocol.MaximumTargets).ToArray();
        }

        private static ToolTarget CloneRow(ToolTarget row) => new ToolTarget
            { Key = row.Key, Name = row.Name, Detail = row.Detail, Priority = row.Priority };

        private static string GroupWaiting(IEnumerable<ToolSnapshot> snapshots)
        {
            var waiting = snapshots.Where(s => !s.Working).GroupBy(s => s.Status).Select(g => g.Count() + " " + g.Key).Take(5).ToArray();
            return waiting.Length == 0 ? "" : string.Join("; ", waiting);
        }

        private bool CurrentGroup(IReadOnlyList<MyShipToolBase> tools, long revision, string targetKey,
            out MyShipToolBase[] ordered, out ToolSnapshot snapshot, out GroupView view)
        {
            ordered = ValidateGroup(tools);
            snapshot = GetGroupSnapshot(ordered);
            view = groupViews[GroupKey(ordered)];
            return snapshot.Managed && revision == snapshot.Revision &&
                (targetKey == null || snapshot.Targets.Any(r => r.Key == targetKey));
        }

        public bool MoveGroupPriority(IReadOnlyList<MyShipToolBase> tools, string targetKey, int direction, long revision)
        {
            MyShipToolBase[] ordered; ToolSnapshot snapshot; GroupView view;
            if (Profiles == null || !CurrentGroup(tools, revision, targetKey, out ordered, out snapshot, out view) ||
                !(ordered[0] is MyShipWelder) || (direction != -1 && direction != 1 && direction != int.MinValue)) return false;
            var keys = snapshot.Targets.Select(r => QueueTargetKey.Parse(r.Key)).ToList();
            int index = snapshot.Targets.FindIndex(r => r.Key == targetKey);
            int destination = direction == int.MinValue ? 0 : Math.Max(0, Math.Min(keys.Count - 1, index + direction));
            var selected = keys[index]; keys.RemoveAt(index); keys.Insert(destination, selected);
            if (Profiles.ReorderMany(ordered.Select(t => t.EntityId).ToArray(), keys, DateTime.UtcNow))
            { TouchGroup(ordered); Profiles.FlushDue(DateTime.UtcNow); }
            return true;
        }

        public bool ResetGroupPriorities(IReadOnlyList<MyShipToolBase> tools, long revision)
        {
            MyShipToolBase[] ordered; ToolSnapshot snapshot; GroupView view;
            if (Profiles == null || !CurrentGroup(tools, revision, null, out ordered, out snapshot, out view) || !(ordered[0] is MyShipWelder)) return false;
            if (Profiles.ClearMany(ordered.Select(t => t.EntityId).ToArray()))
            { TouchGroup(ordered); Profiles.FlushDue(DateTime.UtcNow); }
            return true;
        }

        public bool SetGroupIgnored(IReadOnlyList<MyShipToolBase> tools, string targetKey, bool ignored, long revision)
        {
            MyShipToolBase[] ordered; ToolSnapshot snapshot; GroupView view;
            if (Policies == null || !CurrentGroup(tools, revision, targetKey, out ordered, out snapshot, out view)) return false;
            if (Policies.SetIgnoredMany(ordered.Select(t => t.EntityId).ToArray(), QueueTargetKey.Parse(targetKey), ignored, DateTime.UtcNow))
            { TouchGroup(ordered); Policies.FlushDue(DateTime.UtcNow); }
            return true;
        }

        public bool SetGroupColorFilter(IReadOnlyList<MyShipToolBase> tools, string mode, string targetKey, long revision)
        {
            ToolColorMode filter;
            if (mode == "all") filter = ToolColorMode.All;
            else if (mode == "only") filter = ToolColorMode.Only;
            else if (mode == "except") filter = ToolColorMode.Except;
            else return false;
            MyShipToolBase[] ordered; ToolSnapshot snapshot; GroupView view;
            if (Policies == null || !CurrentGroup(tools, revision, filter == ToolColorMode.All ? null : targetKey, out ordered, out snapshot, out view)) return false;
            uint color = 0;
            if (filter != ToolColorMode.All && !view.Paint.TryGetValue(targetKey, out color)) return false;
            if (Policies.SetColorFilterMany(ordered.Select(t => t.EntityId).ToArray(), filter, color, DateTime.UtcNow))
            { TouchGroup(ordered); Policies.FlushDue(DateTime.UtcNow); }
            return true;
        }

        private void TouchGroup(IEnumerable<MyShipToolBase> tools)
        {
            foreach (var tool in tools)
            {
                var state = states.GetOrCreateValue(tool);
                state.Revision++; state.NextRows = DateTime.MinValue;
                RefreshStoredRows(tool, state);
            }
        }
    }
}
