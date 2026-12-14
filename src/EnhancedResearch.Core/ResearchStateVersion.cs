using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public static class ResearchStateVersion
    {
        public static string For(PlayerProgress progress)
        {
            // Exclude wall-clock time: only authoritative queue/completion changes invalidate a request.
            string value = progress.QueueRevision.ToString(CultureInfo.InvariantCulture) + "\n" + string.Join("|", progress.Completed) + "\n" +
                string.Join("|", progress.Payments.Select(p => p.TransactionId)) + "\n" +
                string.Join("\n", progress.Queue.Select(j => j.SkillId + "|" +
                    j.DurationSeconds.ToString("R", CultureInfo.InvariantCulture))) + "\n" +
                string.Join("\n", progress.Suspended.Select(j => j.SkillId + "|" +
                    j.DurationSeconds.ToString("R", CultureInfo.InvariantCulture) + "|" + j.ProgressSeconds.ToString("R", CultureInfo.InvariantCulture)));
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }
    }
}
