using System;
using System.Collections.Generic;
using EnhancedResearch.Core;
using VRage.Game;

namespace EnhancedResearch.Torch
{
    internal sealed class EnhancedContent
    {
        private readonly bool enabled;
        private readonly HashSet<string> sources;
        public EnhancedContent(ServerSettings settings)
        {
            enabled = settings.EnableEnhancedIntegration;
            sources = new HashSet<string>(settings.EnhancedModSources, StringComparer.OrdinalIgnoreCase);
        }

        public bool Contains(MyModContext context)
        {
            if (!enabled || context == null || context.IsBaseGame) return false;
            var item = context.ModItem;
            return sources.Contains(ModResearchRules.SourceKey(item.PublishedServiceName,
                item.PublishedFileId, context.ModId ?? context.ModName));
        }
    }
}
