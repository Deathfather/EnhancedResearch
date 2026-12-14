using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Xml.Serialization;

namespace EnhancedWeldersGrinders
{
    public sealed class ToolOverride
    {
        [XmlAttribute] public string DefinitionId { get; set; } = "";
        [XmlAttribute] public double SpeedMultiplier { get; set; } = 1;
        [XmlAttribute] public bool Exclude { get; set; }
    }

    public sealed class Settings
    {
        public bool Enabled { get; set; } = true;
        public bool BatchWelders { get; set; } = true;
        public bool CoordinateWelderGroups { get; set; } = true;
        public bool BatchGrinders { get; set; } = true;
        public int MaxTargetsPerPulse { get; set; } = 4;
        public bool PreserveAggregateWork { get; set; } = true;
        public double MaxBatchWorkMultiplier { get; set; } = 8;
        public int ProjectionScanIntervalMs { get; set; } = 750;
        public int MaxProjectedBlocksPerPulse { get; set; } = 4;
        public double WelderSpeedMultiplier { get; set; } = 1;
        public double GrinderSpeedMultiplier { get; set; } = 1;
        public bool EnhancedTierScaling { get; set; } = true;
        public double TierSpeedMultiplier { get; set; } = 1.5;
        public int DiagnosticsIntervalSeconds { get; set; }
        public List<ToolOverride> Overrides { get; set; } = new List<ToolOverride>();

        public void Validate()
        {
            Range(MaxTargetsPerPulse, 1, 64, nameof(MaxTargetsPerPulse));
            Range(MaxBatchWorkMultiplier, 1, 64, nameof(MaxBatchWorkMultiplier));
            Range(MaxProjectedBlocksPerPulse, 1, 64, nameof(MaxProjectedBlocksPerPulse));
            Range(ProjectionScanIntervalMs, 0, 10000, nameof(ProjectionScanIntervalMs));
            Range(WelderSpeedMultiplier, 0.05, 32, nameof(WelderSpeedMultiplier));
            Range(GrinderSpeedMultiplier, 0.05, 32, nameof(GrinderSpeedMultiplier));
            Range(TierSpeedMultiplier, 1, 4, nameof(TierSpeedMultiplier));
            Range(DiagnosticsIntervalSeconds, 0, 3600, nameof(DiagnosticsIntervalSeconds));
            if (Overrides == null || Overrides.Count > 4096) throw new ArgumentException("Invalid tool overrides.");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in Overrides)
            {
                if (item == null || !Regex.IsMatch(item.DefinitionId ?? "", @"^MyObjectBuilder_Ship(Welder|Grinder)/[^\s/]+$") ||
                    !unique.Add(item.DefinitionId)) throw new ArgumentException("Overrides require unique ship-tool definition IDs.");
                Range(item.SpeedMultiplier, 0.05, 128, "Override speed");
            }
        }

        private static void Range(double value, double min, double max, string name)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
                throw new ArgumentException(name + " must be between " + min + " and " + max + ".");
        }
    }
}
