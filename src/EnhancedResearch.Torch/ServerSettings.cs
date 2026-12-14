using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using EnhancedResearch.Core;

namespace EnhancedResearch.Torch
{
    public sealed class ServerSettings
    {
        public ResearchPolicy Timing { get; set; } = new ResearchPolicy();
        public double OnlineResearchMultiplier { get; set; } = 5;
        public double OfflineResearchGraceSeconds { get; set; } = 60;
        public bool AllowResearchBuyout { get; set; } = true;
        public ResearchPricing Pricing { get; set; } = new ResearchPricing();
        public EngineeringPolicy Engineering { get; set; } = new EngineeringPolicy();
        public CompanionPolicy Companion { get; set; } = new CompanionPolicy { AllowWorkshopUi = true };
        public bool AutoLoadWorkshopInterfaces { get; set; } = true;
        public bool EnableEnhancedIntegration { get; set; } = true;
        public bool SharedResearchGroups { get; set; } = true;
        public bool RespectVanillaResearch { get; set; } = false;
        public bool ExemptArmor { get; set; } = true;
        public bool FreeVanillaArmor { get; set; } = true;
        public bool FreeStarterInfrastructure { get; set; } = true;
        public bool ResearchTieredArmor { get; set; } = true;
        public string[] EnhancedModSources { get; set; } = ModResearchRules.DefaultEnhancedSources();
        public double ComponentFallbackTierMultiplier { get; set; } = 1.5;
        public double UnpricedComponentCreditsPerKg { get; set; } = 10;
        public List<BaselineOverride> BaselineOverrides { get; set; } = new List<BaselineOverride>();
        public double UpgradeDistanceMeters { get; set; } = 10;
        public bool EnableUpgrades { get; set; } = false;
        public bool AllowGridCargoForNonConveyorBlocks { get; set; } = false;
        public bool EnableShipWelderUpgrades { get; set; } = true;
        public double UpgradeIntervalSeconds { get; set; } = 5;
        public string[] ExemptDefinitions { get; set; } = StarterBlocks.Defaults().ToArray();

        public void Validate()
        {
            if (Timing == null || Pricing == null) throw new ArgumentException("Timing and credit settings are required.");
            Timing.Validate();
            if (!Finite(OnlineResearchMultiplier) || OnlineResearchMultiplier < 1 || OnlineResearchMultiplier > 100 ||
                !Finite(OfflineResearchGraceSeconds) || OfflineResearchGraceSeconds < 0 || OfflineResearchGraceSeconds > 600)
                throw new ArgumentException("Online research speed must be 1-100x; offline grace must be 0-600 seconds.");
            Pricing.Validate();
            if (Engineering == null) throw new ArgumentException("Engineering settings are required.");
            Engineering.Validate(Timing, Pricing);
            if (Companion == null) throw new ArgumentException("Companion settings are required.");
            Companion.Validate();
            if (EnhancedModSources == null || EnhancedModSources.Any(s => !ValidSource(s)) ||
                EnhancedModSources.Distinct(StringComparer.OrdinalIgnoreCase).Count() != EnhancedModSources.Length)
                throw new ArgumentException("Enhanced sources need unique Steam/ID, mod.io/ID or local/folder-name entries.");
            if (!Finite(ComponentFallbackTierMultiplier) || ComponentFallbackTierMultiplier < 1 || ComponentFallbackTierMultiplier > 100 ||
                !Finite(UnpricedComponentCreditsPerKg) || UnpricedComponentCreditsPerKg <= 0)
                throw new ArgumentException("Component tier multiplier must be 1-100; component SC/kg must be positive.");
            if (!Finite(UpgradeDistanceMeters) || UpgradeDistanceMeters <= 0 || UpgradeDistanceMeters > 50)
                throw new ArgumentException("Upgrade distance must be greater than zero and at most 50 metres.");
            if (!Finite(UpgradeIntervalSeconds) || UpgradeIntervalSeconds < 1 || UpgradeIntervalSeconds > 120)
                throw new ArgumentException("Ship upgrade interval must be 1-120 seconds.");
            if (ExemptDefinitions == null || ExemptDefinitions.Any(id => !ValidId(id)) ||
                ExemptDefinitions.Distinct(StringComparer.Ordinal).Count() != ExemptDefinitions.Length)
                throw new ArgumentException("Free blocks need unique MyObjectBuilder_Type/Subtype identifiers.");
            if (BaselineOverrides == null || BaselineOverrides.Any(o => o == null || !ValidId(o.DefinitionId) ||
                o.BaseCredits <= 0 || (o.BaseSeconds.HasValue && (!Finite(o.BaseSeconds.Value) || o.BaseSeconds <= 0))) ||
                BaselineOverrides.Select(o => o.DefinitionId).Distinct(StringComparer.Ordinal).Count() != BaselineOverrides.Count)
                throw new ArgumentException("Overrides need unique base definition IDs and positive values, or blank values for defaults.");
        }

        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        private static bool ValidSource(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.IndexOfAny(new[] { '\r', '\n' }) >= 0) return false;
            if (value.StartsWith("local/", StringComparison.OrdinalIgnoreCase)) return value.Length > 6;
            var parts = value.Split('/');
            ulong id;
            return parts.Length == 2 && (parts[0].Equals("Steam", StringComparison.OrdinalIgnoreCase) ||
                parts[0].Equals("mod.io", StringComparison.OrdinalIgnoreCase)) && ulong.TryParse(parts[1], out id) && id > 0;
        }
        private static bool ValidId(string id) { return id != null && Regex.IsMatch(id, @"\AMyObjectBuilder_[A-Za-z0-9_]+/[^/\r\n]*\z"); }
    }

    public sealed class BaselineOverride
    {
        public string DefinitionId { get; set; }
        public double? BaseSeconds { get; set; }
        public long? BaseCredits { get; set; }
    }
}
