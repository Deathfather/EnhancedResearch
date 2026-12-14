using Sandbox.Graphics.GUI;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal sealed class ResearchWorkspace : MyGuiControlBase
    {
        private readonly ResearchPanel browser;
        private readonly ResearchQueuePanel queue;
        private readonly MyGuiControlTabPage page;

        public ResearchWorkspace(ResearchPanel browser, ResearchQueuePanel queue, MyGuiControlTabPage page)
            : base(size: Vector2.Zero)
        {
            this.browser = browser; this.queue = queue; this.page = page;
            CanHaveFocus = false;
        }

        internal static float HeaderBottom(MyGuiControlTabPage page)
        {
            var tabs = page.Owner as MyGuiControlTabControl;
            return tabs == null ? page.Rectangle.Y :
                tabs.GetPositionAbsoluteTopLeft().Y + tabs.ButtonsOffset.Y + tabs.TabButtonSize.Y;
        }

        internal static RectangleF Bounds(RectangleF browser, RectangleF queue, RectangleF page, float headerBottom)
        {
            float left = page.X + 0.004f;
            float top = headerBottom + 0.002f;
            float right = System.Math.Min(page.Right - 0.004f, queue.Right);
            float bottom = System.Math.Min(page.Bottom - 0.004f, System.Math.Max(browser.Bottom, queue.Bottom));
            return new RectangleF(left, top, System.Math.Max(0, right - left), System.Math.Max(0, bottom - top));
        }

        public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
        {
            var bounds = Bounds(browser.Rectangle, queue.Rectangle, page.Rectangle, HeaderBottom(page));
            var center = bounds.Position + bounds.Size / 2;
            ResearchPanel.Paint(center, bounds.Size, ResearchConsole.Background * transitionAlpha);
            ResearchPanel.Paint(new Vector2(center.X, bounds.Y), new Vector2(bounds.Width, 0.0012f), ResearchConsole.Line * transitionAlpha);
            ResearchPanel.Paint(new Vector2(bounds.X + 0.085f, bounds.Y), new Vector2(0.17f, 0.0015f), ResearchConsole.Cyan * transitionAlpha);
            float divider = (browser.Rectangle.Right + queue.Rectangle.X) / 2;
            ResearchPanel.Paint(new Vector2(divider, center.Y), new Vector2(0.0008f, bounds.Height - 0.014f), ResearchConsole.Line * transitionAlpha);
        }
    }
}
