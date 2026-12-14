using System;
using System.Linq;

namespace EnhancedResearch.Core
{
    // Native research IDs describe unlock triggers. These audited roles describe what the blocks do.
    internal static class ResearchGroupFamilies
    {
        // These baseline definitions explicitly enable ship control in the game's block data.
        private static readonly string[] PilotSeats = {
            "BuggyCockpit", "CockpitOpen", "DBSmallBlockFighterCockpit", "FighterCockpitType2", "LargeBlockCaptainChair",
            "LargeBlockClosedSlopedCockpit", "LargeBlockCockpit", "LargeBlockCockpitIndustrial", "LargeBlockCockpitSeat",
            "LargeBlockModularBridgeCockpit", "LargeBlockOpenSlopedCockpit", "LargeBlockStandingCockpit",
            "LargeBlockSuspendedControlSeat", "LargeBlockSuspendedControlSeatB", "OpenCockpitLarge", "OpenCockpitSmall",
            "RoverCockpit", "SmallBlockCapCockpit", "SmallBlockClosedSlopedCockpit", "SmallBlockCockpit",
            "SmallBlockCockpitIndustrial", "SmallBlockFlushCockpit", "SmallBlockOpenSlopedCockpit", "SmallBlockStandingCockpit",
            "SmallBlockSuspendedControlSeat", "SmallBlockSuspendedControlSeatB", "SpeederCockpit", "SpeederCockpitCompact"
        };

        internal static string For(string group, string block)
        {
            var parts = block.Split('/');
            if (parts.Length != 2) return null;
            var type = parts[0].Replace("MyObjectBuilder_", "");
            var id = parts[1];
            if (type == "TerminalBlock" && id == "LargeCrate") return "Cargo Crates and Freight Props";
            if (type == "FunctionalBlock" && id == "LargeBlockConduitDamaged") return "Decorative Conduits";
            switch (group)
            {
                case "16": case "Common_14:MyObjectBuilder_Cockpit":
                    if (type == "Gyro") return "Gyroscopes";
                    if (type == "RemoteControl") return "Remote Controls";
                    if (type != "Cockpit") return null;
                    if (Has(id, "Bathroom", "Toilet")) return "Bathroom Fixtures";
                    if (Has(id, "ConsoleModule")) return "Console Furniture";
                    if (Has(id, "Couch")) return "Lounge Seating";
                    if (Has(id, "LabDesk")) return "Laboratory Furniture";
                    if (Has(id, "Desk")) return "Office Furniture";
                    if (Has(id, "PassengerBench")) return "Passenger Benches";
                    if (Has(id, "PassengerSeat")) return "Passenger Seats";
                    if (Has(id, "JumpSeat")) return "Jump Seats";
                    if (PilotSeats.Contains(id, StringComparer.Ordinal))
                        return group == "16" ? "Cockpits and Control Seats" : "Specialty Cockpits";
                    return null;
                case "16T0":
                    if (type != "Thrust") return null;
                    if (Has(id, "Atmospheric")) return Has(id, "SmallBlock") ? "Small-grid Atmospheric Thrusters" : "Large-grid Atmospheric Thrusters";
                    if (Has(id, "ModularThruster")) return "Modular Ion Thrusters";
                    return Has(id, "Thrust") ? "Ion Thrusters" : null;
                case "Common_16:MyObjectBuilder_Thrust":
                    return Has(id, "Round") && Has(id, "Atmospheric") ? "Rounded Atmospheric Thrusters" : null;
                case "Common_21:MyObjectBuilder_Thrust":
                    return Has(id, "DarkEnergy") ? "Dark Energy Thrusters" : Has(id, "Hydrogen") ? "Hydrogen Thrusters" : null;
                case "21":
                case "Common_15:MyObjectBuilder_OxygenTank":
                    if (type != "OxygenTank") return null;
                    return Has(id, "DarkEnergy") ? "Dark Energy Tanks" : Has(id, "Hydrogen") ? "Hydrogen Tanks" :
                        group == "21" ? "Standard Oxygen Tanks" : "Compact and Lab Oxygen Tanks";
                case "19":
                    return type == "OxygenGenerator" ? Has(id, "DarkEnergy") ? "Dark Energy Generators" : "O2/H2 Generators" : null;
                case "Common_19:MyObjectBuilder_HydrogenEngine":
                    return type == "HydrogenEngine" ? Has(id, "DarkEnergy") ? "Dark Energy Engines" : "Hydrogen Engines" : null;
                case "14":
                    return Has(id, "MagneticPlate") ? "Magnetic Plates" : Has(id, "LandingGear") ? "Landing Gear" : null;
                case "18":
                    if (type == "MotorSuspension" || type == "Wheel")
                        return Has(id, "SmallSuspension", "SmallShortSuspension", "SmallWheel")
                            ? "Small-grid Wheels and Suspension" : "Large-grid Wheels and Suspension";
                    return Has(id, "Hinge") ? "Hinges" : Has(id, "Rotor", "Stator") ? "Rotors" : null;
                case "25T0":
                    return type == "ShipConnector" ? "Connectors" : type == "ConveyorSorter" ? "Conveyor Sorters" : null;
                case "Common_24:MyObjectBuilder_ConveyorConnector": return Has(id, "3X") ? "Extended Conveyor Tubes" : null;
                case "JumpDrivePlaceholder":
                    return type == "JumpDrive" ? "Jump Drives" : type == "SafeZoneBlock" ? "Safe Zones" : null;
                case "26":
                    switch (type)
                    {
                        case "GravityGenerator": return "Gravity Generators";
                        case "GravityGeneratorSphere": return "Spherical Gravity Generators";
                        case "VirtualMass": return "Artificial Mass";
                        case "SpaceBall": return "Space Balls";
                        default: return null;
                    }
                case "27T0": return type == "SolarPanel" ? "Solar Panels" : type == "WindTurbine" ? "Wind Turbines" : null;
                case "23T0mod":
                    return Has(id, "Effectiveness") ? "Yield Modules" : Has(id, "Energy") ? "Power Efficiency Modules" :
                        Has(id, "Productivity") ? "Speed Modules" : null;
                case "23": case "Common_7:MyObjectBuilder_Warhead":
                    if (type != "Warhead") return null;
                    return Has(id, "Barrel") ? "Explosive Barrels" :
                        group == "23" ? "Warheads" : "Warheads Type II";
                case "28":
                    if (Has(id, "SlidingHatch")) return "Hatch Doors";
                    return type == "Door" || type == "AirtightSlideDoor" ? "Interior Doors" : null;
                case "Common_22:MyObjectBuilder_Door":
                    return type == "Door" && Has(id, "BrigDoor") ? "Brig Doors" : null;
                case "3":
                    if (type == "EmissiveBlock" && Has(id, "Neon")) return "Neon Tubes";
                    if (Has(id, "LabEquipment")) return "Lab Experiments";
                    if (Has(id, "Planter")) return "Inset Planters";
                    if (Has(id, "Stowage")) return "Wall Stowage";
                    if (Has(id, "AirDuct")) return "Ventilation Duct Lights";
                    return type == "InteriorLight" && Has(id, "Light") ? "Interior Lights" : null;
                case "3T0":
                    if (type == "Searchlight") return "Tracking Searchlights";
                    if (Has(id, "RotatingLight")) return "Rotating Warning Lights";
                    return type == "ReflectorLight" ? "Spotlights and Floodlights" : null;
                case "5":
                    return Has(id, "CylindricalColumn") ? "Cylindrical Columns" : Has(id, "Round") ? "Rounded Cladding" : null;
                case "30": return Has(id, "AlgaeFarm") ? "Algae Farms" : null;
                case "17": case "34": case "Common_4:MyObjectBuilder_LargeMissileTurret":
                case "Common_16:MyObjectBuilder_SmallGatlingGun":
                case "Common_16:MyObjectBuilder_SmallMissileLauncherReload":
                case "Common_17:MyObjectBuilder_SmallMissileLauncher":
                    return Weapon(group, type, id);
                case "SEEnhanced_MissingVanillaAfterKOC_24":
                    return Has(id, "CargoTerminal") ? "Cargo Terminals" : Has(id, "BulkContainer") ? "Bulk Cargo Containers" : null;
                case "Common_3:MyObjectBuilder_Projector":
                    return Has(id, "Console") ? "Holographic Consoles" : Has(id, "Projector") ? "Blueprint Projectors" : null;
                case "Common_3:MyObjectBuilder_LCDPanelsBlock":
                    return Has(id, "Microscope") ? "Microscope Desks" : Has(id, "Billboard") ? "Text and LCD Displays" : null;
                case "Common_3:MyObjectBuilder_TextPanel":
                    return type == "TextPanel" ? "Text and LCD Displays" : null;
                case "Common_5:MyObjectBuilder_CargoContainer":
                    if (Has(id, "WeaponRack", "LockerRoom")) return "Armory Storage";
                    if (Has(id, "LabDesk", "LabCornerDesk")) return "Lab Workbenches";
                    if (Has(id, "Lab")) return "Lab Storage Cabinets";
                    return Has(id, "Bookshelf") ? "Bookshelves" : Has(id, "Locker") ? "Lockers" : null;
                case "Common_15:MyObjectBuilder_CryoChamber":
                    return Has(id, "Vat") ? "Laboratory Vats" : type == "CryoChamber" ? "Cryo Chambers" : null;
                case "Common_5:MyObjectBuilder_InteriorLight":
                    return Has(id, "Kitchen") ? "Inset Kitchens" : Has(id, "ConduitLight") ? "Conduit Lighting" : null;
                case "Common_5:MyObjectBuilder_LCDPanelsBlock":
                    return Has(id, "Medical") ? "Medical Displays" : Has(id, "LabEquipment") ? "Lab Equipment" : null;
                case "Common_5:MyObjectBuilder_TerminalBlock":
                    return Has(id, "FirstAid") ? "First Aid Cabinets" : Has(id, "Freezer") ? "Lab Freezers" :
                        Has(id, "Kitchen") ? "Kitchen Appliances" : null;
                case "Common_5:MyObjectBuilder_CubeBlock": return Interior(id);
                case "Variants:StoreGroup:MyObjectBuilder_StoreBlock":
                    return Has(id, "Atm") ? "ATMs" : id == "StoreBlock" ? "Stores" : null;
                case "Variants:DecorativeStorageGroup1:MyObjectBuilder_CubeBlock":
                    return Has(id, "Freight") ? "Cargo Crates and Freight Props" :
                        Has(id, "Barrel") ? "Barrel Props" : Has(id, "StorageBin") ? "Storage Bin Props" : null;
                case "Variants:PrototechGroup:MyObjectBuilder_FunctionalBlock":
                    return Has(id, "MicroEmitter") ? "Prototech Microwave Emitters" : null;
                default:
                    bool armor = group.StartsWith("Variants:Armor", StringComparison.Ordinal) && Has(group, "Ramp") ||
                        group.StartsWith("Variants:AQD_BVG_", StringComparison.Ordinal) || group.StartsWith("Pairs:AQD_", StringComparison.Ordinal);
                    if (!armor) return null;
                    string span = new[] { "3x1", "4x1", "5x1" }.FirstOrDefault(part => Has(group, part));
                    return (Has(group, "Heavy", "_HA_") ? "Heavy Armor " : "Light Armor ") +
                        (span == null ? "" : span + " ") +
                        (Has(group, "Corner") ? "Ramp Corners" : Has(group, "Transition") ? "Slope Transitions" :
                        Has(group, "Slope") ? "Slopes" : Has(group, "LongRamp") ? "Long Ramps" : "Ramps");
            }
        }

        private static string Weapon(string group, string type, string id)
        {
            bool turret = Has(type, "Turret");
            string variant = Has(id, "Type2") && Has(id, "Calibre") ? " Type II" : "";
            if (Has(id, "Torpedo")) return "Torpedo Launchers";
            if (Has(id, "Railgun")) return "Railguns";
            if (Has(id, "LargeCalibre")) return "Artillery" + (turret ? " Turrets" : " Guns") + variant;
            if (Has(id, "MediumCalibre")) return "Assault Cannon" + (turret ? " Turrets" : "s") + variant;
            if (Has(id, "Autocannon")) return turret ? "Autocannon Turrets" : "Autocannons";
            if (Has(type, "Gatling")) return turret ? "Gatling Turrets" : "Gatling Guns";
            if (Has(type, "Missile")) return turret ? "Rocket Turrets" :
                Has(id, "Reload") ? "Reloadable Rocket Launchers" : group == "17" ? "Rocket Launchers" : null;
            return null;
        }

        private static string Interior(string id)
        {
            if (Has(id, "AirDuct")) return "Ventilation Ducts";
            if (Has(id, "Intake")) return "Exterior Intake Blocks";
            if (Has(id, "ModularBridge", "BridgeWindow")) return "Bridge Structure";
            if (Has(id, "BarredWindow")) return "Barred Windows";
            if (Has(id, "ExtendedWindow")) return "Bay Windows";
            if (Has(id, "Corridor", "Passage") && !Has(id, "FloorPassage")) return "Corridors and Passages";
            if (Has(id, "Window", "Viewport")) return "Windows and Viewports";
            if (Has(id, "Catwalk")) return "Catwalks";
            if (Has(id, "Stairs", "Ramp")) return "Stairs and Ramps";
            if (Has(id, "Railing")) return "Railings";
            if (Has(id, "CoverWall", "FireCover", "Embrasure")) return "Defensive Cover";
            if (Has(id, "BarCounter")) return "Bar Counters";
            if (Has(id, "Conduit")) return "Decorative Conduits";
            if (Has(id, "CableRun", "Pipes")) return "Decorative Pipes and Cable Runs";
            if (Has(id, "ConsoleModule")) return "Console Panels";
            if (Has(id, "Floor") && !Has(id, "Truss")) return "Interior Floors";
            if (Has(id, "LabDesk", "LabSink")) return "Laboratory Fixtures";
            if (Has(id, "Desk")) return "Office Desks";
            if (Has(id, "Vivarium")) return "Vivariums";
            if (Has(id, "Shower")) return "Showers";
            if (Has(id, "Kitchen")) return "Kitchen Fixtures";
            if (Has(id, "TrussFloor")) return "Walkable Scaffolds";
            if (Has(id, "Pillar")) return "Structural Pillars";
            return null;
        }

        private static bool Has(string value, params string[] terms)
        {
            return terms.Any(t => value.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static bool CanCombine(string role)
        {
            return role == "Text and LCD Displays" || role == "Decorative Conduits" || role == "Cargo Crates and Freight Props";
        }
    }
}
