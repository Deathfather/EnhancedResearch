using System.Text;
using EnhancedResearch.Core;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal sealed class ResearchVariantsScreen : MyGuiScreenBase
    {
        public ResearchVariantsScreen(ResearchItem item) : this(item, false) { }
        public ResearchVariantsScreen(ResearchItem item, bool requirements)
            : base(new Vector2(0.5f), ResearchConsole.Background.ToVector4(), new Vector2(0.66f, 0.64f))
        {
            CanHideOthers = false; EnabledBackgroundFade = true;
            float textScale = ClientPlugin.Instance?.Display.TextScale ?? 1f;
            Controls.Add(new MyGuiControlLabel(new Vector2(-0.29f, -0.27f), text: item.Name, textScale: 0.75f * textScale,
                isAutoEllipsisEnabled: true, maxWidth: 0.58f));
            var table = new MyGuiControlTable { Position = new Vector2(0, -0.015f), Size = new Vector2(0.59f, 0.44f),
                ColumnsCount = 1, VisibleRowsCount = 11 };
            table.SetCustomColumnWidths(new[] { 1f });
            HarmonyLib.AccessTools.PropertySetter(typeof(MyGuiControlTable), "TextScale").Invoke(table, new object[] { 0.8f * textScale });
            var names = requirements ? ResearchConsole.Requirements(item, ClientPlugin.Instance.Items, ClientPlugin.Instance.Completed) : ResearchConsole.Members(item);
            table.SetColumnName(0, new StringBuilder(names.Count + (requirements ? " certification requirements" : " unlocked block variants")));
            foreach (string name in names)
            {
                var row = new MyGuiControlTable.Row();
                row.AddCell(new MyGuiControlTable.Cell(name, toolTip: name) { IsAutoScaleEnabled = true, MinTextScale = 0.55f * textScale });
                table.Add(row);
            }
            Controls.Add(table);
            Controls.Add(new MyGuiControlButton(new Vector2(0, 0.265f), visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                size: new Vector2(0.18f, 0.037f), text: new StringBuilder("Close"), textScale: 0.65f,
                onButtonClick: ignored => CloseScreen()));
        }
        public override string GetFriendlyName() { return "EnhancedResearchVariants"; }
    }
}
