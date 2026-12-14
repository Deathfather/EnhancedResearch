using System;
using System.Text.RegularExpressions;

namespace EnhancedResearch.Core
{
    public static partial class ResearchFamilyCorrections
    {
        private const string AtmosphericThrusters = "Atmospheric Thrusters";
        private const string IonThrusters = "Ion Thrusters";
        private const string Pistons = "Pistons";
        private const string RoundedCladding = "Rounded Cladding";
        private static readonly Regex AqdSlope = new Regex(
            @"\AMyObjectBuilder_CubeBlock/AQD_(?:LG|SG)_(HA|LA)_Slope([345]x1)(?:_(Corner|CornerSplit|InvCorner|Transition|TransitionMirror))?\z",
            RegexOptions.CultureInvariant);
        private static readonly Regex Cladding = new Regex(
            @"\AMyObjectBuilder_CubeBlock/(?:Large|Small)BlockRound(?:Edge(?:Corner(?:B|InvB?)?|Slope(?:Base|Tip))?|HalfEdge(?:Corner(?:B|InvB?)?)?)\z",
            RegexOptions.CultureInvariant);

        public static SkillCatalog Apply(SkillCatalog source, ResearchEngine raw)
        {
            return ResearchGroupSplits.Apply(source, raw, Classify, role => role != null, "research-family-corrections-v2",
                consolidatePurchases: true);
        }

        private static string Classify(string group, string block)
        {
            switch (group)
            {
                case "16T0:small-grid-atmospheric-thrusters":
                case "16T0:large-grid-atmospheric-thrusters":
                case "Common_16:MyObjectBuilder_Thrust":
                    return block.StartsWith("MyObjectBuilder_Thrust/", StringComparison.Ordinal) &&
                        block.IndexOf("Atmospheric", StringComparison.OrdinalIgnoreCase) >= 0 ? AtmosphericThrusters : null;
                case "16T0:ion-thrusters":
                case "16T0:modular-ion-thrusters":
                    return block.StartsWith("MyObjectBuilder_Thrust/", StringComparison.Ordinal) ? IonThrusters : null;
                case "17:artillery-guns":
                case "17:assault-cannons":
                case "34:artillery-turrets":
                case "34:assault-cannon-turrets":
                case "34:autocannon-turrets":
                case "Common_16:MyObjectBuilder_SmallMissileLauncher":
                case "Common_16:MyObjectBuilder_SmallMissileLauncherReload:assault-cannons-type-ii":
                case "Common_4:MyObjectBuilder_LargeMissileTurret:artillery-turrets-type-ii":
                case "Common_4:MyObjectBuilder_LargeMissileTurret:assault-cannon-turrets-type-ii":
                case "Common_4:MyObjectBuilder_LargeGatlingTurret":
                    return WeaponFamily(block);
                case "Common_22:MyObjectBuilder_ExtendedPistonBase":
                case "Common_22:MyObjectBuilder_PistonBase":
                case "Common_22:MyObjectBuilder_PistonTop":
                    return PistonFamily(block);
                case "5:rounded-cladding":
                    return Cladding.IsMatch(block) ? RoundedCladding : null;
                case "Variants:RoundEdgeGroup:MyObjectBuilder_CubeBlock":
                    return block == "MyObjectBuilder_CubeBlock/LargeBlockRoundEdgeB" ||
                        block == "MyObjectBuilder_CubeBlock/LargeBlockRoundEdgeC" ? RoundedCladding : null;
                default:
                    return ArmorSlopeFamily(group, block);
            }
        }

        private static string WeaponFamily(string block)
        {
            switch (block)
            {
                case "MyObjectBuilder_SmallMissileLauncher/LargeBlockLargeCalibreGun":
                case "MyObjectBuilder_SmallMissileLauncher/LargeBlockLargeCalibreGunType2":
                    return "Artillery Guns";
                case "MyObjectBuilder_SmallMissileLauncherReload/SmallBlockMediumCalibreGun":
                case "MyObjectBuilder_SmallMissileLauncherReload/SmallBlockMediumCalibreGunType2":
                    return "Assault Cannons";
                case "MyObjectBuilder_LargeMissileTurret/LargeCalibreTurret":
                case "MyObjectBuilder_LargeMissileTurret/LargeCalibreTurretType2":
                    return "Artillery Turrets";
                case "MyObjectBuilder_LargeMissileTurret/LargeBlockMediumCalibreTurret":
                case "MyObjectBuilder_LargeMissileTurret/LargeBlockMediumCalibreTurretType2":
                case "MyObjectBuilder_LargeMissileTurret/SmallBlockMediumCalibreTurret":
                case "MyObjectBuilder_LargeMissileTurret/SmallBlockMediumCalibreTurretType2":
                    return "Assault Cannon Turrets";
                case "MyObjectBuilder_LargeGatlingTurret/AutoCannonTurret":
                case "MyObjectBuilder_LargeGatlingTurret/AutoCannonTurretType2":
                    return "Autocannon Turrets";
                default:
                    return null;
            }
        }

        private static string PistonFamily(string block)
        {
            switch (block)
            {
                case "MyObjectBuilder_ExtendedPistonBase/LargePistonBase":
                case "MyObjectBuilder_ExtendedPistonBase/LargePistonBaseReskin":
                case "MyObjectBuilder_ExtendedPistonBase/SmallPistonBase":
                case "MyObjectBuilder_ExtendedPistonBase/SmallPistonBaseReskin":
                case "MyObjectBuilder_PistonBase/LargePistonBase":
                case "MyObjectBuilder_PistonBase/SmallPistonBase":
                case "MyObjectBuilder_PistonTop/LargePistonTop":
                case "MyObjectBuilder_PistonTop/LargePistonTopReskin":
                case "MyObjectBuilder_PistonTop/SmallPistonTop":
                case "MyObjectBuilder_PistonTop/SmallPistonTopReskin":
                    return Pistons;
                default:
                    return null;
            }
        }

        private static string ArmorSlopeFamily(string group, string block)
        {
            if (!block.StartsWith("MyObjectBuilder_CubeBlock/AQD_", StringComparison.Ordinal))
                return null;
            var match = AqdSlope.Match(block);
            if (!match.Success)
                return null;

            var material = match.Groups[1].Value;
            var length = match.Groups[2].Value;
            var weight = material == "HA" ? "Heavy" : "Light";
            var shape = match.Groups[3].Value;
            string expectedGroup;
            if (shape == "TransitionMirror")
                expectedGroup = "Pairs:AQD_" + material + "_Slope" + length + "_TransitionMirror";
            else if (length == "5x1")
                expectedGroup = "Variants:AQD_BVG_" + material + "_Slope5x1";
            else
                expectedGroup = "Variants:Armor" + weight + "LongRampGroup";
            return group == expectedGroup + ":MyObjectBuilder_CubeBlock" ? weight + " Armor " + length + " Slopes" : null;
        }
    }
}
