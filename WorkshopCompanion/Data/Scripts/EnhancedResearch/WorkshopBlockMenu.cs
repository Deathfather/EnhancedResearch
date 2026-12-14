using System;
using System.Collections.Generic;
using EnhancedResearch.Display;
using Sandbox.Definitions;
using VRage.Game;
using VRage.ObjectBuilders;
using VRage.Utils;

namespace EnhancedResearch.Workshop
{
    internal sealed class WorkshopBlockMenu
    {
        internal const string HiddenClangDefinition = "MyObjectBuilder_UpgradeModule/KnowledgeOfClang";
        private readonly Dictionary<MyCubeBlockDefinition, bool> original = new Dictionary<MyCubeBlockDefinition, bool>();
        private readonly Dictionary<MyCubeBlockDefinition, BlockNotice> notices = new Dictionary<MyCubeBlockDefinition, BlockNotice>();
        private string catalog, version;
        private bool bypass;

        internal void Apply(WorkshopResearchClient client, Func<string, MyCubeBlockDefinition> resolve = null)
        {
            if (!client.Ready) return;
            bool creativeTools = client.CanBypassResearch;
            if (catalog == client.CatalogVersion && version == client.StateVersion && bypass == creativeTools) return;
            if (catalog != client.CatalogVersion) Restore();
            var find = resolve ?? Resolve;
            foreach (var item in client.Items.Values)
            {
                bool learned = creativeTools || client.Completed.Contains(item.Id);
                foreach (var member in item.Blocks)
                {
                    var definition = find(member.Id);
                    SetAvailability(definition, learned);
                    if (definition != null && definition.Public && original[definition])
                        UpdateNotice(definition, learned, item.Name);
                }
            }
            // The native menu can show this obsolete block even though paid research excludes it.
            SetAvailability(find(HiddenClangDefinition), false);
            catalog = client.CatalogVersion; version = client.StateVersion; bypass = creativeTools;
        }

        private void SetAvailability(MyCubeBlockDefinition definition, bool visible)
        {
            if (definition == null) return;
            bool enabled;
            if (!original.TryGetValue(definition, out enabled)) original.Add(definition, enabled = definition.Enabled);
            definition.Enabled = enabled && visible;
        }

        private void UpdateNotice(MyCubeBlockDefinition definition, bool learned, string technology)
        {
            BlockNotice existing;
            if (notices.TryGetValue(definition, out existing))
            {
                if (learned) { existing.Restore(definition); notices.Remove(definition); }
                return;
            }
            if (!learned) notices.Add(definition, new BlockNotice(definition, technology));
        }

        private sealed class BlockNotice
        {
            private readonly string originalText, decoratedText;
            private readonly MyStringId? originalTranslation;

            internal BlockNotice(MyCubeBlockDefinition definition, string technology)
            {
                originalText = definition.DescriptionString;
                originalTranslation = definition.DescriptionEnum;
                // Keen's G-menu details read DescriptionText even for some disabled variants.
                string description = definition.DescriptionText;
                string heading = ResearchText.UnknownTechnology;
                if (!string.IsNullOrWhiteSpace(technology)) heading += "\nRequires: " + technology;
                decoratedText = string.IsNullOrEmpty(description) ? heading : heading + "\n\n" + description;
                definition.DescriptionEnum = null;
                definition.DescriptionString = decoratedText;
            }

            internal void Restore(MyCubeBlockDefinition definition)
            {
                if (definition.DescriptionEnum.HasValue || definition.DescriptionString != decoratedText) return;
                definition.DescriptionString = originalText;
                definition.DescriptionEnum = originalTranslation;
            }
        }

        internal void Restore()
        {
            foreach (var pair in notices) pair.Value.Restore(pair.Key);
            notices.Clear();
            foreach (var entry in original) entry.Key.Enabled = entry.Value;
            original.Clear(); catalog = version = null; bypass = false;
        }
        private static MyCubeBlockDefinition Resolve(string value)
        {
            MyDefinitionId id; MyCubeBlockDefinition definition;
            return MyDefinitionId.TryParse(value, out id) && MyDefinitionManager.Static.TryGetCubeBlockDefinition(id, out definition) ? definition : null;
        }
    }

    internal sealed class WorkshopProgressionPreview
    {
        private static readonly string[] NoPrerequisites = new string[0];
        private readonly Dictionary<MyResearchGroupDefinition, SerializableDefinitionId[]> originalGroups =
            new Dictionary<MyResearchGroupDefinition, SerializableDefinitionId[]>();
        private readonly Dictionary<MyResearchBlockDefinition, string[]> originalRequirements =
            new Dictionary<MyResearchBlockDefinition, string[]>();
        private readonly List<SerializableDefinitionId> candidates = new List<SerializableDefinitionId>();
        private readonly HashSet<string> completed = new HashSet<string>(StringComparer.Ordinal);
        private MyResearchGroupDefinition root;
        private string catalog, state;
        private bool bypass, survival;

        internal void Apply(WorkshopResearchClient client, bool survivalMode)
        {
            if (!client.Ready || (catalog == client.CatalogVersion && state == client.StateVersion &&
                survival == survivalMode && bypass == client.CanBypassResearch)) return;
            var definitions = MyDefinitionManager.Static;
            if (definitions == null) return;
            Apply(client, survivalMode, definitions.GetResearchGroupDefinitions(), definitions.GetResearchBlockDefinitions(), id =>
            {
                MyCubeBlockDefinition block;
                if (!definitions.TryGetCubeBlockDefinition(id, out block) || !block.Enabled || !block.Public ||
                    (survivalMode && !block.AvailableInSurvival)) return false;
                var pair = definitions.GetDefinitionGroup(block.BlockPairName);
                // Match the native graph's selection of a representative for each grid-size pair.
                return pair != null && (pair.Large == null || pair.Small == null || pair.Small.Id != block.Id);
            });
        }

        internal void Apply(WorkshopResearchClient client, bool survivalMode, IEnumerable<MyResearchGroupDefinition> groups,
            IEnumerable<MyResearchBlockDefinition> blocks, Func<MyDefinitionId, bool> canDisplay)
        {
            if (!client.Ready) return;
            bool creativeTools = client.CanBypassResearch;
            if (catalog == null || catalog != client.CatalogVersion)
            {
                Restore();
                catalog = client.CatalogVersion;
                foreach (var group in groups)
                {
                    if (group.Members == null) continue;
                    originalGroups.Add(group, group.Members);
                    candidates.AddRange(group.Members);
                    if (root == null && group.Members.Length != 0) root = group;
                }
                foreach (var block in blocks)
                {
                    if (block.UnlockedByGroups != null && block.UnlockedByGroups.Length != 0)
                        originalRequirements.Add(block, block.UnlockedByGroups);
                    candidates.Add(block.Id);
                }
                foreach (var item in client.Items.Values)
                    foreach (var member in item.Blocks)
                    {
                        MyDefinitionId id;
                        if (MyDefinitionId.TryParse(member.Id, out id)) candidates.Add(id);
                    }
            }
            else if (bypass == creativeTools && survival == survivalMode &&
                (state == client.StateVersion || completed.SetEquals(client.Completed)))
            {
                state = client.StateVersion;
                return;
            }
            state = client.StateVersion;
            bypass = creativeTools;
            survival = survivalMode;
            completed.Clear();
            completed.UnionWith(client.Completed);
            if (root == null) return;

            var visible = new List<SerializableDefinitionId>();
            var seen = new HashSet<MyDefinitionId>();
            foreach (var candidate in candidates)
            {
                MyDefinitionId id = candidate;
                if (seen.Add(id) && canDisplay(id)) visible.Add(candidate);
            }
            // Vanilla selects Nodes[0].Items[0] unconditionally, so never create an empty preview.
            if (visible.Count == 0) { RestoreDefinitions(); return; }
            foreach (var pair in originalRequirements) pair.Key.UnlockedByGroups = NoPrerequisites;
            foreach (var pair in originalGroups) pair.Key.Members = null;
            root.Members = visible.ToArray();
        }

        private void RestoreDefinitions()
        {
            foreach (var pair in originalGroups) pair.Key.Members = pair.Value;
            foreach (var pair in originalRequirements) pair.Key.UnlockedByGroups = pair.Value;
        }

        internal void Restore()
        {
            RestoreDefinitions();
            originalGroups.Clear(); originalRequirements.Clear(); candidates.Clear(); completed.Clear();
            root = null; catalog = state = null;
        }
    }
}
