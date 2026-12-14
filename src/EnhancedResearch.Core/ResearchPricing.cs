using System;
using System.Linq;

namespace EnhancedResearch.Core
{
    public sealed class ResearchPricing
    {
        public long BaseCredits { get; set; } = 1000;
        public double ComponentValueFraction { get; set; } = 0.01;
        public double CreditsPerBuildSecond { get; set; } = 2;
        public decimal TierMultiplier { get; set; } = 1.5m;
        public decimal QuantumMultiplier { get; set; } = 8m;
        public long BaseCreditStep { get; set; } = 8;

        public void Validate()
        {
            if (BaseCredits <= 0 || BaseCreditStep <= 0 || TierMultiplier < 1 || TierMultiplier > 100 ||
                QuantumMultiplier < 1 || QuantumMultiplier > 100 ||
                !ResearchPolicy.Finite(ComponentValueFraction) || ComponentValueFraction < 0 ||
                !ResearchPolicy.Finite(CreditsPerBuildSecond) || CreditsPerBuildSecond < 0)
                throw new ArgumentException("Invalid research pricing configuration.");
        }

        public long Quote(int tier, double buildSeconds, double componentValue, bool quantum, long? baseCreditsOverride = null)
        {
            Validate();
            if (tier < 0 || tier > 3 || !ResearchPolicy.Finite(buildSeconds) || buildSeconds < 0 ||
                !ResearchPolicy.Finite(componentValue) || componentValue < 0 || baseCreditsOverride <= 0)
                throw new ArgumentException("Invalid construction effort.");
            decimal baseline = baseCreditsOverride ?? checked((long)Math.Ceiling(BaseCredits +
                componentValue * ComponentValueFraction + buildSeconds * CreditsPerBuildSecond));
            baseline = Math.Ceiling(baseline / BaseCreditStep) * BaseCreditStep;
            for (int i = 0; i < tier; i++) baseline *= TierMultiplier;
            // Multiples of 8 at T0 keep all three default 1.5x steps exact in whole Space Credits.
            long normal = checked((long)Math.Ceiling(baseline));
            return checked((long)Math.Ceiling(normal * (quantum ? QuantumMultiplier : 1m)));
        }
    }
}
