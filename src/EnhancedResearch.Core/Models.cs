using System;
using System.Collections.Generic;

namespace EnhancedResearch.Core
{
    public sealed class Skill
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public int Tier { get; set; }
        public bool Quantum { get; set; }
        public int PcuWeight { get; set; }
        public string NormalCounterpartId { get; set; }
        public string BaseDefinitionId { get; set; }
        public double BuildSeconds { get; set; }
        public double ComponentValue { get; set; }
        public double? BaseSecondsOverride { get; set; }
        public long CreditCost { get; set; }
        public double? DurationSecondsOverride { get; set; }
        public bool LegacyRecord { get; set; }
        public bool ConsolidatesResearch { get; set; }
        public bool ShouldSerializeConsolidatesResearch() { return ConsolidatesResearch; }
        public string ReplacementSkillId { get; set; }
        public List<string> SplitSkillIds { get; set; } = new List<string>();
        public bool ShouldSerializeSplitSkillIds() { return SplitSkillIds.Count > 0; }
        public List<string> Prerequisites { get; set; } = new List<string>();
        public List<string> Unlocks { get; set; } = new List<string>();
    }

    public sealed class ResearchPolicy
    {
        public const double MaximumJobSeconds = 315360000; // Ten years, a persistence/DateTime safety bound.
        // Starting test values, not a change to any existing block balance.
        public double BaseSeconds { get; set; } = 300;
        public double SecondsPerBuildSecond { get; set; } = 2;
        public double SecondsPerMaterialRoot { get; set; } = 1;
        public double TierMultiplier { get; set; } = 1.5;
        public double QuantumMultiplier { get; set; } = 8;
        public double BaseTimeStepSeconds { get; set; } = 8;
        public double MinimumSeconds { get; set; } = 60;
        public double MaximumSeconds { get; set; } = 604800;
        public int QueueLimit { get; set; } = 50;

        public void Validate()
        {
            if (!Finite(BaseSeconds) || BaseSeconds <= 0 || !Finite(SecondsPerBuildSecond) || SecondsPerBuildSecond < 0 ||
                !Finite(SecondsPerMaterialRoot) || SecondsPerMaterialRoot < 0 ||
                !Finite(TierMultiplier) || TierMultiplier < 1 || TierMultiplier > 100 ||
                !Finite(QuantumMultiplier) || QuantumMultiplier < 1 || QuantumMultiplier > 100 ||
                !Finite(BaseTimeStepSeconds) || BaseTimeStepSeconds <= 0)
                throw new ArgumentException("Invalid research timing policy.");
            if (!Finite(MinimumSeconds) || !Finite(MaximumSeconds) || MinimumSeconds <= 0 ||
                MaximumSeconds < MinimumSeconds || MaximumSeconds * Math.Pow(TierMultiplier, 3) * QuantumMultiplier > MaximumJobSeconds ||
                QueueLimit < 1 || QueueLimit > 1000)
                throw new ArgumentException("Invalid research limits.");
        }

        internal static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
    }

    public sealed class CatalogSnapshot
    {
        public string Version { get; set; }
        public ResearchPolicy Timing { get; set; }
        public ResearchPricing Pricing { get; set; }
        public List<Skill> Skills { get; set; } = new List<Skill>();
    }

    public sealed class PlayerProgress
    {
        public int SchemaVersion { get; set; } = 1;
        public string CatalogVersion { get; set; }
        public ulong SteamId { get; set; }
        public DateTime LastEvaluatedUtc { get; set; }
        public long QueueRevision { get; set; }
        public ResearchBankJournal Bank { get; set; }
        public List<string> Completed { get; set; } = new List<string>();
        public List<CertificationAward> Certifications { get; set; } = new List<CertificationAward>();
        public List<ResearchPayment> Payments { get; set; } = new List<ResearchPayment>();
        public List<ResearchJob> Queue { get; set; } = new List<ResearchJob>();
        public List<ResearchJob> Suspended { get; set; } = new List<ResearchJob>();
    }

    public sealed class ResearchJob
    {
        public string SkillId { get; set; }
        public DateTime StartedUtc { get; set; }
        public double DurationSeconds { get; set; }
        public double ProgressSeconds { get; set; }
    }

    public sealed class CertificationAward
    {
        public string SkillId { get; set; }
        public DateTime CompletedUtc { get; set; }
    }

    public sealed class ResearchEstimate
    {
        public double DurationSeconds { get; internal set; }
        public long CreditCost { get; internal set; }
    }

    // Issued by a server payment adapter only, never accepted from a network client.
    public sealed class ResearchPayment
    {
        public string TransactionId { get; set; }
        public ulong SteamId { get; set; }
        public string SkillId { get; set; }
        public long Credits { get; set; }
        public long BankIdentityId { get; set; }
        public bool IsRush { get; set; }
    }

    public sealed class ResearchBankJournal
    {
        public string LedgerId { get; set; }
        public int LegacyPaymentCount { get; set; }
        public int ConfirmedPaymentCount { get; set; }
        public long IdentityId { get; set; }
        // An observation, never an instruction to overwrite the game's current balance.
        public long LastObservedBalance { get; set; }
        public DateTime BalanceObservedUtc { get; set; }
    }
}
