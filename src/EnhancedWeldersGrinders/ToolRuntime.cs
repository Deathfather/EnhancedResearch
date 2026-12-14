using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using NLog;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using VRage.Game.Entity;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game;

namespace EnhancedWeldersGrinders
{
    internal sealed partial class ToolState
    {
        public ToolState() { }
        public readonly List<MySlimBlock> Candidates = new List<MySlimBlock>();
        public readonly HashSet<MySlimBlock> Selected = new HashSet<MySlimBlock>();
        public HashSet<MySlimBlock> Original;
        public int Cursor;
        public int ProjectionCursor;
        public bool ProjectionScanned;
        public int LastProjectionScan;
        public bool InUse;
        public float Scale = 1;
        public float BoneScale = 1;
        public float BaseSpeed = 1;
        public int NativeDivisor;
        public long Started;
        public DateTime NextDiagnostic;
        public ToolDiagnosticSample Diagnostic;
        public MyShipToolBase Tool;
    }

    internal sealed partial class ToolRuntime
    {
        private sealed class BlockOrder : IComparer<MySlimBlock>
        {
            public int Compare(MySlimBlock x, MySlimBlock y)
            {
                int n = x.CubeGrid.EntityId.CompareTo(y.CubeGrid.EntityId);
                if (n != 0) return n;
                n = x.Position.X.CompareTo(y.Position.X);
                if (n != 0) return n;
                n = x.Position.Y.CompareTo(y.Position.Y);
                return n != 0 ? n : x.Position.Z.CompareTo(y.Position.Z);
            }
        }

        private static readonly BlockOrder Order = new BlockOrder();
        private readonly ConditionalWeakTable<MyShipToolBase, ToolState> states = new ConditionalWeakTable<MyShipToolBase, ToolState>();
        private readonly Dictionary<MyDefinitionId, float> speeds = new Dictionary<MyDefinitionId, float>();
        private readonly HashSet<MyDefinitionId> excluded = new HashSet<MyDefinitionId>();
        public readonly Settings Settings;
        public int TieredDefinitions { get; private set; }
        private long pulses, detected, selected, projectionScans, projectionSkips, elapsedTicks;

        public ToolRuntime(Settings settings, IEnumerable<MyCubeBlockDefinition> definitions) : this(settings, definitions, null) { }

        internal ToolRuntime(Settings settings, IEnumerable<MyCubeBlockDefinition> definitions, Func<int> coordinationClock)
        {
            coordinationTime = coordinationClock ?? (() => MySandboxGame.TotalGamePlayTimeInMilliseconds);
            settings.Validate();
            Settings = settings;
            var overrides = new Dictionary<string, ToolOverride>(StringComparer.Ordinal);
            foreach (var item in settings.Overrides) overrides.Add(item.DefinitionId, item);
            foreach (var definition in definitions)
            {
                bool welder = definition is MyShipWelderDefinition;
                if (!welder && !(definition is MyShipGrinderDefinition)) continue;
                string type = definition.Id.TypeId.ToString();
                string subtype = definition.Id.SubtypeName;
                int knownTier = WorkPolicy.EnhancedTier(subtype);
                bool enhanced = knownTier != 0 && ToolIdentity.EnhancedSource(definition.Context) &&
                    subtype.Contains(welder ? "ShipWelder" : "ShipGrinder");
                ToolOverride item;
                bool custom = overrides.TryGetValue(definition.Id.ToString(), out item);
                if (!ToolIdentity.BaseTool(type, subtype) && !enhanced && !custom) continue;
                int tier = settings.EnhancedTierScaling && enhanced ? knownTier : 0;
                double factor = WorkPolicy.TierFactor(tier, settings.TierSpeedMultiplier);
                if (custom)
                {
                    if (item.Exclude) excluded.Add(definition.Id);
                    factor = item.SpeedMultiplier;
                }
                if (tier > 0 && !excluded.Contains(definition.Id)) TieredDefinitions++;
                speeds[definition.Id] = (float)(factor * (welder ? settings.WelderSpeedMultiplier : settings.GrinderSpeedMultiplier));
            }
        }

        public bool Handles(MyShipToolBase tool) => Settings.Enabled && speeds.Count != 0 && tool?.SlimBlock?.BlockDefinition != null &&
            speeds.ContainsKey(tool.BlockDefinition.Id) && !excluded.Contains(tool.BlockDefinition.Id);

        public ToolState Prepare(MyShipToolBase tool, ref HashSet<MySlimBlock> targets)
        {
            if (!Handles(tool)) return null;
            var state = states.GetOrCreateValue(tool);
            if (state.InUse) return null;
            float speed;
            if (!speeds.TryGetValue(tool.BlockDefinition.Id, out speed)) speed = 1;
            state.Scale = speed;
            state.BaseSpeed = speed;
            state.Original = targets;
            state.Started = Settings.DiagnosticsIntervalSeconds > 0 ? Stopwatch.GetTimestamp() : 0;
            state.InUse = true;
            state.Tool = tool;
            state.ResearchDeniedTargets = ResearchPatches.HasDeniedTargets(tool);
            try
            {
                bool welder = tool is MyShipWelder;
                bool batch = welder ? Settings.BatchWelders : Settings.BatchGrinders;
                if (batch || tool.CubeGrid != null)
                {
                    int nativeDivisor = 0;
                    foreach (var block in targets)
                    {
                        if (block == null) continue;
                        if (!welder || (block != tool.SlimBlock && !block.IsFullIntegrity)) nativeDivisor++;
                        var grid = block.CubeGrid;
                        if (grid == null || grid.Closed || grid.MarkedForClose || grid.Physics == null || !grid.Physics.Enabled ||
                            grid.GetCubeBlock(block.Position) != block || block == tool.SlimBlock) continue;
                        if (welder)
                        {
                            if (block.IsFullIntegrity && !block.HasDeformation && block.MaxDeformation <= 0.0001f && block.StockpileEmpty) continue;
                            if (!ResearchPatches.CanWeld(tool, block.BlockDefinition.Id)) { state.ResearchDeniedTargets = true; continue; }
                        }
                        else if (grid.Immune || !grid.Editable) continue;
                        state.Candidates.Add(block);
                    }
                    // Only sort live candidates. Never retain target snapshots between pulses.
                    state.Candidates.Sort(Order);
                    PreparePresentation(tool, state);
                    int count = state.Candidates.Count;
                    nativeDivisor = welder ? state.Candidates.Count(b => !b.IsFullIntegrity) : count;
                    bool coordinate = welder && Settings.CoordinateWelderGroups && tool.EntityId != 0;
                    bool constrained = batch || coordinate || (welder && HasPriorities(tool));
                    int take = constrained ? Math.Min(count, Settings.MaxTargetsPerPulse) : count;
                    int start = WorkPolicy.BatchStart(state.Cursor, count);
                    int batchDivisor = 0;
                    var priorityBatch = welder ? PriorityBatch(tool, state, take, coordinate ? Math.Min(count, CoordinationProbeLimit) : take) : null;
                    for (int i = 0; i < take; i++)
                    {
                        var block = priorityBatch != null ? priorityBatch[i] : state.Candidates[(start + i) % count];
                        state.Selected.Add(block);
                        if (!welder || !block.IsFullIntegrity) batchDivisor++;
                    }
                    if (priorityBatch == null) state.Cursor = WorkPolicy.NextCursor(start, take, count);
                    int nominalBatchDivisor = batchDivisor;
                    if (coordinate)
                    {
                        CoordinatePhysical((MyShipWelder)tool, state, priorityBatch, start, take);
                        batchDivisor = state.Selected.Count(b => !b.IsFullIntegrity);
                    }
                    state.NativeDivisor = Math.Max(1, Math.Min(4, nativeDivisor));
                    if (Settings.PreserveAggregateWork && (batch || priorityBatch != null))
                    {
                        state.Scale *= WorkPolicy.WorkCompensation(count, take, nativeDivisor, nominalBatchDivisor, Settings.MaxBatchWorkMultiplier);
                        state.BoneScale = WorkPolicy.BoneCompensation(count, take, Settings.MaxBatchWorkMultiplier);
                    }
                    if (coordinate) state.Scale = CoordinationIntegrityScale(state.Scale, nominalBatchDivisor, batchDivisor);
                    targets = state.Selected;
                }
                CaptureProgress(tool, state, targets);
                pulses++;
                detected += state.Original.Count;
                selected += targets.Count;
                if (Settings.DiagnosticsIntervalSeconds > 0 && DateTime.UtcNow >= state.NextDiagnostic)
                {
                    state.NextDiagnostic = DateTime.UtcNow.AddSeconds(Math.Max(5, Settings.DiagnosticsIntervalSeconds));
                    state.Tool = tool;
                    try { state.Diagnostic = ToolDiagnostics.Capture(state, targets); }
                    catch (Exception error) { LogManager.GetCurrentClassLogger().Warn(error, "Tool diagnostic capture failed; normal tool work is unchanged."); }
                }
                return state;
            }
            catch
            {
                Finish(state, ref targets);
                throw;
            }
        }

        public void Finish(ToolState state, ref HashSet<MySlimBlock> targets, bool worked = false, Exception error = null)
        {
            if (state == null) return;
            targets = state.Original;
            FinishProjectionCoordination(state, worked, error);
            bool observationFailed = false;
            try { FinishPresentation(state, worked, error); }
            catch (Exception displayError) { observationFailed = true; LogManager.GetCurrentClassLogger().Warn(displayError, "Tool status update failed; native work is unchanged."); }
            if (state.CoordinatedPhysical && state.Tool != null && (observationFailed || error != null || state.Tool.CubeGrid == null))
                foreach (var block in state.Selected) coordinator.Release(state.Tool.EntityId, PhysicalCoordinationKey(block));
            if (state.Started != 0) elapsedTicks += Stopwatch.GetTimestamp() - state.Started;
            if (state.Diagnostic != null)
            {
                try { ToolDiagnostics.Report(state.Tool, state.Diagnostic, worked, error); }
                catch (Exception diagnosticError) { LogManager.GetCurrentClassLogger().Warn(diagnosticError, "Tool diagnostic report failed; normal tool work is unchanged."); }
            }
            state.Diagnostic = null;
            state.Tool = null;
            state.Original = null;
            state.Scale = 1;
            state.BoneScale = 1;
            state.InUse = false;
            state.Candidates.Clear();
            state.Selected.Clear();
            state.Progress.Clear();
            state.CoordinatedPhysical = false;
            state.CoordinationCandidates.Clear(); state.CoordinationKeys.Clear(); state.CoordinationSeen.Clear();
        }

        public void ReportSuppressed(MyShipToolBase tool)
        {
            if (!Handles(tool)) return;
            if (tool.EntityId != 0) coordinator.ReleaseTool(tool.EntityId);
            var state = states.GetOrCreateValue(tool);
            if (state.ResearchReason.Length > 0) { state.ExternalWork = false; state.LastPulse = DateTime.UtcNow; return; }
            state.ExternalWork = true;
            state.LastPulse = DateTime.UtcNow;
            if (Settings.DiagnosticsIntervalSeconds == 0) return;
            if (DateTime.UtcNow < state.NextDiagnostic) return;
            state.NextDiagnostic = DateTime.UtcNow.AddSeconds(Math.Max(5, Settings.DiagnosticsIntervalSeconds));
            LogManager.GetCurrentClassLogger().Info("Tool diagnostic: entity {0} [{1}] native activation suppressed by Research upgrade mode or another plugin; batching did not run.",
                tool.EntityId, tool.BlockDefinition.Id);
        }

        public float Scale(float native, MyShipToolBase tool)
        {
            ToolState state;
            return states.TryGetValue(tool, out state) && state.InUse ? native * state.Scale : native;
        }

        public float ScaleBones(float native, MyShipToolBase tool)
        {
            ToolState state;
            return states.TryGetValue(tool, out state) && state.InUse ? native * state.BoneScale : native;
        }

        public bool BeginProjection(MyShipWelder tool)
        {
            if (!Handles(tool) || (!Settings.BatchWelders && !Settings.CoordinateWelderGroups && !HasPriorities(tool))) return true;
            var state = states.GetOrCreateValue(tool);
            // A failed selected batch must not spend components on projections
            // while an omitted physical block could still be welded.
            if (state.InUse && HasDeferredPhysicalWork(tool, state))
            {
                projectionSkips++;
                return false;
            }
            int now = MySandboxGame.TotalGamePlayTimeInMilliseconds;
            if (!WorkPolicy.ProjectionDue(now, state.LastProjectionScan, state.ProjectionScanned, Settings.ProjectionScanIntervalMs))
            {
                projectionSkips++;
                return false;
            }
            state.LastProjectionScan = now;
            state.ProjectionScanned = true;
            projectionScans++;
            return true;
        }

        private bool HasDeferredPhysicalWork(MyShipWelder tool, ToolState state)
        {
            var inventory = tool.GetInventory();
            foreach (var block in state.Candidates)
            {
                if (state.Selected.Contains(block) || block.CubeGrid.Closed ||
                    block.CubeGrid.GetCubeBlock(block.Position) != block) continue;
                if (Settings.CoordinateWelderGroups && coordinator.IsClaimedByOther(tool.EntityId, PhysicalCoordinationKey(block), coordinationTime())) return true;
                if (!block.CanContinueBuild(inventory) && !block.HasDeformation && block.MaxDeformation <= 0.0001f) continue;
                float amount = MySession.Static.WelderSpeedMultiplier * state.BaseSpeed / state.NativeDivisor;
                bool? rising = block.ComponentStack.WillFunctionalityRise(amount);
                if (rising != true || MySession.Static.CheckLimitsAndNotify(block.BuiltBy, block.BlockDefinition.GetLimitType(),
                    block.BlockDefinition.PCU - MyCubeBlockDefinition.PCU_CONSTRUCTION_STAGE_COST)) return true;
            }
            return false;
        }

        public void LimitProjections(MyShipWelder tool, ref MyWelder.ProjectionRaycastData[] result)
        {
            if (!Handles(tool) || result == null) return;
            var state = states.GetOrCreateValue(tool);
            ObserveProjections(tool, state, result);
            bool coordinate = Settings.CoordinateWelderGroups && tool.EntityId != 0;
            var filtered = PriorityProjections(tool, result, coordinate ? CoordinationProbeLimit : 0, coordinate);
            if (filtered != null) result = filtered;
            else
            {
                if (!Settings.BatchWelders && !coordinate && !HasPriorities(tool)) return;
                if (!coordinate && result.Length <= Settings.MaxProjectedBlocksPerPulse && !HasPriorities(tool)) return;
                Array.Sort(result, (a, b) => Order.Compare(a.hitCube, b.hitCube));
                int start = WorkPolicy.BatchStart(state.ProjectionCursor, result.Length);
                int offered = coordinate ? CoordinationProbeLimit : Settings.MaxProjectedBlocksPerPulse;
                var batch = new MyWelder.ProjectionRaycastData[Math.Min(result.Length, offered)];
                for (int i = 0; i < batch.Length; i++) batch[i] = result[(start + i) % result.Length];
                state.ProjectionCursor = WorkPolicy.NextCursor(start, batch.Length, result.Length);
                result = batch;
            }
            if (coordinate)
            {
                result = CoordinateProjections(tool, result);
                // Only actual selected placements enter retry tracking, never the offered alternatives.
                if (HasPriorities(tool))
                    foreach (var item in result)
                    {
                        var key = ProjectionKey(item);
                        if (key.IsValid && state.RetryAfter.Count < 128) state.RetryAfter[key] = DateTime.UtcNow.AddSeconds(2);
                    }
            }
        }

        public string Metrics() => string.Format("{0} pulses; {1} detected / {2} processed targets; {3} projection scans / {4} deferred; {5:F2} ms measured tool work.",
            pulses, detected, selected, projectionScans, projectionSkips, elapsedTicks * 1000.0 / Stopwatch.Frequency);
    }
}
