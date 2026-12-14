using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using EnhancedResearch.Shared;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.Gui;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.SessionComponents;
using Sandbox.Graphics.GUI;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Input;
using VRage.Game;

namespace EnhancedResearch.Client
{
    internal static class MenuIntegration
    {
        private static readonly List<WeakReference<ResearchPanel>> panels = new List<WeakReference<ResearchPanel>>();
        private static readonly FieldInfo Tabs = AccessTools.Field(typeof(MyGuiScreenToolbarConfigBase), "m_tabControl");
        private static readonly FieldInfo Graph = AccessTools.Field(typeof(MyGuiScreenToolbarConfigBase), "m_researchGraph");
        private static readonly FieldInfo Info = AccessTools.Field(typeof(MyGuiScreenToolbarConfigBase), "m_blockGroupInfo");
        private static readonly MethodInfo CreateItem = AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "CreateNodeItem");
        [ThreadStatic] private static int drawingBlockItem;
        private static bool openRequested;

        public static void Install(Harmony harmony)
        {
            if (Tabs == null || Graph == null || Info == null || CreateItem == null) throw new NotSupportedException("G-menu API changed; patch not installed.");
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "CreateResearchGraph"),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(SkipOriginalGraph)));
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "RecreateControls"),
                postfix: new HarmonyMethod(typeof(MenuIntegration), nameof(AttachPanel)));
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "RecreateBlockCategories"),
                transpiler: new HarmonyMethod(typeof(MenuIntegration), nameof(IncludeLockedCategories)));
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "IsBlockResearched"),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(IncludeLockedBlocks)));
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "AddDefinitionAtPosition"),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(BeginBlockItem)),
                finalizer: new HarmonyMethod(typeof(MenuIntegration), nameof(EndBlockItem)));
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenToolbarConfigBase), "GetDefinitionTooltip"),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(BeginTooltip)),
                postfix: new HarmonyMethod(typeof(MenuIntegration), nameof(EndTooltip)));
            harmony.Patch(AccessTools.Method(typeof(MySessionComponentResearch), "CanUse", new[] { typeof(long), typeof(MyDefinitionId) }),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(CanUse)));
            harmony.Patch(AccessTools.Method(typeof(MySessionComponentResearch), "IsBlockUnlocked"),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(CanUse)));
            harmony.Patch(AccessTools.Method(typeof(MySessionComponentResearch), "RequiresResearch"),
                prefix: new HarmonyMethod(typeof(MenuIntegration), nameof(RequiresResearch)));
        }

        private static IEnumerable<CodeInstruction> IncludeLockedCategories(IEnumerable<CodeInstruction> instructions)
        {
            var canUse = AccessTools.Method(typeof(MySessionComponentResearch), "CanUse",
                new[] { typeof(MyCharacter), typeof(MyDefinitionId) });
            var replacement = AccessTools.Method(typeof(MenuIntegration), nameof(CategoryVisible));
            int replaced = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(canUse))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    replaced++;
                }
                yield return instruction;
            }
            if (replaced != 1) throw new NotSupportedException("G-menu category research filter changed.");
        }

        private static bool CategoryVisible(MySessionComponentResearch research, MyCharacter character, MyDefinitionId id)
        {
            return ClientPlugin.Instance?.Active == true || research.CanUse(character, id);
        }

        private static bool IncludeLockedBlocks(MyCubeBlockDefinition block, ref bool __result)
        {
            if (ClientPlugin.Instance?.Active != true || drawingBlockItem != 0) return true;
            __result = block != null;
            return false;
        }

        // Enumeration shows locked blocks; actual item enabled states still use real research/DLC checks.
        // Never change the global CanUse result just to populate a menu.
        private static void BeginBlockItem(out int __state) { __state = drawingBlockItem; drawingBlockItem++; }
        private static void EndBlockItem(int __state) { drawingBlockItem = __state; }
        private static void BeginTooltip(ref bool researched, out bool __state)
        {
            __state = ClientPlugin.Instance?.Active == true && !researched;
            if (__state) researched = true;
        }
        private static void EndTooltip(bool __state, ref string __result)
        {
            if (__state && !ResearchAdminAccess.CanLocalBypassResearch()) __result += "\n" + ResearchText.UnknownTechnology;
        }

        private static bool SkipOriginalGraph(MyGuiScreenToolbarConfigBase __instance,
            ref List<MyGuiControlResearchGraph.GraphNode> __result)
        {
            if (ClientPlugin.Instance?.Active != true) return true;
            // Keen indexes Nodes[0].Items[0] during construction. Keep one hidden compatibility item,
            // never walk research groups or build the original tree.
            var node = new MyGuiControlResearchGraph.GraphNode { Name = "EnhancedResearch_Compatibility" };
            var definition = MyDefinitionManager.Static.GetDefinitionsOfType<MyCubeBlockDefinition>().First(d => d.Public);
            CreateItem.Invoke(__instance, new object[] { node, definition });
            __result = new List<MyGuiControlResearchGraph.GraphNode> { node };
            return false;
        }

        private static void AttachPanel(MyGuiScreenToolbarConfigBase __instance)
        {
            if (ClientPlugin.Instance?.Active != true) return;
            var tabs = (MyGuiControlTabControl)Tabs.GetValue(__instance);
            var page = tabs.Controls.GetControlByName("ResearchPage") as MyGuiControlTabPage;
            if (page == null) return;
            var graph = (MyGuiControlResearchGraph)Graph.GetValue(__instance);
            graph.Visible = false;
            graph.Enabled = false;
            page.Controls.Clear();
            page.Enabled = true;
            var panel = new ResearchPanel(__instance, page);
            page.Controls.Add(panel);
            panels.Add(new WeakReference<ResearchPanel>(panel));
        }

        private static bool CanUse(long identityId, MyDefinitionId id, ref bool __result)
        {
            var client = ClientPlugin.Instance;
            if (client?.Active != true) return true;
            var item = client.ForBlock(DefinitionIds.Key(id));
            __result = ResearchAdminAccess.CanLocalBypassResearch() ||
                client.Ready && (item == null || client.Completed.Contains(item.Id));
            return false;
        }
        private static bool RequiresResearch(MyDefinitionId id, ref bool __result)
        {
            if (ClientPlugin.Instance?.Active != true) return true;
            __result = !ResearchAdminAccess.CanLocalBypassResearch() &&
                (!ClientPlugin.Instance.Ready || ClientPlugin.Instance.ForBlock(DefinitionIds.Key(id)) != null);
            return false;
        }
        internal static void RequestOpen() { openRequested = true; }
        public static void Update()
        {
            var focused = MyScreenManager.GetScreenWithFocus();
            var toolbar = focused as MyGuiScreenToolbarConfigBase;
            if (ClientPlugin.Instance?.Ready == true && MyInput.Static != null &&
                (focused == MyGuiScreenGamePlay.Static || toolbar != null) &&
                MyInput.Static.IsAnyAltKeyPressed() && MyInput.Static.IsNewKeyPressed(MyKeys.R)) RequestOpen();
            if (openRequested && ClientPlugin.Instance?.Ready == true && (focused == MyGuiScreenGamePlay.Static || toolbar != null))
            {
                openRequested = false;
                if (toolbar != null)
                {
                    if (ResearchVisible(toolbar)) toolbar.CloseScreen();
                    else ((MyGuiControlTabControl)Tabs.GetValue(toolbar)).SelectedPage = 1;
                }
                else MyGuiSandbox.AddScreen(MyGuiScreenGamePlay.ActiveGameplayScreen = MyGuiSandbox.CreateScreen(
                        MyPerGameSettings.GUI.ToolbarConfigScreen, 0, MySession.Static.ControlledEntity as MyShipController, "ResearchPage", true, null));
            }
            for (int i = panels.Count - 1; i >= 0; i--)
            {
                ResearchPanel panel;
                if (!panels[i].TryGetTarget(out panel)) panels.RemoveAt(i);
                else panel.Tick();
            }
        }
        public static void Clear() { panels.Clear(); openRequested = false; }
        public static bool ResearchVisible(MyGuiScreenToolbarConfigBase screen)
        {
            return ((MyGuiControlTabControl)Tabs.GetValue(screen)).SelectedPage == 1;
        }
        public static IEnumerable<MyGuiControlBase> NativeInfoControls(MyGuiScreenToolbarConfigBase screen)
        {
            var info = Info.GetValue(screen) as MyGuiControlBlockGroupInfo;
            var controls = info == null ? new List<MyGuiControlBase>() : info.GetControls().Concat(new[] { info }).ToList();
            foreach (string field in new[] { "m_categoriesListbox", "m_searchBox", "m_categoryHintLeft", "m_categoryHintRight" })
            {
                var control = AccessTools.Field(typeof(MyGuiScreenToolbarConfigBase), field)?.GetValue(screen) as MyGuiControlBase;
                if (control != null) controls.Add(control);
            }
            return controls;
        }
    }
}
