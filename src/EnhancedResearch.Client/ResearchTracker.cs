using System;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using HarmonyLib;
using Sandbox.Game.Gui;
using Sandbox.Graphics.GUI;
using Sandbox.Graphics;
using Sandbox.ModAPI;
using VRage.Utils;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal static class ResearchTracker
    {
        private static DateTime nextUpdate;
        private static string text;
        private static string badge;
        private static Color timerColor;
        private static ResearchJob trackedJob;
        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(MyGuiScreenHudSpace), "Draw"),
                postfix: new HarmonyMethod(typeof(ResearchTracker), nameof(Draw)));
        }
        private static void Draw(bool __result)
        {
            var client = ClientPlugin.Instance;
            if (!__result || client == null || !client.Ready || !MyHud.IsVisible || MyHud.MinimalHud || MyHud.CutsceneHud ||
                MyAPIGateway.Gui.IsCursorVisible || MyAPIGateway.Gui.ChatEntryVisible) return;
            var camera = MyAPIGateway.Session?.Camera;
            if (camera == null) return;
            var viewport = camera.ViewportSize;
            if (viewport.X <= 0f || viewport.Y <= 0f) return;
            var job = client.Queue.Count == 0 ? null : client.Queue[0];
            if (text == null || DateTime.UtcNow >= nextUpdate || !ReferenceEquals(trackedJob, job))
            {
                var now = client.ServerNow;
                ResearchItem item = null;
                if (job != null) client.Items.TryGetValue(job.SkillId, out item);
                text = ResearchText.CompactTrackerText(job, now);
                badge = ResearchText.TrackerBadge(client.ActiveResearch, job, now);
                timerColor = ResearchConsole.TrackerColor(job, item, now);
                trackedJob = job;
                nextUpdate = DateTime.UtcNow.AddSeconds(1);
            }
            ResearchText.TrackerSlot(viewport.X, viewport.Y, out float center, out float width);
            DrawLine(text, center, viewport.Y * ResearchText.TrackerHudY, width, .64f, timerColor);
            if (badge != null) DrawLine(badge, center, viewport.Y * ResearchText.TrackerBoostY, width, .57f, ResearchConsole.OnlineBoost);
        }

        private static void DrawLine(string value, float center, float y, float width, float font, Color color)
        {
            var position = MyGuiManager.GetNormalizedCoordinateFromScreenCoordinate(new Vector2(center, y));
            float maxWidth = MyGuiManager.GetNormalizedSizeFromScreenSize(new Vector2(width, 0f)).X;
            float scale = Math.Min(font, MyGuiManager.MeasureScaleNeeded("Blue", value, maxWidth));
            var align = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            var shadow = MyGuiManager.GetNormalizedCoordinateFromScreenCoordinate(new Vector2(center + 1f, y + 1f));
            MyGuiManager.DrawString("Blue", value, shadow, scale, ResearchConsole.HudTextShadow, align);
            MyGuiManager.DrawString("Blue", value, position, scale, color, align);
        }
    }
}
