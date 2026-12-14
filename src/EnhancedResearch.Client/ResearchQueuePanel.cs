using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal sealed class ResearchQueuePanel : MyGuiControlParent
    {
        private readonly MyGuiControlLabel summary;
        private readonly MyGuiControlLabel empty;
        private readonly MyGuiControlList list;
        private readonly List<QueueRow> rows = new List<QueueRow>();
        private float textScale = 1;
        private bool headBuyout;

        public void SetTextScale(float value)
        {
            textScale = value;
            foreach (var row in rows) row.SetTextScale(value);
        }

        public ResearchQueuePanel(Vector2 position) : base(position, new Vector2(0.285f, 0.72f))
        {
            // Use the research table's native texture so GUI opacity settings apply to both.
            Controls.Add(Label(-0.129f, -0.325f, "RESEARCH QUEUE", 0.258f, 0.66f));
            summary = Label(-0.129f, -0.285f, "", 0.258f, 0.49f);
            Controls.Add(summary);
            list = new MyGuiControlList(new Vector2(0, 0.022f), new Vector2(0.275f, 0.54f),
                visualStyle: MyGuiControlListStyleEnum.Simple);
            Controls.Add(list);
            empty = Label(-0.122f, -0.170f, "No research queued.", 0.244f, 0.55f);
            Controls.Add(empty);
        }

        public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
        {
            var center = GetPositionAbsoluteCenter();
            ResearchPanel.Paint(center + new Vector2(0, -0.258f), new Vector2(0.26f, 0.0014f), ResearchConsole.Mint * transitionAlpha);
            base.Draw(transitionAlpha, backgroundTransitionAlpha);
        }

        public void Refresh(IReadOnlyList<ResearchJob> jobs, IDictionary<string, ResearchItem> items, DateTime now)
        {
            // Keep controls and scroll position across clock ticks and normal server refreshes.
            var active = ClientPlugin.Instance?.ActiveResearch;
            bool headAction = jobs.Count > 0 && active != null && active.SkillId == jobs[0].SkillId && active.BuyoutCredits > 0;
            if (headBuyout != headAction || rows.Count != jobs.Count || rows.Where((r, i) => r.SkillId != jobs[i].SkillId).Any())
            {
                headBuyout = headAction;
                float scroll = list.GetScrollBar().Value;
                rows.Clear();
                foreach (var job in jobs) { var row = new QueueRow(job.SkillId, headBuyout && rows.Count == 0); row.SetTextScale(textScale); rows.Add(row); }
                list.InitControls(rows);
                list.GetScrollBar().Value = scroll;
            }
            empty.Visible = jobs.Count == 0;
            var timings = CalculateTimings(jobs, now);
            summary.Text = jobs.Count == 0 ? "0 queued" : jobs.Count + " queued  |  " +
                (timings[0].Training ? "1 active" : "Syncing");
            for (int i = 0; i < rows.Count; i++)
            {
                ResearchItem item;
                string name = items.TryGetValue(jobs[i].SkillId, out item) ? item.Name : jobs[i].SkillId;
                rows[i].Refresh(i, name, item, timings[i]);
            }
        }

        internal static IReadOnlyList<ResearchConsole.QueueTiming> CalculateTimings(IReadOnlyList<ResearchJob> jobs, DateTime now)
        {
            return ResearchConsole.CalculateTimings(jobs, now);
        }

        private static MyGuiControlLabel Label(float x, float y, string text, float width, float scale)
        {
            return new MyGuiControlLabel(new Vector2(x, y), text: text, textScale: scale, font: "White",
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
                isAutoEllipsisEnabled: true, maxWidth: width);
        }

        private sealed class QueueRow : MyGuiControlParent
        {
            public string SkillId { get; }
            private readonly MyGuiControlLabel name;
            private readonly MyGuiControlLabel state;
            private readonly MyGuiControlLabel remaining;
            private readonly MyGuiControlLabel finish;
            private readonly MyGuiControlButton up;
            private readonly MyGuiControlButton down;
            private readonly MyGuiControlButton cancel;
            private readonly MyGuiControlButton finishNow;
            private readonly float statusY;
            private string displayedName;
            private bool active, boosted;
            private Color accent;

            internal void SetTextScale(float value)
            {
                name.TextScale = 0.56f * value;
                state.TextScale = remaining.TextScale = 0.49f * value;
                finish.TextScale = 0.46f * value;
                if (finishNow != null) finishNow.TextScale = 0.52f * value;
            }

            public QueueRow(string skillId, bool head) : base(size: new Vector2(0.252f, head ? 0.116f : 0.088f))
            {
                SkillId = skillId;
                float top = head ? -0.014f : 0;
                statusY = top;
                name = Label(-0.116f, top - 0.025f, "", 0.150f, 0.56f);
                state = Label(-0.116f, top, "", 0.118f, 0.46f);
                remaining = Label(0.007f, top, "", 0.109f, 0.46f);
                finish = Label(-0.116f, top + 0.020f, "", 0.232f, 0.42f);
                Controls.Add(name); Controls.Add(state); Controls.Add(remaining);
                Controls.Add(finish);
                up = MoveButton(0.052f, top, -1);
                down = MoveButton(0.081f, top, 1);
                cancel = new MyGuiControlButton(new Vector2(0.110f, top - 0.025f), visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                    size: new Vector2(0.024f, 0.023f), onButtonClick: ignored => ClientPlugin.Instance.CancelResearch(SkillId));
                cancel.Icon = new MyGuiHighlightTexture {
                    Normal = "Textures\\GUI\\Controls\\button_close_symbol.dds",
                    Highlight = "Textures\\GUI\\Controls\\button_close_symbol_highlight.dds", SizePx = new Vector2(24, 24) };
                cancel.SetToolTip("Cancel research (keeps payment and earned time)");
                Controls.Add(up); Controls.Add(down); Controls.Add(cancel);
                if (head)
                {
                    finishNow = new MyGuiControlButton(new Vector2(0, 0.037f), visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                        size: new Vector2(0.232f, 0.028f), onButtonClick: ignored => ClientPlugin.Instance.RequestBuyout(SkillId));
                    finishNow.SetToolTip("Review the Space Credits quote before finishing research.");
                    finishNow.Visible = false;
                    Controls.Add(finishNow);
                }
            }

            private MyGuiControlButton MoveButton(float x, float offset, int direction)
            {
                var button = new MyGuiControlButton(new Vector2(x, offset - 0.025f), visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                    size: new Vector2(0.024f, 0.023f), onButtonClick: ignored => ClientPlugin.Instance.MoveQueue(SkillId, direction));
                button.Icon = new MyGuiHighlightTexture {
                    Normal = "Textures\\GUI\\Controls\\button_arrow_left.dds",
                    Highlight = "Textures\\GUI\\Controls\\button_arrow_left_highlight.dds", SizePx = new Vector2(30, 29) };
                button.IconRotation = direction < 0 ? MathHelper.PiOver2 : -MathHelper.PiOver2;
                button.SetToolTip(direction < 0 ? "Move earlier (keeps saved research time)" : "Move later (keeps saved research time)");
                return button;
            }

            public void Refresh(int index, string title, ResearchItem item, ResearchConsole.QueueTiming timing)
            {
                active = timing.Training || timing.AwaitingServer;
                accent = timing.AwaitingServer ? ResearchConsole.Amber : ResearchConsole.TimerColor(item);
                string fullName = (index + 1) + ". " + title;
                if (displayedName != fullName)
                {
                    displayedName = fullName;
                    name.Text = fullName;
                    name.DoEllipsisAndScaleAdjust(resetEllipsis: true);
                    name.SetToolTip(title);
                }
                up.Enabled = ClientPlugin.Instance.CanMoveQueue(SkillId, -1);
                down.Enabled = ClientPlugin.Instance.CanMoveQueue(SkillId, 1);
                cancel.Enabled = ClientPlugin.Instance.CanCancel(SkillId);
                var client = ClientPlugin.Instance;
                var activeInfo = client.ActiveResearch;
                string boost = ResearchText.BoostBadge(activeInfo, SkillId, index == 0 && timing.Training);
                boosted = boost != null;
                state.Text = boost ?? (timing.AwaitingServer ? "Syncing" : timing.Training ? "Training" : timing.Paused ? "Paused" : "Queued");
                if (finishNow != null)
                {
                    finishNow.Visible = timing.Training && activeInfo?.SkillId == SkillId && activeInfo.BuyoutCredits > 0;
                    finishNow.Enabled = finishNow.Visible && client.Ready && !client.Busy;
                    if (finishNow.Visible) finishNow.Text = ResearchText.FinishButton(activeInfo.BuyoutCredits);
                }
                name.ColorMask = (active ? accent : ResearchConsole.Text).ToVector4();
                state.ColorMask = ResearchConsole.QueueStatusColor(boosted, timing).ToVector4();
                remaining.ColorMask = (timing.Training ? accent : ResearchConsole.Text).ToVector4();
                finish.ColorMask = ResearchConsole.Muted.ToVector4();
                remaining.Text = timing.AwaitingServer ? "" :
                    ResearchPanel.Duration(timing.RemainingSeconds) + (timing.Training ? " left" : " to train");
                finish.Text = timing.AwaitingServer ? "Awaiting server confirmation" :
                    "Finishes " + timing.FinishUtc.ToLocalTime().ToString("MMM d, HH:mm:ss");
            }
            public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
            {
                var center = GetPositionAbsoluteCenter();
                ResearchPanel.Paint(center, Size, (active ? ResearchConsole.ControlFill(accent, true) : ResearchConsole.Raised) * transitionAlpha);
                if (active) ResearchPanel.Paint(center + new Vector2(-Size.X / 2 + 0.001f, 0),
                    new Vector2(0.002f, Size.Y), accent * transitionAlpha);
                if (boosted) ResearchPanel.Paint(center + new Vector2(-0.061f, statusY), new Vector2(0.120f, 0.020f),
                    ResearchConsole.ControlFill(ResearchConsole.OnlineBoost, true) * transitionAlpha);
                base.Draw(transitionAlpha, backgroundTransitionAlpha);
            }
        }
    }
}
