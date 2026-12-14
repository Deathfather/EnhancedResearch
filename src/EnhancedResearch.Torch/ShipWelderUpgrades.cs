using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game.Entity;

namespace EnhancedResearch.Torch
{
    internal sealed class ShipWelderUpgrades
    {
        private sealed class Mode
        {
            public ulong Player;
            public int Value;
            public DateTime Retry;
            public DateTime NextError;
            public readonly HashSet<string> Upgraded = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<string, DateTime> Failed = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        }
        private readonly Dictionary<long, Mode> modes = new Dictionary<long, Mode>();
        private readonly Dictionary<long, List<MySlimBlock>> detected = new Dictionary<long, List<MySlimBlock>>();
        private readonly HashSet<string> handled = new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<string> handledOrder = new Queue<string>();
        private readonly UpgradeService upgrades;
        private readonly PaidResearchService research;
        private readonly ServerSettings settings;
        private readonly Func<ulong, bool> admitted;
        private DateTime nextUpgrade;

        public ShipWelderUpgrades(UpgradeService upgrades, PaidResearchService research, ServerSettings settings, Func<ulong, bool> admitted)
        { this.upgrades = upgrades; this.research = research; this.settings = settings; this.admitted = admitted; }

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(MyShipWelder), "Activate"),
                prefix: new HarmonyMethod(typeof(ShipWelderUpgrades), nameof(Activate)));
        }

        private static bool Activate(MyShipWelder __instance, HashSet<MySlimBlock> targets, ref bool __result)
        {
            var service = ResearchPlugin.Instance?.ShipWelders;
            if (service == null || !service.modes.ContainsKey(__instance.EntityId)) return true;
            __result = false;
            // Only targets supplied by the engine's real welder detector may be upgraded.
            service.detected[__instance.EntityId] = targets.Where(b => b != __instance.SlimBlock).Take(128).ToList();
            return false;
        }

        public void Handle(ulong playerId, ResearchRequest request, ResearchReply reply)
        {
            MyEntity entity;
            MyPlayer player;
            MySession.Static.Players.TryGetPlayerBySteamId(playerId, out player);
            if (player?.Identity == null || !MyEntities.TryGetEntityById(request.WelderId, out entity) || !(entity is MyShipWelder))
                throw new InvalidOperationException("Ship welder is not available.");
            var welder = (MyShipWelder)entity;
            if (!((IMyTerminalBlock)welder).HasPlayerAccess(player.Identity.IdentityId))
                throw new InvalidOperationException("You do not have access to this welder.");
            if (request.Action == "welder-mode")
            {
                if (request.UpgradeMode < -1 || request.UpgradeMode > 5) throw new ArgumentException("Invalid welder mode.");
                Mode current;
                modes.TryGetValue(welder.EntityId, out current);
                int value = request.UpgradeMode == -1 ? (current == null ? 1 : 0) : request.UpgradeMode;
                string command = playerId + ":" + request.RequestId;
                if (value != 0 && (!settings.EnableUpgrades || !settings.EnableShipWelderUpgrades))
                    throw new InvalidOperationException("Ship-welder upgrades are disabled by the server.");
                if (value != 0 && !ResearchAuthorizationApi.CanUse(player.Identity.IdentityId, welder.BlockDefinition.Id))
                    throw new InvalidOperationException("Research this ship welder before arming upgrade mode.");
                if (!handled.Contains(command))
                {
                    if (current == null && value != 0 && modes.Count >= 64)
                        throw new InvalidOperationException("Too many armed upgrade welders. Disarm another welder first.");
                    if (current == null || current.Value != value || current.Player != playerId)
                    {
                        modes.Remove(welder.EntityId); detected.Remove(welder.EntityId);
                        if (value != 0) modes.Add(welder.EntityId, new Mode { Player = playerId, Value = value });
                    }
                    handled.Add(command); handledOrder.Enqueue(command);
                    while (handledOrder.Count > 4096) handled.Remove(handledOrder.Dequeue());
                }
            }
            Mode mode;
            reply.WelderId = welder.EntityId;
            reply.UpgradeMode = modes.TryGetValue(welder.EntityId, out mode) ? mode.Value : 0;
            reply.Message = reply.UpgradeMode == 0 ? "Ship welder: normal welding." : "Ship welder: upgrade mode armed. Connected cargo will fund upgrades.";
        }

        public void Update()
        {
            foreach (var id in modes.Keys.ToArray())
            {
                MyEntity entity;
                MyPlayer player;
                MySession.Static.Players.TryGetPlayerBySteamId(modes[id].Player, out player);
                if (!settings.EnableUpgrades || !settings.EnableShipWelderUpgrades || !admitted(modes[id].Player) ||
                    modes[id].Upgraded.Count >= 8192 ||
                    player?.Identity == null || !MyEntities.TryGetEntityById(id, out entity) || entity.Closed ||
                    !(entity is MyShipWelder) || !((IMyTerminalBlock)entity).HasPlayerAccess(player.Identity.IdentityId))
                { modes.Remove(id); detected.Remove(id); }
            }
            foreach (var entry in detected.ToArray())
            {
                Mode mode;
                MyEntity entity;
                if (!modes.TryGetValue(entry.Key, out mode)) continue;
                if (!admitted(mode.Player) || !MyEntities.TryGetEntityById(entry.Key, out entity) || !(entity is MyShipWelder) || entity.Closed)
                { modes.Remove(entry.Key); detected.Remove(entry.Key); continue; }
                var welder = (MyShipWelder)entity;
                MyPlayer player;
                MySession.Static.Players.TryGetPlayerBySteamId(mode.Player, out player);
                if (player?.Identity == null) { modes.Remove(entry.Key); continue; }
                // The player who armed a shared tool can differ from its current owner/controller.
                // Recheck that actor on fresh native detection before continuing upgrade work.
                if (!ResearchAuthorizationApi.CanUse(player.Identity.IdentityId, welder.BlockDefinition.Id))
                { modes.Remove(entry.Key); detected.Remove(entry.Key); continue; }
                if (!welder.IsWorking || !welder.UseConveyorSystem || DateTime.UtcNow < nextUpgrade || DateTime.UtcNow < mode.Retry) continue;
                mode.Retry = DateTime.UtcNow.AddSeconds(settings.UpgradeIntervalSeconds);
                foreach (var expired in mode.Failed.Where(p => p.Value <= DateTime.UtcNow).Select(p => p.Key).ToArray()) mode.Failed.Remove(expired);
                foreach (var block in entry.Value.OrderBy(b => b.CubeGrid.EntityId).ThenBy(b => b.Position.X).ThenBy(b => b.Position.Y).ThenBy(b => b.Position.Z))
                {
                    string key = block.CubeGrid.EntityId + ":" + block.Position;
                    if (!block.IsFullIntegrity || mode.Upgraded.Contains(key) || mode.Failed.ContainsKey(key) ||
                        block.BuiltBy != player.Identity.IdentityId || block.CubeGrid.GetCubeBlock(block.Position) != block) continue;
                    var targets = upgrades.Targets(block.CubeGrid.EntityId, block.Position).Where(id => research.CanUse(mode.Player, id) &&
                        UpgradePaths.MatchesMode(EnhancedResearch.Shared.DefinitionIds.Key(block.BlockDefinition.Id), id, mode.Value)).ToList();
                    if (targets.Count != 1) continue;
                    try
                    {
                        nextUpgrade = DateTime.UtcNow.AddSeconds(settings.UpgradeIntervalSeconds);
                        upgrades.UpgradeWithWelder(mode.Player, welder, block, targets[0]);
                        foreach (var active in modes.Values) active.Upgraded.Add(key);
                        nextUpgrade = DateTime.UtcNow.AddSeconds(settings.UpgradeIntervalSeconds);
                        Sandbox.Game.MyVisualScriptLogicProvider.SendChatMessage("Upgraded " + block.BlockDefinition.DisplayNameText + ".", "Research", player.Identity.IdentityId);
                        break;
                    }
                    catch (Exception error)
                    {
                        mode.Failed[key] = DateTime.UtcNow.AddSeconds(60);
                        if (DateTime.UtcNow >= mode.NextError)
                        {
                            Sandbox.Game.MyVisualScriptLogicProvider.SendChatMessage(error.Message, "Research upgrade", player.Identity.IdentityId);
                            mode.NextError = DateTime.UtcNow.AddSeconds(30);
                        }
                        break;
                    }
                }
            }
            // Detection snapshots expire every update: a moving welder cannot upgrade an old target.
            detected.Clear();
        }

    }
}
