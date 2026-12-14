using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.EntityComponents;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace EnhancedWeldersGrinders
{
    internal sealed class WorkObservation
    {
        public MySlimBlock Block;
        public float Integrity;
        public BoneSignature BoneSignature;
        public QueueTargetKey Key;
    }

    internal sealed partial class ToolState
    {
        public readonly List<WorkObservation> Progress = new List<WorkObservation>();
        public readonly List<ToolTarget> Rows = new List<ToolTarget>();
        public readonly Dictionary<string, uint> Paint = new Dictionary<string, uint>(StringComparer.Ordinal);
        public readonly List<ToolTarget> ProjectionRows = new List<ToolTarget>();
        public readonly Dictionary<string, uint> ProjectionPaint = new Dictionary<string, uint>(StringComparer.Ordinal);
        public readonly List<QueueTargetKey> ProjectionKeys = new List<QueueTargetKey>();
        public readonly Dictionary<QueueTargetKey, DateTime> RetryAfter = new Dictionary<QueueTargetKey, DateTime>();
        public bool ExternalWork, ActualWork, ProgressTruncated;
        public bool ResearchDeniedTargets;
        public string ResearchReason = "";
        public DateTime LastPulse, LastPlacement, NextRows, ProjectionRowsAt, ViewUntil, RowsAt;
        public long Revision = 1;
        public string Current = "", Waiting = "", RowSignature = "";
        public int Attempts;
    }

    internal sealed partial class ToolRuntime
    {
        private sealed class BlueprintStamp { public string Hash; }
        private readonly ConditionalWeakTable<MyCubeGrid, BlueprintStamp> blueprints = new ConditionalWeakTable<MyCubeGrid, BlueprintStamp>();
        private readonly Dictionary<long, WeakReference<MyShipToolBase>> known = new Dictionary<long, WeakReference<MyShipToolBase>>();
        private KeyValuePair<long, WeakReference<MyShipToolBase>>[] knownSnapshot = new KeyValuePair<long, WeakReference<MyShipToolBase>>[0];
        private DateTime nextKnownSnapshot;
        private DateTime nextRegistryCleanup;
        public QueueProfiles Profiles { get; set; }
        public ToolPolicies Policies { get; set; }
        public string SuspendedReason { get; set; }

        public IEnumerable<MyShipToolBase> KnownTools()
        {
            if (DateTime.UtcNow >= nextKnownSnapshot)
            { knownSnapshot = known.ToArray(); nextKnownSnapshot = DateTime.UtcNow.AddSeconds(1); }
            foreach (var pair in knownSnapshot)
            {
                MyShipToolBase tool;
                if (!pair.Value.TryGetTarget(out tool) || tool.Closed || tool.MarkedForClose) { known.Remove(pair.Key); continue; }
                yield return tool;
            }
        }

        private void Register(MyShipToolBase tool)
        {
            if (tool.EntityId == 0 || known.ContainsKey(tool.EntityId)) return;
            if (known.Count >= 4096 && DateTime.UtcNow >= nextRegistryCleanup)
            { nextRegistryCleanup = DateTime.UtcNow.AddMinutes(1); foreach (var ignored in KnownTools()) { } }
            if (known.Count < 4096) known.Add(tool.EntityId, new WeakReference<MyShipToolBase>(tool));
        }

        private static QueueTargetKey Key(MySlimBlock block) => QueueTargetKey.Physical(block.CubeGrid.EntityId,
            block.Position.X, block.Position.Y, block.Position.Z, block.BlockDefinition.Id.ToString());

        private QueueTargetKey ProjectionKey(MyWelder.ProjectionRaycastData projection)
        {
            var grid = projection.hitCube.CubeGrid;
            BlueprintStamp stamp;
            if (!blueprints.TryGetValue(grid, out stamp))
            {
                // Hash at most 8192 blueprint blocks once per projection entity. Large blueprints
                // still build natively, but cannot create persistent per-block projection priorities.
                stamp = new BlueprintStamp();
                if (grid.BlocksCount <= 8192)
                {
                    var blocks = grid.CubeBlocks.OrderBy(b => b.Position.X).ThenBy(b => b.Position.Y).ThenBy(b => b.Position.Z);
                    var text = new StringBuilder().Append(grid.GridSize.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    foreach (var block in blocks) text.Append(block.Position).Append('|').Append(block.BlockDefinition.Id)
                        .Append('|').Append(block.Orientation).Append('\n');
                    using (var sha = SHA256.Create()) stamp.Hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-", "").ToLowerInvariant();
                }
                blueprints.Add(grid, stamp);
            }
            if (stamp.Hash == null) return default(QueueTargetKey);
            var projectedBlock = projection.hitCube;
            return QueueTargetKey.Projected(projection.cubeProjector.EntityId, stamp.Hash, projectedBlock.Position.X, projectedBlock.Position.Y, projectedBlock.Position.Z, projectedBlock.BlockDefinition.Id.ToString());
        }

        private static uint Paint(MySlimBlock block) => block.ColorMaskHSV.PackHSVToUint();
        private bool Allowed(MyShipToolBase tool, MySlimBlock block, QueueTargetKey key) => Policies == null || Policies.Allows(tool.EntityId, key, Paint(block));
        private bool HasPriorities(MyShipToolBase tool) => Profiles != null && Profiles.HasPriorities(tool.EntityId);

        private void PreparePresentation(MyShipToolBase tool, ToolState state)
        {
            if (tool.CubeGrid == null || MySession.Static == null) return;
            Register(tool);
            state.ExternalWork = false;
            state.LastPulse = DateTime.UtcNow;
            state.Attempts++;
            foreach (var expired in state.RetryAfter.Where(p => p.Value <= DateTime.UtcNow).Select(p => p.Key).ToArray()) state.RetryAfter.Remove(expired);
            state.ProjectionKeys.Clear();
            if (HasPriorities(tool))
            {
                var seen = state.Candidates.Select(Key).Take(QueueProfiles.MaximumObservationKeys).ToArray();
                var removed = new List<QueueTargetKey>();
                foreach (var key in Profiles.Snapshot(tool.EntityId))
                {
                    MyEntity entity;
                    if (!MyEntities.TryGetEntityById(key.EntityId, out entity)) continue; // May be streamed/unloaded.
                    if (key.IsProjected)
                    {
                        var projector = entity as Sandbox.Game.Entities.Blocks.MyProjectorBase;
                        if (projector == null || projector.Closed || projector.ProjectedGrid == null) { removed.Add(key); continue; }
                        var projected = projector.ProjectedGrid.GetCubeBlock(new Vector3I(key.X, key.Y, key.Z));
                        if (projected == null || projected.BlockDefinition.Id.ToString() != key.DefinitionId) { removed.Add(key); continue; }
                        var currentKey = ProjectionKey(new MyWelder.ProjectionRaycastData(BuildCheckResult.OK, projected, projector));
                        if (!currentKey.Equals(key)) { removed.Add(key); continue; }
                        var actual = projector.CubeGrid.GetCubeBlock(projector.CubeGrid.WorldToGridInteger(projector.ProjectedGrid.GridIntegerToWorld(projected.Position)));
                        if (actual != null && actual.BlockDefinition.Id == projected.BlockDefinition.Id) removed.Add(key);
                        continue;
                    }
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed) { removed.Add(key); continue; }
                    var block = grid.GetCubeBlock(new Vector3I(key.X, key.Y, key.Z));
                    if (block == null || block.BlockDefinition.Id.ToString() != key.DefinitionId ||
                        (block.IsFullIntegrity && !block.HasDeformation && block.MaxDeformation <= 0.0001f && block.StockpileEmpty)) removed.Add(key);
                }
                Profiles.Observe(tool.EntityId, seen, removed, DateTime.UtcNow);
            }
            Policies?.Observe(tool.EntityId, DateTime.UtcNow);
            // Keep excluded native candidates in the player list, but never submit them to native work.
            if (DateTime.UtcNow < state.ViewUntil && DateTime.UtcNow >= state.NextRows)
            {
                state.RowsAt = DateTime.UtcNow;
                state.NextRows = DateTime.UtcNow.AddSeconds(1);
                state.Rows.Clear(); state.Paint.Clear();
                foreach (var block in state.Candidates.OrderBy(b => Profiles?.Priority(tool.EntityId, Key(b)) ?? int.MaxValue).Take(ToolProtocol.MaximumTargets))
                    AddRow(tool, state, block, Key(block), false);
                if (DateTime.UtcNow - state.ProjectionRowsAt < TimeSpan.FromSeconds(1.5))
                    foreach (var row in state.ProjectionRows.Take(ToolProtocol.MaximumTargets - state.Rows.Count))
                    { state.Rows.Add(row); state.Paint[row.Key] = state.ProjectionPaint[row.Key]; }
                UpdateRevision(state);
            }
            if (Policies != null)
            {
                var filter = Policies.ColorFilter(tool.EntityId);
                bool ignored = Policies.HasIgnoredTargets(tool.EntityId);
                if (filter.Mode != ToolColorMode.All || ignored)
                    state.Candidates.RemoveAll(b => !filter.Allows(Paint(b)) || (ignored && Policies.IsIgnored(tool.EntityId, Key(b))));
            }
        }

        private List<MySlimBlock> PriorityBatch(MyShipToolBase tool, ToolState state, int take, int offered = 0)
        {
            if (Profiles == null || !HasPriorities(tool) || state.Candidates.Count == 0) return null;
            // Reserve occasional native attempts for missing components so conveyor delivery still
            // happens. A blocked first choice never monopolizes every activation.
            var inventory = tool.GetInventory();
            if (offered < take) offered = take;
            var result = Profiles.Select(tool.EntityId, state.Candidates, Key, offered, ref state.Cursor,
                block => !state.RetryAfter.ContainsKey(Key(block)) && (block.CanContinueBuild(inventory) || block.HasDeformation || block.MaxDeformation > 0.0001f));
            if (result.Count < offered)
            {
                int start = WorkPolicy.BatchStart(state.Cursor, state.Candidates.Count);
                for (int i = 0; i < state.Candidates.Count && result.Count < offered; i++)
                {
                    var block = state.Candidates[(start + i) % state.Candidates.Count];
                    if (!result.Contains(block)) result.Add(block);
                }
            }
            else if (take > 1 && state.Attempts % 4 == 0)
            {
                var blocked = state.Candidates.FirstOrDefault(b => !result.Take(take).Contains(b) && !b.CanContinueBuild(inventory));
                if (blocked != null)
                {
                    result.Remove(blocked);
                    result.Insert(Math.Min(take - 1, result.Count), blocked);
                    if (result.Count > offered) result.RemoveAt(result.Count - 1);
                }
            }
            return result;
        }

        private void CaptureProgress(MyShipToolBase tool, ToolState state, HashSet<MySlimBlock> targets)
        {
            state.Progress.Clear();
            state.ProgressTruncated = targets.Count > 64;
            if (tool.CubeGrid == null || MySession.Static == null) return;
            foreach (var block in targets.Take(64))
            {
                var bones = tool is MyShipWelder ? ToolBoneObservation.Capture(block) : default(BoneSignature);
                if (tool is MyShipWelder && !bones.Available) state.ProgressTruncated = true;
                state.Progress.Add(new WorkObservation { Block = block, Integrity = block.Integrity, BoneSignature = bones, Key = Key(block) });
            }
        }

        private void FinishPresentation(ToolState state, bool nativeResult, Exception error)
        {
            var tool = state.Tool;
            if (tool?.CubeGrid == null || MySession.Static == null) return;
            state.ActualWork = false;
            state.Waiting = "";
            var finished = new List<QueueTargetKey>();
            foreach (var observation in state.Progress)
            {
                var block = observation.Block;
                bool gone = block.CubeGrid.Closed || block.CubeGrid.GetCubeBlock(block.Position) != block;
                bool changed = tool is MyShipWelder
                    ? block.Integrity > observation.Integrity || ToolBoneObservation.Capture(block).ChangedFrom(observation.BoneSignature)
                    : gone || block.Integrity < observation.Integrity;
                if (changed) { state.ActualWork = true; state.Current = Name(block); }
                if (changed) state.RetryAfter.Remove(observation.Key);
                else if (state.RetryAfter.Count < 128) state.RetryAfter[observation.Key] = DateTime.UtcNow.AddSeconds(1);
                if (gone || (block.IsFullIntegrity && !block.HasDeformation && block.MaxDeformation <= 0.0001f && block.StockpileEmpty)) finished.Add(observation.Key);
                ObserveCoordinatedPhysical(state, block, changed, gone ||
                    (block.IsFullIntegrity && !block.HasDeformation && block.MaxDeformation <= 0.0001f && block.StockpileEmpty));
            }
            if (tool is MyShipWelder && !state.ActualWork && state.Progress.Count > 0)
            {
                var inventory = tool.GetInventory();
                var missing = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var observation in state.Progress)
                {
                    var block = observation.Block;
                    if (!block.IsFullIntegrity && !block.CanContinueBuild(inventory)) block.GetMissingComponents(missing);
                }
                if (missing.Count > 0)
                    state.Waiting = "Waiting for components or conveyor delivery. Needed to finish: " +
                        string.Join(", ", missing.OrderBy(x => x.Key, StringComparer.Ordinal).Take(6).Select(x => ComponentName(x.Key) + " ×" + x.Value)) + ".";
                else state.Waiting = "Waiting for native build, ownership, safe-zone or world-limit checks.";
            }
            if (tool is MyShipWelder && !state.ActualWork && state.Progress.Count == 0 && state.ProjectionKeys.Count > 0)
                state.Waiting = nativeResult ? "Waiting for native projected placement." : "Waiting for projected components or native placement checks.";
            if (error != null) state.Waiting = "Native operation interrupted; retrying on the next activation.";
            else if (!state.ActualWork && state.ResearchDeniedTargets) state.Waiting = "Research required for one or more reachable blocks.";
            if (HasPriorities(tool)) Profiles.Observe(tool.EntityId, state.Progress.Select(p => p.Key), finished, DateTime.UtcNow);
            state.Progress.Clear(); // Never retain a physical target between native pulses.
        }

        // A projection's Activate return value only means its build request was queued. Count
        // actual successful placement later, after the native projector server method runs.
        internal void ProjectionBuilt(long builder, string name)
        {
            WeakReference<MyShipToolBase> reference; MyShipToolBase tool;
            if (!known.TryGetValue(builder, out reference) || !reference.TryGetTarget(out tool)) return;
            var state = states.GetOrCreateValue(tool);
            state.LastPlacement = DateTime.UtcNow; state.Current = name;
        }

        private void ObserveProjections(MyShipWelder tool, ToolState state, MyWelder.ProjectionRaycastData[] result)
        {
            if (tool.CubeGrid == null || MySession.Static == null) return;
            if (DateTime.UtcNow >= state.ViewUntil && !HasPriorities(tool)) return;
            state.Rows.RemoveAll(r => r.Key.StartsWith("P|", StringComparison.Ordinal));
            state.ProjectionRows.Clear(); state.ProjectionPaint.Clear(); state.ProjectionRowsAt = DateTime.UtcNow;
            foreach (var projection in result.Take(QueueProfiles.MaximumObservationKeys))
            {
                var key = ProjectionKey(projection);
                if (!key.IsValid) continue;
                state.ProjectionKeys.Add(key);
                if (state.Rows.Count < ToolProtocol.MaximumTargets && !state.Rows.Any(r => r.Key == key.ToString()))
                {
                    AddRow(tool, state, projection.hitCube, key, true);
                    state.ProjectionRows.Add(state.Rows[state.Rows.Count - 1]);
                    state.ProjectionPaint[key.ToString()] = Paint(projection.hitCube);
                }
            }
            Profiles?.Observe(tool.EntityId, state.ProjectionKeys, new QueueTargetKey[0], DateTime.UtcNow);
            UpdateRevision(state);
        }

        private MyWelder.ProjectionRaycastData[] PriorityProjections(MyShipWelder tool, MyWelder.ProjectionRaycastData[] result,
            int offered = 0, bool deferRetry = false)
        {
            bool priority = HasPriorities(tool);
            bool ignored = Policies != null && Policies.HasIgnoredTargets(tool.EntityId);
            var filter = Policies?.ColorFilter(tool.EntityId) ?? default(ToolColorFilter);
            if (!priority && !ignored && filter.Mode == ToolColorMode.All) return null;
            var allowed = result.Where(p => {
                if (!filter.Allows(Paint(p.hitCube))) return false;
                if (!ignored) return true;
                var key = ProjectionKey(p);
                return !key.IsValid || !Policies.IsIgnored(tool.EntityId, key);
            }).ToArray();
            var state = states.GetOrCreateValue(tool);
            if (priority && allowed.All(p => ProjectionKey(p).IsValid))
            {
                var inventory = tool.GetInventory();
                int budget = offered > 0 ? offered : Settings.MaxProjectedBlocksPerPulse;
                var selected = Profiles.Select(tool.EntityId, allowed, ProjectionKey, Math.Min(allowed.Length, budget), ref state.ProjectionCursor,
                    p => !state.RetryAfter.ContainsKey(ProjectionKey(p)) && (MySession.Static.CreativeMode || (p.hitCube.BlockDefinition.Components.Length > 0 && inventory.ContainItems(1, p.hitCube.BlockDefinition.Components[0].Definition.Id))));
                if (selected.Count == 0 && allowed.Length > 0)
                    selected.Add(allowed[WorkPolicy.BatchStart(state.ProjectionCursor++, allowed.Length)]); // Keep native conveyor requests alive.
                else if (selected.Count > 1 && state.Attempts % 4 == 0)
                {
                    var blocked = allowed.Where(p => !selected.Any(s => ReferenceEquals(s.hitCube, p.hitCube)))
                        .Where(p => p.hitCube.BlockDefinition.Components.Length > 0 && !inventory.ContainItems(1, p.hitCube.BlockDefinition.Components[0].Definition.Id)).Take(1).ToArray();
                    if (blocked.Length > 0) selected[Math.Min(selected.Count, Settings.MaxProjectedBlocksPerPulse) - 1] = blocked[0];
                }
                if (!deferRetry)
                    foreach (var item in selected) if (state.RetryAfter.Count < 128) state.RetryAfter[ProjectionKey(item)] = DateTime.UtcNow.AddSeconds(2);
                return selected.ToArray();
            }
            if (allowed.Length == result.Length) return null;
            int take = offered > 0 ? Math.Min(allowed.Length, offered) : Settings.BatchWelders ? Math.Min(allowed.Length, Settings.MaxProjectedBlocksPerPulse) : allowed.Length;
            int start = WorkPolicy.BatchStart(state.ProjectionCursor, allowed.Length);
            var batch = new MyWelder.ProjectionRaycastData[take];
            for (int i = 0; i < take; i++) batch[i] = allowed[(start + i) % allowed.Length];
            state.ProjectionCursor = WorkPolicy.NextCursor(start, take, allowed.Length);
            return batch;
        }

        private void AddRow(MyShipToolBase tool, ToolState state, MySlimBlock block, QueueTargetKey key, bool projected)
        {
            uint paint = Paint(block);
            bool allowed = Allowed(tool, block, key);
            string detail = !allowed ? "Skipped by target/color filter" : projected ? "Projected; native placement checks" : tool is MyShipWelder ?
                (block.CanContinueBuild(tool.GetInventory()) || block.HasDeformation ? "Ready" : "Waiting for components/checks") : "Ready to grind";
            int rank = Profiles?.Priority(tool.EntityId, key) ?? int.MaxValue;
            state.Rows.Add(new ToolTarget { Key = key.ToString(), Name = Name(block) + " (" + block.Position.X + ", " + block.Position.Y + ", " + block.Position.Z + ")",
                Detail = detail, Priority = rank == int.MaxValue ? 0 : rank + 1 });
            state.Paint[key.ToString()] = paint;
        }

        private static string Name(MySlimBlock block) => Clean(block.FatBlock is MyTerminalBlock terminal ? terminal.CustomName.ToString() : block.BlockDefinition.DisplayNameText);
        private static string Clean(string value) => (value ?? "Block").Replace('\r', ' ').Replace('\n', ' ');
        private static string ComponentName(string subtype)
        {
            var definition = MyDefinitionManager.Static.GetComponentDefinition(new MyDefinitionId(typeof(MyObjectBuilder_Component), subtype));
            return Clean(definition?.DisplayNameText ?? subtype);
        }

        private static void UpdateRevision(ToolState state)
        {
            string signature = string.Join("\n", state.Rows.Select(r => r.Key + ":" + (state.Paint.TryGetValue(r.Key, out var color) ? color.ToString(CultureInfo.InvariantCulture) : "")));
            if (signature != state.RowSignature) { state.RowSignature = signature; state.Revision++; }
        }

        public ToolSnapshot GetSnapshot(MyShipToolBase tool)
        {
            bool handled = Handles(tool);
            if (handled) Register(tool);
            var state = states.GetOrCreateValue(tool);
            state.ViewUntil = DateTime.UtcNow.AddSeconds(3);
            bool fresh = DateTime.UtcNow - state.LastPulse < TimeSpan.FromSeconds(1.5);
            bool external = fresh && state.ExternalWork;
            var snapshot = new ToolSnapshot { ToolId = tool.EntityId, Name = Clean(tool.CustomName.ToString()), Managed = handled && !external,
                Revision = state.Revision, Radius = tool.DetectorSphere.Radius, CenterX = tool.DetectorSphere.Center.X,
                CenterY = tool.DetectorSphere.Center.Y, CenterZ = tool.DetectorSphere.Center.Z };
            bool armed = tool.Enabled || tool.IsShooting;
            bool powered = tool.ResourceSink != null && tool.ResourceSink.IsPoweredByType(MyResourceDistributorComponent.ElectricityId);
            snapshot.Working = SuspendedReason == null && handled && armed && tool.IsFunctional && powered &&
                ((fresh && state.ActualWork) || DateTime.UtcNow - state.LastPlacement < TimeSpan.FromSeconds(0.6));
            snapshot.Status = !handled ? "Native tool" : fresh && state.ResearchReason.Length > 0 ? "Research required / unavailable" : SuspendedReason != null ? "Work suspended — preferences unavailable" : external ? "Research upgrade / external control" : !armed ? "Disabled" :
                !tool.IsFunctional ? "Damaged / nonfunctional" : !powered ? "No power" : !tool.CheckSafeZoneInteraction(tool.OwnerId) ? "Blocked by safe zone" :
                snapshot.Working ? (tool is MyShipWelder ? "Welding" : "Grinding") : fresh && state.Waiting.Length > 0 ? "Waiting" : "Idle — armed";
            snapshot.Current = snapshot.Working ? state.Current : "";
            snapshot.Waiting = fresh && state.ResearchReason.Length > 0 ? state.ResearchReason : SuspendedReason ?? (fresh ? state.Waiting : "");
            if (Policies != null)
            {
                var filter = Policies.ColorFilter(tool.EntityId);
                snapshot.PolicySummary = filter.Mode == ToolColorMode.All ? "All paint colors" :
                    filter.Mode == ToolColorMode.Only ? "Only chosen paint" : "Except chosen paint";
                int ignored = Policies.IgnoredCount(tool.EntityId);
                if (ignored > 0) snapshot.PolicySummary += " · " + ignored + (ignored == 1 ? " skipped target" : " skipped targets");
            }
            if (fresh && DateTime.UtcNow - state.RowsAt < TimeSpan.FromSeconds(1.5))
                foreach (var row in state.Rows) snapshot.Targets.Add(new ToolTarget { Key = row.Key, Name = row.Name, Detail = row.Detail, Priority = row.Priority });
            return snapshot;
        }

        public ToolVisualState GetVisualState(MyShipToolBase tool)
        {
            ToolState state;
            bool managed = Handles(tool);
            bool fresh = states.TryGetValue(tool, out state) && DateTime.UtcNow - state.LastPulse < TimeSpan.FromSeconds(1.5);
            bool external = fresh && state.ExternalWork;
            bool powered = tool.ResourceSink != null && tool.ResourceSink.IsPoweredByType(MyResourceDistributorComponent.ElectricityId);
            return new ToolVisualState { ToolId = tool.EntityId, Managed = managed && !external && (state == null || !state.ProgressTruncated),
                Working = SuspendedReason == null && managed && !external && tool.IsFunctional && (tool.Enabled || tool.IsShooting) && powered &&
                    ((fresh && state.ActualWork) || (state != null && DateTime.UtcNow - state.LastPlacement < TimeSpan.FromSeconds(0.6))) };
        }

        public bool MovePriority(MyShipToolBase tool, string targetKey, int direction, long revision)
        {
            if (!(tool is MyShipWelder) || Profiles == null || !Handles(tool)) return false;
            var state = states.GetOrCreateValue(tool);
            if (!HasCurrentRows(state) || revision != state.Revision || !state.Rows.Any(r => r.Key == targetKey)) return false;
            if (direction != -1 && direction != 1 && direction != int.MinValue) return false;
            var order = state.Rows.Select(r => QueueTargetKey.Parse(r.Key)).ToList();
            int index = state.Rows.FindIndex(r => r.Key == targetKey);
            int destination = direction == int.MinValue ? 0 : Math.Max(0, Math.Min(order.Count - 1, index + direction));
            var key = order[index]; order.RemoveAt(index); order.Insert(destination, key);
            bool changed = Profiles.Reorder(tool.EntityId, order, DateTime.UtcNow);
            if (changed) { state.Revision++; state.NextRows = DateTime.MinValue; RefreshStoredRows(tool, state); Profiles.FlushDue(DateTime.UtcNow); }
            return true;
        }

        public bool ResetPriorities(MyShipToolBase tool, long revision)
        {
            var state = states.GetOrCreateValue(tool);
            if (revision != state.Revision || Profiles == null || !(tool is MyShipWelder) || !Handles(tool)) return false;
            bool changed = Profiles.Clear(tool.EntityId);
            if (changed) { state.Revision++; state.NextRows = DateTime.MinValue; Profiles.FlushDue(DateTime.UtcNow); }
            if (changed) RefreshStoredRows(tool, state);
            return true;
        }

        public bool SetIgnored(MyShipToolBase tool, string targetKey, bool ignored, long revision)
        {
            var state = states.GetOrCreateValue(tool);
            if (!Handles(tool) || Policies == null || !HasCurrentRows(state) || revision != state.Revision || !state.Rows.Any(r => r.Key == targetKey)) return false;
            bool changed = Policies.SetIgnored(tool.EntityId, QueueTargetKey.Parse(targetKey), ignored, DateTime.UtcNow);
            if (changed) { state.Revision++; state.NextRows = DateTime.MinValue; Policies.FlushDue(DateTime.UtcNow); }
            if (changed) RefreshStoredRows(tool, state);
            return true;
        }

        public bool SetColorFilter(MyShipToolBase tool, string mode, string targetKey, long revision)
        {
            var state = states.GetOrCreateValue(tool);
            if (!Handles(tool) || Policies == null || revision != state.Revision) return false;
            ToolColorMode filter;
            if (mode == "all") filter = ToolColorMode.All;
            else if (mode == "only") filter = ToolColorMode.Only;
            else if (mode == "except") filter = ToolColorMode.Except;
            else return false;
            uint color = 0;
            if (filter != ToolColorMode.All && (!HasCurrentRows(state) || !state.Rows.Any(r => r.Key == targetKey) ||
                !state.Paint.TryGetValue(targetKey, out color))) return false;
            bool changed = Policies.SetColorFilter(tool.EntityId, filter, color, DateTime.UtcNow);
            if (changed) { state.Revision++; state.NextRows = DateTime.MinValue; Policies.FlushDue(DateTime.UtcNow); }
            if (changed) RefreshStoredRows(tool, state);
            return true;
        }

        public bool ResetColorFilter(MyShipToolBase tool) => SetColorFilter(tool, "all", "", states.GetOrCreateValue(tool).Revision);

        private static bool HasCurrentRows(ToolState state)
        {
            DateTime now = DateTime.UtcNow;
            // A UI request renews demand, not evidence. Only native activations refresh these
            // timestamps; retained values from an unobserved or inactive tool cannot authorize edits.
            return now - state.LastPulse < TimeSpan.FromSeconds(1.5) && now - state.RowsAt < TimeSpan.FromSeconds(1.5);
        }

        private void RefreshStoredRows(MyShipToolBase tool, ToolState state)
        {
            foreach (var row in state.Rows)
            {
                var key = QueueTargetKey.Parse(row.Key);
                int rank = Profiles?.Priority(tool.EntityId, key) ?? int.MaxValue;
                row.Priority = rank == int.MaxValue ? 0 : rank + 1;
                uint paint;
                if (Policies != null && state.Paint.TryGetValue(row.Key, out paint))
                    row.Detail = Policies.Allows(tool.EntityId, key, paint) ? "Allowed; native checks apply" : "Skipped by target/color filter";
            }
            var sorted = state.Rows.OrderBy(r => r.Priority == 0 ? int.MaxValue : r.Priority).ToArray();
            state.Rows.Clear(); state.Rows.AddRange(sorted); UpdateRevision(state);
        }
    }
}
