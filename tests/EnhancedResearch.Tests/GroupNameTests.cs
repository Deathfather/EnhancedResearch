using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;

internal static class GroupNameTests
{
    internal static void Run(Action<bool, string> check)
    {
        var cases = new Dictionary<string, Skill[]> {
            ["Cockpits & Flight Controls"] = new[] { Block("Cockpit/ControlSeat", "Control Seat"), Block("Gyro/LargeBlockGyro", "Gyroscope") },
            ["Sloped Cockpits & Passenger Seats"] = new[] { Block("Cockpit/LargeBlockClosedSlopedCockpit", "Sloped Cockpit"), Block("Cockpit/PassengerSeatLarge", "Passenger Seat") },
            ["Ion & Atmospheric Thrusters"] = new[] { Block("Thrust/LargeBlockLargeThrust", "Ion Thruster"), Block("Thrust/SmallBlockLargeAtmosphericThrust", "Atmospheric Thruster") },
            ["Hydrogen & Dark Energy Thrusters"] = new[] { Block("Thrust/LargeBlockLargeHydrogenThrust", "Hydrogen Thruster"), Block("Thrust/SmallBlockSmallDarkEnergyThrust", "Dark Energy Thruster") },
            ["Jump Drives & Safe Zones"] = new[] { Block("JumpDrive/LargeJumpDrive", "Jump Drive"), Block("SafeZoneBlock/SafeZoneBlock", "Safe Zone") },
            ["Compact Jump Drive"] = new[] { Block("JumpDrive/SmallJumpDrive", "Jump Drive") },
            ["Gatling Guns & Autocannons"] = new[] { Block("SmallGatlingGun/", "Gatling Gun"), Block("SmallGatlingGun/SmallBlockAutocannon", "Autocannon") },
            ["Cannons, Rockets & Railguns"] = new[] { Block("SmallMissileLauncher/LargeBlockLargeCalibreGun", "Artillery"), Block("SmallMissileLauncherReload/LargeRailgun", "Railgun") },
            ["Air Vents & Fans"] = new[] { Block("AirVent/LargeBlockAirVent", "Air Vent"), Block("AirVent/LargeBlockAirVentFanFull", "Air Vent Fan Full") },
            ["Oxygen & Dark Energy Generators"] = new[] { Block("OxygenGenerator/LargeBlockOxygenGenerator", "Oxygen Generator"), Block("OxygenGenerator/DarkEnergyGeneratorLarge", "Dark Energy Generator") },
            ["Lockers, Cabinets & Weapon Racks"] = new[] { Block("CargoContainer/LargeBlockLockers", "Lockers"), Block("CargoContainer/SmallBlockWeaponRack", "Weapon Rack") },
            ["Kitchen & Medical Appliances"] = new[] { Block("TerminalBlock/LargeFreezer", "Lab Freezer"), Block("TerminalBlock/SmallBlockFirstAidCabinet", "First Aid Cabinet") },
            ["Beds & Bunks"] = new[] { Block("CryoChamber/LargeBlockBed", "Bed"), Block("CryoChamber/SmallBlockBunkBed", "Bunk Bed") },
            ["Pistons"] = new[] { Block("ExtendedPistonBase/LargePistonBase", "Piston"), Block("ExtendedPistonBase/LargePistonBaseReskin", "Square Piston") },
            ["Piston Heads"] = new[] { Block("PistonTop/LargePistonTop", "Top Piston Part"), Block("PistonTop/LargePistonTopReskin", "Top Square Piston Part") },
            ["Laboratory & Medical Fixtures"] = new[] { Block("LCDPanelsBlock/LabEquipment", "Lab Equipment"), Block("LCDPanelsBlock/MedicalStation", "Medical Station") },
            ["Conduit Lights & Kitchen Fixtures"] = new[] { Block("InteriorLight/LargeBlockConduitLight", "Conduit Light"), Block("InteriorLight/LargeBlockInsetKitchen", "Inset Kitchen") },
            ["Interior Structures & Decoration"] = new[] { Block("CubeBlock/LargeStairs", "Stairs"), Block("CubeBlock/LargeBlockDesk", "Desk") }
        };
        foreach (var example in cases)
            for (int tier = 0; tier < 4; tier++)
                foreach (string variant in new[] { "", "x8v", "x8vS", "x8vH", "x8vHS" })
                {
                    string prefix = new[] { "", "Enhanced ", "Proficient ", "Elite " }[tier] + (variant.Length == 0 ? "" : "Quantum ");
                    string suffix = variant == "x8vS" ? " (Speed)" : variant == "x8vH" ? " (Hybrid)" : variant == "x8vHS" ? " (Hybrid Speed)" : "";
                    var members = example.Value.Select(s => new Skill { Id = s.Id + (tier == 0 ? "" : "T" + tier) + variant,
                        BaseDefinitionId = s.Id, Name = s.Name, Tier = tier, Quantum = variant.Length > 0, CreditCost = 10,
                        NormalCounterpartId = variant.Length == 0 ? null : s.Id + (tier == 0 ? "" : "T" + tier),
                        Prerequisites = variant.Length == 0 ? new List<string>() : new List<string> { s.Id + (tier == 0 ? "" : "T" + tier) },
                        Unlocks = new List<string> { s.Id + (tier == 0 ? "" : "T" + tier) + variant } }).ToArray();
                    check(Label(members).Name == prefix + example.Key + suffix, "bundle describes its actual contents across tier/Quantum: " + prefix + example.Key + suffix);
                }
        check(Label(Block("Thrust/LargeBlockCustomPlasmaDrive", "Plasma"), Block("Thrust/OtherModEngine", "Other")).Name == "Thrusters",
            "unknown third-party propulsion is not mislabeled as ion");
        check(Label(Block("OxygenTank/A", null), Block("OxygenTank/B", null)).Name == "Gas Storage Tanks",
            "missing localization cannot break catalog generation");
        var eventSource = Engine(new[] { Block("CubeBlock/Wreath", "Christmas Wreath"), Block("CubeBlock/Santa", "Santa Claus Statue") });
        var events = new ResearchEngine(GroupedResearch.Build(eventSource, new ResearchGroupSpec[0]), new ResearchPolicy());
        var player = events.NewPlayer(77, new DateTime(2026, 10, 17, 0, 0, 0, DateTimeKind.Utc));
        check(events.Catalog.Skills.Count(s => !s.LegacyRecord) == 1 && events.CanUseBlock(player, "MyObjectBuilder_CubeBlock/Wreath") &&
            !events.CanUseBlock(player, "MyObjectBuilder_CubeBlock/Santa"), "event wreath leaves research without deleting the block or excluding unrelated event content");
    }

    private static Skill Block(string id, string name)
    {
        id = "MyObjectBuilder_" + id;
        return new Skill { Id = id, BaseDefinitionId = id, Name = name, CreditCost = 10, Unlocks = new List<string> { id } };
    }

    private static ResearchEngine Engine(IEnumerable<Skill> skills)
    {
        return new ResearchEngine(new SkillCatalog("names", skills), new ResearchPolicy { BaseSeconds = 100,
            SecondsPerBuildSecond = 0, SecondsPerMaterialRoot = 0, MinimumSeconds = 1, BaseTimeStepSeconds = 1 });
    }

    private static Skill Label(params Skill[] skills)
    {
        var raw = skills.ToList();
        foreach (var skill in skills.Where(s => s.Quantum))
            raw.Add(new Skill { Id = skill.NormalCounterpartId, Name = skill.Name, BaseDefinitionId = skill.BaseDefinitionId,
                Tier = skill.Tier, CreditCost = 10, Unlocks = new List<string> { skill.NormalCounterpartId } });
        return GroupedResearch.Build(Engine(raw), new[] { new ResearchGroupSpec { Id = "Bundle",
            Members = skills.Select(s => s.BaseDefinitionId).Distinct().ToList() } }).Skills.Single(s => !s.LegacyRecord && s.Quantum == skills[0].Quantum);
    }
}
