using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EnhancedResearch.Client;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace EnhancedResearch.Workshop
{
    // Warfare 3's supported screen host owns focus, input and rendering order. Research
    // data/actions stay in the same client used by the old HUD and native companion.
    internal sealed class ModResearchWindow : MyModScreen, IResearchWindow
    {
        private readonly WorkshopResearchClient client;
        private readonly ResearchDisplaySettings settings;
        private readonly List<Hit> hits = new List<Hit>();
        private readonly HashSet<string>[] expanded = { new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>() };
        private List<ResearchItem> filtered = new List<ResearchItem>();
        private List<ResearchConsole.NavigationEntry> categories = new List<ResearchConsole.NavigationEntry>();
        private IReadOnlyList<ResearchConsole.QueueTiming> timings = new List<ResearchConsole.QueueTiming>();
        private readonly List<string> inspector = new List<string>();
        private readonly StringBuilder measure = new StringBuilder();
        private readonly StringBuilder fontSample = new StringBuilder("Ag");
        private static readonly MyStringId Solid = MyStringId.GetOrCompute("SquareSimple");
        private RectangleF bounds, searchBounds, resizeBounds, headerBounds;
        private Vector2 mouse, dragOrigin, dragSize, dragPosition, positionOffset;
        private bool pointer, searchFocus, dragging, resizing, selectAll, modal, launcherArmed;
        private int view, tier = -1, variant, sort, page, categoryPage, queuePage, inspectorPage, caret;
        private int revision = -1;
        private string selected, category, family, needle = "", inspectorTitle, cancelId, cancelState;
        private ResearchBuyoutOffer buyoutOffer;
        private DateTime nextClock, saveAt, openedAt;
        private float scale = 1f, alpha = 1f, nativeFontHeight;
        private const float DesignWidth = 1280f, DesignHeight = 820f;
        internal const string ToolbarHint = "Press Alt+R to open Research, or type /research in chat.";

        private sealed class Hit
        {
            public RectangleF Bounds;
            public Action Click;
            public bool Enabled;
        }

        public bool Visible { get { return IsOpen; } }

        public ModResearchWindow(WorkshopResearchClient client)
            : base("Space Engineers [Enhanced] - Research")
        {
            this.client = client;
            client.BuyoutOffered += ShowBuyout;
            settings = ResearchDisplaySettings.Load();
            EnabledBackgroundFade = true;
            CloseButtonEnabled = false;
            DrawMouseCursor = true;
            CloseOnEscape = true;
            PausesGameInSinglePlayer = false;
        }

        public void Toggle(bool? open = null)
        {
            if (open ?? !IsOpen) { Refresh(); Open(); }
            else Close();
        }
        public void Suspend() { if (IsOpen) CloseNow(); dragging = resizing = searchFocus = launcherArmed = false; }
        public void Tick(bool toolbarOpen = false)
        {
            if (client.Revision != revision) Refresh();
            if (DateTime.UtcNow >= nextClock)
            {
                nextClock = DateTime.UtcNow.AddSeconds(1);
                timings = ResearchConsole.CalculateTimings(client.Queue, client.ServerNow);
            }
            if (saveAt != default(DateTime) && DateTime.UtcNow >= saveAt)
            {
                saveAt = default(DateTime); settings.Save();
            }
        }
        public void FocusBlock(string id)
        {
            var item = client.ForBlock(id);
            if (item == null) return;
            view = ResearchConsole.IsCertification(item) ? 3 : client.Completed.Contains(item.Id) ? 2 :
                client.Saved.ContainsKey(item.Id) || client.Queue.Any(j => j.SkillId == item.Id) ? 1 : 0;
            tier = item.Tier; variant = item.Quantum ? 1 : 0; selected = item.Id;
            category = ResearchBrowser.Category(item); family = null; needle = ""; caret = 0;
            expanded[view].Add(category); Refresh();
            page = Math.Max(0, filtered.FindIndex(i => i.Id == selected) / Rows);
            Toggle(true);
        }
        protected override void OnOpened() { openedAt = DateTime.UtcNow; Layout(); }
        protected override void OnLayoutChanged() { Layout(); }
        protected override void OnClosed(bool isUnloading)
        {
            searchFocus = dragging = resizing = false; CloseInspector(); settings.Save();
        }

        private void Layout()
        {
            var viewport = MyAPIGateway.Session.Camera.ViewportSize;
            bounds = ModResearchLayout.Calculate(viewport, settings.WindowWidth, positionOffset, out scale);
            searchBounds = Rect(230, 154, 680, 40);
            headerBounds = Rect(0, 0, 1226, 42);
            resizeBounds = Rect(1250, 790, 30, 30);
        }
        private int Rows { get { return ModResearchLayout.Rows(settings.TextScale); } }
        private float RowHeight { get { return 38f * settings.TextScale; } }
        private RectangleF Rect(float x, float y, float w, float h)
        {
            return new RectangleF(bounds.X + x * scale, bounds.Y + y * scale, w * scale, h * scale);
        }
        private bool Over(RectangleF rectangle)
        {
            return pointer && mouse.X >= rectangle.X && mouse.X < rectangle.X + rectangle.Width &&
                mouse.Y >= rectangle.Y && mouse.Y < rectangle.Y + rectangle.Height;
        }
        protected override bool OnCancelling()
        {
            if (!modal) return true;
            CloseInspector(); return false;
        }

        protected override void OnHandleInput()
        {
            pointer = MyScreenSpace.TryGetCursorPositionPixels(out mouse);
            var input = MyAPIGateway.Input;
            if (input.IsNewKeyPressed(MyKeys.R) && input.IsAnyAltKeyPressed() && DateTime.UtcNow - openedAt > TimeSpan.FromMilliseconds(200)) { Close(); return; }
            if (input.IsNewLeftMousePressed() && pointer)
            {
                bool wasSearch = searchFocus;
                searchFocus = !modal && Over(searchBounds);
                if (searchFocus && !wasSearch) caret = needle.Length;
                if (!modal && Over(resizeBounds))
                {
                    resizing = true; dragOrigin = mouse; dragSize = new Vector2(settings.WindowWidth, settings.WindowHeight); return;
                }
                if (!modal && Over(headerBounds))
                {
                    dragging = true; dragOrigin = mouse; dragPosition = positionOffset; return;
                }
                for (int i = hits.Count - 1; i >= 0; i--)
                    if (hits[i].Enabled && Over(hits[i].Bounds)) { hits[i].Click(); break; }
            }
            if (input.IsNewLeftMouseReleased())
            {
                dragging = resizing = false;
                saveAt = DateTime.UtcNow.AddMilliseconds(500);
            }
            if (pointer && input.IsLeftMousePressed())
            {
                if (dragging) { positionOffset = dragPosition + mouse - dragOrigin; Layout(); }
                if (resizing)
                {
                    float adjustment = (mouse.X - dragOrigin.X) / (DesignWidth * Math.Max(scale, .1f));
                    settings.WindowWidth = Math.Max(840, Math.Min(1600, dragSize.X + adjustment * 1080));
                    settings.WindowHeight = Math.Max(560, Math.Min(1000, settings.WindowWidth * 710 / 1080));
                    Layout();
                }
            }
            if (searchFocus && !modal) EditSearch();
            int wheel = input.DeltaMouseScrollWheelValue();
            if (wheel != 0)
            {
                int direction = wheel > 0 ? -1 : 1;
                if (modal) inspectorPage = Math.Max(0, Math.Min(Math.Max(0, (inspector.Count - 1) / 15), inspectorPage + direction));
                else if (Over(Rect(930, 84, 330, 650))) queuePage = Math.Max(0, Math.Min(Math.Max(0, (client.Queue.Count - 1) / 5), queuePage + direction));
                else if (Over(Rect(18, 160, 198, 520))) categoryPage = Math.Max(0, Math.Min(Math.Max(0, (categories.Count - 1) / 12), categoryPage + direction));
                else page = Math.Max(0, Math.Min(Math.Max(0, (filtered.Count - 1) / Rows), page + direction));
            }
        }

        private void EditSearch()
        {
            var input = MyAPIGateway.Input;
            if (input.IsAnyCtrlKeyPressed() && input.IsNewKeyPressed(MyKeys.A)) { selectAll = true; return; }
            if (input.IsNewKeyPressed(MyKeys.Left)) { caret = Math.Max(0, caret - 1); selectAll = false; }
            if (input.IsNewKeyPressed(MyKeys.Right)) { caret = Math.Min(needle.Length, caret + 1); selectAll = false; }
            if (input.IsNewKeyPressed(MyKeys.Home)) { caret = 0; selectAll = false; }
            if (input.IsNewKeyPressed(MyKeys.End)) { caret = needle.Length; selectAll = false; }
            string before = needle;
            foreach (char character in input.TextInput)
            {
                if (input.IsAnyAltKeyPressed() || input.IsAnyCtrlKeyPressed()) continue;
                if (character == '\b')
                {
                    if (selectAll) { needle = ""; caret = 0; }
                    else if (caret > 0) { needle = needle.Remove(caret - 1, 1); caret--; }
                    selectAll = false;
                }
                else if (!char.IsControl(character) && needle.Length < 128)
                {
                    if (selectAll) { needle = ""; caret = 0; selectAll = false; }
                    needle = needle.Insert(caret, character.ToString()); caret++;
                }
            }
            if (input.IsNewKeyPressed(MyKeys.Delete))
            {
                if (selectAll) { needle = ""; caret = 0; selectAll = false; }
                else if (caret < needle.Length) needle = needle.Remove(caret, 1);
            }
            if (before != needle) { page = categoryPage = 0; Refresh(); }
        }

        private void Refresh()
        {
            revision = client.Revision;
            if (view == 3 && !client.HasCertifications) view = 0;
            if (client.HighestTier == 0 || tier > client.HighestTier) tier = -1;
            if (!client.HasQuantum && variant == 1) variant = 0;
            var data = client.Items.Values.Where(i => ResearchConsole.IsCertification(i) ? view == 3 : view != 3 &&
                (tier < 0 || tier == i.Tier) && (variant == 2 || i.Quantum == (variant == 1)) &&
                (view == 2 ? client.Completed.Contains(i.Id) : !client.Completed.Contains(i.Id) &&
                    ((client.Saved.ContainsKey(i.Id) || client.Queue.Any(j => j.SkillId == i.Id)) == (view == 1))) &&
                ResearchBrowser.Matches(i, needle)).ToList();
            categories = ResearchConsole.Navigation(data, expanded[view]);
            filtered = ResearchConsole.Sort(data.Where(i => view == 3 || ResearchConsole.InCategory(i, category, family)), sort, client.Status).ToList();
            page = Math.Max(0, Math.Min(page, Math.Max(0, (filtered.Count - 1) / Rows)));
            categoryPage = Math.Max(0, Math.Min(categoryPage, Math.Max(0, (categories.Count - 1) / 12)));
            queuePage = Math.Max(0, Math.Min(queuePage, Math.Max(0, (client.Queue.Count - 1) / 5)));
            timings = ResearchConsole.CalculateTimings(client.Queue, client.ServerNow);
        }

        protected override void OnDraw(float transitionAlpha)
        {
            alpha = transitionAlpha; Layout();
            nativeFontHeight = MyScreenSpaceText.MeasurePixels("Blue", fontSample, 1f).Y;
            pointer = MyScreenSpace.TryGetCursorPositionPixels(out mouse);
            hits.Clear();
            Box(0, 0, 1280, 820, ResearchConsole.Background);
            Box(0, 0, 1280, 42, ResearchConsole.Surface);
            Label(18, 9, 1140, "Space Engineers [Enhanced] - Research", ResearchConsole.Text, .86f);
            Button(1234, 5, 34, 31, "X", () => Close(), ResearchConsole.Muted);
            if (client.Ready)
                Label(20, 49, 870, ResearchConsole.Rank(client.Items.Values, client.Completed), ResearchConsole.TierColor(tier), .65f);
            int tabs = client.HasCertifications ? 4 : 3;
            int tabWidth = 688 / tabs;
            for (int i = 0; i < tabs; i++)
            {
                int current = i;
                Button(230 + i * tabWidth, 79, tabWidth - 8, 38, new[] { "Research", "Purchased", "Completed", "Certifications" }[i], () => {
                    view = current; category = family = selected = null; page = categoryPage = 0;
                    if (view != 0) { tier = -1; variant = 2; needle = ""; caret = 0; }
                    Refresh();
                }, ResearchConsole.ViewColor(i), view == i);
            }
            if (view != 3)
            {
                for (int i = -1; client.HighestTier > 0 && i <= Math.Min(3, client.HighestTier); i++)
                {
                    int current = i;
                    Button(230 + (i + 1) * 76, 120, 68, 29, i < 0 ? "All" : "T" + i, () => {
                        tier = current; page = categoryPage = 0; category = family = null; Refresh();
                    }, ResearchConsole.TierColor(i), tier == i);
                }
                if (client.HasQuantum)
                    Button(620, 120, 152, 29, new[] { "Standard v", "Quantum v", "All variants v" }[variant], () => VariantMenu(), ResearchConsole.VariantColor(variant));
                if (client.HighestTier == 0 && !client.HasQuantum)
                    Label(230, 125, 540, family ?? category ?? "All technologies", ResearchConsole.Muted, .72f);
                Button(780, 120, 130, 29, "Refresh", () => client.Refresh(), ResearchConsole.Cyan, false, !client.Busy);
                Box(230, 154, 680, 40, searchFocus ? ResearchConsole.Selected : ResearchConsole.Raised);
                Label(242, 164, 628, needle.Length == 0 ? "Search Research" : needle, needle.Length == 0 ? ResearchConsole.Muted : ResearchConsole.Text, .76f);
                if (searchFocus && DateTime.UtcNow.Millisecond < 500)
                {
                    float length = MyScreenSpaceText.MeasurePixels("Blue", measure.Clear().Append(needle.Substring(0, caret)), Font(.76f)).X / scale;
                    Box(242 + Math.Min(625, length), 163, 1, 23, ResearchConsole.Cyan);
                }
                Button(875, 159, 28, 28, "X", () => { needle = ""; caret = 0; page = categoryPage = 0; Refresh(); }, ResearchConsole.Muted);
                Label(230, 204, 380, client.Ready ? filtered.Count + " technologies" : "Awaiting research data", ResearchConsole.Muted, .65f);
                Button(670, 199, 240, 30, ResearchConsole.SortNames[sort] + " v", () => SortMenu(), ResearchConsole.SortColor(sort));
                DrawCategories();
                DrawLibrary();
            }
            else DrawCertificates();
            DrawDetails();
            DrawQueue();
            DrawOptions();
            Box(230, 681, 680, 1, ResearchConsole.Line);
            Label(230, 687, 680, client.Message, ResearchConsole.Muted, .62f);
            Label(935, 779, 324, client.Ready ? client.Credits.ToString("N0") + " SC" : "Balance unavailable", ResearchConsole.Text, .72f);
            Label(1251, 790, 26, "//", Over(resizeBounds) ? ResearchConsole.Cyan : ResearchConsole.Muted, .8f);
            if (Over(resizeBounds)) Label(1150, 790, 95, "Resize", ResearchConsole.Cyan, .62f);
            if (modal) DrawInspector();
        }

        private void DrawCategories()
        {
            Box(18, 79, 198, 596, ResearchConsole.Surface);
            Label(28, 91, 176, "CATEGORIES", ResearchConsole.Muted, .65f);
            Button(26, 122, 180, 30, "All technologies", () => { category = family = null; page = 0; Refresh(); }, ResearchConsole.Cyan, category == null);
            for (int i = 0; i < 12; i++)
            {
                int index = categoryPage * 12 + i;
                if (index >= categories.Count) break;
                var item = categories[index];
                Button(28, 158 + i * 38, 178, 35, (item.Depth > 0 ? "  " : item.HasChildren ? item.Expanded ? "- " : "+ " : "") + item.Name,
                    () => { category = item.Category; family = item.Type; selected = null; page = 0;
                        if (item.Depth == 0 && !expanded[view].Remove(item.Key)) expanded[view].Add(item.Key); Refresh(); },
                    ResearchConsole.CategoryColor(item.Category), category == item.Category && family == item.Type);
                Box(26, 158 + i * 38, 2, 35, ResearchConsole.CategoryBar);
            }
            Button(27, 627, 30, 30, "<", () => categoryPage--, ResearchConsole.Cyan, false, categoryPage > 0);
            Label(67, 635, 90, (categoryPage + 1) + " / " + Math.Max(1, (categories.Count + 11) / 12), ResearchConsole.Muted, .6f);
            Button(175, 627, 30, 30, ">", () => categoryPage++, ResearchConsole.Cyan, false, (categoryPage + 1) * 12 < categories.Count);
        }

        private void DrawLibrary()
        {
            Box(230, 234, 680, 390, ResearchConsole.Surface);
            Box(230, 234, 680, 32, ResearchConsole.Raised);
            Label(274, 242, 370, "TECHNOLOGY", ResearchConsole.Text, .64f);
            Label(667, 242, 130, "STATUS", ResearchConsole.Text, .64f);
            Label(808, 242, 94, "TIME", ResearchConsole.Text, .64f);
            for (int i = 0; i < Rows; i++)
            {
                int index = page * Rows + i;
                if (index >= filtered.Count) break;
                var item = filtered[index];
                float y = 268 + i * RowHeight;
                if (y + RowHeight > 624) break;
                var rectangle = Rect(230, y, 680, RowHeight - 2);
                Box(230, y, 680, RowHeight - 2, selected == item.Id ? ResearchConsole.Selected : Over(rectangle) ? ResearchConsole.Raised : ResearchConsole.Surface);
                hits.Add(new Hit { Bounds = rectangle, Enabled = true, Click = () => selected = item.Id });
                if (item.Blocks.Count > 0)
                    MyScreenSpaceSprite.DrawPixels(MyStringId.GetOrCompute(item.Blocks[0].Id), PixelRect(238, y + 3, 28, 28), null, Fade(Color.White));
                Label(274, y + 8, 379, item.Name, ResearchConsole.Text, .69f);
                Label(667, y + 8, 132, client.Status(item), ResearchConsole.StateColor(client.Status(item)), .65f);
                Label(808, y + 8, 94, ResearchText.Duration(item.Seconds), ResearchConsole.Text, .65f);
            }
            Button(230, 635, 34, 30, "<", () => page--, ResearchConsole.Cyan, false, page > 0);
            Label(277, 643, 570, (page + 1) + " / " + Math.Max(1, (filtered.Count + Rows - 1) / Rows), ResearchConsole.Muted, .65f);
            Button(876, 635, 34, 30, ">", () => page++, ResearchConsole.Cyan, false, (page + 1) * Rows < filtered.Count);
        }

        private void DrawCertificates()
        {
            Box(18, 79, 198, 596, ResearchConsole.Surface);
            Label(30, 96, 174, "ENGINEERING", ResearchConsole.Gold, .78f);
            if (client.Ready)
                Label(30, 137, 174, client.Certifications.Count + " certifications earned", ResearchConsole.Mint, .68f);
            Label(230, 141, 680, "ENGINEERING CERTIFICATIONS", ResearchConsole.Gold, .86f);
            var certificates = filtered.OrderBy(i => i.Tier).ToList();
            for (int i = 0; i < certificates.Count; i++)
            {
                var item = certificates[i];
                float y = 203 + i * 140;
                Button(230, y, 680, 126, "", () => selected = item.Id, ResearchConsole.TierColor(item.Tier), selected == item.Id);
                Label(248, y + 14, 640, item.Name + "  |  T" + item.Tier, ResearchConsole.TierColor(item.Tier), .9f);
                Label(248, y + 46, 640, ResearchConsole.CertificateStatus(item, client.Completed, client.Queue, client.Saved.ContainsKey(item.Id)), ResearchConsole.Mint, .67f);
                Label(248, y + 70, 640, ResearchConsole.CertificateProgress(item, client.Items, client.Completed), ResearchConsole.Text, .67f);
                Label(248, y + 96, 640, ResearchConsole.CertificateFooter(item, client.Queue, client.Certifications, client.ServerNow, ResearchText.Duration), ResearchConsole.Muted, .62f);
            }
        }

        private void DrawDetails()
        {
            ResearchItem item;
            if (selected == null || !client.Items.TryGetValue(selected, out item))
            {
                if (client.Ready) Label(230, 724, 680, "Select a technology", ResearchConsole.Muted, .78f);
                return;
            }
            Label(230, 716, 680, item.Name, ResearchConsole.TierColor(item.Tier), .8f);
            ResearchJob banked;
            string price = client.Completed.Contains(item.Id) ? "Research complete" :
                client.Saved.TryGetValue(item.Id, out banked) ? "Already paid  |  " + ResearchText.Duration(banked.DurationSeconds - banked.ProgressSeconds) + " remaining" :
                item.Credits.ToString("N0") + " SC  |  " + ResearchText.Duration(item.Seconds);
            Label(230, 742, 680, price, ResearchConsole.Text, .67f);
            string required = ResearchConsole.Prerequisites(item, client.Items, client.Completed, new HashSet<string>(client.Queue.Select(q => q.SkillId))).Replace("\n", "  |  ");
            Label(230, 765, 680, required, ResearchConsole.Amber, .6f);
            Button(230, 788, 320, 27, ResearchConsole.IsCertification(item) ? "Requirements" : "View " + item.Blocks.Count + " variants", () => Inspect(item), ResearchConsole.Cyan);
            Button(570, 788, 340, 27, client.Saved.ContainsKey(item.Id) ? "Resume" : view == 3 ? "Certify" : "Research", () => client.Enroll(item.Id),
                ResearchConsole.TierColor(item.Tier), false, client.CanEnroll(item));
        }

        private void DrawQueue()
        {
            Box(930, 79, 332, 684, ResearchConsole.Surface);
            Label(944, 92, 300, "RESEARCH QUEUE", ResearchConsole.Text, .85f);
            Box(944, 156, 304, 2, ResearchConsole.Mint);
            if (!client.Ready) return;
            Label(944, 126, 300, client.Queue.Count + " queued" + (client.Queue.Count > 0 ? "  |  1 active" : ""), ResearchConsole.Muted, .65f);
            if (client.Queue.Count == 0) Label(946, 192, 298, "No research queued.", ResearchConsole.Muted, .72f);
            var active = client.ActiveResearch;
            bool headAction = queuePage == 0 && active != null && active.BuyoutCredits > 0 && client.Queue.Count > 0 &&
                client.Queue[0].SkillId == active.SkillId;
            for (int i = 0; i < 5; i++)
            {
                int index = queuePage * 5 + i;
                if (index >= client.Queue.Count || index >= timings.Count) break;
                var job = client.Queue[index]; var time = timings[index];
                ResearchItem item; string name = client.Items.TryGetValue(job.SkillId, out item) ? item.Name : "Research";
                bool current = time.Training || time.AwaitingServer;
                Color accent = time.AwaitingServer ? ResearchConsole.Amber : ResearchConsole.TimerColor(item);
                float y = 174 + i * 104 + (headAction && i > 0 ? 30 : 0);
                float rowHeight = headAction && i == 0 ? 128 : 98;
                Box(940, y, 312, rowHeight, current ? ResearchConsole.ControlFill(accent, true) : ResearchConsole.Raised);
                if (current) Box(940, y, 2, rowHeight, accent);
                Label(950, y + 9, 204, (index + 1) + ". " + name, current ? accent : ResearchConsole.Text, .67f);
                string id = job.SkillId;
                Button(1156, y + 6, 27, 25, "^", () => client.Move(id, -1), ResearchConsole.Cyan, false, client.CanMove(id, -1));
                Button(1187, y + 6, 27, 25, "v", () => client.Move(id, 1), ResearchConsole.Cyan, false, client.CanMove(id, 1));
                Button(1218, y + 6, 27, 25, "X", () => AskCancel(id), ResearchConsole.Amber, false, !client.Busy);
                string badge = ResearchText.BoostBadge(active, job.SkillId, index == 0 && time.Training);
                if (badge != null) Box(949, y + 39, 153, 22, ResearchConsole.ControlFill(ResearchConsole.OnlineBoost, true));
                Label(955, y + 42, 145, badge ?? (time.AwaitingServer ? "Syncing" : time.Training ? "Training" : time.Paused ? "Paused" : "Queued"),
                    ResearchConsole.QueueStatusColor(badge != null, time), .59f);
                Label(1109, y + 42, 132, time.AwaitingServer ? "" : ResearchText.Duration(time.RemainingSeconds) + (time.Training ? " left" : " to train"),
                    time.Training ? accent : ResearchConsole.Text, .59f);
                Label(950, y + 72, 295, time.AwaitingServer ? "Awaiting server confirmation" : "Finishes " + time.FinishUtc.ToLocalTime().ToString("MMM d, HH:mm:ss"), ResearchConsole.Muted, .56f);
                if (headAction && i == 0 && time.Training)
                    Button(950, y + 94, 292, 25, ResearchText.FinishButton(active.BuyoutCredits), () => client.RequestBuyout(id), ResearchConsole.Cyan, false, !client.Busy);
            }
            Button(943, 727, 32, 30, "<", () => queuePage--, ResearchConsole.Cyan, false, queuePage > 0);
            Label(985, 736, 214, (queuePage + 1) + " / " + Math.Max(1, (client.Queue.Count + 4) / 5), ResearchConsole.Muted, .6f);
            Button(1218, 727, 32, 30, ">", () => queuePage++, ResearchConsole.Cyan, false, (queuePage + 1) * 5 < client.Queue.Count);
        }

        private void DrawOptions()
        {
            Label(25, 692, 180, "DISPLAY", ResearchConsole.Muted, .61f);
            Label(25, 716, 100, "Text " + (int)(settings.TextScale * 100) + "%", ResearchConsole.Text, .62f);
            Button(131, 708, 32, 28, "-", () => { settings.TextScale = Math.Max(.8f, settings.TextScale - .05f); SaveDisplay(); Refresh(); }, ResearchConsole.Muted);
            Button(172, 708, 32, 28, "+", () => { settings.TextScale = Math.Min(1.2f, settings.TextScale + .05f); SaveDisplay(); Refresh(); }, ResearchConsole.Muted);
            Label(25, 752, 100, "Window", ResearchConsole.Text, .62f);
            Button(131, 744, 32, 28, "-", () => ResizeSetting(-54), ResearchConsole.Muted);
            Button(172, 744, 32, 28, "+", () => ResizeSetting(54), ResearchConsole.Muted);
            Button(25, 786, 180, 29, "? Research guide", () => ShowText("Research guide",
                (client.HighestTier > 0 || client.HasQuantum ? ResearchHelp.Text : ResearchHelp.Standard).Split('\n').ToList()), ResearchConsole.Cyan);
        }
        private void ResizeSetting(float adjustment)
        {
            settings.WindowWidth = Math.Max(840, Math.Min(1600, settings.WindowWidth + adjustment));
            settings.WindowHeight = Math.Max(560, Math.Min(1000, settings.WindowWidth * 710 / 1080)); SaveDisplay(); Layout();
        }
        private void SaveDisplay() { settings.Validate(); saveAt = DateTime.UtcNow.AddMilliseconds(600); }

        private void Inspect(ResearchItem item)
        {
            ShowText(item.Name, ResearchConsole.IsCertification(item) ? ResearchConsole.Requirements(item, client.Items, client.Completed) : ResearchConsole.Members(item));
        }
        private void ShowText(string title, List<string> lines)
        {
            modal = true; inspectorTitle = title; inspector.Clear();
            foreach (string line in lines)
            {
                string rest = line ?? "";
                while (rest.Length > 0)
                {
                    float width = MyScreenSpace.PixelSizeToNormalized(new Vector2(830 * scale, 0)).X;
                    int count = MyScreenSpaceText.GetCharsThatFit("Blue", measure.Clear().Append(rest), Font(.7f), width);
                    count = Math.Max(1, Math.Min(rest.Length, count));
                    if (count < rest.Length)
                    {
                        int space = rest.LastIndexOf(' ', count - 1, count);
                        if (space > count / 2) count = space;
                    }
                    inspector.Add(rest.Substring(0, count)); rest = rest.Substring(count).TrimStart();
                }
                if (string.IsNullOrEmpty(line)) inspector.Add("");
            }
            inspectorPage = 0; cancelId = null; buyoutOffer = null;
            menuValues = null; menuSelect = null;
        }
        private void AskCancel(string id)
        {
            cancelState = client.StateVersion;
            ShowText("Cancel research?", new List<string> { "Payment and earned research time stay saved.",
                "You can resume from Purchased without paying again.",
                Math.Max(0, client.AffectedByCancellation(id).Count - 1) + " dependent items will also pause." });
            cancelId = id;
        }
        private List<string> menuValues;
        private Action<int> menuSelect;
        private void VariantMenu() { ShowMenu("Variants", new[] { "Standard", "Quantum", "All variants" }, i => { variant = i; page = 0; Refresh(); }); }
        private void SortMenu() { ShowMenu("Sort research", ResearchConsole.SortNames, i => { sort = i; page = 0; Refresh(); }); }
        private void ShowMenu(string title, string[] values, Action<int> action)
        {
            ShowText(title, new List<string>()); menuValues = values.ToList(); menuSelect = action;
        }
        private void DrawInspector()
        {
            hits.Clear();
            Box(0, 42, 1280, 778, new Color(10, 15, 18, 245));
            if (buyoutOffer != null) { DrawBuyoutConfirmation(); return; }
            Box(185, 128, 910, 570, ResearchConsole.Surface);
            Box(185, 128, 910, 2, ResearchConsole.Cyan);
            Label(212, 151, 845, inspectorTitle, ResearchConsole.Text, .95f);
            if (menuValues != null)
            {
                for (int i = 0; i < menuValues.Count; i++)
                {
                    int value = i;
                    Button(215, 208 + i * 44, 848, 38, menuValues[i], () => { var action = menuSelect; CloseInspector(); action(value); },
                        inspectorTitle == "Variants" ? ResearchConsole.VariantColor(i) : ResearchConsole.SortColor(i));
                }
            }
            else
            {
                using (MyScreenSpace.UsingScissorRectanglePixels(PixelRect(210, 199, 856, 419)))
                    for (int i = 0; i < 15; i++)
                    {
                        int index = inspectorPage * 15 + i;
                        if (index >= inspector.Count) break;
                        Label(218, 208 + i * 26, 836, inspector[index], ResearchConsole.Text, .7f);
                    }
                if (inspector.Count > 15)
                {
                    Button(215, 625, 34, 30, "<", () => inspectorPage--, ResearchConsole.Cyan, false, inspectorPage > 0);
                    Label(267, 632, 686, (inspectorPage + 1) + " / " + ((inspector.Count + 14) / 15), ResearchConsole.Muted, .64f);
                    Button(1030, 625, 34, 30, ">", () => inspectorPage++, ResearchConsole.Cyan, false, (inspectorPage + 1) * 15 < inspector.Count);
                }
            }
            if (cancelId != null)
                Button(215, 659, 410, 30, "Cancel and keep progress", () => { client.Cancel(cancelId, cancelState); CloseInspector(); }, ResearchConsole.Amber, false, !client.Busy);
            Button(cancelId == null ? 435 : 650, 659, 410, 30, cancelId == null ? "Close" : "Keep queued", CloseInspector, ResearchConsole.Cyan);
        }
        private void ShowBuyout(ResearchBuyoutOffer offer)
        {
            if (!IsOpen || modal) return;
            modal = true; buyoutOffer = offer; searchFocus = false;
        }

        private void DrawBuyoutConfirmation()
        {
            var offer = buyoutOffer;
            ResearchItem item;
            string name = client.Items.TryGetValue(offer.SkillId, out item) ? item.Name : "Active technology";
            bool current = client.Queue.Count > 0 && ResearchText.ValidOffer(offer, client.Queue[0].SkillId, client.ServerNow);
            Box(320, 285, 640, 224, ResearchConsole.Surface);
            Box(320, 285, 640, 2, ResearchConsole.Cyan);
            Label(346, 308, 588, "Confirm Finish Now", ResearchConsole.Text, .95f);
            Label(346, 356, 588, name, ResearchConsole.Text, .82f);
            Label(346, 395, 588, !current ? "Quote expired or active research changed." :
                client.Credits < offer.Credits ? "Insufficient balance | Quote: " + offer.Credits.ToString("N0") + " SC" :
                "Maximum charge: " + offer.Credits.ToString("N0") + " SC", ResearchConsole.Amber, .72f);
            Button(346, 455, 278, 32, "Keep training", CloseInspector, ResearchConsole.Muted);
            Button(654, 455, 280, 32, "Confirm Finish Now", () => { client.ConfirmBuyout(offer); CloseInspector(); },
                ResearchConsole.Cyan, false, client.CanConfirmBuyout(offer));
        }

        private void CloseInspector() { modal = false; cancelId = null; buyoutOffer = null; menuValues = null; menuSelect = null; }

        private bool CanShowToolbarLauncher(IMyGui gui, bool toolbarOpen)
        {
            return toolbarOpen && !IsOpen && gui.IsCursorVisible && !gui.ChatEntryVisible &&
                gui.GetCurrentScreen == MyTerminalPageEnum.None;
        }

        internal bool PollToolbarLauncher(IMyGui gui, bool toolbarOpen)
        {
            Vector2 cursor;
            var input = MyAPIGateway.Input;
            if (!CanShowToolbarLauncher(gui, toolbarOpen) || input == null || !MyScreenSpace.TryGetCursorPosition(out cursor))
                return UpdateToolbarLauncherClick(false, false, false);
            return UpdateToolbarLauncherClick(ModResearchLayout.IsToolbarLauncherHit(cursor),
                input.IsNewLeftMousePressed(), input.IsNewLeftMouseReleased());
        }

        internal bool UpdateToolbarLauncherClick(bool over, bool pressed, bool released)
        {
            if (!over) { launcherArmed = false; return false; }
            if (pressed) launcherArmed = true;
            if (!released) return false;
            bool clicked = launcherArmed;
            launcherArmed = false;
            return clicked;
        }

        private void DrawToolbarLauncher(IMyGui gui)
        {
            Vector2 cursor;
            if (!CanShowToolbarLauncher(gui, true) || !MyScreenSpace.TryGetCursorPosition(out cursor)) return;
            bool hovered = ModResearchLayout.IsToolbarLauncherHit(cursor);
            var button = ModResearchLayout.ToolbarLauncher;
            var accent = hovered ? ResearchConsole.Mint : ResearchConsole.Cyan;
            const MyScreenSpaceLayer layer = MyScreenSpaceLayer.AboveEverything;
            MyScreenSpaceSprite.Draw(Solid, new Vector2(button.X, button.Y), new Vector2(button.Width, button.Height),
                ResearchConsole.ControlFill(accent, hovered && launcherArmed, hovered), layer: layer);
            MyScreenSpaceSprite.Draw(Solid, new Vector2(button.X, button.Y + button.Height - .001f),
                new Vector2(button.Width, .001f), accent, layer: layer);
            MyScreenSpaceText.Draw("Blue", "Open Research", button.Center, .80f, ResearchConsole.AccentText(accent, hovered),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, button.Width - .010f, layer);
        }

        public void DrawHud()
        {
            var gui = MyAPIGateway.Gui;
            if (IsOpen || gui == null || gui.ChatEntryVisible) return;
            var camera = MyAPIGateway.Session.Camera;
            if (camera == null) return;
            var viewport = camera.ViewportSize;
            if (viewport.X <= 0f || viewport.Y <= 0f) return;
            if (ResearchSession.IsToolbarScreen(gui.ActiveGamePlayScreen))
            {
                DrawToolbarLauncher(gui);
                MyScreenSpaceText.DrawPixels("Blue", ToolbarHint, new Vector2(viewport.X * .5f, viewport.Y * .04f), .72f,
                    ResearchConsole.Mint, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                    viewport.X * .8f, MyScreenSpaceLayer.AboveEverything);
                return;
            }
            if (!client.Ready || gui.IsCursorVisible) return;
            var head = client.Queue.FirstOrDefault();
            var now = client.ServerNow;
            float center, width;
            ResearchText.TrackerSlot(viewport.X, viewport.Y, out center, out width);
            ResearchItem item = null;
            if (head != null) client.Items.TryGetValue(head.SkillId, out item);
            Color timer = ResearchConsole.TrackerColor(head, item, now);
            DrawTrackerLine(ResearchText.CompactTrackerText(head, now), center, viewport.Y * ResearchText.TrackerHudY, width, .64f, timer);
            string badge = ResearchText.TrackerBadge(client.ActiveResearch, head, now);
            if (badge != null) DrawTrackerLine(badge, center, viewport.Y * ResearchText.TrackerBoostY, width, .57f, ResearchConsole.OnlineBoost);
        }

        private void DrawTrackerLine(string text, float center, float y, float width, float font, Color color)
        {
            float measured = MyScreenSpaceText.MeasurePixels("Blue", measure.Clear().Append(text), font).X;
            if (measured > width) font *= width / measured;
            var align = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            const MyScreenSpaceLayer layer = MyScreenSpaceLayer.AboveHud;
            MyScreenSpaceText.DrawPixels("Blue", text, new Vector2(center + 1f, y + 1f), font,
                ResearchConsole.HudTextShadow, align, width, layer);
            MyScreenSpaceText.DrawPixels("Blue", text, new Vector2(center, y), font,
                color, align, width, layer);
        }

        private Color Fade(Color value) { return value * alpha; }
        private float Font(float value) { return ModResearchLayout.FontScale(value, settings.TextScale, scale, nativeFontHeight); }
        private Rectangle PixelRect(float x, float y, float width, float height)
        {
            var rectangle = Rect(x, y, width, height);
            return new Rectangle((int)rectangle.X, (int)rectangle.Y, Math.Max(1, (int)rectangle.Width), Math.Max(1, (int)rectangle.Height));
        }
        private void Box(float x, float y, float width, float height, Color color)
        {
            MyScreenSpaceSprite.DrawPixels(Solid, PixelRect(x, y, width, height), null, Fade(color));
        }
        private void Label(float x, float y, float width, string value, Color color, float font)
        {
            MyScreenSpaceText.DrawPixels("Blue", value ?? "", new Vector2(bounds.X + x * scale, bounds.Y + y * scale),
                Font(font), Fade(color), MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, width * scale);
        }
        private void Button(float x, float y, float width, float height, string value, Action action, Color accent,
            bool selectedButton = false, bool enabled = true)
        {
            var rectangle = Rect(x, y, width, height);
            bool hover = enabled && !modal && Over(rectangle);
            Box(x, y, width, height, ResearchConsole.ControlFill(accent, selectedButton, hover));
            if (selectedButton) Box(x, y + height - 2, width, 2, accent);
            const float size = .67f;
            float inset = Math.Min(9f, width / 6f);
            Label(x + inset, y + Math.Max(1f, (height - ModResearchLayout.LineHeight(size, settings.TextScale)) * .5f),
                width - 2 * inset, value, enabled ? ResearchConsole.AccentText(accent, selectedButton) : ResearchConsole.Muted, size);
            hits.Add(new Hit { Bounds = rectangle, Enabled = enabled, Click = action });
        }
    }
}
