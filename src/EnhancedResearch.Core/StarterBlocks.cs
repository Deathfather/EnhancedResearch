using System;
using System.Collections.Generic;

namespace EnhancedResearch.Core
{
    public static class StarterBlocks
    {
        private static readonly HashSet<string> Ids = new HashSet<string>(StringComparer.Ordinal) {
            "MyObjectBuilder_Assembler/BasicAssembler",
            "MyObjectBuilder_Refinery/Blast Furnace",
            "MyObjectBuilder_SurvivalKit/SurvivalKit",
            "MyObjectBuilder_SurvivalKit/SurvivalKitLarge",
            "MyObjectBuilder_SurvivalKit/SurvivalKitSmallReskin",
            "MyObjectBuilder_SurvivalKit/SurvivalKitLargeReskin"
        };

        private static readonly string[] InfrastructureIds = {
            "MyObjectBuilder_CubeBlock/LargeBlockInteriorWall",
            "MyObjectBuilder_CubeBlock/LargeBlockSciFiWall",
            "MyObjectBuilder_CubeBlock/PipeWorkBlockA",
            "MyObjectBuilder_CubeBlock/PipeWorkBlockB",
            "MyObjectBuilder_CubeBlock/AngledInteriorWallA",
            "MyObjectBuilder_CubeBlock/AngledInteriorWallB",
            "MyObjectBuilder_CubeBlock/LargeBlockInsetWall",
            "MyObjectBuilder_InteriorLight/LargeBlockInsetWallLight",
            "MyObjectBuilder_CubeBlock/LargeBlockInsetWallPillar",
            "MyObjectBuilder_CubeBlock/LargeBlockInsetWallCorner",
            "MyObjectBuilder_CubeBlock/LargeBlockInsetWallCornerInverted",
            "MyObjectBuilder_CubeBlock/LargeBlockInsetWallSlope",
            "MyObjectBuilder_OxygenGenerator/",
            "MyObjectBuilder_OxygenGenerator/OxygenGeneratorSmall",
            "MyObjectBuilder_OxygenGenerator/LargeBlockOxygenGeneratorLab",
            "MyObjectBuilder_OxygenGenerator/SmallBlockOxygenGeneratorLab",
            "MyObjectBuilder_LandingGear/LargeBlockLandingGear",
            "MyObjectBuilder_LandingGear/SmallBlockLandingGear",
            "MyObjectBuilder_LandingGear/LargeBlockLandingGearReskin",
            "MyObjectBuilder_LandingGear/SmallBlockLandingGearReskin",
            "MyObjectBuilder_WindTurbine/LargeBlockWindTurbine",
            "MyObjectBuilder_WindTurbine/LargeBlockWindTurbineReskin",
            "MyObjectBuilder_FunctionalBlock/LargeBlockAlgaeFarm",
            "MyObjectBuilder_FunctionalBlock/LargeBlockAlgaeFarmReskin",
            "MyObjectBuilder_Assembler/FoodProcessor",
            "MyObjectBuilder_SolarPanel/LargeBlockSolarPanel",
            "MyObjectBuilder_SolarPanel/SmallBlockSolarPanel",
            "MyObjectBuilder_SolarPanel/LargeBlockColorableSolarPanel",
            "MyObjectBuilder_SolarPanel/LargeBlockColorableSolarPanelCorner",
            "MyObjectBuilder_SolarPanel/LargeBlockColorableSolarPanelCornerInverted",
            "MyObjectBuilder_SolarPanel/SmallBlockColorableSolarPanel",
            "MyObjectBuilder_SolarPanel/SmallBlockColorableSolarPanelCorner",
            "MyObjectBuilder_SolarPanel/SmallBlockColorableSolarPanelCornerInverted"
        };

        private static readonly string[] CargoContainerIds = {
            "MyObjectBuilder_CargoContainer/LargeBlockSmallContainer",
            "MyObjectBuilder_CargoContainer/LargeBlockLargeContainer",
            "MyObjectBuilder_CargoContainer/SmallBlockSmallContainer",
            "MyObjectBuilder_CargoContainer/SmallBlockMediumContainer",
            "MyObjectBuilder_CargoContainer/SmallBlockLargeContainer",
            "MyObjectBuilder_CargoContainer/SmallBlockModularContainer",
            "MyObjectBuilder_CargoContainer/LargeBlockLargeIndustrialContainer",
            "MyObjectBuilder_CargoContainer/LargeBlockBulkContainerA",
            "MyObjectBuilder_CargoContainer/LargeBlockBulkContainerB",
            "MyObjectBuilder_CargoContainer/LargeBlockBulkContainerC"
        };

        public static bool Contains(string definitionId) { return Ids.Contains(definitionId); }
        public static List<string> Defaults() { return new List<string>(Ids); }
        public static HashSet<string> InfrastructureDefaults() { return new HashSet<string>(InfrastructureIds, StringComparer.Ordinal); }
        public static HashSet<string> CargoContainerDefaults() { return new HashSet<string>(CargoContainerIds, StringComparer.Ordinal); }
    }
}
