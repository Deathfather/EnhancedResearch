using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NLog;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems.Conveyors;
using Sandbox.Game.GameSystems;
using Sandbox.Game.Weapons;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Entity;

namespace EnhancedWeldersGrinders
{
    internal sealed class ToolDiagnosticSample
    {
        public MySlimBlock[] Blocks;
        public float Integrity;
        public int Detected, Candidates, Selected;
    }

    internal sealed class ComponentSupply
    {
        public string Name;
        public int Needed;
        public decimal InWelder, InCargo, Reachable;
    }

    internal static class ToolDiagnostics
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        public static ToolDiagnosticSample Capture(ToolState state, HashSet<MySlimBlock> targets)
        {
            var blocks = (targets.Count > 0 ? targets : state.Original).Where(b => b != null).Take(4).ToArray();
            return new ToolDiagnosticSample { Blocks = blocks, Integrity = blocks.Sum(b => b.Integrity),
                Detected = state.Original.Count, Candidates = state.Candidates.Count, Selected = targets.Count };
        }

        public static void Report(MyShipToolBase tool, ToolDiagnosticSample sample, bool worked, Exception error)
        {
            var inventory = tool.GetInventory();
            var text = new StringBuilder("Tool diagnostic: ").Append(Clean(tool.CustomName.ToString()))
                .Append(" [").Append(tool.BlockDefinition.Id).Append("; entity ").Append(tool.EntityId).Append("]")
                .Append(" enabled=").Append(tool.Enabled).Append(" working=").Append(tool.IsWorking)
                .Append(" conveyor=").Append(tool.UseConveyorSystem)
                .Append(" detected=").Append(sample.Detected).Append(" candidates=").Append(sample.Candidates)
                .Append(" selected=").Append(sample.Selected).Append(" native-result=").Append(worked)
                .Append(" sampled-integrity-gain=").Append((sample.Blocks.Sum(b => b.Integrity) - sample.Integrity).ToString("0.###", CultureInfo.InvariantCulture));
            if (inventory != null)
                text.Append(" inventory-items=").Append(inventory.ItemCount)
                    .Append(" free-volume=").Append(((decimal)inventory.MaxVolume - (decimal)inventory.CurrentVolume).ToString("0.###", CultureInfo.InvariantCulture));
            if (error != null) text.Append(" exception=").Append(Clean(error.Message));

            var missing = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var block in sample.Blocks)
            {
                if (block.CubeGrid == null || block.CubeGrid.Closed || block.CubeGrid.GetCubeBlock(block.Position) != block) continue;
                text.Append(" | target=").Append(block.BlockDefinition.Id).Append('@').Append(block.Position)
                    .Append(" build=").Append(block.BuildLevelRatio.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(" can-build=").Append(inventory != null && block.CanContinueBuild(inventory));
                block.GetMissingComponents(missing);
            }

            if (tool is SpaceEngineers.Game.Entities.Blocks.MyShipWelder && missing.Count > 0)
            {
                // Explicit, opt-in diagnostics only: inspect stock and routes; never move components.
                var terminals = new List<IMyTerminalBlock>();
                var terminalSystem = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(tool.CubeGrid);
                if (terminalSystem != null) terminalSystem.GetBlocks(terminals);
                var cargo = terminals.OfType<IMyCargoContainer>().Take(128).ToArray();
                text.Append(" | cargo-inspected=").Append(cargo.Length);
                foreach (var need in missing.OrderBy(p => p.Key, StringComparer.Ordinal).Take(8))
                {
                    var id = new MyDefinitionId(typeof(MyObjectBuilder_Component), need.Key);
                    var supply = new ComponentSupply { Name = need.Key, Needed = need.Value,
                        InWelder = inventory == null ? 0 : (decimal)inventory.GetItemAmount(id) };
                    foreach (var container in cargo)
                    {
                        var store = container.GetInventory(0) as MyInventory;
                        if (store == null) continue;
                        decimal amount = (decimal)store.GetItemAmount(id);
                        if (amount <= 0) continue;
                        supply.InCargo += amount;
                        var endpoint = container as IMyConveyorEndpointBlock;
                        bool route = endpoint != null && (store.GetFlags() & MyInventoryFlags.CanSend) != 0 &&
                            MyGridConveyorSystem.Reachable(endpoint, tool, tool.OwnerId, id);
                        if (route) supply.Reachable += amount;
                        text.Append(" | cargo=").Append(Clean(container.CustomName)).Append('#').Append(container.EntityId)
                            .Append(' ').Append(need.Key).Append('=').Append(amount.ToString(CultureInfo.InvariantCulture))
                            .Append(" route=").Append(route);
                    }
                    text.Append(" | ").Append(Describe(supply));
                }
            }
            Log.Info(text.ToString());
        }

        internal static string Describe(ComponentSupply supply)
        {
            string status = supply.InWelder >= supply.Needed ? "in-welder" : supply.Reachable > 0 ? "reachable-in-cargo" :
                supply.InCargo > 0 ? "cargo-route-blocked" : "not-found-in-inspected-cargo";
            return string.Format(CultureInfo.InvariantCulture, "{0}: missing={1}, welder={2}, cargo={3}, reachable={4}, {5}",
                supply.Name, supply.Needed, supply.InWelder, supply.InCargo, supply.Reachable, status);
        }

        private static string Clean(string value) => (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
    }
}
