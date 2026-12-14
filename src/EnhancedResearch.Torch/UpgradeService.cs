using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;
using EnhancedResearch.Shared;
using Sandbox.Definitions;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ObjectBuilders;
using VRage.Utils;
using VRageMath;
using VRage.Game.ObjectBuilders.Components;
using Sandbox.Game.GameSystems;
using Sandbox.Game.GameSystems.Conveyors;
using Sandbox.Common.ObjectBuilders;
using SpaceEngineers.Game.Entities.Blocks;

namespace EnhancedResearch.Torch
{
    internal sealed class UpgradeService
    {
        private sealed class Quote
        {
            public ulong Player;
            public long Grid;
            public long Block;
            public Vector3I Position;
            public string Target;
            public string Source;
            public long Welder;
            public DateTime Expires;
        }
        private sealed class Plan
        {
            public MyCubeGrid Grid;
            public MySlimBlock Block;
            public MyCubeBlockDefinition Target;
            public Dictionary<long, IMyInventory> Cargo;
            public List<ComponentCost> Cost;
            public List<RefundAllocation> Withdrawals;
            public List<RefundAllocation> Refunds;
            public MyObjectBuilder_CubeBlock Original;
            public MyObjectBuilder_Inventory[] BlockInventories;
        }
        private readonly Dictionary<string, Quote> quotes = new Dictionary<string, Quote>(StringComparer.Ordinal);
        private readonly CatalogBuilder catalog;
        private readonly PaidResearchService research;
        private readonly ServerSettings settings;
        private bool recoveryRequired;

        public UpgradeService(CatalogBuilder catalog, PaidResearchService research, ServerSettings settings)
        {
            this.catalog = catalog; this.research = research; this.settings = settings;
        }

        public void Preview(ulong steamId, ResearchRequest request, ResearchReply reply)
        {
            if (!settings.EnableUpgrades) throw new InvalidOperationException("In-place upgrades are disabled by the server.");
            var position = new Vector3I(request.X, request.Y, request.Z);
            if (string.IsNullOrEmpty(request.SkillId))
            {
                reply.UpgradeTargets = Targets(request.GridId, position).Where(id => research.CanUse(steamId, id)).ToList();
                if (reply.UpgradeTargets.Count == 0) throw new InvalidOperationException("No researched upgrade is available for this block.");
                return;
            }
            var plan = Prepare(steamId, request.GridId, position, request.SkillId, null);
            PreviewPlan(steamId, plan, 0, reply);
        }

        public List<string> Targets(long gridId, Vector3I position)
        {
            MyEntity entity;
            List<string> targets;
            if (!MyEntities.TryGetEntityById(gridId, out entity) || !(entity is MyCubeGrid)) return new List<string>();
            var block = ((MyCubeGrid)entity).GetCubeBlock(position);
            return block != null && catalog.UpgradeTargets.TryGetValue(DefinitionIds.Key(block.BlockDefinition.Id), out targets)
                ? targets.ToList() : new List<string>();
        }

        public void UpgradeWithWelder(ulong steamId, MyShipWelder welder, MySlimBlock block, string target)
        {
            var plan = Prepare(steamId, block.CubeGrid.EntityId, block.Position, target, welder);
            var reply = new ResearchReply();
            PreviewPlan(steamId, plan, welder.EntityId, reply);
            Execute(steamId, reply.Confirmation);
        }

        private void PreviewPlan(ulong steamId, Plan plan, long welder, ResearchReply reply)
        {
            foreach (string expired in quotes.Where(p => p.Value.Expires < DateTime.UtcNow).Select(p => p.Key).ToList()) quotes.Remove(expired);
            if (quotes.Count >= 128) throw new InvalidOperationException("Too many pending upgrade previews.");
            string token = Guid.NewGuid().ToString("N");
            quotes.Add(token, new Quote { Player = steamId, Grid = plan.Grid.EntityId, Block = plan.Block.FatBlock?.EntityId ?? 0,
                Source = DefinitionIds.Key(plan.Block.BlockDefinition.Id), Welder = welder,
                Position = plan.Block.Position, Target = DefinitionIds.Key(plan.Target.Id), Expires = DateTime.UtcNow.AddSeconds(60) });
            reply.Confirmation = token;
            reply.Message = plan.Block.BlockDefinition.DisplayNameText + " -> " + plan.Target.DisplayNameText + "\n\nConsumes from connected cargo:\n" +
                string.Join("\n", plan.Cost.Select(c => c.Amount + " " + MyDefinitionManager.Static.GetComponentDefinition(MyDefinitionId.Parse(c.Id)).DisplayNameText)) +
                "\n\nOriginal components refunded to cargo. Your personal inventory is not used. Stored items and supported block state are retained.";
        }

        public void Execute(ulong steamId, string token)
        {
            string committedToken;
            string checkpointKey = "EnhancedResearch.LastUpgrade.v1." + steamId;
            if (!string.IsNullOrEmpty(token) && MyAPIGateway.Utilities.GetVariable(checkpointKey, out committedToken) && committedToken == token) return;
            Quote quote;
            if (token == null || !quotes.TryGetValue(token, out quote) || quote.Player != steamId || quote.Expires < DateTime.UtcNow)
                throw new InvalidOperationException("Upgrade confirmation expired. Preview again.");
            quotes.Remove(token);
            MyEntity welderEntity = null;
            if (quote.Welder != 0 && (!MyEntities.TryGetEntityById(quote.Welder, out welderEntity) || !(welderEntity is MyShipWelder)))
                throw new InvalidOperationException("Upgrade welder is no longer present.");
            var plan = Prepare(steamId, quote.Grid, quote.Position, quote.Target, welderEntity as MyShipWelder);
            if ((plan.Block.FatBlock?.EntityId ?? 0) != quote.Block || DefinitionIds.Key(plan.Block.BlockDefinition.Id) != quote.Source)
                throw new InvalidOperationException("Block changed since preview.");
            if (MyAsyncSaving.InProgress) throw new InvalidOperationException("World save in progress. Try again shortly.");
            if (!MySession.Static.Save()) throw new IOException("Could not create the pre-upgrade checkpoint. Nothing changed.");
            // Saving can invoke other plugins. Recheck inventory, permissions and the target before any debit.
            plan = Prepare(steamId, quote.Grid, quote.Position, quote.Target, welderEntity as MyShipWelder);
            if ((plan.Block.FatBlock?.EntityId ?? 0) != quote.Block || DefinitionIds.Key(plan.Block.BlockDefinition.Id) != quote.Source)
                throw new InvalidOperationException("Block changed during checkpoint.");
            var inventories = plan.Withdrawals.Concat(plan.Refunds).Select(a => plan.Cargo[a.CargoId]).Distinct().ToDictionary(i => i,
                i => ((MyInventory)i).GetObjectBuilder());
            var replacement = UpgradeState.Replacement(plan.Block, plan.Target, plan.Original);
            replacement.EntityId = MyEntityIdentifier.AllocateId();
            bool removed = false;
            bool cleared = false;
            try
            {
                foreach (var component in plan.Withdrawals)
                {
                    var inventory = plan.Cargo[component.CargoId];
                    var id = MyDefinitionId.Parse(component.ComponentId);
                    var before = inventory.GetItemAmount(id);
                    inventory.RemoveItemsOfType(Amount(component.Amount), id);
                    if (inventory.GetItemAmount(id) != before - Amount(component.Amount))
                        throw new InvalidOperationException("Component consumption did not complete exactly.");
                }
                // Keen drops inventories when a block is razed. Contents already exist in the
                // replacement snapshot, so empty every old inventory before removal to avoid duplication.
                cleared = true;
                ClearBlockInventories(plan.Block);
                plan.Grid.RazeBlock(plan.Block.Position, steamId);
                removed = plan.Grid.GetCubeBlock(plan.Block.Position) == null;
                if (!removed) throw new InvalidOperationException("Block removal was rejected.");
                var upgraded = AddAndBroadcast(plan.Grid, replacement, plan.Target);
                VerifyInventories(upgraded, plan.BlockInventories);
                UpgradeState.Verify(upgraded, replacement);
                foreach (var refund in plan.Refunds)
                {
                    var inventory = plan.Cargo[refund.CargoId];
                    var id = MyDefinitionId.Parse(refund.ComponentId);
                    if (!inventory.CanItemsBeAdded(Amount(refund.Amount), id)) throw new InvalidOperationException("Refund cargo capacity changed.");
                    var before = inventory.GetItemAmount(id);
                    inventory.AddItems(Amount(refund.Amount), (MyObjectBuilder_PhysicalObject)MyObjectBuilderSerializer.CreateNewObject(id));
                    if (inventory.GetItemAmount(id) != before + Amount(refund.Amount))
                        throw new InvalidOperationException("Component refund did not complete exactly.");
                }
                MyAPIGateway.Utilities.SetVariable(checkpointKey, token);
                if (!MySession.Static.Save()) throw new IOException("Upgrade checkpoint failed.");
            }
            catch
            {
                try
                {
                    if (removed)
                    {
                        var block = plan.Grid.GetCubeBlock(plan.Original.Min);
                        if (block != null)
                        {
                            ClearBlockInventories(block);
                            plan.Grid.RazeBlock(block.Position, steamId);
                            if (plan.Grid.GetCubeBlock(block.Position) != null) throw new InvalidOperationException("Rollback removal failed.");
                        }
                        var restored = (MyObjectBuilder_CubeBlock)plan.Original.Clone();
                        restored.EntityId = MyEntityIdentifier.AllocateId();
                        AddAndBroadcast(plan.Grid, restored, plan.Block.BlockDefinition);
                    }
                    else if (cleared)
                    {
                        for (int i = 0; i < plan.BlockInventories.Length; i++)
                            RestoreInventory((IMyInventory)plan.Block.FatBlock.GetInventory(i), plan.BlockInventories[i]);
                    }
                    foreach (var snapshot in inventories)
                        RestoreInventory(snapshot.Key, snapshot.Value);
                    MyAPIGateway.Utilities.SetVariable(checkpointKey, "");
                    if (!MySession.Static.Save()) recoveryRequired = true;
                }
                catch { recoveryRequired = true; }
                if (recoveryRequired) research.PauseForRecovery();
                throw;
            }
        }

        private Plan Prepare(ulong steamId, long gridId, Vector3I position, string targetId, MyShipWelder welder)
        {
            if (!settings.EnableUpgrades) throw new InvalidOperationException("In-place upgrades are disabled by the server.");
            if (recoveryRequired || research.RecoveryRequired) throw new InvalidOperationException("Upgrade recovery requires administrator attention.");
            MyPlayer player;
            MySession.Static.Players.TryGetPlayerBySteamId(steamId, out player);
            MyEntity entity;
            if (player?.Identity == null || (welder == null && player.Character == null) || !MyEntities.TryGetEntityById(gridId, out entity) || !(entity is MyCubeGrid))
                throw new InvalidOperationException("Player and target grid must be present.");
            var grid = (MyCubeGrid)entity;
            var block = grid.GetCubeBlock(position);
            if (block == null || (block.FatBlock != null && block.FatBlock.OwnerId != player.Identity.IdentityId && block.FatBlock.OwnerId != 0) ||
                block.BuiltBy != player.Identity.IdentityId || !grid.Editable || grid.Projector != null)
                throw new InvalidOperationException("Only your own built blocks can be upgraded.");
            block.ComputeWorldCenter(out var center);
            if (welder == null && Vector3D.DistanceSquared(center, player.Character.PositionComp.GetPosition()) > settings.UpgradeDistanceMeters * settings.UpgradeDistanceMeters)
                throw new InvalidOperationException("Move closer to the block.");
            if (welder != null && (!welder.IsWorking || !welder.UseConveyorSystem || !((IMyTerminalBlock)welder).HasPlayerAccess(player.Identity.IdentityId)))
                throw new InvalidOperationException("Ship welder must be working, accessible and using conveyors.");
            if (!block.IsFullIntegrity || block.HasDeformation || grid.WillRemoveBlockSplitGrid(block) || grid.BlocksCount <= 1)
                throw new InvalidOperationException("Block must be fully repaired and removable without splitting the grid.");
            if (!Targets(gridId, position).Contains(targetId)) throw new InvalidOperationException("That target is not an exact upgrade of this block.");
            var target = catalog.Definitions[targetId];
            if (!research.CanUse(steamId, targetId)) throw new InvalidOperationException("Research the target block first.");
            if (target.Size != block.BlockDefinition.Size || target.Center != block.BlockDefinition.Center || target.CubeSize != grid.GridSizeEnum ||
                !StateFiles.Format(target.MountPoints).Equals(StateFiles.Format(block.BlockDefinition.MountPoints), StringComparison.Ordinal))
                throw new InvalidOperationException("Block footprint or attachment points differ.");
            if (!MySession.Static.GetComponent<MySessionComponentDLC>().HasDefinitionDLC(target, steamId))
                throw new InvalidOperationException("Target block DLC is not owned.");
            long actor = welder?.EntityId ?? player.Character.EntityId;
            if (!MySessionComponentSafeZones.IsActionAllowed(center, MySafeZoneAction.Building, actor, steamId) ||
                !MySessionComponentSafeZones.IsActionAllowed(center, MySafeZoneAction.Grinding, actor, steamId))
                throw new InvalidOperationException("Safe zone does not permit this upgrade.");
            if (!MySession.Static.CheckLimitsAndNotify(player.Identity.IdentityId, target.GetLimitType(),
                Math.Max(0, target.PCU - block.BlockDefinition.PCU), 0, grid.BlocksCount))
                throw new InvalidOperationException("Upgrade exceeds server block limits.");
            var original = block.GetObjectBuilder();
            UpgradeState.Validate(block, target, original);
            if (original.BuiltBy != player.Identity.IdentityId)
                throw new InvalidOperationException("This prototype only upgrades blocks you built, so PCU stays charged to the correct player.");
            if (original.MultiBlockId != 0) throw new InvalidOperationException("Multiblock assemblies require a dedicated upgrade adapter.");
            // Reject references that would break when the engine assigns the replacement a new entity ID.
            var terminal = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (terminal == null) throw new InvalidOperationException("Target terminal network is unavailable.");
            if (UpgradeState.References(original, original.EntityId, true))
                throw new InvalidOperationException("Remove this block's self-referencing toolbar/automation action before upgrading.");
            var controllers = new List<IMyTerminalBlock>();
            terminal.GetBlocks(controllers);
            foreach (var controller in controllers)
            {
                if (controller == block.FatBlock) continue;
                if (block.FatBlock != null && UpgradeState.References(controller.GetObjectBuilderCubeBlock(), block.FatBlock.EntityId))
                    throw new InvalidOperationException("Another block references this block. Remove its toolbar/automation link before upgrading.");
            }
            var groups = new List<IMyBlockGroup>();
            terminal.GetBlockGroups(groups);
            foreach (var group in groups)
            {
                var members = new List<IMyTerminalBlock>(); group.GetBlocks(members);
                if (block.FatBlock != null && members.Any(b => b.EntityId == block.FatBlock.EntityId))
                    throw new InvalidOperationException("Remove this block from terminal groups before upgrading.");
            }
            var cost = Costs(target);
            var refund = Costs(block.BlockDefinition);
            var anchor = (IMyConveyorEndpointBlock)welder ?? block.FatBlock as IMyConveyorEndpointBlock;
            if (anchor == null && !settings.AllowGridCargoForNonConveyorBlocks)
                throw new InvalidOperationException("This block has no conveyor port. Use a conveyor-connected ship welder.");
            var cargoGrid = welder?.CubeGrid ?? grid;
            var cargo = cargoGrid.GetFatBlocks().OfType<IMyCargoContainer>().Where(c => c.EntityId != (block.FatBlock?.EntityId ?? 0) &&
                c.HasPlayerAccess(player.Identity.IdentityId)).ToDictionary(c => c.EntityId, c => (IMyInventory)c.GetInventory(0));
            var containers = cargo.Select(c => new UpgradeCargo { Id = c.Key,
                FreeVolume = Math.Max(0, (decimal)c.Value.MaxVolume - (decimal)c.Value.CurrentVolume),
                Available = cost.ToDictionary(r => r.Id, r => (((MyInventory)c.Value).GetFlags() & MyInventoryFlags.CanSend) != 0 &&
                    (anchor == null || CanRoute(c.Value.Owner as IMyConveyorEndpointBlock, anchor, player.Identity.IdentityId, r.Id))
                    ? (long)(decimal)c.Value.GetItemAmount(MyDefinitionId.Parse(r.Id)) : 0),
                AcceptedRefunds = new HashSet<string>(refund.Where(r => ((MyInventory)c.Value).CheckConstraint(MyDefinitionId.Parse(r.Id)) &&
                    c.Value.CanPutItems && (((MyInventory)c.Value).GetFlags() & MyInventoryFlags.CanReceive) != 0 &&
                    (anchor == null || CanRoute(anchor, c.Value.Owner as IMyConveyorEndpointBlock, player.Identity.IdentityId, r.Id))).Select(r => r.Id)) });
            var materials = UpgradePlanner.Plan(cost, refund, containers);
            return new Plan { Grid = grid, Block = block, Target = target, Original = original, Cargo = cargo,
                BlockInventories = Enumerable.Range(0, block.FatBlock?.InventoryCount ?? 0)
                    .Select(i => block.FatBlock.GetInventory(i).GetObjectBuilder()).ToArray(),
                Cost = cost, Withdrawals = materials.Withdrawals, Refunds = materials.Refunds };
        }
        private static bool CanRoute(IMyConveyorEndpointBlock from, IMyConveyorEndpointBlock to, long identity, string item)
        {
            return from != null && to != null && MyGridConveyorSystem.Reachable(from, to, identity, MyDefinitionId.Parse(item));
        }
        private static List<ComponentCost> Costs(MyCubeBlockDefinition definition)
        {
            return UpgradePlanner.Aggregate(definition.Components.Select(c => new ComponentCost {
                Id = DefinitionIds.Key(c.Definition.Id), Amount = c.Count, Volume = (decimal)c.Definition.Volume }));
        }
        private static MySlimBlock AddAndBroadcast(MyCubeGrid grid, MyObjectBuilder_CubeBlock builder, MyCubeBlockDefinition definition)
        {
            var added = ((IMyCubeGrid)grid).AddBlock(builder, false);
            if (added == null) throw new InvalidOperationException("Engine rejected the replacement block.");
            var location = new MyCubeGrid.MyBlockLocation { BlockDefinition = definition.Id, Min = added.Min, Max = added.Max,
                CenterPos = added.Position, Orientation = builder.BlockOrientation, EntityId = builder.EntityId, Owner = builder.BuiltBy };
            var visuals = new MyCubeGrid.MyBlockVisuals(((Vector3)builder.ColorMaskHSV).PackHSVToUint(), MyStringHash.GetOrCompute(builder.SkinSubtypeId));
            MyMultiplayer.RaiseEvent(grid, g => g.BuildBlockSucess, visuals, location, builder, 0L, true, builder.Owner);
            if (added.FatBlock != null) grid.ChangeOwnerRequest(grid, (MyCubeBlock)added.FatBlock, builder.Owner, builder.ShareMode);
            return (MySlimBlock)added;
        }
        private static void ClearBlockInventories(MySlimBlock block)
        {
            for (int i = 0; i < (block.FatBlock?.InventoryCount ?? 0); i++) block.FatBlock.GetInventory(i).Clear();
        }
        private static void RestoreInventory(IMyInventory inventory, MyObjectBuilder_Inventory snapshot)
        {
            inventory.Clear();
            foreach (var item in snapshot.Items)
                inventory.AddItems(item.Amount, (MyObjectBuilder_PhysicalObject)item.PhysicalContent.Clone());
            if (Contents(((MyInventory)inventory).GetObjectBuilder()) != Contents(snapshot))
                throw new InvalidOperationException("Inventory rollback did not restore exact contents.");
        }
        private static string Contents(MyObjectBuilder_Inventory inventory)
        {
            return string.Join("\n", inventory.Items.Select(i => UpgradeState.SerializeState(i.PhysicalContent) + "|" +
                ((decimal)i.Amount).ToString(System.Globalization.CultureInfo.InvariantCulture)).OrderBy(s => s, StringComparer.Ordinal));
        }
        private static void VerifyInventories(MySlimBlock block, MyObjectBuilder_Inventory[] snapshots)
        {
            if ((block.FatBlock?.InventoryCount ?? 0) != snapshots.Length) throw new InvalidOperationException("Replacement inventory layout differs.");
            for (int i = 0; i < snapshots.Length; i++)
            {
                var inventory = block.FatBlock.GetInventory(i);
                if (inventory.CurrentVolume > inventory.MaxVolume || Contents(inventory.GetObjectBuilder()) != Contents(snapshots[i]))
                    throw new InvalidOperationException("Replacement cannot preserve the original inventory contents.");
            }
        }
        private static MyFixedPoint Amount(long value) { return (MyFixedPoint)checked((int)value); }
    }
}
