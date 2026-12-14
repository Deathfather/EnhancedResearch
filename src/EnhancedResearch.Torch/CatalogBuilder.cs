using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;
using EnhancedResearch.Shared;
using Sandbox.Definitions;

namespace EnhancedResearch.Torch
{
    internal sealed class CatalogBuilder
    {
        public readonly SkillCatalog Catalog;
        public readonly ResearchEngine PreviousEngine;
        public readonly Dictionary<string, MyCubeBlockDefinition> Definitions;
        public readonly List<ResearchItem> Items;
        public readonly List<List<ResearchItem>> Pages;
        public readonly List<string> StandaloneBranches = new List<string>();
        public readonly List<string> FallbackComponents;
        public readonly List<string> CompatibilityWarnings = new List<string>();
        public readonly int EnhancedDefinitionCount;
        public readonly HashSet<string> FreeDefinitions;
        public readonly Dictionary<string, List<string>> UpgradeTargets = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public CatalogBuilder(ServerSettings settings)
        {
            settings.Validate();
            var allDefinitions = MyDefinitionManager.Static.GetDefinitionsOfType<MyCubeBlockDefinition>()
                .ToDictionary(d => DefinitionIds.Key(d.Id), StringComparer.Ordinal);
            var installed = new HashSet<string>(allDefinitions.Keys, StringComparer.Ordinal);
            var content = new EnhancedContent(settings);
            var enhanced = new HashSet<string>(allDefinitions.Values.Where(d => content.Contains(d.Context))
                .Select(d => DefinitionIds.Key(d.Id)), StringComparer.Ordinal);
            EnhancedDefinitionCount = enhanced.Count;
            Definitions = allDefinitions.Values
                .Where(d => d.Public && d.AvailableInSurvival)
                .ToDictionary(d => DefinitionIds.Key(d.Id), StringComparer.Ordinal);
            var buildable = new HashSet<string>(Definitions.Keys, StringComparer.Ordinal);
            var exempt = new HashSet<string>(settings.ExemptDefinitions, StringComparer.Ordinal);
            var baselineBranches = installed.ToDictionary(id => id,
                id => ModResearchRules.Resolve(id, enhanced, installed, buildable, exempt), StringComparer.Ordinal);
            var vanilla = settings.RespectVanillaResearch || settings.ExemptArmor || settings.ResearchTieredArmor || settings.FreeVanillaArmor ? VanillaResearchDefaults.Read(
                System.IO.Path.Combine(VRage.FileSystem.MyFileSystem.ContentPath, "Data")) : new VanillaResearchDefaults();
            FreeDefinitions = vanilla.Exemptions(baselineBranches, exempt, settings.RespectVanillaResearch, settings.ExemptArmor,
                settings.ResearchTieredArmor);
            exempt = FreeDefinitions;
            var available = new HashSet<string>(buildable, StringComparer.Ordinal);
            available.UnionWith(exempt);
            var skills = new List<Skill>();
            var branches = installed.ToDictionary(id => id,
                id => ModResearchRules.Resolve(id, enhanced, installed, buildable, exempt), StringComparer.Ordinal);
            var overrides = settings.BaselineOverrides.ToDictionary(o => o.DefinitionId, StringComparer.Ordinal);
            foreach (var entry in overrides.Values)
                if (!installed.Contains(entry.DefinitionId))
                    CompatibilityWarnings.Add("Inactive override (block not installed): " + entry.DefinitionId);
                else if (branches[entry.DefinitionId].BaseId != entry.DefinitionId ||
                    entry.BaseCredits <= 0 || (entry.BaseSeconds.HasValue && (double.IsNaN(entry.BaseSeconds.Value) ||
                    double.IsInfinity(entry.BaseSeconds.Value) || entry.BaseSeconds <= 0)))
                    throw new ArgumentException("Invalid base override: " + entry.DefinitionId);
            var effort = new ConstructionEffort(allDefinitions.Values, settings);
            FallbackComponents = effort.FallbackComponents;
            foreach (var definition in Definitions.Values.OrderBy(d => DefinitionIds.Key(d.Id), StringComparer.Ordinal))
            {
                var branch = branches[DefinitionIds.Key(definition.Id)];
                foreach (string source in UpgradePaths.Sources(DefinitionIds.Key(definition.Id), branch, available, installed, enhanced))
                    AddUpgrade(source, DefinitionIds.Key(definition.Id));
                if (exempt.Contains(DefinitionIds.Key(definition.Id))) continue;
                if (!settings.SharedResearchGroups && GroupedResearch.Excluded(DefinitionIds.Key(definition.Id))) continue;
                int tier = branch.Tier;
                bool quantum = branch.Quantum;
                string normalId = branch.NormalId;
                string baseId = branch.BaseId;
                var baseDefinition = allDefinitions[baseId];
                double buildSeconds = effort.BuildSeconds(baseDefinition);
                double componentValue = effort.ComponentValue(baseDefinition);
                BaselineOverride baseline;
                overrides.TryGetValue(baseId, out baseline);
                long price = settings.Pricing.Quote(tier, buildSeconds, componentValue, quantum, baseline?.BaseCredits);
                var skill = new Skill { Id = DefinitionIds.Key(definition.Id), Name = definition.DisplayNameText ?? DefinitionIds.Key(definition.Id),
                    Tier = tier, Quantum = quantum, PcuWeight = Math.Max(0, definition.PCU), CreditCost = price,
                    NormalCounterpartId = normalId, BuildSeconds = buildSeconds, ComponentValue = componentValue,
                    BaseDefinitionId = baseId, BaseSecondsOverride = baseline?.BaseSeconds };
                skill.Unlocks.Add(skill.Id);
                if (branch.Prerequisite != null) skill.Prerequisites.Add(branch.Prerequisite);
                if (branch.Warning != null) StandaloneBranches.Add(skill.Id + ": " + branch.Warning);
                skills.Add(skill);
            }
            CompatibilityWarnings.AddRange(effort.DefinitionWarnings);
            Catalog = new SkillCatalog(CatalogFingerprint.Raw(skills, settings.Timing), skills);
            if (settings.SharedResearchGroups)
            {
                PreviousEngine = new ResearchEngine(Catalog, settings.Timing);
                // Variant groups live in Keen's dedicated collection, not the generic definition list.
                Catalog = GroupedResearch.Build(PreviousEngine, MyDefinitionManager.Static.GetResearchGroupDefinitions()
                    .Select(g => new ResearchGroupSpec { Id = g.Id.SubtypeName, Name = g.DisplayNameText,
                        Members = (g.Members ?? new VRage.ObjectBuilders.SerializableDefinitionId[0]).Select(id => DefinitionIds.Key(id)).ToList() }),
                    MyDefinitionManager.Static.GetResearchBlockDefinitions().Select(b => new ResearchBlockSpec {
                        Id = DefinitionIds.Key(b.Id), UnlockedByGroups = (b.UnlockedByGroups ?? new string[0]).ToList() }),
                    ResearchFallbackGroups.Create(MyDefinitionManager.Static.GetBlockVariantGroupDefinitions()
                        .Select(p => p.Value).Select(g => new ResearchGroupSpec { Id = g.Id.SubtypeName,
                            Members = (g.Blocks ?? new MyCubeBlockDefinition[0]).Select(b => DefinitionIds.Key(b.Id)).ToList() }),
                        branches.ToDictionary(p => p.Key, p => p.Value.BaseId, StringComparer.Ordinal),
                        allDefinitions.ToDictionary(p => p.Key, p => p.Value.BlockPairName, StringComparer.Ordinal)),
                    settings.ResearchTieredArmor ? vanilla.ArmorGroups() : null);
            }
            Catalog = EngineeringCertifications.Build(Catalog, settings.Timing, settings.Pricing, settings.Engineering);
            if (settings.FreeVanillaArmor)
            {
                var vanillaArmor = new HashSet<string>(vanilla.Armor.Where(vanilla.Blocks.Contains), StringComparer.Ordinal);
                if (vanillaArmor.Count == 0) throw new InvalidOperationException("No vanilla armor definitions were found.");
                var adjusted = FreeBlockCatalog.Apply(Catalog, vanillaArmor);
                if (adjusted != Catalog)
                {
                    PreviousEngine = new ResearchEngine(Catalog, settings.Timing, PreviousEngine);
                    Catalog = adjusted;
                }
                FreeDefinitions.UnionWith(vanillaArmor);
            }
            if (settings.FreeStarterInfrastructure)
            {
                // Keep the earlier starter catalog available for profile migration.
                foreach (var starters in new[] { StarterBlocks.InfrastructureDefaults(), StarterBlocks.CargoContainerDefaults() })
                {
                    var adjusted = FreeBlockCatalog.Apply(Catalog, starters);
                    if (adjusted != Catalog)
                    {
                        PreviousEngine = new ResearchEngine(Catalog, settings.Timing, PreviousEngine);
                        Catalog = adjusted;
                    }
                    FreeDefinitions.UnionWith(starters);
                }
            }
            SkillCatalog corrected = Catalog;
            if (settings.SharedResearchGroups)
            {
                var raw = PreviousEngine;
                while (raw.PreviousEngine != null) raw = raw.PreviousEngine;
                var adjusted = ResearchGroupSplits.Apply(Catalog, raw);
                if (adjusted != Catalog)
                {
                    PreviousEngine = new ResearchEngine(Catalog, settings.Timing, PreviousEngine);
                    Catalog = adjusted;
                }
                corrected = ResearchFamilyCorrections.Apply(Catalog, raw);
            }
            var dlcBlocks = new HashSet<string>(Definitions.Where(p => p.Value.DLCs != null && p.Value.DLCs.Length > 0)
                .Select(p => p.Key), StringComparer.Ordinal);
            // BuildInfo implements its toolbar selector with hidden dummy block definitions.
            var toolbarSelectors = new HashSet<string>(new[] {
                "MyObjectBuilder_CubeBlock/BuildInfo_MultiTool_Large", "MyObjectBuilder_CubeBlock/BuildInfo_MultiTool_Small"
            }.Where(Definitions.ContainsKey), StringComparer.Ordinal);
            corrected = FreeBlockCatalog.Apply(corrected, toolbarSelectors);
            FreeDefinitions.UnionWith(toolbarSelectors);
            corrected = EngineeringCertifications.RemoveDlcOnlyPrerequisites(corrected, dlcBlocks);
            if (corrected != Catalog)
            {
                PreviousEngine = new ResearchEngine(Catalog, settings.Timing, PreviousEngine);
                Catalog = corrected;
            }
            var prototech = vanilla.Prototech;
            prototech.UnionWith(MyDefinitionManager.Static.GetBlockVariantGroupDefinitions().Values
                .Where(g => g.Id.SubtypeName == "PrototechGroup")
                .SelectMany(g => g.Blocks ?? new MyCubeBlockDefinition[0])
                .Select(b => DefinitionIds.Key(b.Id)));
            var timingBaseline = new ResearchEngine(Catalog, settings.Timing, PreviousEngine);
            var factors = Catalog.Skills.Where(s => !s.LegacyRecord)
                .SelectMany(s => s.Unlocks).ToDictionary(id => id, id =>
                {
                    var components = Definitions[id].Components;
                    bool validRecipe = components != null && components.Length > 0 &&
                        components.All(c => c.Definition != null && c.Count > 0);
                    bool usesComputer = validRecipe && components.Any(c =>
                        DefinitionIds.Key(c.Definition.Id) == ConstructionResearchTiming.ComputerId);
                    return ConstructionResearchTiming.Factor(prototech.Contains(id) || prototech.Contains(branches[id].BaseId),
                        validRecipe, usesComputer);
                }, StringComparer.Ordinal);
            Catalog = ConstructionResearchTiming.Apply(timingBaseline, factors);
            if (Catalog != timingBaseline.Catalog) PreviousEngine = timingBaseline;
            var engine = new ResearchEngine(Catalog, settings.Timing, PreviousEngine);
            Items = Catalog.Skills.Where(s => !s.LegacyRecord && !GroupedResearch.Excluded(s.Id)).Select(s => new ResearchItem {
                Id = s.Id, Name = s.Name, Tier = s.Tier, Quantum = s.Quantum,
                Category = EngineeringCertifications.IsCertification(s.Id) ? "Engineering Certification" :
                    Definitions[s.Unlocks[0]].Id.TypeId.ToString().Replace("MyObjectBuilder_", ""), Credits = s.CreditCost,
                Seconds = engine.Estimate(s.Id).DurationSeconds, Prerequisites = s.Prerequisites,
                Blocks = s.Unlocks.Select(id => new ResearchBlock { Id = id, Name = Definitions[id].DisplayNameText }).ToList() }).ToList();
            Pages = ResearchCatalogPages.Build(Items);
        }
        private void AddUpgrade(string source, string target)
        {
            if (source == null || source == target) return;
            List<string> targets;
            if (!UpgradeTargets.TryGetValue(source, out targets)) UpgradeTargets.Add(source, targets = new List<string>());
            if (!targets.Contains(target)) targets.Add(target);
        }
    }
}
