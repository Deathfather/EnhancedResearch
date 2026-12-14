using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace EnhancedResearch.Core
{
    // One instance per server research profile. Steam IDs must come from authenticated connections.
    public sealed class PlayerResearchRepository : IDisposable
    {
        private sealed class Entry
        {
            public PlayerProgress State;
            public HashSet<string> Completed;
            public DateTime? NextCompletionUtc;
            public long TrainingRevision = -1;
            public string StateVersion;

            public Entry(PlayerProgress state)
            {
                State = state;
                Completed = new HashSet<string>(state.Completed, StringComparer.Ordinal);
            }
        }

        private readonly object gate = new object();
        private readonly Dictionary<ulong, Entry> players = new Dictionary<ulong, Entry>();
        private readonly Dictionary<ulong, Task<PlayerProgress>> pendingWrites = new Dictionary<ulong, Task<PlayerProgress>>();
        private readonly ResearchEngine engine;
        private readonly ProgressStore store;
        private readonly Func<DateTime> utcNow;
        private readonly FileStream profileLock;
        private readonly Action<PlayerProgress> saveReorder;
        private bool disposed;

        public PlayerResearchRepository(string directory, ResearchEngine engine, Func<DateTime> utcNow = null)
            : this(directory, engine, utcNow, null) { }

        public static PlayerResearchRepository WithPublishedCatalogHistory(string directory, ResearchEngine engine,
            Func<string, ResearchEngine> findPublishedCatalog)
        {
            return new PlayerResearchRepository(directory, engine, null, null, findPublishedCatalog);
        }

        internal PlayerResearchRepository(string directory, ResearchEngine engine, Func<DateTime> utcNow,
            Action<PlayerProgress> saveReorder, Func<string, ResearchEngine> findPublishedCatalog = null)
        {
            this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
            store = new ProgressStore(directory, engine, findPublishedCatalog);
            this.saveReorder = saveReorder ?? store.Save;
            profileLock = new FileStream(Path.Combine(Path.GetFullPath(directory), ".research.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        public PlayerProgress Read(ulong steamId)
        {
            lock (gate)
            {
                return Copy(Current(steamId, Now()).State);
            }
        }

        internal void FillStatus(ulong steamId, ResearchRequest request, ResearchReply reply,
            ResearchPresenceClock presence, bool allowBuyout)
        {
            lock (gate)
            {
                // Current persists due completions before replacing the cache entry. Other reads
                // cannot mutate the entry, so its wire token can be reused until the next commit.
                var entry = Current(steamId, Now());
                var version = entry.StateVersion ?? (entry.StateVersion = ResearchStateVersion.For(entry.State));
                ResearchProgressReply.Fill(reply, request, entry.State, version, engine, presence, allowBuyout,
                    Now(), true);
            }
        }

        public ResearchEstimate CheckEnrollment(ulong steamId, string skillId)
        {
            lock (gate)
            {
                EnsureWritable(steamId);
                DateTime now = Now();
                engine.CheckEnrollment(Copy(Current(steamId, now).State), skillId, now);
                return engine.Estimate(skillId);
            }
        }

        // The Torch banking adapter issues the receipt. This does not debit the game bank itself.
        public PlayerProgress EnqueuePaid(ulong steamId, string skillId, ResearchPayment receipt)
        {
            lock (gate)
            {
                EnsureWritable(steamId);
                DateTime now = Now();
                var candidate = Copy(Current(steamId, now).State);
                engine.Enqueue(candidate, skillId, now, receipt);
                Commit(candidate);
                return Copy(candidate);
            }
        }

        public Task<PlayerProgress> ReorderAsync(ulong steamId, string stateVersion, IReadOnlyList<string> order)
        {
            return EditQueueAsync(steamId, stateVersion, (player, now) => engine.Reorder(player, order, now));
        }

        public Task<PlayerProgress> CancelAsync(ulong steamId, string stateVersion, string skillId)
        {
            return EditQueueAsync(steamId, stateVersion, (player, now) => engine.Cancel(player, skillId, now));
        }

        public Task<PlayerProgress> ResumeAsync(ulong steamId, string stateVersion, string skillId)
        {
            return EditQueueAsync(steamId, stateVersion, (player, now) => engine.Resume(player, skillId, now));
        }

        private Task<PlayerProgress> EditQueueAsync(ulong steamId, string stateVersion, Action<PlayerProgress, DateTime> edit)
        {
            lock (gate)
            {
                EnsureWritable(steamId);
                if (pendingWrites.Count >= 16)
                    throw new InvalidOperationException("Research storage is busy. Try again shortly.");
                DateTime now = Now();
                var candidate = Copy(Current(steamId, now).State);
                if (stateVersion != ResearchStateVersion.For(candidate))
                    throw new InvalidOperationException("Research changed. Refresh before editing the queue.");
                long previousRevision = candidate.QueueRevision;
                edit(candidate, now);
                if (candidate.QueueRevision == previousRevision) return Task.FromResult(candidate);
                return SaveInBackground(candidate, saveReorder);
            }
        }

        public bool HasSavedProfile(ulong steamId)
        {
            return File.Exists(store.PlayerPath(steamId));
        }

        // Service at most one accelerated queue per call. Idle players and 1x timers need no periodic writes.
        public Task CheckpointTrainingAsync()
        {
            lock (gate)
            {
                DateTime now = Now();
                if (pendingWrites.Count >= 16) return null;
                foreach (var entry in players.Values)
                {
                    var state = entry.State;
                    if (pendingWrites.ContainsKey(state.SteamId) || now - state.LastEvaluatedUtc < TimeSpan.FromSeconds(60) ||
                        (state.Bank != null && state.Bank.ConfirmedPaymentCount != state.Payments.Count) ||
                        !engine.HasUnbankedBonus(state, now)) continue;
                    var candidate = Copy(state);
                    engine.Advance(candidate, now);
                    return SaveInBackground(candidate, store.Save);
                }
                return null;
            }
        }

        private Task<PlayerProgress> SaveInBackground(PlayerProgress candidate, Action<PlayerProgress> write)
        {
            ulong steamId = candidate.SteamId;
            // Only pure research data reaches the worker. No game API or world-save access.
            var operation = Task.Run(() => {
                try
                {
                    write(candidate);
                    lock (gate)
                    {
                        players[steamId] = new Entry(candidate);
                        engine.TrainingSaved(candidate);
                    }
                    return Copy(candidate);
                }
                finally { lock (gate) pendingWrites.Remove(steamId); }
            });
            pendingWrites.Add(steamId, operation);
            return operation;
        }

        public bool CanUseBlock(ulong steamId, string definitionId)
        {
            lock (gate)
            {
                var entry = Current(steamId, Now());
                string skillId;
                return !engine.Catalog.TryGetSkillForBlock(definitionId, out skillId) || entry.Completed.Contains(skillId);
            }
        }

        public void Evict(ulong steamId)
        {
            lock (gate)
            {
                EnsureWritable(steamId);
                players.Remove(steamId);
            }
        }

        internal PlayerProgress LoadForPaymentRecovery(ulong steamId)
        {
            lock (gate)
            {
                EnsureWritable(steamId);
                return store.LoadOrCreate(steamId, Now());
            }
        }

        internal void SavePaymentState(PlayerProgress player)
        {
            lock (gate)
            {
                EnsureWritable(player.SteamId);
                engine.Validate(player);
                Commit(Copy(player));
            }
        }

        // The world is payment authority; newer independently saved queue edits are not rolled back.
        public void ReconcileCommitted(PlayerProgress committed)
        {
            lock (gate)
            {
                DateTime now = Now();
                engine.Validate(committed);
                EnsureWritable(committed.SteamId);
                var existing = store.LoadOrCreate(committed.SteamId, now);
                if (existing.Bank != null || committed.Bank != null)
                    throw new InvalidOperationException("JSON purchase journals must be reconciled with the bank, not a legacy snapshot.");
                var recorded = committed.Payments.ToDictionary(p => p.TransactionId, StringComparer.Ordinal);
                foreach (var payment in existing.Payments)
                {
                    ResearchPayment receipt;
                    if (!recorded.TryGetValue(payment.TransactionId, out receipt) || receipt.SteamId != payment.SteamId ||
                        receipt.SkillId != payment.SkillId || receipt.Credits != payment.Credits || receipt.BankIdentityId != payment.BankIdentityId ||
                        receipt.IsRush != payment.IsRush)
                        throw new InvalidOperationException("Research payments do not match the world checkpoint. Explicit recovery required.");
                }
                bool samePayments = existing.Payments.Count == committed.Payments.Count;
                if (!samePayments && existing.QueueRevision > committed.QueueRevision)
                    throw new InvalidOperationException("World payment and queue histories diverged. Explicit recovery required.");
                bool keepLocal = samePayments && (existing.QueueRevision > committed.QueueRevision ||
                    (existing.QueueRevision == committed.QueueRevision && existing.LastEvaluatedUtc > committed.LastEvaluatedUtc));
                var candidate = Copy(keepLocal ? existing : committed);
                engine.Advance(candidate, now);
                Commit(candidate);
            }
        }

        public void Dispose()
        {
            Task[] pending;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                pending = pendingWrites.Values.Cast<Task>().ToArray();
            }
            // Stop accepting work, then drain writes without holding the cache lock.
            try { Task.WaitAll(pending); }
            catch (AggregateException) { /* Failed atomic writes retain the prior record; callers observe the error. */ }
            lock (gate)
            {
                try
                {
                    DateTime now = utcNow();
                    foreach (var entry in players.Values)
                    {
                        var state = entry.State;
                        if ((state.Bank != null && state.Bank.ConfirmedPaymentCount != state.Payments.Count) ||
                            !engine.HasUnbankedBonus(state, now)) continue;
                        var candidate = Copy(state);
                        engine.Advance(candidate, now);
                        store.Save(candidate);
                    }
                }
                finally
                {
                    players.Clear();
                    profileLock.Dispose();
                }
            }
        }

        private Entry Current(ulong steamId, DateTime now)
        {
            Entry entry;
            if (!players.TryGetValue(steamId, out entry))
            {
                var loaded = store.LoadOrCreate(steamId, now);
                EnsureConfirmed(loaded);
                engine.Advance(loaded, now);
                return Commit(loaded);
            }
            EnsureConfirmed(entry.State);
            long revision = engine.TrainingRevision;
            if (entry.TrainingRevision != revision)
            {
                entry.NextCompletionUtc = engine.NextCompletion(entry.State);
                entry.TrainingRevision = revision;
            }
            if (!pendingWrites.ContainsKey(steamId) && entry.NextCompletionUtc.HasValue && now >= entry.NextCompletionUtc.Value)
            {
                var candidate = Copy(entry.State);
                engine.Advance(candidate, now);
                return Commit(candidate);
            }
            return entry;
        }

        private Entry Commit(PlayerProgress candidate)
        {
            var entry = new Entry(candidate);
            // Never publish new unlocks or queue changes until their save succeeds.
            store.Save(candidate);
            players[candidate.SteamId] = entry;
            engine.TrainingSaved(candidate);
            return entry;
        }

        private static void EnsureConfirmed(PlayerProgress player)
        {
            if (player.Bank != null && player.Bank.ConfirmedPaymentCount != player.Payments.Count)
                throw new InvalidOperationException("This player's purchase needs bank reconciliation before research can resume.");
        }

        private DateTime Now()
        {
            EnsureOpen();
            DateTime now = utcNow();
            if (now.Kind != DateTimeKind.Utc || now == DateTime.MinValue)
                throw new InvalidOperationException("Research requires a valid UTC server clock.");
            return now;
        }

        private void EnsureOpen()
        {
            if (disposed) throw new ObjectDisposedException(nameof(PlayerResearchRepository));
        }

        private void EnsureWritable(ulong steamId)
        {
            EnsureOpen();
            if (pendingWrites.ContainsKey(steamId))
                throw new InvalidOperationException("Your queue is being saved. Try again shortly.");
        }

        internal static PlayerProgress Copy(PlayerProgress source)
        {
            return new PlayerProgress { SchemaVersion = source.SchemaVersion, CatalogVersion = source.CatalogVersion,
                SteamId = source.SteamId, LastEvaluatedUtc = source.LastEvaluatedUtc, QueueRevision = source.QueueRevision,
                Bank = source.Bank == null ? null : new ResearchBankJournal { LedgerId = source.Bank.LedgerId,
                    LegacyPaymentCount = source.Bank.LegacyPaymentCount, ConfirmedPaymentCount = source.Bank.ConfirmedPaymentCount,
                    IdentityId = source.Bank.IdentityId, LastObservedBalance = source.Bank.LastObservedBalance,
                    BalanceObservedUtc = source.Bank.BalanceObservedUtc },
                Completed = new List<string>(source.Completed),
                Certifications = source.Certifications.Select(a => new CertificationAward { SkillId = a.SkillId, CompletedUtc = a.CompletedUtc }).ToList(),
                Queue = source.Queue.Select(job => new ResearchJob { SkillId = job.SkillId,
                    StartedUtc = job.StartedUtc, DurationSeconds = job.DurationSeconds, ProgressSeconds = job.ProgressSeconds }).ToList(),
                Suspended = source.Suspended.Select(job => new ResearchJob { SkillId = job.SkillId,
                    StartedUtc = job.StartedUtc, DurationSeconds = job.DurationSeconds, ProgressSeconds = job.ProgressSeconds }).ToList(),
                Payments = source.Payments.Select(payment => new ResearchPayment { SteamId = payment.SteamId,
                    TransactionId = payment.TransactionId, SkillId = payment.SkillId, Credits = payment.Credits,
                    BankIdentityId = payment.BankIdentityId, IsRush = payment.IsRush }).ToList() };
        }
    }
}
