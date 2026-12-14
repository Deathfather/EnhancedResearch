using System;
using System.Collections.Generic;
using System.Text;
using EnhancedResearch.Core;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal sealed class UpgradeChoiceScreen : MyGuiScreenBase
    {
        public UpgradeChoiceScreen(List<ResearchItem> choices, Action<string> select)
            : base(new Vector2(0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, new Vector2(0.65f, 0.30f))
        {
            CanHideOthers = false;
            EnabledBackgroundFade = true;
            Controls.Add(new MyGuiControlLabel(new Vector2(-0.27f, -0.105f), text: "Upgrade target", textScale: 0.85f));
            var options = new MyGuiControlCombobox(new Vector2(0, -0.025f), new Vector2(0.55f, 0.05f));
            for (int i = 0; i < choices.Count; i++) options.AddItem(i, choices[i].Name);
            options.SelectItemByKey(0);
            Controls.Add(options);
            Controls.Add(new MyGuiControlButton(new Vector2(-0.15f, 0.08f), size: new Vector2(0.20f, 0.045f),
                text: new StringBuilder("Cancel"), onButtonClick: ignored => CloseScreen()));
            Controls.Add(new MyGuiControlButton(new Vector2(0.15f, 0.08f), size: new Vector2(0.20f, 0.045f),
                text: new StringBuilder("Preview"), onButtonClick: ignored => {
                    int index = (int)options.GetSelectedKey();
                    if (index < 0 || index >= choices.Count) return;
                    CloseScreen(); select(choices[index].Id);
                }));
        }
        public override string GetFriendlyName() { return "EnhancedResearchUpgradeChoice"; }
    }
}
