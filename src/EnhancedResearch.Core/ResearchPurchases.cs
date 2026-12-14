using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EnhancedResearch.Core
{
    public interface IResearchBank
    {
        void EnsureAvailable();
        long IdentityFor(ulong steamId);
        long Balance(long identityId);
        PaymentCheckpoint ReadCheckpoint(ulong steamId);
        PlayerProgress ReadLegacyCheckpoint(ulong steamId);
        // The host must prevent world snapshots between the debit and marker update.
        void DebitAndCheckpoint(long identityId, long credits, PaymentCheckpoint checkpoint);
    }

    public sealed class ResearchPurchases
    {
        private readonly ResearchEngine engine;
        private readonly PlayerResearchRepository repository;
        private readonly IResearchBank bank;
        private readonly Func<DateTime> utcNow;
        private readonly HashSet<ulong> reconciled = new HashSet<ulong>();
        private readonly HashSet<ulong> busy = new HashSet<ulong>();

        public ResearchPurchases(ResearchEngine engine, PlayerResearchRepository repository, IResearchBank bank, Func<DateTime> utcNow = null)
        {
            this.engine = engine; this.repository = repository; this.bank = bank;
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public PlayerProgress Read(ulong steamId)
        {
            EnsureReconciled(steamId);
            return repository.Read(steamId);
        }

        public void FillStatus(ulong steamId, ResearchRequest request, ResearchReply reply,
            ResearchPresenceClock presence, bool allowBuyout)
        {
            EnsureReconciled(steamId);
            repository.FillStatus(steamId, request, reply, presence, allowBuyout);
        }

        private void EnsureReconciled(ulong steamId)
        {
            if (busy.Contains(steamId)) throw new InvalidOperationException("Your research purchase is being recorded.");
            if (reconciled.Contains(steamId)) return;
            bank.EnsureAvailable();
            busy.Add(steamId);
            try
            {
                var player = repository.LoadForPaymentRecovery(steamId);
                var checkpoint = bank.ReadCheckpoint(steamId);
                if (player.Bank == null)
                {
                    if (checkpoint != null) throw new InvalidDataException("The bank has a JSON ledger but the player profile is missing or older. Restore matching backups.");
                    var legacy = bank.ReadLegacyCheckpoint(steamId);
                    if (legacy != null)
                    {
                        if (legacy.SteamId != steamId) throw new InvalidDataException("Legacy checkpoint identity mismatch.");
                        repository.ReconcileCommitted(legacy);
                        player = repository.LoadForPaymentRecovery(steamId);
                    }
                    else if (player.Payments.Count != 0) throw new InvalidDataException("Paid legacy profile has no bank checkpoint. Recovery required.");
                    long identity = bank.IdentityFor(steamId), balance = bank.Balance(identity);
                    if (identity <= 0 || balance < 0) throw new InvalidOperationException("Player Space Credits account is not available yet.");
                    player.SchemaVersion = Math.Max(2, player.SchemaVersion);
                    player.Bank = new ResearchBankJournal { LedgerId = Guid.NewGuid().ToString("N"), IdentityId = identity,
                        LegacyPaymentCount = player.Payments.Count, ConfirmedPaymentCount = player.Payments.Count,
                        LastObservedBalance = balance, BalanceObservedUtc = utcNow() };
                    repository.SavePaymentState(player);
                }
                int applied;
                if (checkpoint != null)
                {
                    checkpoint.ValidateAgainst(player);
                    applied = checkpoint.PaymentCount;
                }
                else
                {
                    ValidateLegacyBaseline(player, bank.ReadLegacyCheckpoint(steamId));
                    applied = player.Bank.LegacyPaymentCount;
                }
                long identityId = bank.IdentityFor(steamId);
                var outstanding = player.Payments.Skip(applied).ToArray();
                if (outstanding.Any(p => p.BankIdentityId != identityId))
                    throw new InvalidDataException("Uncheckpointed research belongs to a different game identity. Administrator recovery required; no account was charged.");
                long cost = 0;
                foreach (var payment in outstanding) cost = checked(cost + payment.Credits);
                if (bank.Balance(identityId) < cost)
                    throw new InvalidOperationException("Research recovery needs " + cost + " SC from this player's restored bank balance. Research is locked until funds or matching backups are restored.");
                if (checkpoint == null || outstanding.Length > 0)
                    bank.DebitAndCheckpoint(identityId, cost, PaymentCheckpoint.For(player, player.Payments.Count));
                player.Bank.ConfirmedPaymentCount = player.Payments.Count;
                player.Bank.IdentityId = identityId;
                player.Bank.LastObservedBalance = bank.Balance(identityId);
                player.Bank.BalanceObservedUtc = utcNow();
                engine.Advance(player, utcNow());
                repository.SavePaymentState(player);
                reconciled.Add(steamId);
            }
            finally { busy.Remove(steamId); }
        }

        public PlayerProgress Enroll(ulong steamId, long identityId, string skillId, string requestId)
        {
            Guid transaction;
            if (!Guid.TryParseExact(requestId, "N", out transaction) || transaction == Guid.Empty)
                throw new ArgumentException("Valid transaction ID required.");
            var player = Read(steamId);
            if (identityId <= 0 || identityId != bank.IdentityFor(steamId)) throw new InvalidOperationException("Player bank identity mismatch.");
            var previous = player.Payments.FirstOrDefault(p => p.TransactionId == requestId);
            if (previous != null)
            {
                if (previous.SkillId != skillId || previous.IsRush) throw new InvalidOperationException("Transaction belongs to another purchase.");
                return player;
            }
            var quote = repository.CheckEnrollment(steamId, skillId);
            bank.EnsureAvailable();
            long before = bank.Balance(identityId);
            if (before < quote.CreditCost) throw new InvalidOperationException("Insufficient Space Credits.");
            engine.Enqueue(player, skillId, utcNow(), new ResearchPayment { SteamId = steamId, SkillId = skillId,
                Credits = quote.CreditCost, TransactionId = requestId, BankIdentityId = identityId });
            return RecordPurchase(player, identityId, quote.CreditCost, before);
        }

        public long QuoteFinish(ulong steamId, string skillId)
        {
            var player = Read(steamId);
            engine.Advance(player, utcNow());
            return engine.QuoteRush(player, skillId);
        }

        public PlayerProgress FinishActive(ulong steamId, long identityId, string skillId, string stateVersion,
            string requestId, long maximumCredits, out long charged)
        {
            if (!Guid.TryParseExact(requestId, "N", out var transaction) || transaction == Guid.Empty)
                throw new ArgumentException("Valid transaction ID required.");
            var player = Read(steamId);
            if (identityId <= 0 || identityId != bank.IdentityFor(steamId)) throw new InvalidOperationException("Player bank identity mismatch.");
            var previous = player.Payments.FirstOrDefault(p => p.TransactionId == requestId);
            if (previous != null)
            {
                if (previous.SkillId != skillId || !previous.IsRush) throw new InvalidOperationException("Transaction belongs to another purchase.");
                charged = previous.Credits;
                return player;
            }
            engine.Advance(player, utcNow());
            if (ResearchStateVersion.For(player) != stateVersion)
                throw new InvalidOperationException("Your research queue changed. Request a new quote.");
            charged = engine.QuoteRush(player, skillId);
            if (charged > maximumCredits) throw new InvalidOperationException("Finish price changed. Request a new quote.");
            bank.EnsureAvailable();
            long before = bank.Balance(identityId);
            if (before < charged) throw new InvalidOperationException("Insufficient Space Credits.");
            engine.RushActive(player, new ResearchPayment { SteamId = steamId, SkillId = skillId,
                Credits = charged, TransactionId = requestId, BankIdentityId = identityId, IsRush = true });
            return RecordPurchase(player, identityId, charged, before);
        }

        private PlayerProgress RecordPurchase(PlayerProgress player, long identityId, long cost, long before)
        {
            ulong steamId = player.SteamId;
            player.Bank.IdentityId = identityId;
            player.Bank.LastObservedBalance = before;
            player.Bank.BalanceObservedUtc = utcNow();
            reconciled.Remove(steamId);
            busy.Add(steamId);
            try
            {
                // Write-ahead intent survives a crash even if it happens before the bank call.
                repository.SavePaymentState(player);
                bank.DebitAndCheckpoint(identityId, cost, PaymentCheckpoint.For(player, player.Payments.Count));
                player.Bank.ConfirmedPaymentCount = player.Payments.Count;
                player.Bank.LastObservedBalance = bank.Balance(identityId);
                player.Bank.BalanceObservedUtc = utcNow();
                repository.SavePaymentState(player);
                reconciled.Add(steamId);
                return repository.Read(steamId);
            }
            finally { busy.Remove(steamId); }
        }

        private void ValidateLegacyBaseline(PlayerProgress player, PlayerProgress legacy)
        {
            int count = player.Bank.LegacyPaymentCount;
            if (legacy == null)
            {
                if (count != 0) throw new InvalidDataException("World predates the JSON migration. Restore the matching bank checkpoint.");
                return;
            }
            engine.Validate(legacy);
            if (legacy.SteamId != player.SteamId || legacy.Bank != null || legacy.Payments.Count != count)
                throw new InvalidDataException("Legacy bank checkpoint does not match this JSON ledger.");
            for (int i = 0; i < count; i++)
            {
                var a = legacy.Payments[i]; var b = player.Payments[i];
                if (a.TransactionId != b.TransactionId || a.SkillId != b.SkillId || a.Credits != b.Credits || a.BankIdentityId != b.BankIdentityId || a.IsRush != b.IsRush)
                    throw new InvalidDataException("Legacy research receipts differ. No credits were changed.");
            }
        }
    }
}
