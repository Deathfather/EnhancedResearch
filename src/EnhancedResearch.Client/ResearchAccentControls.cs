using System;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal static class ResearchAccentStyle
    {
        internal static readonly MyGuiCompositeTexture Fill = new MyGuiCompositeTexture {
            Center = new MyGuiSizedTexture { Texture = "Textures\\GUI\\Blank.dds", SizePx = Vector2.One } };

        // Styles belong to each research control, never to the game's shared style table.
        internal static T Copy<T>(T original) where T : new()
        {
            var result = new T();
            foreach (var field in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance))
                field.SetValue(result, field.GetValue(original));
            return result;
        }
        internal static void Edge(MyGuiControlBase control, Color color, bool vertical, float alpha)
        {
            var size = control.Size;
            var center = control.GetPositionAbsoluteCenter();
            ResearchPanel.Paint(center + (vertical ? new Vector2(-size.X / 2 + 0.0008f, 0) : new Vector2(0, size.Y / 2 - 0.0008f)),
                vertical ? new Vector2(0.0016f, size.Y - 0.002f) : new Vector2(size.X, 0.0016f),
                color * (control.Enabled ? alpha : alpha * 0.35f));
        }
    }

    internal sealed class ResearchAccentButton : MyGuiControlButton
    {
        private readonly StyleDefinition style;
        internal Color Accent { get; private set; }
        internal bool Active { get; private set; }
        internal bool CategoryEdge { get; set; }
        public ResearchAccentButton(Vector2 position, Vector2 size, string text, Action click, float textScale = 0.6f)
            : base(position, visualStyle: MyGuiControlButtonStyleEnum.Rectangular, size: size,
                text: text == null ? null : new StringBuilder(text), textScale: textScale,
                onButtonClick: ignored => click(), isAutoscaleEnabled: true, isEllipsisEnabled: true)
        {
            style = ResearchAccentStyle.Copy(GetVisualStyle(MyGuiControlButtonStyleEnum.Rectangular));
            style.NormalTexture = style.HighlightTexture = style.FocusTexture = style.ActiveTexture = ResearchAccentStyle.Fill;
            style.NormalFont = style.HighlightFont = "White";
            SetAccent(ResearchConsole.Cyan, false);
        }
        internal void SetAccent(Color accent, bool active)
        {
            Accent = accent; Active = active;
            style.TextColor = ResearchConsole.AccentText(accent, active).ToVector4();
            style.TextColorHighlight = style.TextColorFocus = style.TextColorActive = ResearchConsole.AccentText(accent, true).ToVector4();
            style.BackgroundColor = ResearchConsole.ControlFill(accent, active).ToVector4();
            CustomStyle = style;
        }
        public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
        {
            ColorMask = ResearchConsole.ControlFill(Accent, Active, HasHighlight || HasFocus).ToVector4();
            base.Draw(transitionAlpha, backgroundTransitionAlpha);
            ResearchAccentStyle.Edge(this, CategoryEdge ? ResearchConsole.CategoryBar : Accent, CategoryEdge, transitionAlpha);
        }
    }

    internal sealed class ResearchAccentTab : MyGuiControlRadioButton
    {
        private readonly StyleDefinition style;
        internal Color Accent { get; private set; }
        public ResearchAccentTab(Vector2 position, Vector2 size, string title, Color accent)
            : base(position, size, isAutoScaleEnabled: true)
        {
            Accent = accent; Text = new StringBuilder(title);
            style = ResearchAccentStyle.Copy(GetVisualStyle(MyGuiControlRadioButtonStyleEnum.Rectangular));
            style.NormalTexture = style.HighlightTexture = style.FocusTexture = style.ActiveTexture = ResearchAccentStyle.Fill;
            style.NormalFont = style.HighlightFont = "White";
            style.TextColor = style.TextColorFocus = ResearchConsole.AccentText(accent).ToVector4();
            style.TextColorHighlight = ResearchConsole.AccentText(accent, true).ToVector4();
            AccessTools.Field(typeof(MyGuiControlRadioButton), "m_styleDef").SetValue(this, style);
            VisualStyle = MyGuiControlRadioButtonStyleEnum.Custom;
        }
        public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
        {
            ColorMask = ResearchConsole.ControlFill(Accent, Selected, HasHighlight || HasFocus).ToVector4();
            style.TextColor = style.TextColorFocus = ResearchConsole.AccentText(Accent, Selected || HasHighlight || HasFocus).ToVector4();
            base.Draw(transitionAlpha, backgroundTransitionAlpha);
            var center = GetPositionAbsoluteCenter();
            ResearchPanel.Paint(center - new Vector2(0, Size.Y / 2 - 0.0008f), new Vector2(Size.X, 0.0016f), Accent * (Enabled ? transitionAlpha : transitionAlpha * 0.35f));
            if (Selected) ResearchAccentStyle.Edge(this, Accent, false, transitionAlpha);
        }
    }

    internal sealed class ResearchAccentCombobox : MyGuiControlCombobox
    {
        private readonly StyleDefinition style;
        internal Color Accent { get; private set; }
        public ResearchAccentCombobox(Vector2 position, Vector2 size)
        {
            Position = position; Size = size;
            style = ResearchAccentStyle.Copy(GetVisualStyle(VisualStyle));
            style.ItemFontNormal = style.ItemFontHighlight = "White";
            SetAccent(ResearchConsole.Cyan);
        }
        internal void SetAccent(Color accent)
        {
            Accent = accent;
            style.TextColor = style.ItemTextColor = ResearchConsole.AccentText(accent).ToVector4();
            style.TextColorHighlight = style.TextColorFocus = style.ItemTextColorHighlight = style.ItemTextColorFocus =
                ResearchConsole.AccentText(accent, true).ToVector4();
            ApplyStyle(style);
        }
        public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
        {
            ColorMask = Color.Lerp(Color.White, Accent, 0.18f).ToVector4();
            base.Draw(transitionAlpha, backgroundTransitionAlpha);
            ResearchAccentStyle.Edge(this, Accent, false, transitionAlpha);
        }
    }
}
