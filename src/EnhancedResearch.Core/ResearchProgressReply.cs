using System;
using System.Linq;

namespace EnhancedResearch.Core
{
    public static class ResearchProgressReply
    {
        public static void Fill(ResearchReply reply, ResearchRequest request, PlayerProgress detachedProgress,
            ResearchEngine engine, ResearchPresenceClock presence, bool allowBuyout, DateTime now)
        {
            Fill(reply, request, detachedProgress, ResearchStateVersion.For(detachedProgress),
                engine, presence, allowBuyout, now, false);
        }

        internal static void Fill(ResearchReply reply, ResearchRequest request, PlayerProgress progress,
            string stateVersion, ResearchEngine engine, ResearchPresenceClock presence, bool allowBuyout,
            DateTime now, bool copyMutableFields)
        {
            reply.StateVersion = stateVersion;
            reply.Unchanged = request.Action == "status" && request.Page == 0 &&
                request.CatalogVersion == reply.CatalogVersion && request.StateVersion == stateVersion;
            int pageSize = ResearchProtocol.PageSize;
            int historyCount = Math.Max(progress.Completed.Count, progress.Suspended.Count);
            reply.PageCount = Math.Max(1, (historyCount + pageSize - 1) / pageSize);
            reply.Page = request.Page > 0 && request.StateVersion != stateVersion
                ? 0 : Math.Max(0, Math.Min(request.Page, reply.PageCount - 1));
            if (!reply.Unchanged)
            {
                int start = reply.Page * pageSize;
                reply.Completed = progress.Completed.Skip(start).Take(pageSize).ToList();
                var suspended = progress.Suspended.Skip(start).Take(pageSize);
                reply.Suspended = (copyMutableFields ? suspended.Select(CopyJob) : suspended).ToList();
            }

            var queue = engine.ProjectQueue(progress, now);
            reply.Queue = copyMutableFields && ReferenceEquals(queue, progress.Queue)
                ? queue.Select(CopyJob).ToList() : queue;
            if (reply.Queue.Count > 0)
            {
                reply.ActiveResearch = new ActiveResearchInfo {
                    SkillId = reply.Queue[0].SkillId,
                    Rate = presence?.RateAt(progress.SteamId, now) ?? 1,
                    BuyoutCredits = allowBuyout ? engine.PreviewRush(progress, now) : 0 };
            }
            reply.Certifications = copyMutableFields ? progress.Certifications.Select(award => new CertificationAward {
                SkillId = award.SkillId, CompletedUtc = award.CompletedUtc }).ToList() : progress.Certifications;
        }

        private static ResearchJob CopyJob(ResearchJob job)
        {
            return new ResearchJob { SkillId = job.SkillId, StartedUtc = job.StartedUtc,
                DurationSeconds = job.DurationSeconds, ProgressSeconds = job.ProgressSeconds };
        }
    }
}
