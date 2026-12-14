using System;
using System.Text.RegularExpressions;

namespace EnhancedWeldersGrinders
{
    public static class WorkPolicy
    {
        private static readonly Regex EnhancedTools = new Regex(@"\A(Large|Small)Ship(Welder|Grinder)(Reskin)?T([123])\z", RegexOptions.CultureInvariant);

        public static int EnhancedTier(string subtype)
        {
            var match = EnhancedTools.Match(subtype ?? "");
            return match.Success ? int.Parse(match.Groups[4].Value) : 0;
        }

        public static double TierFactor(int tier, double multiplier)
        {
            if (tier < 0 || tier > 3) throw new ArgumentOutOfRangeException(nameof(tier));
            return Math.Pow(multiplier, tier);
        }

        public static int BatchStart(int cursor, int count) => count == 0 ? 0 : cursor % count;
        public static int NextCursor(int start, int taken, int count) => count == 0 ? 0 : (start + taken) % count;

        // The native tool shares one pulse across at most four targets. Concentrate
        // the same nominal work into the selected batch, without banking idle time.
        public static float WorkCompensation(int candidates, int selected, int nativeDivisor, int batchDivisor, double cap = double.MaxValue)
        {
            if (candidates <= 0 || selected <= 0) return 1;
            return (float)Math.Min(cap, (double)candidates / selected * Math.Max(1, Math.Min(4, batchDivisor)) /
                Math.Max(1, Math.Min(4, nativeDivisor)));
        }

        public static float BoneCompensation(int candidates, int selected, double cap)
        {
            return candidates <= 0 || selected <= 0 ? 1 : (float)Math.Min(cap, (double)candidates / selected);
        }

        public static bool ProjectionDue(int now, int last, bool scanned, int interval)
        {
            return !scanned || unchecked((uint)(now - last)) >= (uint)interval;
        }
    }
}
