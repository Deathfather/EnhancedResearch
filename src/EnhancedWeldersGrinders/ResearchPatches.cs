using System;
using System.Collections.Generic;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Network;
using VRageMath;

namespace EnhancedWeldersGrinders
{
    internal static class ToolResearchPolicy
    {
        internal static bool CanUse(IResearchAuthorizer authority, long owner, long controller, MyDefinitionId definition)
        {
            if (!authority.Enabled) return true;
            // An unowned player tool may not borrow the original builder's research.
            return owner > 0 && controller >= 0 && authority.CanUse(owner, definition) &&
                (controller == 0 || controller == owner || authority.CanUse(controller, definition));
        }

        internal static bool CanProjectFromTool(IResearchAuthorizer authority, bool local, long requestedOwner,
            long actualOwner, long controller, MyDefinitionId tool, MyDefinitionId target) =>
            !authority.Enabled || (local && requestedOwner == actualOwner && CanUse(authority, actualOwner, controller, tool) &&
                CanUse(authority, actualOwner, controller, target));

        internal static bool CanProjectFromCharacter(IResearchAuthorizer authority, bool local, long requestedOwner,
            long actualIdentity, ulong actualSteam, ulong sender, MyDefinitionId target) =>
            !authority.Enabled || (actualIdentity > 0 && requestedOwner == actualIdentity &&
                (local || (actualSteam != 0 && actualSteam == sender)) && authority.CanUse(actualIdentity, target));
    }

    // Security is independent of the optimization master switch and definition allowlist.
    internal static class ResearchPatches
    {
        internal static IResearchAuthorizer Authorizer = new ResearchAccess();
        internal static bool Installed;
        [ThreadStatic] private static Activation current;

        private sealed class Activation
        {
            internal MyShipToolBase Tool;
            internal Activation Previous;
            internal long Owner, Controller;
            internal HashSet<MySlimBlock> OriginalTargets, FilteredTargets;
            internal readonly Dictionary<MyDefinitionId, bool> Definitions = new Dictionary<MyDefinitionId, bool>();
        }

        internal static void Install(Harmony harmony)
        {
            Installed = false;
            foreach (var type in new[] { typeof(MyShipWelder), typeof(MyShipGrinder) })
            {
                var activate = AccessTools.DeclaredMethod(type, "Activate", new[] { typeof(HashSet<MySlimBlock>) });
                if (activate == null) throw new NotSupportedException("Ship-tool research activation signature changed.");
                harmony.Patch(activate,
                    prefix: new HarmonyMethod(typeof(ResearchPatches), nameof(BeginActivation)) { priority = Priority.First, before = new[] { NativePatches.ResearchOwner } },
                    finalizer: new HarmonyMethod(typeof(ResearchPatches), nameof(EndActivation)) { priority = Priority.Last });
                harmony.Patch(activate,
                    prefix: new HarmonyMethod(typeof(ResearchPatches), nameof(FilterTargets)) { priority = Priority.Last, after = new[] { NativePatches.ResearchOwner } });
            }
            var projected = AccessTools.DeclaredMethod(typeof(MyShipWelder), "FindProjectedBlocks");
            if (projected == null) throw new NotSupportedException("Projected research discovery signature changed.");
            harmony.Patch(projected, postfix: new HarmonyMethod(typeof(ResearchPatches), nameof(FilterProjections)) { priority = Priority.First });
            var mount = AccessTools.DeclaredMethod(typeof(MySlimBlock), "IncreaseMountLevel", new[] {
                typeof(float), typeof(long), typeof(MyInventoryBase), typeof(float), typeof(bool), typeof(MyOwnershipShareModeEnum), typeof(bool), typeof(bool) });
            if (mount == null) throw new NotSupportedException("Ship-welder research mutation signature changed.");
            harmony.Patch(mount, prefix: new HarmonyMethod(typeof(ResearchPatches), nameof(BeforeMount)) { priority = Priority.First });
            var build = AccessTools.DeclaredMethod(typeof(MyProjectorBase), "BuildInternal",
                new[] { typeof(Vector3I), typeof(long), typeof(long), typeof(bool), typeof(long) });
            if (build == null) throw new NotSupportedException("Projected research mutation signature changed.");
            harmony.Patch(build, prefix: new HarmonyMethod(typeof(ResearchPatches), nameof(BeforePlacement)) { priority = Priority.First });
            Installed = true;
        }

        private static long Controller(MyShipToolBase tool)
        {
            var control = tool.CubeGrid?.GridSystems?.ControlSystem?.GetController();
            return control == null ? 0 : control.Player?.Identity?.IdentityId ?? -1;
        }

        private static bool Authorized(MyShipToolBase tool, MyDefinitionId definition, bool usePulseCache)
        {
            var authority = Authorizer;
            if (!authority.Enabled) return true;
            if (tool == null || tool.Closed || tool.MarkedForClose || tool.SlimBlock?.BlockDefinition == null) return false;
            long owner = tool.OwnerId, controller = Controller(tool);
            var scope = current;
            bool cached;
            if (usePulseCache && scope != null && ReferenceEquals(scope.Tool, tool) && scope.Owner == owner && scope.Controller == controller &&
                scope.Definitions.TryGetValue(definition, out cached)) return cached;
            bool allowed = ToolResearchPolicy.CanUse(authority, owner, controller, definition);
            if (usePulseCache && scope != null && ReferenceEquals(scope.Tool, tool) && scope.Owner == owner && scope.Controller == controller && scope.Definitions.Count < 4096)
                scope.Definitions[definition] = allowed;
            return allowed;
        }

        private static bool BeginActivation(MyShipToolBase __instance, ref bool __result, out Activation __state)
        {
            __state = null;
            if (!Authorizer.Enabled) { NativePatches.Runtime?.SetResearchBlock(__instance, ""); return true; }
            try
            {
                if (!Authorized(__instance, __instance.BlockDefinition.Id, false))
                {
                    __result = false;
                    NativePatches.Runtime?.SetResearchBlock(__instance, "Research required for this ship tool, or Research is unavailable.");
                    NativePatches.Runtime?.ReportSuppressed(__instance);
                    return false;
                }
                __state = new Activation { Tool = __instance, Owner = __instance.OwnerId, Controller = Controller(__instance), Previous = current };
                __state.Definitions[__instance.BlockDefinition.Id] = true;
                current = __state;
                NativePatches.Runtime?.SetResearchBlock(__instance, "");
                return true;
            }
            catch
            {
                __result = false;
                NativePatches.Runtime?.SetResearchBlock(__instance, "Research unavailable; ship-tool work is paused.");
                return false;
            }
        }

        private static Exception EndActivation(Exception __exception, Activation __state, ref HashSet<MySlimBlock> targets)
        {
            if (__state != null)
            {
                if (__state.OriginalTargets != null) targets = __state.OriginalTargets;
                __state.FilteredTargets?.Clear(); __state.FilteredTargets = null; __state.OriginalTargets = null;
                current = __state.Previous;
                __state.Tool = null; __state.Previous = null; __state.Definitions.Clear();
            }
            return __exception;
        }

        private static void FilterTargets(MyShipToolBase __instance, ref HashSet<MySlimBlock> targets, bool __runOriginal)
        {
            if (!__runOriginal || !(__instance is MyShipWelder) || !Authorizer.Enabled || targets == null) return;
            var scope = current;
            if (scope == null || !ReferenceEquals(scope.Tool, __instance)) return;
            HashSet<MySlimBlock> allowed = null;
            foreach (var target in targets)
            {
                if (target?.BlockDefinition != null && CanWeld(__instance, target.BlockDefinition.Id)) continue;
                if (allowed == null) allowed = new HashSet<MySlimBlock>(targets);
                allowed.Remove(target);
            }
            if (allowed == null) return;
            scope.OriginalTargets = targets; scope.FilteredTargets = allowed; targets = allowed;
            NativePatches.Runtime?.MarkResearchTargetsDenied(__instance);
        }

        private static void FilterProjections(MyShipWelder __instance, ref MyWelder.ProjectionRaycastData[] __result)
        {
            if (!Authorizer.Enabled || __result == null) return;
            List<MyWelder.ProjectionRaycastData> allowed = null;
            for (int i = 0; i < __result.Length; i++)
            {
                var target = __result[i];
                if (target.hitCube?.BlockDefinition != null && CanWeld(__instance, target.hitCube.BlockDefinition.Id))
                {
                    allowed?.Add(target); continue;
                }
                if (allowed == null)
                {
                    allowed = new List<MyWelder.ProjectionRaycastData>(__result.Length);
                    for (int previous = 0; previous < i; previous++) allowed.Add(__result[previous]);
                }
            }
            if (allowed == null) return;
            __result = allowed.ToArray();
            NativePatches.Runtime?.MarkResearchTargetsDenied(__instance);
        }

        internal static bool CanWeld(MyShipToolBase tool, MyDefinitionId definition)
        {
            try { return Authorized(tool, definition, true); }
            catch { return false; }
        }

        internal static bool HasDeniedTargets(MyShipToolBase tool) =>
            current != null && ReferenceEquals(current.Tool, tool) && current.OriginalTargets != null;

        private static bool BeforeMount(MySlimBlock __instance, MyInventoryBase __2)
        {
            if (!Authorizer.Enabled) return true;
            try
            {
                var welder = __2?.Entity as MyShipWelder;
                if (welder == null) welder = current?.Tool as MyShipWelder;
                if (welder == null) return true; // Hand welding retains its own native Research check.
                return __instance?.BlockDefinition != null && Authorized(welder, welder.BlockDefinition.Id, false) &&
                    Authorized(welder, __instance.BlockDefinition.Id, false);
            }
            catch { return false; }
        }

        private static bool BeforePlacement(MyProjectorBase __instance, Vector3I __0, long __1, long __2)
        {
            if (!Authorizer.Enabled) return true;
            try
            {
                var target = __instance?.ProjectedGrid?.GetCubeBlock(__0);
                MyEntity builder;
                if (target?.BlockDefinition == null || __1 <= 0 || !MyEntities.TryGetEntityById(__2, out builder) || builder.Closed || builder.MarkedForClose) return false;
                var tool = builder as MyShipToolBase;
                if (tool != null)
                {
                    // Native automated ship welding queues this call on the server. A remote
                    // client cannot nominate another player's researched welder as its builder.
                    if (!(tool is MyShipWelder) || tool.SlimBlock?.BlockDefinition == null) return false;
                    return ToolResearchPolicy.CanProjectFromTool(Authorizer, MyEventContext.Current.IsLocallyInvoked,
                        __1, tool.OwnerId, Controller(tool), tool.BlockDefinition.Id, target.BlockDefinition.Id);
                }
                var player = MySession.Static?.Players.GetControllingPlayer(builder);
                if (player?.Identity == null) return false;
                // Always recheck here: discovery/queue-time permissions may have changed.
                bool local = MyEventContext.Current.IsLocallyInvoked;
                return ToolResearchPolicy.CanProjectFromCharacter(Authorizer, local, __1, player.Identity.IdentityId,
                    player.Id.SteamId, local ? 0 : MyEventContext.Current.Sender.Value, target.BlockDefinition.Id);
            }
            catch { return false; }
        }
    }
}
