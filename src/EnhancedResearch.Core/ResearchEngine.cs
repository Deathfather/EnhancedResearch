using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    public interface IResearchTrainingClock
    {
        long Revision { get; }
        double BonusSeconds(ulong id, DateTime from, DateTime to);
        DateTime Finish(ulong id, DateTime from, double workSeconds);
        void ForgetThrough(ulong id, DateTime savedThrough);
    }

    // Server-owned state. No construction, repair, upgrade, or block-use events affect research.
    public sealed class ResearchEngine
    {
        public SkillCatalog Catalog { get; private set; }
        public ResearchEngine PreviousEngine { get; private set; }
        private readonly ResearchPolicy policy;
        private readonly IResearchTrainingClock training;
        internal int QueueLimit { get { return policy.QueueLimit; } }

        public ResearchEngine(SkillCatalog catalog, ResearchPolicy policy, ResearchEngine previousEngine = null)
            : this(catalog, policy, previousEngine, null) { }

        public ResearchEngine(SkillCatalog catalog, ResearchPolicy policy, ResearchEngine previousEngine,
            IResearchTrainingClock training)
        {
            Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            PreviousEngine = previousEngine;
            this.training = training;
            policy.Validate();
            this.policy = new ResearchPolicy {
                BaseSeconds = policy.BaseSeconds, SecondsPerBuildSecond = policy.SecondsPerBuildSecond,
                SecondsPerMaterialRoot = policy.SecondsPerMaterialRoot, TierMultiplier = policy.TierMultiplier,
                QuantumMultiplier = policy.QuantumMultiplier, BaseTimeStepSeconds = policy.BaseTimeStepSeconds,
                MinimumSeconds = policy.MinimumSeconds, MaximumSeconds = policy.MaximumSeconds,
                QueueLimit = policy.QueueLimit };
        }

        public PlayerProgress NewPlayer(ulong steamId, DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            if (steamId == 0) throw new ArgumentException("Player Steam ID required.");
            return new PlayerProgress { SteamId = steamId, CatalogVersion = Catalog.Version, LastEvaluatedUtc = nowUtc };
        }

        public ResearchEstimate Estimate(string skillId)
        {
            Skill skill = Catalog.Get(skillId);
            double baseline = skill.BaseSecondsOverride ?? (policy.BaseSeconds + skill.BuildSeconds * policy.SecondsPerBuildSecond +
                Math.Sqrt(skill.ComponentValue) * policy.SecondsPerMaterialRoot);
            baseline = Math.Min(policy.MaximumSeconds, Math.Max(policy.MinimumSeconds,
                Math.Ceiling(baseline / policy.BaseTimeStepSeconds) * policy.BaseTimeStepSeconds));
            return new ResearchEstimate {
                // Derive every tier from one T0 baseline. Clamp/round before multiplying, never between tiers.
                DurationSeconds = skill.DurationSecondsOverride ?? baseline * Math.Pow(policy.TierMultiplier, skill.Tier) * (skill.Quantum ? policy.QuantumMultiplier : 1),
                CreditCost = skill.CreditCost };
        }

        public void CheckEnrollment(PlayerProgress player, string skillId, DateTime nowUtc)
        {
            Advance(player, nowUtc);
            if (player.Completed.Contains(skillId) || player.Queue.Any(job => job.SkillId == skillId))
                throw new InvalidOperationException("Skill already complete or queued.");
            Skill skill = Catalog.Get(skillId);
            if (skill.LegacyRecord) throw new InvalidOperationException("This block is now part of shared research. Refresh the research catalog.");
            if (player.Queue.Count >= policy.QueueLimit) throw new InvalidOperationException("Research queue is full.");
            var reachable = new HashSet<string>(player.Completed);
            foreach (var job in player.Queue) reachable.Add(job.SkillId);
            if (skill.Prerequisites.Any(id => !reachable.Contains(id)))
                throw new InvalidOperationException("Queue the prerequisite research first.");
        }

        public void Enqueue(PlayerProgress player, string skillId, DateTime nowUtc, ResearchPayment payment)
        {
            CheckEnrollment(player, skillId, nowUtc);
            if (player.Suspended.Any(job => job.SkillId == skillId))
                throw new InvalidOperationException("Research is already paid. Resume it instead.");
            var quote = Estimate(skillId);
            Guid transaction;
            if (payment == null || payment.IsRush || payment.SteamId != player.SteamId || payment.SkillId != skillId ||
                payment.Credits != quote.CreditCost || !Guid.TryParse(payment.TransactionId, out transaction) ||
                transaction == Guid.Empty || player.Payments.Any(p => p.TransactionId == transaction.ToString("N")))
                throw new InvalidOperationException("Valid server-issued payment receipt required.");
            player.Payments.Add(new ResearchPayment { SteamId = payment.SteamId, SkillId = skillId,
                Credits = payment.Credits, BankIdentityId = payment.BankIdentityId, TransactionId = transaction.ToString("N") });
            player.Queue.Add(new ResearchJob { SkillId = skillId, DurationSeconds = quote.DurationSeconds });
            Advance(player, nowUtc);
        }

        public List<string> Advance(PlayerProgress player, DateTime nowUtc)
        {
            Validate(player);
            RequireUtc(nowUtc);
            DateTime now = nowUtc < player.LastEvaluatedUtc ? player.LastEvaluatedUtc : nowUtc;
            if (training != null) return AdvanceWithPresence(player, now);
            DateTime start = player.LastEvaluatedUtc;
            var completed = new List<string>();
            while (player.Queue.Count > 0)
            {
                var job = player.Queue[0];
                if (job.StartedUtc == default(DateTime)) job.StartedUtc = start;
                DateTime finish = job.StartedUtc.AddSeconds(job.DurationSeconds - job.ProgressSeconds);
                if (finish > now) break;
                player.Completed.Add(job.SkillId);
                if (EngineeringCertifications.IsCertification(job.SkillId))
                    player.Certifications.Add(new CertificationAward { SkillId = job.SkillId, CompletedUtc = finish });
                completed.Add(job.SkillId);
                player.Queue.RemoveAt(0);
                start = finish;
            }
            player.LastEvaluatedUtc = now;
            return completed;
        }

        private List<string> AdvanceWithPresence(PlayerProgress player, DateTime now)
        {
            var completed = new List<string>();
            DateTime cursor = player.LastEvaluatedUtc;
            while (player.Queue.Count > 0)
            {
                var job = player.Queue[0];
                if (job.StartedUtc == default(DateTime)) job.StartedUtc = cursor;
                DateTime finish = training.Finish(player.SteamId, cursor, RemainingWork(job, cursor));
                if (finish > now)
                {
                    // StartedUtc still accrues normal wall time. Only the extra work is banked.
                    job.ProgressSeconds += training.BonusSeconds(player.SteamId, cursor, now);
                    break;
                }
                player.Completed.Add(job.SkillId);
                if (EngineeringCertifications.IsCertification(job.SkillId))
                    player.Certifications.Add(new CertificationAward { SkillId = job.SkillId, CompletedUtc = finish });
                completed.Add(job.SkillId);
                player.Queue.RemoveAt(0);
                cursor = finish;
            }
            player.LastEvaluatedUtc = now;
            return completed;
        }

        internal long TrainingRevision { get { return training == null ? 0 : training.Revision; } }

        internal DateTime? NextCompletion(PlayerProgress p)
        {
            if (p.Queue.Count == 0) return null;
            var active = p.Queue[0];
            if (training == null)
                return active.StartedUtc.AddSeconds(active.DurationSeconds - active.ProgressSeconds);
            return training.Finish(p.SteamId, p.LastEvaluatedUtc, RemainingWork(active, p.LastEvaluatedUtc));
        }

        internal bool HasUnbankedBonus(PlayerProgress p, DateTime now)
        {
            return training != null && p.Queue.Count > 0 &&
                training.BonusSeconds(p.SteamId, p.LastEvaluatedUtc, now) > 0;
        }

        internal void TrainingSaved(PlayerProgress p)
        {
            if (training != null) training.ForgetThrough(p.SteamId, p.LastEvaluatedUtc);
        }

        // Replies retain the existing timer format. The stored quote and saved work stay in 1x units.
        public List<ResearchJob> ProjectQueue(PlayerProgress player, DateTime now)
        {
            if (training == null) return player.Queue;
            DateTime cursor = player.LastEvaluatedUtc;
            if (now < cursor) now = cursor;
            var projected = new List<ResearchJob>(player.Queue.Count);
            foreach (var job in player.Queue)
            {
                bool first = projected.Count == 0;
                double work = RemainingWork(job, cursor);
                DateTime finish = training.Finish(player.SteamId, cursor, work);
                DateTime displayStart = first ? now : (cursor > now ? cursor : now);
                double remaining = Math.Max(0, (finish - displayStart).TotalSeconds);
                double duration = work > 0 && remaining > 0 ? remaining / work * job.DurationSeconds : job.DurationSeconds;
                projected.Add(new ResearchJob { SkillId = job.SkillId, StartedUtc = first ? now : default(DateTime),
                    DurationSeconds = duration, ProgressSeconds = duration - remaining });
                cursor = finish;
            }
            return projected;
        }

        private static double RemainingWork(ResearchJob job, DateTime through)
        {
            double baseline = job.StartedUtc == default(DateTime) ? 0 : Math.Max(0, (through - job.StartedUtc).TotalSeconds);
            return Math.Max(0, job.DurationSeconds - job.ProgressSeconds - baseline);
        }

        public void Reorder(PlayerProgress player, IReadOnlyList<string> order, DateTime nowUtc)
        {
            Advance(player, nowUtc);
            if (order == null || order.Count != player.Queue.Count || order.Distinct(StringComparer.Ordinal).Count() != order.Count ||
                !new HashSet<string>(order, StringComparer.Ordinal).SetEquals(player.Queue.Select(j => j.SkillId)))
                throw new InvalidOperationException("Queue changed. Refresh before reordering.");
            var jobs = player.Queue.ToDictionary(j => j.SkillId, StringComparer.Ordinal);
            var reachable = new HashSet<string>(player.Completed, StringComparer.Ordinal);
            foreach (string id in order)
            {
                if (Catalog.Get(id).Prerequisites.Any(p => !reachable.Contains(p)))
                    throw new InvalidOperationException("Prerequisite research must remain ahead of its dependent blocks.");
                reachable.Add(id);
            }
            if (order.Count == 0 || order.SequenceEqual(player.Queue.Select(j => j.SkillId))) return;
            long revision = checked(player.QueueRevision + 1);
            var active = player.Queue[0];
            if (active.SkillId != order[0])
            {
                active.ProgressSeconds += Math.Max(0, (player.LastEvaluatedUtc - active.StartedUtc).TotalSeconds);
                active.StartedUtc = default(DateTime);
                jobs[order[0]].StartedUtc = player.LastEvaluatedUtc;
            }
            player.Queue = order.Select(id => jobs[id]).ToList();
            player.QueueRevision = revision;
            Validate(player);
        }

        public void Cancel(PlayerProgress player, string skillId, DateTime nowUtc)
        {
            Advance(player, nowUtc);
            if (!player.Queue.Any(j => j.SkillId == skillId))
                throw new InvalidOperationException("Research is no longer queued. Refresh before canceling.");
            long revision = checked(player.QueueRevision + 1);
            var removed = new HashSet<string>(StringComparer.Ordinal) { skillId };
            foreach (var job in player.Queue)
                if (Catalog.Get(job.SkillId).Prerequisites.Any(removed.Contains)) removed.Add(job.SkillId);
            var active = player.Queue[0];
            if (removed.Contains(active.SkillId))
                active.ProgressSeconds += Math.Max(0, (player.LastEvaluatedUtc - active.StartedUtc).TotalSeconds);
            foreach (var job in player.Queue.Where(j => removed.Contains(j.SkillId)))
            {
                job.StartedUtc = default(DateTime);
                player.Suspended.Add(job);
            }
            player.Queue.RemoveAll(j => removed.Contains(j.SkillId));
            player.SchemaVersion = 3;
            player.QueueRevision = revision;
            // The successor starts at cancellation, never at the canceled job's old start time.
            Advance(player, player.LastEvaluatedUtc);
        }

        public void Resume(PlayerProgress player, string skillId, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(skillId) || !Catalog.Contains(skillId))
                throw new InvalidOperationException("Unknown research item.");
            CheckEnrollment(player, skillId, nowUtc);
            var job = player.Suspended.SingleOrDefault(j => j.SkillId == skillId);
            if (job == null) throw new InvalidOperationException("No saved research to resume. Refresh the list.");
            long revision = checked(player.QueueRevision + 1);
            player.Suspended.Remove(job);
            player.Queue.Add(job);
            player.QueueRevision = revision;
            Advance(player, player.LastEvaluatedUtc);
        }

        public bool CanUseBlock(PlayerProgress player, string definitionId)
        {
            string skillId;
            return !Catalog.TryGetSkillForBlock(definitionId, out skillId) || player.Completed.Contains(skillId);
        }

        internal long QuoteRush(PlayerProgress player, string skillId)
        {
            if (player.Queue.Count == 0 || player.Queue[0].SkillId != skillId || EngineeringCertifications.IsCertification(skillId))
                throw new InvalidOperationException("Only your active non-certification research can be finished with Space Credits.");
            long price = PreviewRush(player, player.LastEvaluatedUtc);
            if (price == 0) throw new InvalidOperationException("That research has already finished.");
            return price;
        }

        public long PreviewRush(PlayerProgress player, DateTime nowUtc)
        {
            if (player.Queue.Count == 0 || EngineeringCertifications.IsCertification(player.Queue[0].SkillId)) return 0;
            var active = player.Queue[0];
            DateTime through = nowUtc > player.LastEvaluatedUtc ? nowUtc : player.LastEvaluatedUtc;
            double bonus = training == null ? 0 : training.BonusSeconds(player.SteamId, player.LastEvaluatedUtc, through);
            double work = RemainingWork(active, through) - bonus;
            if (work <= 0) return 0;
            int creditsPerMinute = 250 * (1 + Catalog.Get(active.SkillId).Tier);
            return (long)Math.Ceiling((decimal)work * creditsPerMinute / 60m);
        }

        internal void RushActive(PlayerProgress player, ResearchPayment payment)
        {
            player.QueueRevision = checked(player.QueueRevision + 1);
            player.Payments.Add(payment);
            player.Completed.Add(payment.SkillId);
            player.Queue.RemoveAt(0);
            Advance(player, player.LastEvaluatedUtc);
        }

        public void Validate(PlayerProgress player)
        {
            if (player != null && player.SchemaVersion < 3 && player.Suspended == null)
                player.Suspended = new List<ResearchJob>();
            if (player != null && player.Certifications == null) player.Certifications = new List<CertificationAward>();
            if (player == null || (player.SchemaVersion != 1 && player.SchemaVersion != 2 && player.SchemaVersion != 3) || player.CatalogVersion != Catalog.Version ||
                player.SteamId == 0 || player.QueueRevision < 0 || player.LastEvaluatedUtc.Kind != DateTimeKind.Utc || player.Queue == null ||
                player.Completed == null || player.Payments == null || player.Suspended == null || player.Queue.Count > policy.QueueLimit ||
                (player.SchemaVersion < 3 && player.Suspended.Count > 0))
                throw new InvalidOperationException("Invalid or unmigrated player research state.");
            ValidateIds(player.Completed);
            if (player.Certifications.Any(a => a == null || !EngineeringCertifications.IsCertification(a.SkillId) ||
                !player.Completed.Contains(a.SkillId) || a.CompletedUtc.Kind != DateTimeKind.Utc || a.CompletedUtc > player.LastEvaluatedUtc) ||
                player.Certifications.Select(a => a.SkillId).Distinct(StringComparer.Ordinal).Count() != player.Certifications.Count ||
                !new HashSet<string>(player.Certifications.Select(a => a.SkillId)).SetEquals(player.Completed.Where(EngineeringCertifications.IsCertification)))
                throw new InvalidOperationException("Invalid certification award history.");
            if (player.Queue.Concat(player.Suspended).Any(job => job == null)) throw new InvalidOperationException("Invalid research job.");
            ValidateIds(player.Queue.Concat(player.Suspended).Select(job => job.SkillId).ToList());
            if (player.Queue.Concat(player.Suspended).Any(job => player.Completed.Contains(job.SkillId)))
                throw new InvalidOperationException("Completed skill cannot be queued.");
            var paidSkills = new HashSet<string>();
            var originalPaidSkills = new HashSet<string>();
            var rushedPurchases = new HashSet<string>(StringComparer.Ordinal);
            var rushedSkills = new Dictionary<string, string>(StringComparer.Ordinal);
            var transactions = new HashSet<Guid>();
            // Receipts record the amount actually charged, not today's price after an explicit catalog migration.
            // Enqueue still requires the exact current quote; recovery verifies the bank's receipt checkpoint.
            foreach (var payment in player.Payments)
            {
                Guid transaction;
                if (payment == null || !Catalog.Contains(payment.SkillId) || payment.SteamId != player.SteamId ||
                    payment.Credits <= 0 || payment.BankIdentityId < 0 ||
                    !Guid.TryParseExact(payment.TransactionId, "N", out transaction) || transaction == Guid.Empty ||
                    !transactions.Add(transaction))
                    throw new InvalidOperationException("Invalid research payment history.");
                var targets = Catalog.PaidTargets(payment.SkillId);
                if (payment.IsRush)
                {
                    if (player.Bank == null || !rushedPurchases.Add(payment.SkillId))
                        throw new InvalidOperationException("Invalid research finish payment.");
                    foreach (var skillId in targets)
                    {
                        string earlierPurchase;
                        if (!paidSkills.Contains(skillId) || !player.Completed.Contains(skillId) ||
                            EngineeringCertifications.IsCertification(skillId) ||
                            (rushedSkills.TryGetValue(skillId, out earlierPurchase) &&
                             (earlierPurchase == skillId || payment.SkillId == skillId || !Catalog.Get(skillId).ConsolidatesResearch)))
                            throw new InvalidOperationException("Invalid research finish payment.");
                        rushedSkills[skillId] = payment.SkillId;
                    }
                    continue;
                }
                if (!originalPaidSkills.Add(payment.SkillId)) throw new InvalidOperationException("Duplicate research purchase.");
                paidSkills.UnionWith(targets);
            }
            if (!paidSkills.SetEquals(player.Completed.Concat(player.Queue.Concat(player.Suspended).Select(job => job.SkillId))))
                throw new InvalidOperationException("Every queued, saved or completed skill must have exactly one payment.");
            PaymentCheckpoint.ValidateJournal(player);
            foreach (var job in player.Suspended)
                if (job.StartedUtc != default(DateTime) || !ResearchPolicy.Finite(job.DurationSeconds) || job.DurationSeconds <= 0 ||
                    job.DurationSeconds > ResearchPolicy.MaximumJobSeconds || !ResearchPolicy.Finite(job.ProgressSeconds) ||
                    job.ProgressSeconds < 0 || job.ProgressSeconds >= job.DurationSeconds ||
                    Catalog.Get(job.SkillId).Prerequisites.Any(id => !paidSkills.Contains(id)))
                    throw new InvalidOperationException("Invalid saved research timer.");
            var reachable = new HashSet<string>(player.Completed);
            foreach (string id in player.Completed)
                if (Catalog.Get(id).Prerequisites.Any(p => !reachable.Contains(p)))
                    throw new InvalidOperationException("Completed skill is missing prerequisite research.");
            for (int i = 0; i < player.Queue.Count; i++)
            {
                var job = player.Queue[i];
                if (Catalog.Get(job.SkillId).Prerequisites.Any(id => !reachable.Contains(id)))
                    throw new InvalidOperationException("Queued prerequisites are missing or out of order.");
                reachable.Add(job.SkillId);
                bool active = job.StartedUtc != default(DateTime);
                if (!ResearchPolicy.Finite(job.DurationSeconds) || job.DurationSeconds <= 0 ||
                    job.DurationSeconds > ResearchPolicy.MaximumJobSeconds ||
                    !ResearchPolicy.Finite(job.ProgressSeconds) || job.ProgressSeconds < 0 || job.ProgressSeconds >= job.DurationSeconds ||
                    (active && (i != 0 || job.StartedUtc.Kind != DateTimeKind.Utc || job.StartedUtc > player.LastEvaluatedUtc)))
                    throw new InvalidOperationException("Invalid research timer.");
            }
        }

        private void ValidateIds(List<string> ids)
        {
            if (ids.Any(id => !Catalog.Contains(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
                throw new InvalidOperationException("Unknown or duplicate skill in player state.");
        }

        private static void RequireUtc(DateTime now)
        {
            if (now.Kind != DateTimeKind.Utc || now == DateTime.MinValue)
                throw new ArgumentException("Use a valid UTC server timestamp.");
        }
    }
}
