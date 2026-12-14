using System;
using System.Collections.Generic;
using HarmonyLib;
using NLog;
using Sandbox;
using Sandbox.Engine.Networking;
using VRage.GameServices;
using ModItem = VRage.Game.MyObjectBuilder_Checkpoint.ModItem;

namespace EnhancedResearch.Torch
{
    internal static class WorkshopInterfaces
    {
        private const ulong Research = 3855812688;
        private const ulong ResearchAlpha = 3820743815;
        private const ulong CoreAlpha = 3015870533;
        private const ulong LegacyTools = 3820977263;
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private static bool autoLoad;

        internal static void Configure(ServerSettings settings)
        {
            autoLoad = settings.AutoLoadWorkshopInterfaces;
        }

        internal static void Install(Harmony harmony)
        {
            // Torch patches the outer wrapper. Use the list Keen consumes before it resolves
            // dependencies, downloads content and sends the mounted list to joining clients.
            var download = AccessTools.Method(typeof(MyWorkshop), "DownloadWorldModsBlockingInternal",
                new[] { typeof(List<ModItem>), typeof(MyWorkshop.CancelToken) });
            if (download == null) throw new MissingMethodException("Cannot locate Keen's Workshop download entry point.");
            harmony.Patch(download, prefix: new HarmonyMethod(typeof(WorkshopInterfaces), nameof(Prepare)));
        }

        private static bool Prepare(List<ModItem> __0, ref MyWorkshop.ResultData __result)
        {
            if (!autoLoad || __0 == null || MySandboxGame.ConfigDedicated?.CrossPlatform == true) return true;
            if (AddMissing(__0)) return true;
            Log.Error("Research and Research (Alpha) share a network channel. Remove regular Research when using Research (Alpha) or Core Framework (Alpha).");
            __result = new MyWorkshop.ResultData { Result = MyGameServiceCallResult.Fail };
            return false;
        }

        private static bool AddMissing(List<ModItem> mods)
        {
            bool coreAlpha = false, regular = false, alpha = false;
            bool inheritedTools = false;
            foreach (var mod in mods)
            {
                if (!string.IsNullOrEmpty(mod.PublishedServiceName) &&
                    !string.Equals(mod.PublishedServiceName, "Steam", StringComparison.OrdinalIgnoreCase)) continue;
                switch (mod.PublishedFileId)
                {
                    case LegacyTools: inheritedTools |= mod.IsDependency; break;
                    case CoreAlpha: coreAlpha = true; break;
                    case Research: regular = true; break;
                    case ResearchAlpha: alpha = true; break;
                }
            }
            // Core Alpha requires the Alpha UI. Adding regular Research as well would create
            // two handlers for the same channel when Steam expands the dependency graph.
            if (regular && (alpha || coreAlpha)) return false;
            // Only retire entries that were injected as dependencies, never a world's explicit mod.
            if (inheritedTools)
                mods.RemoveAll(mod => mod.PublishedFileId == LegacyTools && mod.IsDependency &&
                    (string.IsNullOrEmpty(mod.PublishedServiceName) ||
                     string.Equals(mod.PublishedServiceName, "Steam", StringComparison.OrdinalIgnoreCase)));
            if (!regular && !alpha) Add(mods, coreAlpha ? ResearchAlpha : Research);
            return true;
        }

        private static void Add(List<ModItem> mods, ulong id)
        {
            mods.Add(new ModItem(id, "Steam", isDependency: true));
            Log.Info("Research: requesting Workshop interface Steam/{0} for this world.", id);
        }
    }
}
