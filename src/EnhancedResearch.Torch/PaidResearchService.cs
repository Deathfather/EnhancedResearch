using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EnhancedResearch.Core;
using EnhancedResearch.Shared;

namespace EnhancedResearch.Torch
{
    internal sealed class PaidResearchService
    {
        private readonly PlayerResearchRepository repository;
        private readonly ResearchPurchases purchases;
        public bool RecoveryRequired { get; private set; }

        public PaidResearchService(ResearchEngine engine, PlayerResearchRepository repository)
        {
            this.repository = repository;
            purchases = new ResearchPurchases(engine, repository, new ResearchBankAdapter());
        }

        public PlayerProgress Read(ulong steamId)
        {
            RequireAvailable();
            return purchases.Read(steamId);
        }

        public void FillStatus(ulong steamId, ResearchRequest request, ResearchReply reply,
            ResearchPresenceClock presence, bool allowBuyout)
        {
            RequireAvailable();
            purchases.FillStatus(steamId, request, reply, presence, allowBuyout);
        }

        private void RequireAvailable()
        {
            if (RecoveryRequired) throw new InvalidOperationException("Research is paused after an upgrade recovery failure. Restart for recovery.");
        }

        public PlayerProgress Enroll(ulong steamId, long identityId, string skillId, string requestId)
        {
            Read(steamId);
            return purchases.Enroll(steamId, identityId, skillId, requestId);
        }

        public long QuoteFinish(ulong steamId, string skillId)
        {
            Read(steamId);
            return purchases.QuoteFinish(steamId, skillId);
        }

        public long FinishActive(ulong steamId, long identityId, string skillId, string stateVersion, string requestId, long limit)
        {
            Read(steamId);
            purchases.FinishActive(steamId, identityId, skillId, stateVersion, requestId, limit, out long charged);
            return charged;
        }

        public bool CanUse(ulong steamId, string definitionId)
        {
            if (ResearchAdminAccess.CanBypassResearch(steamId)) return true;
            if (RecoveryRequired) return false;
            Read(steamId);
            return repository.CanUseBlock(steamId, definitionId);
        }
        public Task<PlayerProgress> ReorderAsync(ulong steamId, string stateVersion, IReadOnlyList<string> order)
        {
            Read(steamId);
            return repository.ReorderAsync(steamId, stateVersion, order);
        }
        internal void PauseForRecovery() { RecoveryRequired = true; }
        public Task<PlayerProgress> CancelAsync(ulong steamId, string stateVersion, string skillId)
        {
            Read(steamId);
            return repository.CancelAsync(steamId, stateVersion, skillId);
        }
        public Task<PlayerProgress> ResumeAsync(ulong steamId, string stateVersion, string skillId)
        {
            Read(steamId);
            return repository.ResumeAsync(steamId, stateVersion, skillId);
        }
    }
}
