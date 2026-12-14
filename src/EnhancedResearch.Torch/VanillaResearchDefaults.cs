using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using EnhancedResearch.Core;

namespace EnhancedResearch.Torch
{
    internal sealed class VanillaResearchDefaults
    {
        public readonly HashSet<string> Blocks = new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> Required = new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> Free = new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> Armor = new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> Prototech = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> armorDescriptions = new Dictionary<string, string>(StringComparer.Ordinal);

        public static VanillaResearchDefaults Read(string dataDirectory)
        {
            var result = new VanillaResearchDefaults();
            var files = Directory.GetFiles(dataDirectory, "*.sbc").Concat(
                Directory.GetFiles(Path.Combine(dataDirectory, "CubeBlocks"), "*.sbc", SearchOption.AllDirectories));
            foreach (string file in files.OrderBy(p => p, StringComparer.Ordinal))
            {
                using (var reader = XmlReader.Create(file, new XmlReaderSettings {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 * 1024 }))
                {
                    var root = XDocument.Load(reader).Root;
                    if (root == null) throw new InvalidDataException("Vanilla definition document is empty: " + file);
                    foreach (var block in root.Elements("CubeBlocks").Elements())
                    {
                        string id = Key(block.Element("Id"));
                        result.Blocks.Add(id);
                        result.armorDescriptions[id] = (string)block.Element("Description");
                    }
                    foreach (var block in root.Elements("ResearchBlocks").Elements("ResearchBlock"))
                        result.Required.Add(Key(block.Element("Id")));
                    foreach (var group in root.Elements("BlockVariantGroups").Elements())
                        if (Key(group.Element("Id")) == "MyObjectBuilder_BlockVariantGroup/PrototechGroup")
                            foreach (var block in group.Elements("Blocks").Elements("Block"))
                                result.Prototech.Add(Key(block));
                    foreach (var category in root.Descendants("Category").Where(c => (string)c.Element("DisplayName") == "DisplayName_Category_ArmorBlocks"))
                        foreach (var id in category.Elements("ItemIds").Elements("string"))
                            result.Armor.Add(id.Value.StartsWith("MyObjectBuilder_", StringComparison.Ordinal) ? id.Value : "MyObjectBuilder_" + id.Value);
                }
            }
            if (result.Blocks.Count == 0 || result.Required.Count == 0)
                throw new InvalidDataException("Vanilla block/research definitions are missing; refusing to infer free research from an empty list.");
            result.Free.UnionWith(result.Blocks.Where(id => !result.Required.Contains(id)));
            return result;
        }

        public HashSet<string> Exemptions(IDictionary<string, ResearchBranch> branches, IEnumerable<string> configured, bool inheritVanilla,
            bool exemptArmor = false, bool researchTieredArmor = false)
        {
            var free = new HashSet<string>(configured, StringComparer.Ordinal);
            var bases = new HashSet<string>(StringComparer.Ordinal);
            if (inheritVanilla) { bases.UnionWith(Free); bases.UnionWith(configured); }
            if (exemptArmor)
            {
                if (Armor.Count == 0) throw new InvalidDataException("Vanilla armor category is missing; refusing to guess armor from display names.");
                bases.UnionWith(Armor);
            }
            free.UnionWith(bases);
            // Only an exact resolved T0 counterpart propagates freedom. A mod merely lacking
            // ResearchBlocks is not vanilla and never becomes free through absence alone.
            foreach (var pair in branches)
                if (bases.Contains(pair.Value.BaseId) &&
                    !(researchTieredArmor && pair.Value.Tier > 0 && Armor.Contains(pair.Value.BaseId))) free.Add(pair.Key);
            return free;
        }

        public List<ResearchGroupSpec> ArmorGroups()
        {
            if (Armor.Count == 0) throw new InvalidDataException("Vanilla armor category is missing.");
            var light = new ResearchGroupSpec { Id = "Armor:Light", Name = "Light Armor" };
            var heavy = new ResearchGroupSpec { Id = "Armor:Heavy", Name = "Heavy Armor" };
            foreach (string id in Armor.OrderBy(id => id, StringComparer.Ordinal))
            {
                string description;
                if (!armorDescriptions.TryGetValue(id, out description) ||
                    (description != "Description_LightArmor" && description != "Description_HeavyArmor"))
                    throw new InvalidDataException("Vanilla armor has no recognized light/heavy classification: " + id);
                (description == "Description_HeavyArmor" ? heavy : light).Members.Add(id);
            }
            return new List<ResearchGroupSpec> { light, heavy };
        }

        private static string Key(XElement id)
        {
            string type = (string)id?.Attribute("Type") ?? (string)id?.Element("TypeId");
            string subtype = (string)id?.Attribute("Subtype") ?? (string)id?.Element("SubtypeId") ?? "";
            if (string.IsNullOrWhiteSpace(type)) throw new InvalidDataException("Vanilla definition has no block type.");
            return (type.StartsWith("MyObjectBuilder_", StringComparison.Ordinal) ? type : "MyObjectBuilder_" + type) + "/" + subtype;
        }
    }
}
