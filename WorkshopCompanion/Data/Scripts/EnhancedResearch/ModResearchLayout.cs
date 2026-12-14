using System;
using VRageMath;

namespace EnhancedResearch.Workshop
{
    internal static class ModResearchLayout
    {
        // Safe GUI coordinates: align with the native search box, stopping short of Close.
        internal static readonly RectangleF ToolbarLauncher = new RectangleF(.758f, .1305f, .199f, .040f);

        internal static bool IsToolbarLauncherHit(Vector2 point)
        {
            return point.X >= ToolbarLauncher.X && point.X < ToolbarLauncher.X + ToolbarLauncher.Width &&
                point.Y >= ToolbarLauncher.Y && point.Y < ToolbarLauncher.Y + ToolbarLauncher.Height;
        }

        internal static RectangleF Calculate(Vector2 viewport, float windowWidth, Vector2 offset, out float scale)
        {
            float requested = windowWidth / 1080f * viewport.Y / 1080f;
            scale = Math.Max(.1f, Math.Min(Math.Min((viewport.X - 32f) / 1280f, (viewport.Y - 40f) / 820f), requested));
            float width = 1280f * scale, height = 820f * scale;
            return new RectangleF(Math.Max(8, Math.Min(viewport.X - width - 8, (viewport.X - width) / 2 + offset.X)),
                Math.Max(8, Math.Min(viewport.Y - height - 8, (viewport.Y - height) / 2 + offset.Y)), width, height);
        }
        internal static int Rows(float textScale) { return Math.Max(5, (int)(350f / (38f * textScale))); }
        internal static float LineHeight(float size, float textScale) { return 26f * size * textScale; }
        internal static float FontScale(float size, float textScale, float layoutScale, float nativeHeight)
        {
            // Pixel positioning does not disable the game's own font scaling.
            return nativeHeight > 0f ? LineHeight(size, textScale) * layoutScale / nativeHeight : size * textScale;
        }
    }
}
