using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    // A compact marker saved alongside the native bank by ordinary world saves, never a purchase-triggered save.
    public sealed class PaymentCheckpoint
    {
        public int Version { get; set; } = 1;
        public ulong SteamId { get; set; }
        public string LedgerId { get; set; }
        public int PaymentCount { get; set; }
        public string Digest { get; set; }

        public static PaymentCheckpoint For(PlayerProgress player, int count)
        {
            if (player.Bank == null || count < 0 || count > player.Payments.Count) throw new ArgumentException("Invalid payment checkpoint.");
            using (var buffer = new MemoryStream())
            {
                using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true))
                {
                    writer.Write(player.SteamId);
                    writer.Write(player.Bank.LedgerId);
                    writer.Write(count);
                    foreach (var payment in player.Payments.Take(count))
                    {
                        writer.Write(payment.TransactionId); writer.Write(payment.SteamId); writer.Write(payment.SkillId);
                        writer.Write(payment.Credits); writer.Write(payment.BankIdentityId);
                    }
                    if (player.Payments.Take(count).Any(p => p.IsRush))
                    {
                        // Old receipt prefixes must continue to hash exactly as before.
                        writer.Write("research-rush-v1");
                        for (int i = 0; i < count; i++) if (player.Payments[i].IsRush) writer.Write(i);
                    }
                }
                using (var sha = SHA256.Create()) return new PaymentCheckpoint { SteamId = player.SteamId,
                    LedgerId = player.Bank.LedgerId, PaymentCount = count, Digest = Convert.ToBase64String(sha.ComputeHash(buffer.ToArray())) };
            }
        }

        public void ValidateAgainst(PlayerProgress player)
        {
            if (Version != 1 || SteamId != player.SteamId || LedgerId != player.Bank.LedgerId ||
                PaymentCount < player.Bank.LegacyPaymentCount || PaymentCount > player.Payments.Count ||
                Digest != For(player, PaymentCount).Digest)
                throw new InvalidDataException("Bank checkpoint and player JSON differ. Restore matching backups; no credits were changed.");
        }

        internal static void ValidateJournal(PlayerProgress player)
        {
            var bank = player.Bank;
            if ((player.SchemaVersion == 1 || player.SchemaVersion == 3) && bank == null) return;
            Guid ledger;
            if ((player.SchemaVersion != 2 && player.SchemaVersion != 3) || bank == null || !Guid.TryParseExact(bank.LedgerId, "N", out ledger) || ledger == Guid.Empty ||
                bank.LegacyPaymentCount < 0 || bank.LegacyPaymentCount > player.Payments.Count ||
                bank.ConfirmedPaymentCount < bank.LegacyPaymentCount || bank.ConfirmedPaymentCount > player.Payments.Count ||
                bank.ConfirmedPaymentCount < player.Payments.Count - 1 || bank.IdentityId <= 0 || bank.LastObservedBalance < 0 ||
                bank.BalanceObservedUtc.Kind != DateTimeKind.Utc || bank.BalanceObservedUtc == DateTime.MinValue ||
                player.Payments.Skip(bank.LegacyPaymentCount).Any(p => p.BankIdentityId <= 0))
                throw new InvalidDataException("Invalid player purchase journal. Administrator recovery required.");
        }
    }
}
