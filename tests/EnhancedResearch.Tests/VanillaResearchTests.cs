using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using EnhancedResearch.Core;
using EnhancedResearch.Torch;

internal static class VanillaResearchTests
{
    internal static void Run(Action<bool, string> check)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "vanilla-defaults-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path, "CubeBlocks"));
        try
        {
            File.WriteAllText(Path.Combine(path, "CubeBlocks", "CubeBlocks.sbc"),
                "<Definitions><CubeBlocks>" +
                "<Definition><Id><TypeId>CubeBlock</TypeId><SubtypeId>Armor</SubtypeId></Id><Description>Description_LightArmor</Description></Definition>" +
                "<Definition><Id Type='CubeBlock' Subtype='HeavyArmor'/><Description>Description_HeavyArmor</Description></Definition>" +
                "<Definition><Id Type='MyObjectBuilder_Assembler' Subtype='PrototechAssembler'/></Definition>" +
                "<Definition><Id Type='MyObjectBuilder_Refinery' Subtype='Refinery'/></Definition>" +
                "</CubeBlocks></Definitions>");
            string research = Path.Combine(path, "ResearchBlocks.sbc");
            File.WriteAllText(Path.Combine(path, "BlockCategories.sbc"), "<Definitions><CategoryClasses><Category>" +
                "<DisplayName>DisplayName_Category_ArmorBlocks</DisplayName><ItemIds><string>CubeBlock/Armor</string><string>CubeBlock/HeavyArmor</string></ItemIds>" +
                "</Category></CategoryClasses></Definitions>");
            File.WriteAllText(research, "<Definitions><ResearchBlocks><ResearchBlock><Id Type='MyObjectBuilder_Refinery' Subtype='Refinery'/>" +
                "<UnlockedByGroups><GroupSubtype>refining</GroupSubtype></UnlockedByGroups></ResearchBlock></ResearchBlocks></Definitions>");
            var vanilla = VanillaResearchDefaults.Read(path);
            check(vanilla.Blocks.Count == 4 && vanilla.Required.Count == 1 && vanilla.Free.Count == 3,
                "vanilla-free blocks are determined from actual block IDs and research requirements, not display names");
            var installed = new HashSet<string>(StringComparer.Ordinal);
            foreach (string root in new[] { "MyObjectBuilder_CubeBlock/Armor", "MyObjectBuilder_Assembler/PrototechAssembler", "MyObjectBuilder_Refinery/Refinery" })
                for (int tier = 0; tier < 4; tier++)
                    foreach (string suffix in new[] { "", "x8v", "x8vS", "x8vH", "x8vHS" })
                        installed.Add(root + (tier == 0 ? "" : "T" + tier) + suffix);
            installed.Add("MyObjectBuilder_CubeBlock/UnrelatedArmorT3");
            var enhanced = new HashSet<string>(installed.Where(id => !id.Contains("Unrelated")), StringComparer.Ordinal);
            var branches = installed.ToDictionary(id => id, id => ModResearchRules.Resolve(id, enhanced, installed, installed, new HashSet<string>()));
            var free = vanilla.Exemptions(branches, new string[0], true);
            check(installed.Where(id => id.StartsWith("MyObjectBuilder_CubeBlock/Armor") || id.StartsWith("MyObjectBuilder_Assembler/PrototechAssembler")).All(free.Contains),
                "armor and Prototech remain free at every tier and in every Quantum variant");
            foreach (string id in installed.Where(id => free.Contains(id) && (branches[id].Tier > 0 || branches[id].Quantum)))
            {
                var branch = ModResearchRules.Resolve(id, enhanced, installed, installed, free);
                check(branch.Prerequisite == null && UpgradePaths.Sources(id, branch, installed, installed, enhanced).Count > 0,
                    "free research preserves the exact in-place replacement path: " + id);
            }
            check(installed.Where(id => id.StartsWith("MyObjectBuilder_Refinery/")).All(id => !free.Contains(id)) &&
                !free.Contains("MyObjectBuilder_CubeBlock/UnrelatedArmorT3"),
                "research-required vanilla families and unrelated mod blocks remain gated");
            check(vanilla.Exemptions(branches, new string[0], false).Count == 0,
                "server operators can disable automatic vanilla exemptions without altering the explicit free list");
            var configured = vanilla.Exemptions(branches, new[] { "MyObjectBuilder_Refinery/Refinery" }, false);
            check(configured.SetEquals(new[] { "MyObjectBuilder_Refinery/Refinery" }),
                "full research exempts only exact configured starter blocks, not paid tier/Quantum upgrades");
            var armorOnly = vanilla.Exemptions(branches, new[] { "MyObjectBuilder_Refinery/Refinery" }, false, true);
            check(installed.Where(id => id.StartsWith("MyObjectBuilder_CubeBlock/Armor")).All(armorOnly.Contains) &&
                !armorOnly.Contains("MyObjectBuilder_CubeBlock/UnrelatedArmorT3"),
                "armor exemption uses exact vanilla armor-category membership and resolved tier/Quantum counterparts");
            check(installed.Where(id => id.StartsWith("MyObjectBuilder_Assembler/PrototechAssembler")).All(id => !armorOnly.Contains(id)),
                "Prototech returns to research even though vanilla does not gate it");
            check(armorOnly.Contains("MyObjectBuilder_Refinery/Refinery") && !armorOnly.Contains("MyObjectBuilder_Refinery/RefineryT1"),
                "actual T0 starter remains free while its tiered upgrade requires research");
            var tieredArmor = vanilla.Exemptions(branches, new[] { "MyObjectBuilder_Refinery/Refinery" }, false, true, true);
            check(installed.Where(id => branches[id].BaseId == "MyObjectBuilder_CubeBlock/Armor")
                .All(id => tieredArmor.Contains(id) == (branches[id].Tier == 0)),
                "tiered armor policy keeps T0 free, including its Quantum variant, but researches every T1-T3 variant");
            check(vanilla.Exemptions(branches, new string[0], true, true, true)
                .All(id => !branches.ContainsKey(id) || branches[id].BaseId != "MyObjectBuilder_CubeBlock/Armor" || branches[id].Tier == 0),
                "tiered armor policy is not overridden by the optional vanilla-free setting");
            check(vanilla.Exemptions(branches, new[] { "MyObjectBuilder_CubeBlock/ArmorT2" }, false, true, true)
                .Contains("MyObjectBuilder_CubeBlock/ArmorT2"), "an exact administrator exemption still overrides tiered armor research");
            var allArmor = vanilla.Exemptions(branches, StarterBlocks.Defaults(), false, false, true);
            check(installed.Where(id => branches[id].BaseId == "MyObjectBuilder_CubeBlock/Armor").All(id => !allArmor.Contains(id)) &&
                StarterBlocks.Defaults().All(allArmor.Contains),
                "turning off T0 armor exemption researches every armor tier while preserving all configured starters");
            var armorGroups = vanilla.ArmorGroups();
            check(armorGroups.Single(g => g.Id == "Armor:Light").Members.SequenceEqual(new[] { "MyObjectBuilder_CubeBlock/Armor" }) &&
                armorGroups.Single(g => g.Id == "Armor:Heavy").Members.SequenceEqual(new[] { "MyObjectBuilder_CubeBlock/HeavyArmor" }),
                "armor bundles use native category IDs and exact light/heavy description metadata");
            check(vanilla.Exemptions(branches, new[] { "MyObjectBuilder_Refinery/Refinery" }, true)
                .Contains("MyObjectBuilder_Refinery/RefineryT1"), "optional vanilla-free policy still propagates configured free families");
            string definitions = Path.Combine(path, "CubeBlocks", "CubeBlocks.sbc");
            File.WriteAllText(definitions, File.ReadAllText(definitions).Replace("Description_HeavyArmor", "Description_UnknownArmor"));
            try { VanillaResearchDefaults.Read(path).ArmorGroups(); check(false, "unknown armor metadata is never guessed into light armor"); }
            catch (InvalidDataException) { check(true, "unknown armor metadata is never guessed into light armor"); }
            File.WriteAllText(research, "<Definitions><ResearchBlocks/></Definitions>");
            try { VanillaResearchDefaults.Read(path); check(false, "empty research metadata cannot silently free every block"); }
            catch (InvalidDataException) { check(true, "empty research metadata cannot silently free every block"); }
            File.WriteAllText(research, "<!DOCTYPE Definitions [<!ENTITY test 'unsafe'>]><Definitions>&test;</Definitions>");
            try { VanillaResearchDefaults.Read(path); check(false, "vanilla XML reader forbids DTD/entity expansion"); }
            catch (XmlException) { check(true, "vanilla XML reader forbids DTD/entity expansion"); }
        }
        finally { Directory.Delete(path, true); }
    }
}
