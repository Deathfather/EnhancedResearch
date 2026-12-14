using System;
using HarmonyLib;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Gui;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI.Interfaces;
using VRage.Game.ModAPI;
using VRage.Input;

namespace EnhancedResearch.Client
{
    internal static class WelderIntegration
    {
        private static bool enabled;
        private static bool preview;
        private static DateTime nextPreview;
        private static DateTime nextHint;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(MyCharacter), nameof(MyCharacter.BeginShoot), new[] { typeof(MyShootActionEnum) }),
                prefix: new HarmonyMethod(typeof(WelderIntegration), nameof(BeginShoot)));
        }

        public static void Update()
        {
            var client = ClientPlugin.Instance;
            var character = MySession.Static?.LocalCharacter;
            if (client?.Ready != true || !client.Active || character == null || character.IsDead ||
                !(character.CurrentWeapon is MyWelder) || MySession.Static.ControlledEntity != character)
            { Clear(); return; }
            if (MyScreenManager.GetScreenWithFocus() != MyGuiScreenGamePlay.Static) return;
            if (MyInput.Static.IsAnyAltKeyPressed() && MyInput.Static.IsNewKeyPressed(MyKeys.U))
            {
                character.EndShoot(MyShootActionEnum.PrimaryAction);
                character.EndShoot(MyShootActionEnum.SecondaryAction);
                enabled = !enabled; preview = false; nextHint = DateTime.MinValue;
                MyAPIGateway.Utilities.ShowNotification(enabled ? "Welder upgrade mode ON" : "Welder upgrade mode OFF", 2000);
            }
            if (enabled && DateTime.UtcNow >= nextHint)
            {
                MyAPIGateway.Utilities.ShowNotification("Welder: Upgrade", 1100);
                nextHint = DateTime.UtcNow.AddSeconds(1);
            }
            if (!preview) return;
            preview = false;
            if (client.Busy) { MyAPIGateway.Utilities.ShowNotification("Research service busy; try again shortly.", 2000); return; }
            client.PreviewUpgrade();
        }

        private static bool BeginShoot(MyCharacter __instance, MyShootActionEnum action)
        {
            if (!enabled || ClientPlugin.Instance?.Active != true || __instance != MySession.Static?.LocalCharacter ||
                !(__instance.CurrentWeapon is MyWelder)) return true;
            if (action == MyShootActionEnum.PrimaryAction && DateTime.UtcNow >= nextPreview)
            { preview = true; nextPreview = DateTime.UtcNow.AddMilliseconds(500); }
            return false;
        }

        public static void Clear() { enabled = false; preview = false; }
    }
}
