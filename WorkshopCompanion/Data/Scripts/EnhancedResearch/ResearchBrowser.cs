using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;

namespace EnhancedResearch.Client
{
    // Presentation only: grouping never changes skill IDs, prerequisites, prices or player state.
    internal static class ResearchBrowser
    {
        internal sealed class Entry
        {
            public string Key;
            public string Name;
            public int Depth;
            public int Count;
            public int CompletedCount;
            public bool Expanded;
            public ResearchItem Item;
        }

        internal static List<Entry> Build(IEnumerable<ResearchItem> items, ISet<string> completed,
            ISet<string> expanded, bool searching)
        {
            var result = new List<Entry>();
            foreach (var tier in items.GroupBy(i => i.Tier).OrderBy(g => g.Key))
            {
                string tierKey = "tier:" + tier.Key;
                var root = Group(tierKey, TierName(tier.Key), 0, tier, completed, searching || expanded.Contains(tierKey));
                result.Add(root);
                if (!root.Expanded) continue;
                foreach (var category in tier.GroupBy(Category).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    string categoryKey = tierKey + "/" + category.Key;
                    var branch = Group(categoryKey, category.Key, 1, category, completed, searching || expanded.Contains(categoryKey));
                    result.Add(branch);
                    if (!branch.Expanded) continue;
                    foreach (var item in category)
                        result.Add(new Entry { Key = item.Id, Name = item.Name, Depth = 2, Item = item });
                }
            }
            return result;
        }

        private static Entry Group(string key, string name, int depth, IEnumerable<ResearchItem> items,
            ISet<string> completed, bool expanded)
        {
            return new Entry { Key = key, Name = name, Depth = depth, Expanded = expanded,
                Count = items.Count(), CompletedCount = items.Count(i => completed.Contains(i.Id)) };
        }

        internal static string TierName(int tier)
        {
            switch (tier)
            {
                case 0: return "T0 / Base blocks";
                case 1: return "T1 / Enhanced";
                case 2: return "T2 / Proficient";
                case 3: return "T3 / Elite";
                default: return "Tier " + tier;
            }
        }

        internal static string Category(ResearchItem item)
        {
            string audited = AuditedCategory(item);
            if (audited != null) return audited;
            string type = item.Category ?? "";
            if (type.Length == 0 && item.Id != null)
                type = item.Id.Split('/')[0].Replace("MyObjectBuilder_", "");
            switch (type)
            {
                case "Assembler": case "Refinery": case "SurvivalKit": case "UpgradeModule":
                    return "Production";
                case "BatteryBlock": case "Reactor": case "HydrogenEngine": case "SolarPanel": case "WindTurbine":
                    return "Power";
                case "CargoContainer": case "Collector": case "Conveyor": case "ConveyorConnector":
                case "ConveyorSorter": case "ShipConnector":
                    return "Logistics";
                case "OxygenGenerator": case "OxygenTank": case "OxygenFarm": case "AirVent":
                    return "Atmosphere";
                case "Thrust": case "Gyro": case "JumpDrive": case "Cockpit": case "RemoteControl":
                case "LandingGear": case "Parachute":
                    return "Flight & Navigation";
                case "MotorStator": case "MotorRotor": case "MotorAdvancedStator": case "MotorAdvancedRotor":
                case "PistonBase": case "ExtendedPistonBase": case "PistonTop": case "MotorSuspension":
                case "Wheel": case "MergeBlock":
                    return "Mechanical";
                case "ShipWelder": case "ShipGrinder": case "Drill": case "Projector": case "OreDetector":
                    return "Tools & Construction";
                case "SmallGatlingGun": case "SmallMissileLauncher": case "SmallMissileLauncherReload":
                case "LargeGatlingTurret": case "LargeMissileTurret": case "InteriorTurret": case "Warhead":
                case "TurretControlBlock": case "Decoy": case "SafeZoneBlock": case "TargetDummyBlock":
                    return "Weapons & Defense";
                case "ButtonPanel": case "SensorBlock": case "TimerBlock": case "MyProgrammableBlock":
                case "EventControllerBlock": case "BasicMissionBlock": case "DefensiveCombatBlock":
                case "OffensiveCombatBlock": case "FlightMovementBlock": case "PathRecorderBlock":
                case "BroadcastController": case "EmotionControllerBlock":
                    return "Automation";
                case "RadioAntenna": case "LaserAntenna": case "Beacon": case "CameraBlock":
                case "TextPanel": case "LCDPanelsBlock": case "TransponderBlock":
                    return "Communications";
                case "Door": case "AirtightHangarDoor": case "AirtightSlideDoor": case "Passage": case "Ladder2":
                    return "Structure";
                case "InteriorLight": case "ReflectorLight": case "Searchlight": case "EmissiveBlock":
                    return "Lighting";
                case "MedicalRoom": case "CryoChamber": case "VendingMachine": case "Kitchen": case "Planter":
                    return "Living & Survival";
                case "StoreBlock": case "ContractBlock": return "Economy";
                case "GravityGenerator": case "GravityGeneratorSphere": case "VirtualMass": case "SpaceBall":
                    return "Gravity";
                case "Jukebox": case "SoundBlock": case "ExhaustBlock": case "HeatVentBlock":
                    return "Decorative";
            }
            string hint = (item.Id + " " + item.Name).ToLowerInvariant();
            if (Contains(hint, "microemitter")) return "Weapons & Defense";
            if (Contains(hint, "separationcharge")) return "Tools & Construction";
            if (Contains(hint, "armor", "armour")) return "Armor";
            if (Contains(hint, "refinery", "assembler")) return "Production";
            if (Contains(hint, "conveyor", "cargo", "container")) return "Logistics";
            if (Contains(hint, "turret", "cannon", "railgun", "gatling", "missile", "launcher")) return "Weapons & Defense";
            if (Contains(hint, "catwalk", "railing", "stairs", "stair", "ladder", "window", "truss", "beam", "pillar", "passage", "floor", "wall", "intake"))
                return "Structure";
            if (type == "CubeBlock" || type == "TerminalBlock" || type == "FunctionalBlock") return "Decorative";
            return "Other Mods";
        }

        internal static string AuditedCategory(ResearchItem item)
        {
            string name = item.Name ?? "";
            var tier = new[] { "", "Enhanced ", "Proficient ", "Elite " };
            if (item.Tier > 0 && item.Tier < tier.Length && name.StartsWith(tier[item.Tier], StringComparison.Ordinal))
                name = name.Substring(tier[item.Tier].Length);
            if (name.StartsWith("Quantum ", StringComparison.Ordinal)) name = name.Substring(8);
            switch (name)
            {
                case "Bathroom Fixtures": case "Passenger Seats": case "Passenger Benches": case "Jump Seats":
                case "Inset Planters": case "Inset Kitchens": case "Inset Terrariums": case "Laboratory Vats":
                case "First Aid Cabinets": case "Kitchen Appliances": case "Kitchen Fixtures": case "Showers":
                case "Vivariums": case "Medical Displays": case "Algae Farms":
                    return "Living & Survival";
                case "Lounge Seating": case "Office Furniture": case "Office Desks": case "Console Furniture":
                case "Console Panels": case "Lab Experiments": case "Laboratory Furniture": case "Laboratory Fixtures":
                case "Microscope Desks": case "Lab Equipment": case "Lab Storage Cabinets": case "Lab Workbenches": case "Lab Freezers":
                case "Bar Counters": case "Bookshelves": case "Wall Stowage": case "Lockers":
                case "Barrel Props": case "Freight Props": case "Storage Bin Props": case "Decorative Pipes and Conduits":
                case "Cargo Crates and Freight Props": case "Decorative Conduits": case "Decorative Pipes and Cable Runs":
                    return "Decorative";
                case "Armory Storage": case "Defensive Cover": case "Prototech Microwave Emitters":
                    return "Weapons & Defense";
                case "Holographic Consoles": case "Billboard Displays": case "Text and LCD Displays":
                    return "Communications";
                case "Ventilation Ducts":
                    return "Atmosphere";
                case "Bridge Structure": case "Walkable Scaffolds": case "Cylindrical Columns": case "Rounded Cladding":
                case "Exterior Intake Blocks": case "Interior Floors": case "Railings": case "Catwalks":
                case "Structural Pillars": case "Stairs and Ramps": case "Corridors and Passages": case "Windows and Viewports":
                case "Barred Windows": case "Bay Windows":
                    return "Structure";
                default: return null;
            }
        }

        internal static bool Matches(ResearchItem item, string needle)
        {
            return (item.Name ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                item.Id.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                item.Blocks.Any(b => (b.Name ?? b.Id).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool Contains(string value, params string[] terms)
        {
            return terms.Any(value.Contains);
        }
    }
}
