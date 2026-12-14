using System;
using VRage.Game;

namespace EnhancedWeldersGrinders
{
    internal static class ToolIdentity
    {
        internal static bool BaseTool(string type, string subtype)
        {
            string tool = type == "MyObjectBuilder_ShipWelder" ? "Welder" : type == "MyObjectBuilder_ShipGrinder" ? "Grinder" : null;
            if (tool == null) return false;
            return subtype == "LargeShip" + tool || subtype == "SmallShip" + tool ||
                subtype == "LargeShip" + tool + "Reskin" || subtype == "SmallShip" + tool + "Reskin";
        }

        internal static bool EnhancedSource(MyModContext context)
        {
            if (context == null || context.IsBaseGame) return false;
            var item = context.ModItem;
            return EnhancedSource(item.PublishedServiceName, item.PublishedFileId, context.ModId ?? context.ModName);
        }

        internal static bool EnhancedSource(string service, ulong id, string local)
        {
            if (id != 0)
            {
                if (string.Equals(service, "Steam", StringComparison.OrdinalIgnoreCase))
                    return id == 2929487237 || id == 3015870533 || id == 875707065;
                if (string.Equals(service, "mod.io", StringComparison.OrdinalIgnoreCase))
                    return id == 6125292 || id == 6080278 || id == 1577155;
                return false;
            }
            return local == "Space Engineers [Enhanced] - Core Framework" ||
                local == "Space Engineers [Enhanced] - Core Framework (Alpha)" ||
                local == "Space Engineers [Enhanced] - Core Framework (Complete)";
        }
    }
}
