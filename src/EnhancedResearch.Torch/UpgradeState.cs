using System;
using System.Reflection;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Cube;
using Sandbox.ModAPI;
using VRage.Game;
using SpaceEngineers.Game.ModAPI;

namespace EnhancedResearch.Torch
{
    internal static class UpgradeState
    {
        public static void Validate(MySlimBlock block, MyCubeBlockDefinition target, MyObjectBuilder_CubeBlock original)
        {
            if (target.Id.TypeId != block.BlockDefinition.Id.TypeId && !IsPistonAlias(original, target.Id))
                throw new InvalidOperationException("Upgrade changes the serialized block type; a conversion adapter is required.");
            if ((block.FatBlock as IMyCockpit)?.Pilot != null)
                throw new InvalidOperationException("Leave the cockpit before upgrading it.");
            if ((block.FatBlock as IMyMechanicalConnectionBlock)?.Top != null || (block.FatBlock as IMyAttachableTopBlock)?.Base != null)
                throw new InvalidOperationException("Detach the mechanical head before upgrading this base or head.");
            if (original is MyObjectBuilder_MechanicalConnectionBlock mechanical && mechanical.TopBlockId.HasValue)
                throw new InvalidOperationException("Finish detaching the mechanical head before upgrading.");
            if (original.ConstructionStockpile?.Items?.Length > 0)
                throw new InvalidOperationException("Empty the construction stockpile before upgrading.");
            if ((block.FatBlock as IMyShipConnector)?.Status == Sandbox.ModAPI.Ingame.MyShipConnectorStatus.Connected)
                throw new InvalidOperationException("Disconnect the connector before upgrading it.");
            if ((block.FatBlock as IMyLandingGear)?.IsLocked == true)
                throw new InvalidOperationException("Unlock the landing gear before upgrading it.");
            if (block.FatBlock is IMyGasTank tank)
            {
                var oldDefinition = block.BlockDefinition as MyGasTankDefinition;
                var next = target as MyGasTankDefinition;
                if (next == null || oldDefinition == null || next.StoredGasId != oldDefinition.StoredGasId ||
                    next.Capacity <= 0 || tank.FilledRatio * tank.Capacity > next.Capacity)
                    throw new InvalidOperationException("Replacement cannot preserve the stored gas.");
            }
            if (block.FatBlock is IMyBatteryBlock battery && target is MyBatteryBlockDefinition nextBattery &&
                battery.CurrentStoredPower > nextBattery.MaxStoredPower)
                throw new InvalidOperationException("Replacement cannot preserve the stored electrical charge.");
        }

        public static MyObjectBuilder_CubeBlock Replacement(MySlimBlock block, MyCubeBlockDefinition target, MyObjectBuilder_CubeBlock original)
        {
            var replacement = CloneForTarget(original, target.Id);
            replacement.SubtypeName = target.Id.SubtypeName;
            // Gas is stored as a ratio; retaining that ratio would manufacture gas in a larger tank.
            if (replacement is MyObjectBuilder_GasTank gas && block.FatBlock is IMyGasTank tank)
                gas.FilledRatio = PreservedRatio(tank.FilledRatio, tank.Capacity, ((MyGasTankDefinition)target).Capacity);
            if (replacement is MyObjectBuilder_BatteryBlock battery && block.FatBlock is IMyBatteryBlock stored)
            {
                battery.CurrentStoredPower = stored.CurrentStoredPower;
                battery.MaxStoredPower = ((MyBatteryBlockDefinition)target).MaxStoredPower;
            }
            if (replacement is MyObjectBuilder_Cockpit cockpit && block.FatBlock is IMyCockpit seat && target is MyCockpitDefinition nextSeat)
            {
                cockpit.OxygenLevel = PreservedRatio(seat.OxygenFilledRatio, seat.OxygenCapacity, nextSeat.OxygenCapacity);
            }
            return replacement;
        }

        internal static MyObjectBuilder_CubeBlock CloneForTarget(MyObjectBuilder_CubeBlock original, MyDefinitionId target)
        {
            var clone = (MyObjectBuilder_CubeBlock)original.Clone();
            if (clone.TypeId == target.TypeId) return clone;
            if (!IsPistonAlias(clone, target)) throw new InvalidOperationException("Unsupported block-type conversion.");
            MyObjectBuilder_PistonBase piston = target.TypeId == typeof(MyObjectBuilder_ExtendedPistonBase)
                ? new MyObjectBuilder_ExtendedPistonBase() : new MyObjectBuilder_PistonBase();
            // ExtendedPistonBase has the same serialized state as PistonBase. Copy the deep-cloned
            // shared schema, including terminal settings and mechanical position, into the exact target type.
            foreach (var field in typeof(MyObjectBuilder_PistonBase).GetFields(BindingFlags.Public | BindingFlags.Instance))
                field.SetValue(piston, field.GetValue(clone));
            return piston;
        }

        private static bool IsPistonAlias(MyObjectBuilder_CubeBlock original, MyDefinitionId target)
        {
            return (original.GetType() == typeof(MyObjectBuilder_PistonBase) || original.GetType() == typeof(MyObjectBuilder_ExtendedPistonBase)) &&
                (target.TypeId == typeof(MyObjectBuilder_PistonBase) || target.TypeId == typeof(MyObjectBuilder_ExtendedPistonBase));
        }

        internal static float PreservedRatio(double ratio, double capacity, double targetCapacity)
        {
            if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio < 0 || ratio > 1 ||
                double.IsNaN(capacity) || double.IsInfinity(capacity) || capacity < 0 ||
                double.IsNaN(targetCapacity) || double.IsInfinity(targetCapacity) || targetCapacity < 0 || ratio * capacity > targetCapacity)
                throw new InvalidOperationException("Replacement cannot preserve its stored resource.");
            return targetCapacity == 0 ? 0 : (float)(ratio * capacity / targetCapacity);
        }

        internal static string SerializeState(object value)
        {
            // Engine object builders are polymorphic; the base-type XML serializer rejects derived blocks/items.
            using (var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture))
            {
                VRage.MyXmlSerializerManager.GetOrCreateSerializer(value.GetType()).Serialize(text, value);
                return text.ToString();
            }
        }

        internal static bool References(MyObjectBuilder_CubeBlock builder, long entityId, bool ignoreOwnId = false)
        {
            if (entityId == 0) return false;
            var root = XDocument.Parse(SerializeState(builder)).Root;
            string id = entityId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return root.DescendantsAndSelf().Any(e =>
                (!e.HasElements && e.Value == id && !(ignoreOwnId && e.Parent == root && e.Name.LocalName == "EntityId")) ||
                e.Attributes().Any(a => a.Value == id));
        }

        public static void Verify(MySlimBlock replacement, MyObjectBuilder_CubeBlock expected)
        {
            if (replacement.FatBlock is IMyGasTank tank && expected is MyObjectBuilder_GasTank gas && Math.Abs(tank.FilledRatio - gas.FilledRatio) > 0.000001)
                throw new InvalidOperationException("Replacement did not preserve its gas quantity.");
            if (replacement.FatBlock is IMyBatteryBlock battery && expected is MyObjectBuilder_BatteryBlock stored &&
                Math.Abs(battery.CurrentStoredPower - stored.CurrentStoredPower) > 0.000001)
                throw new InvalidOperationException("Replacement did not preserve its electrical charge.");
            if (replacement.FatBlock is IMyCockpit seat && expected is MyObjectBuilder_Cockpit cockpit &&
                Math.Abs(seat.OxygenFilledRatio - cockpit.OxygenLevel) > 0.000001)
                throw new InvalidOperationException("Replacement did not preserve its cockpit oxygen.");
        }
    }
}
