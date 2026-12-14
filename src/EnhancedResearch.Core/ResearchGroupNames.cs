using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    internal static class ResearchGroupNames
    {
        internal static string For(ResearchGroupSpec spec, List<Skill> members)
        {
            var first = members[0];
            var types = members.Select(s => s.Id.Split('/')[0].Replace("MyObjectBuilder_", "")).Distinct().ToArray();
            var families = members.Select(Family).ToArray();
            bool compactJumpDrive = types.Length == 1 && types[0] == "JumpDrive" && families.All(f => f == "SmallJumpDrive");
            if (members.Count == 1 && !compactJumpDrive) return first.Name ?? first.Id;
            string name;
            if (spec != null && !string.IsNullOrWhiteSpace(spec.Name) && spec.Name != spec.Id) name = spec.Name;
            else if (compactJumpDrive) name = "Compact Jump Drive";
            else name = Bundle(types, families, members);
            if (first.Quantum && !name.Contains("Quantum")) name = "Quantum " + name;
            string tierName = new[] { "", "Enhanced ", "Proficient ", "Elite " }[first.Tier];
            if (tierName.Length > 0 && !name.StartsWith(tierName, StringComparison.Ordinal)) name = tierName + name;
            if (first.Id.EndsWith("x8vHS", StringComparison.OrdinalIgnoreCase)) name += " (Hybrid Speed)";
            else if (first.Id.EndsWith("x8vH", StringComparison.OrdinalIgnoreCase)) name += " (Hybrid)";
            else if (first.Id.EndsWith("x8vS", StringComparison.OrdinalIgnoreCase)) name += " (Speed)";
            return name;
        }

        private static string Bundle(string[] types, string[] families, List<Skill> members)
        {
            Func<string[], bool> only = allowed => types.All(allowed.Contains);
            Func<string, bool> allNamed = text => members.All(s => Contains(s.Name, text));
            Func<string, bool> allFamily = text => families.All(f => Contains(f, text));
            if (families.All(f => Contains(f, "AccessPanel"))) return "Access Panels";
            if (families.All(f => Contains(f, "ServerRack"))) return "Server Racks";
            if (families.All(f => Contains(f, "Prototech")))
                return "Prototech " + (types.Length == 1 ? types[0] == "Thrust" ? "Thrusters" : types[0] == "Gyro" ? "Gyroscopes" :
                    types[0] == "BatteryBlock" ? "Batteries" : types[0] == "Refinery" ? "Refineries" :
                    types[0] == "JumpDrive" ? "Jump Drives" : types[0] == "Assembler" ? "Assemblers" : "Systems" : "Systems");
            if (types.Length == 1) switch (types[0])
            {
                case "Refinery": return "Refineries";
                case "Assembler": return "Assemblers";
                case "Drill": return "Drills";
                case "ShipWelder": return "Ship Welders";
                case "ShipGrinder": return "Ship Grinders";
                case "CargoContainer":
                    if (families.All(f => Has(f, "BulkContainer", "CargoTerminal"))) return "Bulk Cargo & Terminals";
                    return families.All(f => Has(f, "Locker", "Cabinet", "Bookshelf", "WeaponRack", "LabCornerDesk"))
                        ? "Lockers, Cabinets & Weapon Racks" : "Cargo Containers";
                case "OxygenGenerator": return allFamily("DarkEnergy") ? "Dark Energy Generators" :
                    families.Any(f => Contains(f, "DarkEnergy")) ? "Oxygen & Dark Energy Generators" : "Oxygen Generators";
                case "OxygenTank": return allNamed("Bulky Hydrogen") ? "Bulky Hydrogen Tanks" :
                    allNamed("Oxygen") ? "Oxygen Tanks" : "Gas Storage Tanks";
                case "AirVent": return "Air Vents & Fans";
                case "UpgradeModule": return "Production Modules";
                case "BatteryBlock": return allNamed("Battery Bank") ? "Battery Banks" : "Batteries";
                case "Reactor": return allFamily("DarkEnergy") ? "Dark Energy Reactors" :
                    allFamily("Clangium") ? "Clangium Reactors" : "Reactors";
                case "HydrogenEngine": return "Hydrogen Engines";
                case "Thrust": return Thrusters(families);
                case "Gyro": return "Gyroscopes";
                case "RemoteControl": return "Remote Controls";
                case "Cockpit": return Cockpits(families);
                case "Beacon": return "Beacons";
                case "RadioAntenna": return "Radio Antennas";
                case "LaserAntenna": return "Laser Antennas";
                case "BroadcastController": return "Broadcast Controllers";
                case "TransponderBlock": return "Action Relays";
                case "LandingGear": return "Landing Gear";
                case "OxygenFarm": return "Oxygen Farms";
                case "Warhead": return "Warheads";
                case "SoundBlock": return "Sound Blocks";
                case "SensorBlock": return "Sensors";
                case "OreDetector": return "Ore Detectors";
                case "Parachute": return "Parachutes";
                case "Decoy": return "Decoys";
                case "ConveyorSorter": return "Conveyor Sorters";
                case "ShipConnector": return "Connectors";
                case "JumpDrive": return "Jump Drives";
                case "SafeZoneBlock": return "Safe Zones";
                case "AirtightHangarDoor": return "Hangar Doors";
                case "Door": return allNamed("Gate") ? "Gates" : "Doors & Hatches";
                case "CubeBlock":
                    if (allFamily("ServerRack")) return "Server Racks";
                    if (allFamily("BeamBlock")) return "Structural Beams";
                    if (allFamily("DeadBody")) return "Decorative Bodies";
                    if (allFamily("Freight")) return "Decorative Freight";
                    if (allFamily("Barrel")) return "Decorative Barrels";
                    if (allFamily("StorageBin")) return "Storage Bins";
                    if (allFamily("Plushie")) return "Plushies";
                    if (allFamily("FloorPlanSign")) return "Floor Plan Signs";
                    if (allFamily("InsetWall")) return "Inset Walls";
                    if (allFamily("StorageShelf")) return "Storage Shelves";
                    if (allFamily("Structural_")) return "Structural Platforms & Frames";
                    if (allFamily("WarningSign")) return "Warning Signs";
                    if (allFamily("Symbol"))
                    {
                        var symbols = families.Select(f => f.Substring(f.IndexOf("Symbol", StringComparison.OrdinalIgnoreCase) + 6)).ToArray();
                        return symbols.All(s => s.Length == 1 && char.IsLetter(s[0])) ? "Lettering" :
                            symbols.All(s => s.Length == 1 && char.IsDigit(s[0])) ? "Numeric Signs" : "Symbols & Punctuation";
                    }
                    if (allFamily("RoundEdge")) return "Rounded Corner Cladding";
                    if (families.All(f => Has(f, "InteriorWall", "AngledInteriorWall", "CylindricalColumn", "RoundEdge", "RoundHalfEdge", "SciFiWall", "PipeWork")))
                        return "Interior Walls, Columns & Cladding";
                    if (families.All(f => Has(f, "ArmorCenter", "ArmorCorner", "ArmorInvCorner", "ArmorSide"))) return "Blast Door Blocks";
                    if (families.All(f => Has(f, "Truss", "Scaffold"))) return "Scaffolding";
                    return "Interior Structures & Decoration";
                case "TextPanel": return "Text & LCD Displays";
                case "Projector": return "Projectors";
                case "SmallGatlingGun": return families.Any(f => Contains(f, "Autocannon")) &&
                    families.Any(f => !Contains(f, "Autocannon")) ? "Gatling Guns & Autocannons" :
                    allFamily("Autocannon") ? "Autocannons" : "Gatling Guns";
                case "InteriorLight": return Lighting(families, members);
                case "ReflectorLight": return "Spotlights & Floodlights";
                case "Searchlight": return "Searchlights";
                case "ExtendedPistonBase": return "Pistons";
                case "PistonBase": return "Piston Bases";
                case "PistonTop": return "Piston Heads";
                case "ButtonPanel": return "Button Panels";
                case "CameraBlock": return "Cameras";
                case "TurretControlBlock": return "Custom Turret Controllers";
                case "Collector": return "Collectors";
                case "MergeBlock": return "Merge Blocks";
                case "Jukebox": return "Jukeboxes";
                case "TimerBlock": return "Timer Blocks";
                case "MyProgrammableBlock": return "Programmable Blocks";
                case "SurvivalKit": return "Survival Kits";
                case "SmallMissileLauncher":
                    if (allFamily("FlareLauncher")) return "Flare Launchers";
                    break;
                case "ExhaustBlock": return "Exhaust Vents & Caps";
                case "HeatVentBlock": return "Heat Vents";
                case "MedicalRoom": return allNamed("Refill") ? "Refill Stations" : "Medical Rooms";
                case "CryoChamber": return allFamily("Bed") ? "Beds & Bunks" : "Cryo Chambers";
                case "Ladder2": return "Ladders & Ladder Shafts";
                case "LCDPanelsBlock": return allFamily("Billboard") ? "Billboard Displays" :
                    families.All(f => Has(f, "LabEquipment", "MedicalStation")) ? "Laboratory & Medical Fixtures" : "Display Consoles";
                case "TerminalBlock": return families.All(f => Has(f, "ControlPanel", "SciFiTerminal")) ? "Control Panels & Terminals" :
                    families.All(f => Has(f, "Freezer", "FirstAid", "Kitchen")) ? "Kitchen & Medical Appliances" : members[0].Name ?? members[0].Id;
            }
            if (only(new[] { "ShipWelder", "ShipGrinder", "Drill" })) return "Ship Tools";
            if (only(new[] { "LargeGatlingTurret", "LargeMissileTurret" })) return "Weapon Turrets";
            if (only(new[] { "SolarPanel", "WindTurbine" })) return "Renewable Power";
            if (only(new[] { "InteriorLight", "ReflectorLight", "Searchlight", "EmissiveBlock" }))
                return types.Contains("EmissiveBlock") ? "Lights & Neon" :
                    only(new[] { "ReflectorLight", "Searchlight" }) ? "Spotlights, Floodlights & Searchlights" : "Interior Lighting & Fixtures";
            // These builder types also implement artillery, assault cannons and railguns.
            if (only(new[] { "SmallMissileLauncher", "SmallMissileLauncherReload" }))
                return families.All(f => Has(f, "Missile", "Rocket") || f.Length == 0) ? "Missile Launchers" : "Cannons, Rockets & Railguns";
            if (only(new[] { "Cockpit", "Gyro", "RemoteControl" })) return "Cockpits & Flight Controls";
            if (only(new[] { "Door", "AirtightSlideDoor", "AirtightHangarDoor" })) return "Doors & Hatches";
            if (types.Any(t => t == "Conveyor" || t == "ConveyorConnector") && only(new[] { "Conveyor", "ConveyorConnector", "CubeBlock" }))
                return "Conveyor Network";
            if (only(new[] { "ConveyorSorter", "ShipConnector" })) return "Connectors & Conveyor Sorters";
            if (only(new[] { "GravityGenerator", "GravityGeneratorSphere", "VirtualMass", "SpaceBall" })) return "Gravity Systems";
            if (only(new[] { "MotorAdvancedRotor", "MotorAdvancedStator", "MotorRotor", "MotorStator", "MotorSuspension", "Wheel" }))
                return types.Any(t => t == "MotorSuspension" || t == "Wheel") ? "Rotors, Hinges & Wheels" : "Rotors & Hinges";
            if (only(new[] { "JumpDrive", "SafeZoneBlock" })) return "Jump Drives & Safe Zones";
            return members[0].Name ?? members[0].Id;
        }

        private static string Thrusters(string[] families)
        {
            var kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (string family in families)
            {
                if (Contains(family, "DarkEnergy")) kinds.Add("Dark Energy");
                else if (Contains(family, "Hydrogen")) kinds.Add("Hydrogen");
                else if (Contains(family, "Atmospheric")) kinds.Add("Atmospheric");
                else if (new[] { "LargeBlockLargeThrust", "LargeBlockSmallThrust", "SmallBlockLargeThrust", "SmallBlockSmallThrust",
                    "LargeBlockLargeThrustSciFi", "LargeBlockSmallThrustSciFi", "SmallBlockLargeThrustSciFi", "SmallBlockSmallThrustSciFi",
                    "LargeBlockLargeModularThruster", "LargeBlockSmallModularThruster", "SmallBlockLargeModularThruster", "SmallBlockSmallModularThruster" }.Contains(family))
                    kinds.Add("Ion");
                else return "Thrusters";
            }
            return string.Join(" & ", new[] { "Ion", "Atmospheric", "Hydrogen", "Dark Energy" }.Where(kinds.Contains)) + " Thrusters";
        }

        private static string Cockpits(string[] families)
        {
            if (families.All(f => Has(f, "SlopedCockpit", "PassengerSeat")))
                return families.Any(f => Contains(f, "SlopedCockpit")) && families.Any(f => Contains(f, "PassengerSeat"))
                    ? "Sloped Cockpits & Passenger Seats" : families.Any(f => Contains(f, "SlopedCockpit")) ? "Sloped Cockpits" : "Passenger Seats";
            return "Cockpits & Seating";
        }

        private static string Lighting(string[] families, List<Skill> members)
        {
            if (families.All(f => Contains(f, "Terrarium"))) return "Inset Terrariums";
            if (members.All(s => Has(s.Name, "Round Light", "Square Light"))) return "Round & Square Lights";
            if (families.All(f => Has(f, "ConduitLight", "InsetKitchen"))) return "Conduit Lights & Kitchen Fixtures";
            return "Interior Lighting & Fixtures";
        }

        private static string Family(Skill skill)
        {
            string id = skill.BaseDefinitionId ?? skill.Id, family; int tier; bool quantum;
            TierNaming.Parse(id.Substring(id.IndexOf('/') + 1), out family, out tier, out quantum);
            return family;
        }

        private static bool Contains(string value, string part)
        {
            return value != null && value.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool Has(string value, params string[] parts)
        {
            return parts.Any(p => Contains(value, p));
        }
    }
}
