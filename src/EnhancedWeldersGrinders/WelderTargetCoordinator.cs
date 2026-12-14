using System;
using System.Collections.Generic;

namespace EnhancedWeldersGrinders
{
    /// <summary>
    /// Short leases for value-only native target identities. Keys must distinguish physical/projected
    /// grid, cell and definition. No entities, inventories, groups or persistent preferences belong here.
    /// </summary>
    internal sealed class WelderTargetCoordinator<TKey> where TKey : IEquatable<TKey>
    {
        public const int MaximumClaims = 32768;
        public const int MaximumTools = 4096;
        public const int MaximumClaimsPerTool = 128;
        public const int MaximumSelections = 64;
        public const int MaximumCandidates = 4096;
        public const int DefaultLeaseMilliseconds = 1500;
        public const int MaximumLeaseMilliseconds = 2000;

        private struct Claim
        {
            public long Owner;
            public byte Channel;
            public int RenewedAt;
        }
        private sealed class ToolClaims { public readonly List<TKey> Targets = new List<TKey>(); }
        private readonly object gate = new object();
        private readonly Dictionary<TKey, Claim> claims = new Dictionary<TKey, Claim>();
        private readonly Dictionary<long, ToolClaims> tools = new Dictionary<long, ToolClaims>();
        private readonly List<TKey> expired = new List<TKey>();
        private readonly HashSet<TKey> selectedKeys = new HashSet<TKey>();
        private readonly int leaseMilliseconds, cleanupMilliseconds;
        private bool pruned;
        private int lastPrune;

        public WelderTargetCoordinator(int leaseMilliseconds = DefaultLeaseMilliseconds)
        {
            if (leaseMilliseconds < 1 || leaseMilliseconds > MaximumLeaseMilliseconds)
                throw new ArgumentOutOfRangeException(nameof(leaseMilliseconds), "Welder leases must last between 1 and 2000 simulation milliseconds.");
            this.leaseMilliseconds = leaseMilliseconds;
            cleanupMilliseconds = Math.Min(250, leaseMilliseconds);
        }

        public int ClaimCount { get { lock (gate) return claims.Count; } }
        public int ToolCount { get { lock (gate) return tools.Count; } }

        /// <summary>
        /// Returns original candidate indices in their supplied order. Candidates must already be
        /// allowed and in native reach. Other live owners are never a fallback. Unselected own claims
        /// are released only in this channel (0 physical, 1 projected); retainUnselected preserves
        /// pending asynchronous projection claims until their existing lease expires. Pending mode
        /// skips every live claim, including this tool's own, to avoid queuing duplicate placements.
        /// Capacity limits return fewer candidates rather than allowing duplicate work. No world scan
        /// or file I/O.
        /// </summary>
        public int[] Select(long toolId, byte channel, IReadOnlyList<TKey> orderedCandidateIds, int take,
            int nowSimulationMs, bool retainUnselected = false)
        {
            RequireTool(toolId);
            if (channel > 1) throw new ArgumentOutOfRangeException(nameof(channel));
            if (orderedCandidateIds == null) throw new ArgumentNullException(nameof(orderedCandidateIds));
            int count = orderedCandidateIds.Count;
            if (count > MaximumCandidates) throw new ArgumentException("The coordination candidate window exceeds 4096 targets.", nameof(orderedCandidateIds));
            if (take < 0 || take > MaximumSelections) throw new ArgumentOutOfRangeException(nameof(take));
            // Copy before mutation, without formatting/allocating target identities. The input array
            // is not retained after this call. Native value keys require no reference/null checks.
            var candidates = new TKey[count];
            for (int i = 0; i < count; i++)
            {
                TKey key = orderedCandidateIds[i]; RequireTarget(key); candidates[i] = key;
            }
            lock (gate)
            {
                if (!pruned || Elapsed(nowSimulationMs, lastPrune) >= (uint)cleanupMilliseconds) PruneCore(nowSimulationMs);
                ToolClaims owned;
                if (!retainUnselected && tools.TryGetValue(toolId, out owned))
                {
                    for (int i = owned.Targets.Count - 1; i >= 0; i--)
                    {
                        TKey target = owned.Targets[i];
                        if (claims[target].Channel != channel) continue;
                        claims.Remove(target); owned.Targets.RemoveAt(i);
                    }
                    // Reuse the owner's short list when this pulse replaces all physical claims.
                    // An empty owner is removed before returning if no replacement is available.
                }
                var selected = new List<int>(Math.Min(take, count));
                selectedKeys.Clear();
                for (int i = 0; i < count && selected.Count < take; i++)
                {
                    TKey target = candidates[i];
                    if (selectedKeys.Contains(target)) continue;
                    Claim other;
                    if (claims.TryGetValue(target, out other))
                    {
                        if (Elapsed(nowSimulationMs, other.RenewedAt) >= (uint)leaseMilliseconds) RemoveClaim(target, other);
                        else if (!retainUnselected && other.Owner == toolId && other.Channel == channel)
                        {
                            other.RenewedAt = nowSimulationMs; claims[target] = other;
                            selectedKeys.Add(target); selected.Add(i); continue;
                        }
                        else continue;
                    }
                    if (claims.Count >= MaximumClaims) continue;
                    if (!tools.TryGetValue(toolId, out owned))
                    {
                        if (tools.Count >= MaximumTools) continue;
                        owned = new ToolClaims(); tools.Add(toolId, owned);
                    }
                    if (owned.Targets.Count >= MaximumClaimsPerTool) continue;
                    claims.Add(target, new Claim { Owner = toolId, Channel = channel, RenewedAt = nowSimulationMs });
                    owned.Targets.Add(target); selectedKeys.Add(target); selected.Add(i);
                }
                if (tools.TryGetValue(toolId, out owned) && owned.Targets.Count == 0) tools.Remove(toolId);
                selectedKeys.Clear();
                return selected.ToArray();
            }
        }

        /// <summary>Checks one target, expiring that key alone; does not scan the global lease store.</summary>
        public bool IsClaimedByOther(long toolId, TKey targetId, int nowSimulationMs)
        {
            RequireTool(toolId); RequireTarget(targetId);
            lock (gate)
            {
                Claim claim;
                if (!claims.TryGetValue(targetId, out claim)) return false;
                if (Elapsed(nowSimulationMs, claim.RenewedAt) >= (uint)leaseMilliseconds)
                { RemoveClaim(targetId, claim); return false; }
                return claim.Owner != toolId;
            }
        }

        /// <summary>Yields a target after no progress, blocked checks or an interrupted native attempt.</summary>
        public bool Release(long toolId, TKey targetId)
        {
            RequireTool(toolId); RequireTarget(targetId);
            lock (gate)
            {
                Claim claim;
                if (!claims.TryGetValue(targetId, out claim) || claim.Owner != toolId) return false;
                RemoveClaim(targetId, claim); return true;
            }
        }

        /// <summary>Releases both channels without searching any other tool or native entity.</summary>
        public int ReleaseTool(long toolId)
        {
            RequireTool(toolId);
            lock (gate)
            {
                ToolClaims owned;
                if (!tools.TryGetValue(toolId, out owned)) return 0;
                int removed = owned.Targets.Count;
                foreach (TKey target in owned.Targets) claims.Remove(target);
                tools.Remove(toolId); return removed;
            }
        }

        /// <summary>Expires the bounded value table only; never searches the game world.</summary>
        public void Prune(int nowSimulationMs) { lock (gate) PruneCore(nowSimulationMs); }
        private void PruneCore(int nowSimulationMs)
        {
            expired.Clear();
            foreach (var pair in claims)
                if (Elapsed(nowSimulationMs, pair.Value.RenewedAt) >= (uint)leaseMilliseconds) expired.Add(pair.Key);
            foreach (TKey target in expired) RemoveClaim(target, claims[target]);
            expired.Clear(); lastPrune = nowSimulationMs; pruned = true;
        }
        private void RemoveClaim(TKey target, Claim claim)
        {
            claims.Remove(target);
            ToolClaims owned;
            if (tools.TryGetValue(claim.Owner, out owned))
            {
                owned.Targets.Remove(target);
                if (owned.Targets.Count == 0) tools.Remove(claim.Owner);
            }
        }
        private static uint Elapsed(int now, int before) => unchecked((uint)(now - before));
        private static void RequireTool(long toolId)
        { if (toolId == 0) throw new ArgumentException("A live welder identity is required.", nameof(toolId)); }
        private static void RequireTarget(TKey key)
        { if (!typeof(TKey).IsValueType && (object)key == null) throw new ArgumentException("A coordination target identity is required.", nameof(key)); }
    }
}
