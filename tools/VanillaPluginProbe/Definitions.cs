using System.Xml.Linq;
using VRage.Game;
using VRage.ObjectBuilders;

// Only the engine boundary is replaced. Keep all catalog decisions in the linked product sources.
namespace VRage.FileSystem
{
    static class MyFileSystem { public static string ContentPath { get; set; } }
}

namespace VRage.Game
{
    readonly record struct MyDefinitionId(string TypeId, string SubtypeName)
    {
        public override string ToString() => TypeId + "/" + SubtypeName;

        public static MyDefinitionId Read(XElement id)
        {
            var type = (string)id.Attribute("Type") ?? (string)id.Element("TypeId")
                ?? throw new InvalidDataException(id.ToString());
            var subtype = (string)id.Attribute("Subtype") ?? (string)id.Element("SubtypeId") ?? "";
            return new(type.StartsWith("MyObjectBuilder_", StringComparison.Ordinal) ? type : "MyObjectBuilder_" + type, subtype);
        }
    }

    record MyModContext(ulong PublishedFileId)
    {
        public bool IsBaseGame => PublishedFileId == 0;
        public MyModContext ModItem => this;
        public string PublishedServiceName => "Steam";
        public string ModId => null;
        public string ModName => null;
    }
}

namespace VRage.ObjectBuilders
{
    readonly record struct SerializableDefinitionId(MyDefinitionId Id)
    {
        public static implicit operator MyDefinitionId(SerializableDefinitionId id) => id.Id;
        public static explicit operator SerializableDefinitionId(MyDefinitionId id) => new(id);
    }
}

namespace Sandbox.Game.World.Generator
{
    // Without the native economy, exercise ConstructionEffort's unpriced-component path.
    class MyMinimalPriceCalculator
    {
        public void CalculateMinimalPrices(SerializableDefinitionId[] ids) { }
        public bool TryGetItemMinimalPrice(MyDefinitionId id, out int price) { price = 0; return false; }
    }
}

namespace Sandbox.Definitions
{
    record MyComponentDefinition(MyDefinitionId Id, MyModContext Context, double Mass);
    record MyCubeBlockDefinition(MyDefinitionId Id, MyModContext Context, string DisplayNameText, string BlockPairName,
        bool Public, bool AvailableInSurvival, int PCU, double MaxIntegrity, string[] DLCs,
        (MyComponentDefinition Definition, int Count)[] Components)
    {
        // Only the ratio is consumed; XML supplies BuildTimeSeconds directly.
        public double IntegrityPointsPerSec => 1;
    }
    record ResearchGroup(MyDefinitionId Id, string DisplayNameText, SerializableDefinitionId[] Members);
    record ResearchRule(MyDefinitionId Id, string[] UnlockedByGroups);
    record Variant(MyDefinitionId Id, MyCubeBlockDefinition[] Blocks);

    sealed class MyDefinitionManager
    {
        public static MyDefinitionManager Static { get; set; }
        readonly Dictionary<MyDefinitionId, MyComponentDefinition> components = new();
        readonly Dictionary<MyDefinitionId, MyCubeBlockDefinition> blocks = new();
        readonly Dictionary<MyDefinitionId, ResearchGroup> groups = new();
        readonly Dictionary<MyDefinitionId, ResearchRule> rules = new();
        readonly Dictionary<MyDefinitionId, MyDefinitionId[]> variants = new();
        public IEnumerable<T> GetDefinitionsOfType<T>() => typeof(T) == typeof(MyComponentDefinition)
            ? components.Values.Cast<T>() : blocks.Values.Cast<T>();
        public IEnumerable<ResearchGroup> GetResearchGroupDefinitions() => groups.Values;
        public IEnumerable<ResearchRule> GetResearchBlockDefinitions() => rules.Values;
        public Dictionary<MyDefinitionId, Variant> GetBlockVariantGroupDefinitions() =>
            variants.ToDictionary(v => v.Key, v => new Variant(v.Key, v.Value.Where(blocks.ContainsKey).Select(i => blocks[i]).ToArray()));

        public void Load(IEnumerable<XElement> files, ulong source)
        {
            var context = new MyModContext(source);
            var defs = files.SelectMany(root => root.Elements()).SelectMany(section => section.Elements())
                .Where(e => (bool?)e.Attribute("Enabled") != false && (bool?)e.Element("Enabled") != false)
                .Where(e => e.Element("Id") != null).ToArray();
            foreach (var e in defs.Where(e => e.Parent.Name == "Components"))
            {
                var id = MyDefinitionId.Read(e.Element("Id"));
                components[id] = new(id, context, (double?)e.Element("Mass") ?? 0);
            }
            foreach (var e in defs)
            {
                var section = e.Parent.Name.LocalName;
                if (section is not ("CubeBlocks" or "ResearchGroups" or "ResearchBlocks" or "BlockVariantGroups")) continue;
                var id = MyDefinitionId.Read(e.Element("Id"));
                var name = (string)e.Element("DisplayName") ?? id.SubtypeName;
                switch (section)
                {
                    case "CubeBlocks":
                        var recipe = e.Elements("Components").Elements("Component").Select(c =>
                            (components.GetValueOrDefault(new MyDefinitionId("MyObjectBuilder_Component", (string)c.Attribute("Subtype"))),
                                (int?)c.Attribute("Count") ?? 0)).ToArray();
                        blocks[id] = new(id, context, name, (string)e.Element("BlockPairName") ?? id.SubtypeName,
                            (bool?)e.Element("Public") ?? true, (bool?)e.Element("AvailableInSurvival") ?? true,
                            (int?)e.Element("PCU") ?? 0, (double?)e.Element("BuildTimeSeconds") ?? 0,
                            e.Elements("DLC").Select(d => d.Value).ToArray(), recipe);
                        break;
                    case "ResearchGroups":
                        groups[id] = new(id, name, e.Elements("Members").Elements("BlockId")
                            .Select(m => (SerializableDefinitionId)MyDefinitionId.Read(m)).ToArray());
                        break;
                    case "ResearchBlocks":
                        rules[id] = new(id, e.Elements("UnlockedByGroups").Elements().Select(g => g.Value).ToArray());
                        break;
                    case "BlockVariantGroups":
                        variants[id] = e.Elements("Blocks").Elements("Block").Select(MyDefinitionId.Read).ToArray();
                        break;
                }
            }
        }
    }
}
