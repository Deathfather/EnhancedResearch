using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Weapons;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game;

namespace EnhancedWeldersGrinders
{
    // Transient value identity: no entity references, strings, blueprint hashes or inventory reservations.
    internal readonly struct CoordinationTargetKey : IEquatable<CoordinationTargetKey>
    {
        private readonly byte kind;
        private readonly long entity, preview;
        private readonly int x, y, z;
        private readonly MyDefinitionId definition;

        internal CoordinationTargetKey(byte kind, long entity, long preview, int x, int y, int z, MyDefinitionId definition)
        { this.kind = kind; this.entity = entity; this.preview = preview; this.x = x; this.y = y; this.z = z; this.definition = definition; }

        public bool Equals(CoordinationTargetKey other) => kind == other.kind && entity == other.entity && preview == other.preview &&
            x == other.x && y == other.y && z == other.z && definition == other.definition;
        public override bool Equals(object obj) => obj is CoordinationTargetKey && Equals((CoordinationTargetKey)obj);
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = kind;
                hash = hash * 397 ^ entity.GetHashCode(); hash = hash * 397 ^ preview.GetHashCode();
                hash = hash * 397 ^ x; hash = hash * 397 ^ y; hash = hash * 397 ^ z;
                return hash * 397 ^ definition.GetHashCode();
            }
        }
    }

    internal sealed partial class ToolState
    {
        public bool CoordinatedPhysical;
        public readonly List<MySlimBlock> CoordinationCandidates = new List<MySlimBlock>();
        public readonly List<CoordinationTargetKey> CoordinationKeys = new List<CoordinationTargetKey>();
        public readonly HashSet<MySlimBlock> CoordinationSeen = new HashSet<MySlimBlock>();
        public readonly Dictionary<CoordinationTargetKey, int> CoordinationRetry = new Dictionary<CoordinationTargetKey, int>();
        public readonly List<CoordinationTargetKey> CoordinationProjectionClaims = new List<CoordinationTargetKey>();
        public readonly Dictionary<CoordinationTargetKey, int> CoordinationProjectionRetry = new Dictionary<CoordinationTargetKey, int>();
    }

    internal sealed partial class ToolRuntime
    {
        internal const int CoordinationProbeLimit = 128;
        private readonly WelderTargetCoordinator<CoordinationTargetKey> coordinator = new WelderTargetCoordinator<CoordinationTargetKey>();
        private readonly Func<int> coordinationTime;

        public void PruneCoordination() => coordinator.Prune(coordinationTime());

        internal static CoordinationTargetKey PhysicalCoordinationKey(MySlimBlock block) =>
            new CoordinationTargetKey(0, block.CubeGrid.EntityId, 0, block.Position.X, block.Position.Y, block.Position.Z, block.BlockDefinition.Id);

        internal static CoordinationTargetKey ProjectedCoordinationKey(MyWelder.ProjectionRaycastData projection) =>
            new CoordinationTargetKey(1, projection.cubeProjector.EntityId, projection.hitCube.CubeGrid.EntityId,
                projection.hitCube.Position.X, projection.hitCube.Position.Y, projection.hitCube.Position.Z, projection.hitCube.BlockDefinition.Id);

        // Preserve the nominal capped per-target amount. Removing other owners' targets must
        // not transfer their work budget or increase the remaining target's native share.
        internal static float CoordinationIntegrityScale(float nominalScale, int nominalDivisor, int actualDivisor) =>
            nominalScale * Math.Max(1, Math.Min(4, actualDivisor)) / Math.Max(1, Math.Min(4, nominalDivisor));

        private void CoordinatePhysical(MyShipWelder tool, ToolState state, List<MySlimBlock> priorityOrder, int start, int take)
        {
            int now = coordinationTime();
            state.CoordinationCandidates.Clear(); state.CoordinationKeys.Clear(); state.CoordinationSeen.Clear();
            foreach (var retry in state.CoordinationRetry)
                if (unchecked((uint)(now - retry.Value)) >= 1000) state.CoordinationKeys.Add(retry.Key);
            foreach (var expired in state.CoordinationKeys) state.CoordinationRetry.Remove(expired);
            state.CoordinationKeys.Clear();
            bool retryOffered = false;
            if (priorityOrder != null)
                foreach (var block in priorityOrder)
                    OfferCoordinatedCandidate(state, block, now, ref retryOffered);
            else
                for (int i = 0; i < Math.Min(state.Candidates.Count, CoordinationProbeLimit); i++)
                    OfferCoordinatedCandidate(state, state.Candidates[(start + i) % state.Candidates.Count], now, ref retryOffered);

            var chosen = coordinator.Select(tool.EntityId, 0, state.CoordinationKeys, take, now);
            state.Selected.Clear();
            foreach (int index in chosen) state.Selected.Add(state.CoordinationCandidates[index]);
            state.CoordinatedPhysical = true;
            // Advance past a fully claimed window instead of repeatedly probing its first blocks.
            if (priorityOrder == null)
                state.Cursor = WorkPolicy.NextCursor(start, chosen.Length == 0 ? Math.Min(state.Candidates.Count, CoordinationProbeLimit) : Math.Max(1, chosen.Length), state.Candidates.Count);
            state.CoordinationCandidates.Clear(); state.CoordinationKeys.Clear(); state.CoordinationSeen.Clear();
        }

        private static void OfferCoordinatedCandidate(ToolState state, MySlimBlock block, int now, ref bool retryOffered)
        {
            if (state.CoordinationCandidates.Count >= CoordinationProbeLimit || !state.CoordinationSeen.Add(block)) return;
            var key = PhysicalCoordinationKey(block);
            int failed;
            if (state.CoordinationRetry.TryGetValue(key, out failed))
            {
                if (unchecked((uint)(now - failed)) < 1000)
                {
                    // Keep an occasional native attempt for component/conveyor recovery.
                    if (retryOffered || state.Attempts % 4 != 0) return;
                    retryOffered = true;
                }
                else state.CoordinationRetry.Remove(key);
            }
            state.CoordinationCandidates.Add(block); state.CoordinationKeys.Add(key);
        }

        private void ObserveCoordinatedPhysical(ToolState state, MySlimBlock block, bool changed, bool finished)
        {
            if (!state.CoordinatedPhysical) return;
            var key = PhysicalCoordinationKey(block);
            if (changed) state.CoordinationRetry.Remove(key);
            if (!changed || finished) coordinator.Release(state.Tool.EntityId, key);
            if (!changed && !finished && (state.CoordinationRetry.ContainsKey(key) || state.CoordinationRetry.Count < CoordinationProbeLimit))
                state.CoordinationRetry[key] = coordinationTime();
        }

        private MyWelder.ProjectionRaycastData[] CoordinateProjections(MyShipWelder tool, MyWelder.ProjectionRaycastData[] candidates)
        {
            var state = states.GetOrCreateValue(tool);
            int now = coordinationTime(), retryDelay = Math.Max(3000, Settings.ProjectionScanIntervalMs * 2);
            state.CoordinationKeys.Clear();
            foreach (var retry in state.CoordinationProjectionRetry)
                if (unchecked((uint)(now - retry.Value)) >= (uint)retryDelay) state.CoordinationKeys.Add(retry.Key);
            foreach (var expired in state.CoordinationKeys) state.CoordinationProjectionRetry.Remove(expired);
            state.CoordinationKeys.Clear();
            int count = Math.Min(CoordinationProbeLimit, candidates.Length);
            var offered = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                var key = ProjectedCoordinationKey(candidates[i]);
                if (state.CoordinationProjectionRetry.ContainsKey(key)) continue;
                state.CoordinationKeys.Add(key); offered.Add(i);
            }
            int take = Math.Min(Settings.MaxProjectedBlocksPerPulse, Math.Min(count, CoordinationProbeLimit - state.CoordinationProjectionRetry.Count));
            var chosen = coordinator.Select(tool.EntityId, 1, state.CoordinationKeys, take,
                now, true);
            var result = new MyWelder.ProjectionRaycastData[chosen.Length];
            for (int i = 0; i < chosen.Length; i++)
            {
                int index = chosen[i];
                result[i] = candidates[offered[index]];
                var key = state.CoordinationKeys[index];
                state.CoordinationProjectionClaims.Add(key);
                if (state.CoordinationProjectionRetry.Count < CoordinationProbeLimit)
                    state.CoordinationProjectionRetry[key] = now;
            }
            state.CoordinationKeys.Clear();
            return result;
        }

        private void FinishProjectionCoordination(ToolState state, bool nativeResult, Exception error)
        {
            // False means native Activate queued no placement. A partial-success result cannot
            // identify individual queued blocks, so keep those short leases conservatively.
            // The owner's longer local backoff lets equipped helpers take over after expiry.
            if ((!nativeResult || error != null) && state.Tool != null)
                foreach (var key in state.CoordinationProjectionClaims) coordinator.Release(state.Tool.EntityId, key);
            state.CoordinationProjectionClaims.Clear();
        }
    }
}
