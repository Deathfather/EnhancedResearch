using System;
using System.Collections.Generic;
using System.Threading;

namespace EnhancedResearch.Core
{
    // Only intervals actually observed by this server earn a bonus. Downtime is baseline.
    public sealed class ResearchPresenceClock : IResearchTrainingClock
    {
        private sealed class Interval
        {
            public DateTime Start;
            public DateTime End;
        }

        private sealed class Presence
        {
            public readonly List<Interval> Intervals = new List<Interval>();
            public DateTime LastEvent;
            public bool Online;
        }

        private readonly object gate = new object();
        private readonly Dictionary<ulong, Presence> players = new Dictionary<ulong, Presence>();
        private readonly double rate;
        private readonly TimeSpan grace;
        private long revision;

        public ResearchPresenceClock(double onlineRate, double graceSeconds)
        {
            if (!ResearchPolicy.Finite(onlineRate) || onlineRate < 1 || onlineRate > 100)
                throw new ArgumentOutOfRangeException(nameof(onlineRate), "Online research speed must be 1-100x.");
            if (!ResearchPolicy.Finite(graceSeconds) || graceSeconds < 0 || graceSeconds > 600)
                throw new ArgumentOutOfRangeException(nameof(graceSeconds), "Offline grace must be 0-600 seconds.");
            rate = onlineRate;
            grace = TimeSpan.FromSeconds(graceSeconds);
        }

        public long Revision { get { return Interlocked.Read(ref revision); } }

        public double RateAt(ulong id, DateTime now)
        {
            lock (gate)
            {
                if (players.TryGetValue(id, out var player))
                    foreach (var period in player.Intervals)
                    {
                        if (period.Start > now) break;
                        if (now < period.End) return rate;
                    }
                return 1;
            }
        }

        public void Join(ulong id, DateTime now)
        {
            if (id == 0 || rate == 1) return;
            lock (gate)
            {
                if (!players.TryGetValue(id, out var player))
                    players.Add(id, player = new Presence());
                if (player.Online) return;
                now = now < player.LastEvent ? player.LastEvent : now;
                var last = player.Intervals.Count > 0 ? player.Intervals[player.Intervals.Count - 1] : null;
                if (last != null && now <= last.End) last.End = DateTime.MaxValue;
                else player.Intervals.Add(new Interval { Start = now, End = DateTime.MaxValue });
                player.LastEvent = now;
                player.Online = true;
                Interlocked.Increment(ref revision);
            }
        }

        public void Leave(ulong id, DateTime now)
        {
            lock (gate)
            {
                if (!players.TryGetValue(id, out var player) || !player.Online) return;
                now = now < player.LastEvent ? player.LastEvent : now;
                player.Intervals[player.Intervals.Count - 1].End = now.Add(grace);
                player.LastEvent = now;
                player.Online = false;
                Interlocked.Increment(ref revision);
            }
        }

        public double BonusSeconds(ulong id, DateTime from, DateTime to)
        {
            if (to <= from) return 0;
            lock (gate)
            {
                if (!players.TryGetValue(id, out var player)) return 0;
                double bonus = 0;
                foreach (var period in player.Intervals)
                {
                    if (period.Start >= to) break;
                    DateTime start = period.Start > from ? period.Start : from;
                    DateTime end = period.End < to ? period.End : to;
                    if (end > start) bonus += (end - start).TotalSeconds * (rate - 1);
                }
                return bonus;
            }
        }

        public DateTime Finish(ulong id, DateTime from, double workSeconds)
        {
            if (workSeconds <= 0) return from;
            lock (gate)
            {
                if (players.TryGetValue(id, out var player))
                    foreach (var period in player.Intervals)
                    {
                        if (period.End <= from) continue;
                        if (period.Start > from)
                        {
                            double gap = (period.Start - from).TotalSeconds;
                            if (workSeconds <= gap) return AddSeconds(from, workSeconds);
                            workSeconds -= gap;
                            from = period.Start;
                        }
                        double capacity = (period.End - from).TotalSeconds * rate;
                        if (workSeconds <= capacity) return AddSeconds(from, workSeconds / rate);
                        workSeconds -= capacity;
                        from = period.End;
                    }
                return AddSeconds(from, workSeconds);
            }
        }

        public void ForgetThrough(ulong id, DateTime savedThrough)
        {
            lock (gate)
            {
                if (!players.TryGetValue(id, out var player)) return;
                player.Intervals.RemoveAll(interval => interval.End <= savedThrough);
                if (!player.Online && player.Intervals.Count == 0) players.Remove(id);
            }
        }

        private static DateTime AddSeconds(DateTime start, double seconds)
        {
            double ticks = Math.Ceiling(seconds * TimeSpan.TicksPerSecond);
            return ticks >= DateTime.MaxValue.Ticks - start.Ticks ? DateTime.MaxValue : start.AddTicks((long)ticks);
        }
    }
}
