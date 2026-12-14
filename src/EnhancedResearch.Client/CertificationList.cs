using System;
using System.Linq;
using EnhancedResearch.Core;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal sealed class CertificationList : MyGuiControlParent
    {
        private readonly CertificateRow[] rows = new CertificateRow[3];
        public CertificationList(Action<string> select)
            : base(new Vector2(0.073f, 0.054f), new Vector2(0.364f, 0.346f))
        {
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = new CertificateRow(new Vector2(0, -0.112f + i * 0.112f), select);
                Controls.Add(rows[i]);
            }
            Visible = false;
        }
        public void Refresh(string selected, float textScale)
        {
            var client = ClientPlugin.Instance;
            for (int i = 0; i < rows.Length; i++)
                rows[i].Refresh(client.Items.Values.FirstOrDefault(item => ResearchConsole.IsCertification(item) && item.Tier == i + 1), selected, textScale, client.Display.NativeSize);
        }
        private sealed class CertificateRow : MyGuiControlParent
        {
            private readonly ResearchAccentButton button;
            private readonly MyGuiControlLabel title, status, progress, footer;
            private string id;
            public CertificateRow(Vector2 position, Action<string> select) : base(position, new Vector2(0.354f, 0.101f))
            {
                button = new ResearchAccentButton(Vector2.Zero, Size, null, () => { if (id != null) select(id); });
                Controls.Add(button);
                title = Label(-0.165f, -0.032f, 0.205f, 0.59f);
                status = Label(0.055f, -0.032f, 0.108f, 0.43f);
                progress = Label(-0.165f, 0, 0.33f, 0.47f);
                footer = Label(-0.165f, 0.031f, 0.33f, 0.43f);
            }
            private MyGuiControlLabel Label(float x, float y, float width, float scale)
            {
                var label = new MyGuiControlLabel(new Vector2(x, y), text: "", textScale: scale,
                    originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, isAutoEllipsisEnabled: true, maxWidth: width);
                Controls.Add(label); return label;
            }
            public void Refresh(ResearchItem item, string selected, float scale, float widthScale)
            {
                Visible = item != null; id = item?.Id;
                if (item == null) return;
                var client = ClientPlugin.Instance;
                Size = new Vector2(0.354f * widthScale, 0.101f); button.Size = Size;
                var labels = new[] { title, status, progress, footer };
                var positions = new[] { -0.165f, 0.055f, -0.165f, -0.165f };
                var widths = new[] { 0.205f, 0.108f, 0.33f, 0.33f };
                for (int i = 0; i < labels.Length; i++)
                {
                    labels[i].PositionX = positions[i] * widthScale;
                    HarmonyLib.AccessTools.Method(typeof(MyGuiControlBase), "SetMaxSize").Invoke(labels[i], new object[] {
                        new Vector2(widths[i] * widthScale, labels[i].MaxSize.Y) });
                }
                bool complete = client.Completed.Contains(item.Id);
                title.Text = item.Name + "  |  T" + item.Tier;
                status.Text = ResearchConsole.CertificateStatus(item, client.Completed, client.Queue, client.Suspended.ContainsKey(item.Id));
                title.ColorMask = ResearchConsole.AccentText(ResearchConsole.TierColor(item.Tier), true).ToVector4();
                status.ColorMask = (complete ? ResearchConsole.Mint : ResearchConsole.AccentText(ResearchConsole.TierColor(item.Tier), true)).ToVector4();
                progress.Text = ResearchConsole.CertificateProgress(item, client.Items, client.Completed);
                footer.Text = ResearchConsole.CertificateFooter(item, client.Queue, client.Certifications, client.ServerNow, ResearchPanel.Duration);
                button.SetAccent(ResearchConsole.TierColor(item.Tier), selected == item.Id);
                button.SetToolTip(item.Name + ": completes Engineering clearance for " + ResearchBrowser.TierName(item.Tier));
                title.TextScale = 0.59f * scale; status.TextScale = 0.43f * scale;
                progress.TextScale = 0.47f * scale; footer.TextScale = 0.43f * scale;
                foreach (var label in Controls.OfType<MyGuiControlLabel>()) label.SetToolTip(label.Text);
            }
        }
    }
}
