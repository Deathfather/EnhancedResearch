using EnhancedResearch.Core;
using EnhancedResearch.Torch;
using Sandbox.Definitions;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using VRage.FileSystem;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
if (args.Length != 2) throw new ArgumentException("Expected SpaceEngineers Content and Workshop 244850 roots.");
MyFileSystem.ContentPath = args[0];
var data = Path.Combine(args[0], "Data");
var regular = Path.Combine(args[1], "3855812688", "Data");
var alpha = Path.Combine(args[1], "3820743815", "Data");
var aqd = Path.Combine(args[1], "1939935505", "Data");
var scripts = Directory.GetFiles(alpha, "*.cs", SearchOption.AllDirectories);
Check(scripts.Length == 14 && new[] {"TerminalSelection.cs", "ToolProtocol.cs", "ToolSession.cs", "ToolTerminal.cs"}
    .All(name => scripts.Count(p => Path.GetFileName(p) == name) == 1) && File.ReadAllText(scripts.Single(p => Path.GetFileName(p) == "Contracts.cs"))
    .Contains("Channel = 48761;") && !File.Exists(Path.Combine(alpha, "..", "StandaloneAssets.xml")), "Expected combined client-only Alpha");
var regularScripts = Directory.GetFiles(regular, "*.cs", SearchOption.AllDirectories);
Check(regularScripts.Length == scripts.Length && scripts.All(p =>
    File.ReadAllBytes(p).SequenceEqual(File.ReadAllBytes(Path.Combine(regular, Path.GetRelativePath(alpha, p))))),
    "Both Workshop builds must ship the same client scripts");
var regularContent = Read(regular, true);
Check(regularContent.Roots.Length == 0, "Regular interface should not change block or research definitions");
var vanilla = VanillaResearchDefaults.Read(data);
var stock = Read(data, false);
var companion = Read(alpha, true);
var thirdParty = Read(aqd, true);
Check(!companion.Roots.Elements("CubeBlocks").Any(), "Unexpected Alpha blocks");
var cases = new List<object>();
var vanillaOnly = Run("stock", false, false, false);
var withRegular = Run("stock-regular", false, false, true);
Check(withRegular.members == vanillaOnly.members, "Regular client changed the stock catalog");
Run("stock-regular-aqd", false, true, true);
var withUi = Run("stock-alpha", true, false, true);
Check(withUi == Run("stock-alpha-repeat", true, false, true), "Catalog replay differed");
Run("stock-alpha-aqd", true, true, true);
Console.WriteLine(JsonSerializer.Serialize(new {
    result = "PASS", method = "Linked CatalogBuilder and Core; XML adapter, last definition wins, raw names and build seconds, native economy unavailable (mass fallback). Not a game boot or live quote test.",
    stock = new { stock.Count, stock.Digest }, alpha = new { companion.Count, companion.Digest, scriptCount = scripts.Length },
    aqd = new { thirdParty.Count, thirdParty.Digest }, sameStockAndAlphaMembership = vanillaOnly.members == withUi.members, cases
}, new JsonSerializerOptions { WriteIndented = true }));

(string version, string members) Run(string label, bool ui, bool optional, bool engineering)
{
    Console.Error.WriteLine("Checking " + label);
    var manager = MyDefinitionManager.Static = new MyDefinitionManager();
    manager.Load(stock.Roots, 0);
    if (ui) manager.Load(companion.Roots, 3820743815);
    else if (engineering) manager.Load(regularContent.Roots, 3855812688);
    if (optional) manager.Load(thirdParty.Roots, 1939935505);
    var settings = new ServerSettings();
    settings.Engineering.Enabled = engineering;
    var builder = new CatalogBuilder(settings);
    var catalog = builder.Catalog;
    var engine = new ResearchEngine(catalog, settings.Timing, builder.PreviousEngine);
    var player = engine.NewPlayer(1, DateTime.UnixEpoch);
    var skills = catalog.Skills.Where(s => !s.LegacyRecord).ToArray();
    var paid = skills.SelectMany(s => s.Unlocks).ToHashSet();
    var installed = builder.Definitions.Keys.ToHashSet();
    var armor = vanilla.Armor.Intersect(installed).ToArray();
    var starters = StarterBlocks.Defaults().Concat(StarterBlocks.InfrastructureDefaults())
        .Concat(StarterBlocks.CargoContainerDefaults()).Intersect(installed).ToArray();
    var mod = builder.Definitions.Where(p => !p.Value.Context.IsBaseGame).Select(p => p.Key).ToArray();
    var missing = paid.Except(installed).ToArray();
    var tiers = skills.Count(s => s.Tier != 0);
    var quantum = skills.Count(s => s.Quantum);
    var certificates = skills.Count(s => EngineeringCertifications.IsCertification(s.Id));
    Check(builder.EnhancedDefinitionCount == 0 && tiers == 0 && quantum == 0 && certificates == 0 &&
        builder.UpgradeTargets.Count == 0, "Unexpected enhanced branch, upgrade or certificate");
    Check(missing.Length == 0 && paid.SetEquals(builder.Items.SelectMany(i => i.Blocks.Select(b => b.Id))), "Invalid catalog coverage");
    Check(armor.Length > 0 && starters.Contains("MyObjectBuilder_Assembler/BasicAssembler") &&
        armor.Concat(starters).All(id => builder.FreeDefinitions.Contains(id) && engine.CanUseBlock(player, id)), "Starter or armor gate");
    Check(optional ? mod.Length > 0 && mod.All(id => paid.Contains(id) && !engine.CanUseBlock(player, id)) : mod.Length == 0, "Third-party coverage");
    var group = skills.First(s => s.Unlocks.Count > 1 && s.Unlocks.Any(id => id.StartsWith("MyObjectBuilder_BatteryBlock/")));
    Check(group.Unlocks.All(id => !engine.CanUseBlock(player, id)), "Unlocked before completion");
    player.Completed.Add(group.Id);
    Check(group.Unlocks.All(id => engine.CanUseBlock(player, id)), "Locked after synthetic completion");
    var members = Hash(Encoding.UTF8.GetBytes(string.Join("\n", skills.OrderBy(s => s.Id, StringComparer.Ordinal)
        .Select(s => s.Id + "|" + string.Join(",", s.Unlocks.Order(StringComparer.Ordinal))))));
    cases.Add(new { label, engineering, installed = installed.Count, active = skills.Length, paid = paid.Count,
        armorFree = armor.Length, starterFree = starters.Length, optionalPaid = mod.Length, builder.EnhancedDefinitionCount,
        tiers, quantum, certificates, absentUnlocks = missing.Length, upgrades = builder.UpgradeTargets.Count,
        lockedThenAllowed = group.Id, groupMembers = group.Unlocks.Count, pages = builder.Pages.Count,
        membershipSha256 = members, detachedCatalogVersion = catalog.Version });
    return (catalog.Version, members);
}

static (XElement[] Roots, int Count, string Digest) Read(string data, bool recursive)
{
    var files = recursive ? Directory.GetFiles(data, "*.sbc", SearchOption.AllDirectories).AsEnumerable() :
        Directory.GetFiles(data, "*.sbc").Concat(Directory.GetFiles(Path.Combine(data, "CubeBlocks"), "*.sbc", SearchOption.AllDirectories));
    var roots = new List<XElement>();
    var manifest = new List<string>();
    foreach (var path in files.Order(StringComparer.Ordinal))
    {
        var bytes = File.ReadAllBytes(path);
        manifest.Add(Path.GetRelativePath(data, path).Replace('\\', '/') + ":" + Hash(bytes));
        using var stream = new MemoryStream(bytes);
        var root = XElement.Load(stream);
        if (root.Elements().Any(e => e.Name.LocalName is "CubeBlocks" or "ResearchGroups" or "ResearchBlocks" or "BlockVariantGroups" or "Components"))
            roots.Add(root);
    }
    return (roots.ToArray(), manifest.Count, Hash(Encoding.UTF8.GetBytes(string.Join("\n", manifest))));
}

static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}
