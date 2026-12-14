using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using NLog;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using SpaceEngineers.Game.Entities.Blocks;
using VRageMath;

namespace EnhancedWeldersGrinders
{
    internal static class NativePatches
    {
        internal const string Owner = "EnhancedWeldersGrinders.Server.v1";
        internal const string ResearchOwner = "EnhancedResearch.Server.v1";
        internal static ToolRuntime Runtime;
        internal static string RuntimeFailure;
        private static DateTime nextErrorLog;
        private static readonly MyWelder.ProjectionRaycastData[] NoProjections = new MyWelder.ProjectionRaycastData[0];

        public static void Install(Harmony harmony)
        {
            try
            {
                ResearchPatches.Install(harmony);
                foreach (var type in new[] { typeof(MyShipWelder), typeof(MyShipGrinder) })
                {
                    var activate = AccessTools.DeclaredMethod(type, "Activate", new[] { typeof(HashSet<MySlimBlock>) });
                    if (activate == null || activate.ReturnType != typeof(bool)) throw new NotSupportedException("Ship-tool Activate signature changed.");
                    harmony.Patch(activate,
                        prefix: new HarmonyMethod(typeof(NativePatches), nameof(Prepare)) { after = new[] { ResearchOwner }, priority = Priority.Last },
                        transpiler: new HarmonyMethod(typeof(NativePatches), nameof(ScaleWork)),
                        finalizer: new HarmonyMethod(typeof(NativePatches), nameof(Finish)));
                }
                var project = AccessTools.DeclaredMethod(typeof(MyShipWelder), "FindProjectedBlocks");
                if (project == null || project.ReturnType != typeof(MyWelder.ProjectionRaycastData[])) throw new NotSupportedException("Ship-tool projection signature changed.");
                harmony.Patch(project,
                    prefix: new HarmonyMethod(typeof(NativePatches), nameof(BeginProjection)),
                    postfix: new HarmonyMethod(typeof(NativePatches), nameof(EndProjection)));
                var build = AccessTools.DeclaredMethod(typeof(MyProjectorBase), "BuildInternal",
                    new[] { typeof(Vector3I), typeof(long), typeof(long), typeof(bool), typeof(long) });
                if (build == null || build.ReturnType != typeof(void)) throw new NotSupportedException("Projector placement signature changed.");
                harmony.Patch(build, prefix: new HarmonyMethod(typeof(NativePatches), nameof(BeforePlacement)),
                    postfix: new HarmonyMethod(typeof(NativePatches), nameof(AfterPlacement)));
            }
            catch
            {
                harmony.UnpatchAll(Owner);
                // An unsupported optimization must not reopen the native research bypass.
                ResearchPatches.Install(harmony);
                throw;
            }
        }

        private static bool Prepare(MyShipToolBase __instance, ref HashSet<MySlimBlock> targets, ref bool __result, bool __runOriginal, out ToolState __state)
        {
            __state = null;
            if (Runtime == null) return true;
            if (Runtime.SuspendedReason != null && Runtime.Handles(__instance)) { __result = false; return false; }
            if (!__runOriginal)
            {
                try { Runtime.ReportSuppressed(__instance); }
                catch (Exception error) { LogManager.GetCurrentClassLogger().Warn(error, "Suppressed-tool diagnostic failed."); }
                return true;
            }
            try { __state = Runtime.Prepare(__instance, ref targets); return true; }
            catch (Exception error)
            {
                RuntimeFailure = error.Message;
                __result = false;
                ReportError(error, "Ship-tool activation skipped after a target-selection failure; the tool remains armed and will retry.");
                return false;
            }
        }

        private static Exception Finish(MyShipToolBase __instance, Exception __exception, bool __result, bool __runOriginal, ref HashSet<MySlimBlock> targets, ToolState __state)
        {
            // Harmony can skip stateful prefixes after another prefix cancels the
            // original. Finalizers still run, so external Research control must
            // also be observed here to leave its client effects under its control.
            if (!__runOriginal && __state == null)
            {
                try { Runtime?.ReportSuppressed(__instance); }
                catch (Exception error) { ReportError(error, "External ship-tool status could not be observed."); }
            }
            Runtime?.Finish(__state, ref targets, __result, __exception);
            return __exception;
        }

        private static float Scale(float native, MyShipToolBase tool) => Runtime?.Scale(native, tool) ?? native;
        private static float ScaleBones(float native, MyShipToolBase tool) => Runtime?.ScaleBones(native, tool) ?? native;

        internal static IEnumerable<CodeInstruction> ScaleWork(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var list = instructions.ToList();
            var getter = AccessTools.PropertyGetter(typeof(MySession),
                __originalMethod.DeclaringType == typeof(MyShipWelder) ? "WelderSpeedMultiplier" : "GrinderSpeedMultiplier");
            int matches = list.Count(i => i.Calls(getter));
            if (getter == null || matches != 1) throw new NotSupportedException("Unexpected ship-tool speed code: " + __originalMethod.Name);
            var bones = AccessTools.Field(typeof(MyShipWelder), "WELDER_MAX_REPAIR_BONE_MOVEMENT_SPEED");
            bool welder = __originalMethod.DeclaringType == typeof(MyShipWelder);
            if (welder && list.Count(i => i.opcode == OpCodes.Ldsfld && Equals(i.operand, bones)) != 1)
                throw new NotSupportedException("Unexpected ship-welder deformation code.");
            foreach (var instruction in list)
            {
                yield return instruction;
                if (instruction.Calls(getter))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativePatches), nameof(Scale)));
                }
                if (welder && instruction.opcode == OpCodes.Ldsfld && Equals(instruction.operand, bones))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativePatches), nameof(ScaleBones)));
                }
            }
        }

        private static bool BeginProjection(MyShipWelder __instance, ref MyWelder.ProjectionRaycastData[] __result)
        {
            try { if (Runtime == null || Runtime.BeginProjection(__instance)) return true; }
            catch (Exception error) { ReportError(error, "Projection scan skipped after a selection failure."); }
            __result = NoProjections;
            return false;
        }

        private static void EndProjection(MyShipWelder __instance, ref MyWelder.ProjectionRaycastData[] __result, bool __runOriginal)
        {
            if (!__runOriginal) return;
            try { Runtime?.LimitProjections(__instance, ref __result); }
            catch (Exception error)
            {
                __result = NoProjections;
                ReportError(error, "Projection work skipped after a filter failure; no unfiltered build request was issued.");
            }
        }

        private static void ReportError(Exception error, string message)
        {
            if (DateTime.UtcNow < nextErrorLog) return;
            nextErrorLog = DateTime.UtcNow.AddSeconds(10);
            LogManager.GetCurrentClassLogger().Error(error, message);
        }

        private static void BeforePlacement(MyProjectorBase __instance, out int __state)
        { __state = __instance.CubeGrid?.BlocksCount ?? -1; }

        private static void AfterPlacement(MyProjectorBase __instance, long builder, int __state)
        {
            if (Runtime == null || __state < 0 || __instance.CubeGrid == null || __instance.CubeGrid.BlocksCount <= __state) return;
            try { Runtime.ProjectionBuilt(builder, "Projected construction"); }
            catch (Exception error) { LogManager.GetCurrentClassLogger().Warn(error, "Projection status update failed; native placement is unchanged."); }
        }
    }
}
