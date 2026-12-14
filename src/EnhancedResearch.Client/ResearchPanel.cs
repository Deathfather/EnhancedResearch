using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using Sandbox.Definitions;
using Sandbox.Game.Gui;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using VRage.Input;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal sealed class ResearchPanel : MyGuiControlParent
    {
        private const int RowsPerPage = 9;
        private readonly ResearchAccentCombobox kind;
        private readonly ResearchAccentCombobox sort;
        private readonly MyGuiControlRadioButton researchTab;
        private readonly MyGuiControlRadioButton purchasedTab;
        private readonly MyGuiControlRadioButton completedTab;
        private readonly MyGuiControlRadioButton certificationsTab;
        private readonly CertificationList certificationList;
        private readonly MyGuiControlLabel heading, domainLabel;
        private readonly MyGuiControlMultilineText certificationSummary;
        private readonly MyGuiControlTextbox search;
        private readonly MyGuiControlSearchBox searchBox;
        private readonly MyGuiControlTable table;
        private readonly MyGuiControlList navigation;
        private readonly MyGuiControlButton[] tiers = new MyGuiControlButton[5];
        private readonly MyGuiControlButton members;
        private string selectedCategory, selectedType;
        private int selectedTier = -1;
        private readonly MyGuiControlMultilineText details;
        private readonly ResearchQueuePanel queue;
        private readonly MyGuiControlLabel balance;
        private readonly MyGuiControlLabel summary;
        private readonly MyGuiControlLabel status;
        private readonly MyGuiControlButton enroll;
        private readonly HashSet<string>[] expandedViews = { new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>() };
        private string previousSearch = "";
        private bool updatingTable;
        private int revision = -1;
        private string selected;
        private DateTime nextClockUpdate;
        private bool populating;
        private readonly MyGuiScreenToolbarConfigBase screen;
        private readonly Dictionary<MyGuiControlBase, bool> infoVisibility = new Dictionary<MyGuiControlBase, bool>();
        private bool researchVisible;
        private int selectedView;
        private readonly MyGuiControlSlider textSize, windowSize;
        private readonly PanelResizeGrip resizeGrip;
        private float? pendingWindowSize;
        private bool syncingDisplay, displaySavePending;
        private readonly Dictionary<MyGuiControlBase, Vector2[]> layout = new Dictionary<MyGuiControlBase, Vector2[]>();
        private float appliedSize, appliedText;

        public ResearchPanel(MyGuiScreenToolbarConfigBase screen, MyGuiControlTabPage researchPage)
        {
            this.screen = screen;
            Position = new Vector2(-0.216f, -0.044f);
            Size = new Vector2(0.54f, 0.72f);
            heading = new MyGuiControlLabel(new Vector2(-0.255f, -0.337f), text: "TECHNOLOGY RESEARCH", textScale: 0.58f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, isAutoEllipsisEnabled: true, maxWidth: 0.51f);
            Controls.Add(heading);
            heading.ColorMask = ResearchConsole.Muted.ToVector4();
            researchTab = ViewTab(-0.192f, "Research");
            purchasedTab = ViewTab(-0.064f, "Purchased");
            completedTab = ViewTab(0.064f, "Completed");
            certificationsTab = ViewTab(0.192f, "Certifications");
            Controls.Add(researchTab); Controls.Add(purchasedTab); Controls.Add(completedTab); Controls.Add(certificationsTab);
            researchTab.Selected = true;
            sort = Combo(0.15f, -0.145f, 0.20f);
            sort.AddItem(0, "Name: A-Z"); sort.AddItem(1, "Name: Z-A");
            sort.AddItem(2, "Time: Shortest"); sort.AddItem(3, "Time: Longest");
            sort.AddItem(4, "Status: A-Z"); sort.AddItem(5, "Status: Z-A");
            sort.AddItem(6, "Type: A-Z"); sort.AddItem(7, "Type: Z-A");
            sort.SetToolTip("Sort research");
            sort.SelectItemByKey(0);
            kind = Combo(0.115f, -0.24f, 0.17f);
            kind.AddItem(0, "Standard"); kind.AddItem(1, "Quantum"); kind.AddItem(2, "All variants");
            kind.SelectItemByKey(0);
            for (int i = 0; i < tiers.Length; i++)
            {
                int tier = i - 1;
                tiers[i] = new ResearchAccentButton(new Vector2(-0.228f + i * 0.055f, -0.24f), new Vector2(0.05f, 0.037f), i == 0 ? "All" : "T" + tier, () => {
                    selectedTier = tier; selectedCategory = selectedType = null; selected = null; Populate(false);
                });
                tiers[i].SetToolTip(i == 0 ? "All tiers" : ResearchBrowser.TierName(tier));
                Controls.Add(tiers[i]);
            }
            var collapse = CreateButton(-0.245f, -0.145f, 0.019f, null, CollapseBranches);
            collapse.Icon = new MyGuiHighlightTexture { Normal = "Textures\\GUI\\Controls\\button_arrow_left.dds",
                Highlight = "Textures\\GUI\\Controls\\button_arrow_left_highlight.dds", SizePx = new Vector2(24, 24) };
            collapse.SetToolTip("Collapse all research branches");
            Controls.Add(collapse);
            var refresh = CreateButton(0.242f, -0.24f, 0.026f, null, () => ClientPlugin.Instance.Refresh());
            refresh.Icon = new MyGuiHighlightTexture { Normal = "Textures\\GUI\\Icons\\Blueprints\\Refresh.png",
                Highlight = "Textures\\GUI\\Icons\\Blueprints\\Refresh.png", SizePx = new Vector2(24, 24) };
            refresh.SetToolTip("Refresh research");
            Controls.Add(refresh);
            searchBox = new MyGuiControlSearchBox(new Vector2(0, -0.19f), new Vector2(0.51f, 0.04f));
            searchBox.Controls.OfType<MyGuiControlLabel>().Single().Text = "Search Research";
            search = searchBox.TextBox;
            search.SetToolTip("Search Research");
            Controls.Add(searchBox);
            navigation = new MyGuiControlList(new Vector2(-0.19f, 0.054f), new Vector2(0.128f, 0.346f),
                visualStyle: MyGuiControlListStyleEnum.Simple);
            Controls.Add(navigation);
            domainLabel = Label(-0.225f, -0.145f, "CATEGORIES", 0.46f);
            domainLabel.ColorMask = ResearchConsole.Muted.ToVector4();
            domainLabel.Size = new Vector2(0.095f, 0.02f); domainLabel.IsAutoEllipsisEnabled = true;
            table = new MyGuiControlTable { Position = new Vector2(0.073f, 0.054f), Size = new Vector2(0.364f, 0.346f),
                ColumnsCount = 4, VisibleRowsCount = RowsPerPage };
            table.SetCustomColumnWidths(new[] { 0.08f, 0.48f, 0.23f, 0.21f });
            table.SetColumnName(1, new StringBuilder("Research"));
            table.SetColumnName(2, new StringBuilder("Status"));
            table.SetColumnName(3, new StringBuilder("Time"));
            table.ItemSelected += (sender, args) => {
                if (args.MouseButton == VRage.Input.MyMouseButtonsEnum.Left)
                    SelectEntry(table.SelectedRow?.UserData as ResearchBrowser.Entry);
            };
            Controls.Add(table);
            certificationList = new CertificationList(id => { selected = id; ShowDetails(); certificationList.Refresh(selected, appliedText); });
            Controls.Add(certificationList);
            certificationSummary = new MyGuiControlMultilineText(new Vector2(-0.19f, 0.054f), new Vector2(0.125f, 0.346f),
                font: "White", textScale: 0.5f, drawScrollbarH: false);
            certificationSummary.Visible = false;
            Controls.Add(certificationSummary);
            summary = Label(-0.105f, -0.145f, "TECHNOLOGIES", 0.46f);
            summary.IsAutoEllipsisEnabled = true;
            summary.Size = new Vector2(0.145f, 0.02f);
            details = new MyGuiControlMultilineText(new Vector2(0.075f, 0.285f), new Vector2(0.36f, 0.07f),
                font: "White", textScale: 0.58f, drawScrollbarH: false);
            Controls.Add(details);
            enroll = CreateButton(0.18f, 0.341f, 0.15f, "Research", () => {
                if (selected != null) ClientPlugin.Instance.Enroll(selected);
            });
            Controls.Add(enroll);
            members = CreateButton(-0.015f, 0.341f, 0.17f, "View variants", () => {
                ResearchItem item;
                if (selected != null && ClientPlugin.Instance.Items.TryGetValue(selected, out item))
                    MyGuiSandbox.AddScreen(new ResearchVariantsScreen(item, ResearchConsole.IsCertification(item)));
            });
            Controls.Add(members);
            status = Label(-0.255f, 0.35f, "", 0.52f);
            status.Size = new Vector2(0.51f, 0.03f);
            status.IsAutoEllipsisEnabled = true;
            status.Position = new Vector2(-0.105f, 0.237f);
            status.Size = new Vector2(0.36f, 0.012f);
            textSize = SizeSlider(0.262f, 80, 120, ClientPlugin.Instance.Display.TextScale, "Text {0}%", "Research text size");
            windowSize = SizeSlider(0.302f, 85, 100, ClientPlugin.Instance.Display.NativeSize, "Window {0}%", "Research panel size within the native G-menu");
            textSize.ValueChanged += ignored => {
                if (syncingDisplay) return;
                ClientPlugin.Instance.Display.TextScale = textSize.Value / 100;
                displaySavePending = true;
                ApplyDisplay();
            };
            windowSize.ValueChanged += ignored => {
                if (!syncingDisplay) pendingWindowSize = WindowScale(windowSize.Value / 100);
            };
            resizeGrip = new PanelResizeGrip(() => ClientPlugin.Instance.Display.NativeSize,
                value => { ClientPlugin.Instance.Display.NativeSize = value; displaySavePending = true; ApplyDisplay(); });
            Controls.Add(resizeGrip);
            var help = CreateButton(-0.19f, 0.341f, 0.125f, "? Guide", () => MyGuiSandbox.AddScreen(
                MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.OK,
                    messageText: new StringBuilder(ResearchHelp.Text), messageCaption: new StringBuilder("Research Guide"))));
            help.SetToolTip("Research guide: tiers, queue, cancellation and shared unlocks"); Controls.Add(help);
            // Queue occupies the native right-hand information column only on the Research page.
            queue = new ResearchQueuePanel(Position + new Vector2(0.432f, -0.012f));
            // Draw one page surface before either column, never over the native tab strip.
            researchPage.Controls.Add(new ResearchWorkspace(this, queue, researchPage));
            researchPage.Controls.Add(queue);
            balance = new MyGuiControlLabel(Position + new Vector2(0.432f, 0.327f), text: "Space Credits", textScale: 0.62f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                isAutoEllipsisEnabled: true, maxWidth: 0.275f);
            researchPage.Controls.Add(balance);
            kind.ItemSelected += FilterChanged;
            sort.ItemSelected += FilterChanged;
            search.TextChanged += ignored => FilterChanged();
            researchTab.SelectedChanged += ignored => SelectView(0);
            purchasedTab.SelectedChanged += ignored => SelectView(1);
            completedTab.SelectedChanged += ignored => SelectView(2);
            certificationsTab.SelectedChanged += ignored => SelectView(3);
            foreach (var control in Controls) layout.Add(control, new[] { control.Position, control.Size });
            ApplyDisplay();
            Tick();
        }

        private void ApplyDisplay()
        {
            var settings = ClientPlugin.Instance.Display;
            settings.Validate();
            if (appliedSize == settings.NativeSize && appliedText == settings.TextScale) return;
            appliedSize = settings.NativeSize; appliedText = settings.TextScale;
            Position = new Vector2(-0.216f - 0.27f * (1 - appliedSize), -0.044f);
            Size = new Vector2(0.54f * appliedSize, 0.72f);
            foreach (var entry in layout)
            {
                // Native controls have fixed minimum heights. Narrow the panel without compressing hit rows.
                entry.Key.Position = new Vector2(entry.Value[0].X * appliedSize, entry.Value[0].Y);
                entry.Key.Size = new Vector2(entry.Value[1].X * appliedSize, entry.Value[1].Y);
            }
            resizeGrip.Position = new Vector2(Size.X / 2 - 0.005f, 0.013f);
            resizeGrip.Size = new Vector2(0.009f, 0.346f);
            syncingDisplay = true;
            textSize.Value = appliedText * 100;
            if (!pendingWindowSize.HasValue) windowSize.Value = appliedSize * 100;
            syncingDisplay = false;
            table.VisibleRowsCount = RowsPerPage;
            HarmonyLib.AccessTools.PropertySetter(typeof(MyGuiControlTable), "TextScale").Invoke(table, new object[] { 0.8f * appliedText });
            details.TextScale = 0.58f * appliedText;
            certificationSummary.TextScale = 0.5f * appliedText;
            queue.SetTextScale(appliedText);
            certificationList.Refresh(selected, appliedText);
            revision = -1;
        }

        public void Tick()
        {
            var client = ClientPlugin.Instance;
            if (client == null) return;
            ApplyDisplay();
            if (screen == null) return;
            bool visible = MenuIntegration.ResearchVisible(screen);
            if (visible)
            {
                if (!researchVisible) screen.FocusedControl = search;
                foreach (var control in MenuIntegration.NativeInfoControls(screen))
                {
                    if (!infoVisibility.ContainsKey(control)) infoVisibility[control] = control.Visible;
                    control.Visible = false;
                }
            }
            else if (researchVisible)
            {
                foreach (var saved in infoVisibility) saved.Key.Visible = saved.Value;
                infoVisibility.Clear();
            }
            researchVisible = visible;
            if (!visible) { CancelSizePreview(); return; }
            UpdateSearch();
            CommitDisplay(MyInput.Static?.IsPrimaryButtonPressed() == true);
            if (revision != client.Revision)
            {
                revision = client.Revision;
                kind.Enabled = client.Items.Values.Any(i => i.Quantum);
                Populate();
            }
            enroll.Enabled = selected != null && client.Items.ContainsKey(selected) && client.CanEnroll(client.Items[selected]);
            if (DateTime.UtcNow >= nextClockUpdate)
            {
                nextClockUpdate = DateTime.UtcNow.AddSeconds(1);
                UpdateQueue();
            }
        }

        private void FilterChanged()
        {
            if (populating) return;
            Populate(false);
        }
        private void UpdateSearch()
        {
            // Native text events are immediate; the buffer check also covers paste/clear paths.
            if ((search.Text ?? "") != previousSearch) Populate(false);
        }
        public override MyGuiControlBase HandleInput()
        {
            var handled = base.HandleInput();
            CommitDisplay(MyInput.Static?.IsPrimaryButtonPressed() == true);
            return handled;
        }
        public override void OnRemoving()
        {
            if (ClientPlugin.Instance != null) { CancelSizePreview(); CommitDisplay(false); }
            base.OnRemoving();
        }
        private void CancelSizePreview()
        {
            resizeGrip.Cancel();
            if (!pendingWindowSize.HasValue) return;
            pendingWindowSize = null;
            syncingDisplay = true;
            windowSize.Value = ClientPlugin.Instance.Display.NativeSize * 100;
            syncingDisplay = false;
        }
        private void CommitDisplay(bool pointerDown)
        {
            if (pointerDown) return;
            if (pendingWindowSize.HasValue)
            {
                ClientPlugin.Instance.Display.NativeSize = pendingWindowSize.Value;
                pendingWindowSize = null;
                displaySavePending = true;
                ApplyDisplay();
            }
            if (!displaySavePending) return;
            displaySavePending = false;
            ClientPlugin.Instance.Display.Save();
        }
        internal static float WindowScale(float value)
        {
            return (float)Math.Round(MathHelper.Clamp(value, 0.85f, 1f), 2);
        }
        private MyGuiControlSlider SizeSlider(float y, int min, int max, float scale, string label, string tooltip)
        {
            var slider = new MyGuiControlSlider(new Vector2(-0.205f, y), min, max, 0.10f, scale * 100,
                labelText: label, labelDecimalPlaces: 0, labelScale: 0.36f, labelSpaceWidth: 0.045f,
                toolTip: tooltip, intValue: true, showLabel: true);
            slider.DebugScale = 0.65f;
            slider.Size = new Vector2(0.10f, 0.03f);
            Controls.Add(slider);
            return slider;
        }

        private sealed class PanelResizeGrip : MyGuiControlBase
        {
            private readonly Func<float> scale;
            private readonly Action<float> resize;
            private bool dragging;
            private float startX, startScale;
            public PanelResizeGrip(Func<float> scale, Action<float> resize)
                : base(size: new Vector2(0.009f, 0.346f), toolTip: "Resize research panel")
            {
                this.scale = scale; this.resize = resize;
                CanPlaySoundOnMouseOver = false;
            }
            public override MyGuiControlBase HandleInput()
            {
                base.HandleInput();
                if (!dragging && IsMouseOver && MyInput.Static.IsNewPrimaryButtonPressed())
                {
                    dragging = true; startX = MyGuiManager.MouseCursorPosition.X; startScale = scale();
                }
                if (!dragging) return null;
                resize(WindowScale(startScale + (MyGuiManager.MouseCursorPosition.X - startX) / 0.54f));
                if (!MyInput.Static.IsPrimaryButtonPressed()) dragging = false;
                return this;
            }
            public override MyGuiControlBase GetExclusiveInputHandler() { return dragging ? this : null; }
            public void Cancel() { dragging = false; }
            public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
            {
                base.Draw(transitionAlpha, backgroundTransitionAlpha);
                Color color = new Color(151, 231, 211) * (IsMouseOver || dragging ? transitionAlpha : transitionAlpha * 0.35f);
                var center = GetPositionAbsoluteCenter();
                MyGuiManager.DrawSpriteBatch("Textures\\GUI\\Blank.dds", center, new Vector2(0.001f, Size.Y), color,
                    MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
                if (!IsMouseOver && !dragging) return;
                var cursor = MyGuiManager.MouseCursorPosition + new Vector2(0.015f, 0.018f);
                MyGuiManager.DrawSpriteBatch("Textures\\GUI\\Controls\\button_arrow_left.dds", cursor - new Vector2(0.004f, 0),
                    new Vector2(0.008f, 0.014f), color, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
                MyGuiManager.DrawSpriteBatch("Textures\\GUI\\Controls\\button_arrow_right.dds", cursor + new Vector2(0.004f, 0),
                    new Vector2(0.008f, 0.014f), color, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
            }
        }
        private void Populate(bool preserveScroll = true)
        {
            var client = ClientPlugin.Instance;
            if (client == null) return;
            balance.Text = client.Credits.ToString("N0") + " SC";
            balance.SetToolTip(balance.Text);
            status.Text = client.Message;
            status.SetToolTip(client.Message);
            bool certificates = selectedView == 3;
            heading.Text = ResearchConsole.Rank(client.Items.Values, client.Completed);
            int rank = client.Items.Values.Where(i => ResearchConsole.IsCertification(i) && client.Completed.Contains(i.Id)).Select(i => i.Tier).DefaultIfEmpty(0).Max();
            heading.ColorMask = ResearchConsole.TierColor(rank).ToVector4();
            certificationsTab.Enabled = client.Items.Values.Any(ResearchConsole.IsCertification);
            certificationsTab.SetToolTip(certificationsTab.Enabled ? "Engineering certifications and earned awards" : "Engineering certifications are not enabled on this server");
            table.Visible = navigation.Visible = searchBox.Visible = sort.Visible = kind.Visible = !certificates;
            certificationList.Visible = certificationSummary.Visible = certificates;
            domainLabel.Text = certificates ? "ENGINEERING" : "CATEGORIES";
            domainLabel.ColorMask = (certificates ? ResearchConsole.Gold : ResearchConsole.Muted).ToVector4();
            kind.SetAccent(ResearchConsole.VariantColor(kind.GetSelectedKey()));
            sort.SetAccent(ResearchConsole.SortColor(sort.GetSelectedKey()));
            foreach (var tierButton in tiers) tierButton.Visible = !certificates;
            string needle = search.Text ?? "";
            if (needle != previousSearch) selectedCategory = selectedType = null;
            var queued = new HashSet<string>(client.Queue.Select(j => j.SkillId), StringComparer.Ordinal);
            var filtered = FilterView(client.Items.Values, client.Completed, queued, client.Suspended, selectedView).Where(i =>
                (certificates || selectedTier < 0 || i.Tier == selectedTier) &&
                (certificates || kind.GetSelectedKey() == 2 || i.Quantum == (kind.GetSelectedKey() == 1)) &&
                (certificates || ResearchBrowser.Matches(i, needle))).ToList();
            PopulateNavigation(filtered);
            for (int i = 0; i < tiers.Length; i++)
            {
                ((ResearchAccentButton)tiers[i]).SetAccent(ResearchConsole.TierColor(i - 1), selectedTier == i - 1);
                tiers[i].Enabled = i == 0 || client.Items.Values.Any(item => item.Tier == i - 1);
            }
            Func<ResearchItem, string> getStatus = item => ItemStatus(item, client.Completed, queued, client.Suspended);
            var rows = SortItems(filtered.Where(i => certificates || ResearchConsole.InCategory(i, selectedCategory, selectedType)), sort.GetSelectedKey(), getStatus).ToList();
            if (selected != null && !rows.Any(i => i.Id == selected)) selected = null;
            previousSearch = needle;
            var entries = rows.Select(i => new ResearchBrowser.Entry { Item = i, Key = i.Id, Name = i.Name }).ToList();
            float scroll = preserveScroll ? table.ScrollBar.Value : 0;
            updatingTable = true;
            table.Clear();
            foreach (var entry in entries)
            {
                var item = entry.Item;
                string state = getStatus(item);
                var row = new MyGuiControlTable.Row(entry);
                MyGuiHighlightTexture? icon = null;
                MyCubeBlockDefinition definition;
                MyDefinitionId definitionId;
                if (MyDefinitionManager.Static != null && MyDefinitionId.TryParse(item.Blocks.FirstOrDefault()?.Id ?? item.Id, out definitionId) &&
                    MyDefinitionManager.Static.TryGetCubeBlockDefinition(definitionId, out definition) && definition.Icons?.Length > 0)
                    icon = new MyGuiHighlightTexture { Normal = definition.Icons[0], Highlight = definition.Icons[0], SizePx = new Vector2(64) };
                string tooltip = item.Name;
                row.AddCell(new MyGuiControlTable.Cell("", toolTip: tooltip, icon: icon,
                    iconOriginAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER));
                // Keep the icon outside the text cell: Keen does not subtract icon width when fitting text.
                var nameCell = FittedCell(item.Name, tooltip);
                nameCell.Margin.Left = 0.008f;
                row.AddCell(nameCell);
                var stateCell = FittedCell(state, state);
                stateCell.TextColor = ResearchConsole.StateColor(state);
                row.AddCell(stateCell);
                row.AddCell(FittedCell(Duration(item.Seconds), Duration(item.Seconds)));
                table.Add(row);
                if (selected == item.Id) table.SelectedRow = row;
            }
            table.ScrollBar.Value = scroll;
            updatingTable = false;
            summary.Text = certificates ? "ENGINEERING CLEARANCE" : rows.Count == 0 ? "No matches" : ResearchText.TechnologyCount(rows.Count);
            certificationSummary.Clear();
            certificationSummary.AppendText(ResearchConsole.Rank(client.Items.Values, client.Completed) + "\n\n" + client.Certifications.Count +
                " / " + client.Items.Values.Count(ResearchConsole.IsCertification) + " certifications earned\n\nT1  Enhanced\nT2  Proficient\nT3  Elite");
            certificationList.Refresh(selected, appliedText);
            ShowDetails(); UpdateQueue();
        }

        private void PopulateNavigation(List<ResearchItem> data)
        {
            float scroll = navigation.GetScrollBar().Value;
            var controls = new List<MyGuiControlBase>();
            var all = new ResearchAccentButton(Vector2.Zero, new Vector2(0.112f, 0.03f), "All technologies", () => {
                selectedCategory = selectedType = null; selected = null; Populate(false);
            });
            all.Size = new Vector2(0.112f, 0.03f);
            all.TextScale = 0.48f;
            all.CategoryEdge = true;
            all.SetAccent(ResearchConsole.Cyan, selectedCategory == null);
            controls.Add(all);
            foreach (var entry in ResearchConsole.Navigation(data, expandedViews[selectedView]))
            {
                var button = new ResearchAccentButton(Vector2.Zero, new Vector2(0.112f, 0.03f), null, () => {
                    selectedCategory = entry.Category; selectedType = entry.Type; selected = null;
                    if (entry.Depth == 0 && !expandedViews[selectedView].Remove(entry.Key)) expandedViews[selectedView].Add(entry.Key);
                    Populate(false);
                });
                button.Size = new Vector2(0.112f, 0.03f);
                button.UserData = entry;
                button.SetToolTip(entry.Name + " | " + ResearchText.TechnologyCount(entry.Count));
                button.Text = (entry.Depth > 0 ? "   " : entry.HasChildren ? entry.Expanded ? "- " : "+ " : "") + entry.Name;
                button.TextScale = 0.48f * (ClientPlugin.Instance?.Display.TextScale ?? 1);
                button.CategoryEdge = true;
                button.SetAccent(ResearchConsole.CategoryColor(entry.Category), selectedCategory == entry.Category && selectedType == entry.Type);
                controls.Add(button);
            }
            navigation.InitControls(controls);
            navigation.GetScrollBar().Value = scroll;
            var selectedButton = controls.OfType<MyGuiControlButton>().FirstOrDefault(b => {
                var entry = b.UserData as ResearchConsole.NavigationEntry;
                return entry != null && entry.Category == selectedCategory && entry.Type == selectedType;
            });
            if (selectedButton != null)
            {
                if (selectedButton.Rectangle.Bottom > navigation.Rectangle.Bottom)
                    navigation.GetScrollBar().Value += selectedButton.Rectangle.Bottom - navigation.Rectangle.Bottom + 0.005f;
                else if (selectedButton.Rectangle.Y < navigation.Rectangle.Y)
                    navigation.GetScrollBar().Value -= navigation.Rectangle.Y - selectedButton.Rectangle.Y + 0.005f;
            }
        }

        private void SelectEntry(ResearchBrowser.Entry entry)
        {
            if (updatingTable || entry == null) return;
            if (entry.Item != null) { selected = entry.Item.Id; ShowDetails(); return; }
        }

        private void CollapseBranches()
        {
            expandedViews[selectedView].Clear();
            selectedCategory = selectedType = selected = null;
            Populate(false);
        }

        private static IEnumerable<ResearchItem> FilterView(IEnumerable<ResearchItem> items, ISet<string> completed,
            ISet<string> queued, IDictionary<string, ResearchJob> saved, int view)
        {
            return items.Where(i => ResearchConsole.IsCertification(i) ? view == 3 : view != 3 && (view == 2 ? completed.Contains(i.Id) : !completed.Contains(i.Id) &&
                ((queued.Contains(i.Id) || saved.ContainsKey(i.Id)) == (view == 1))));
        }

        private static string ItemStatus(ResearchItem item, ISet<string> completed, ISet<string> queued,
            IDictionary<string, ResearchJob> suspended)
        {
            return completed.Contains(item.Id) ? "Complete" : queued.Contains(item.Id) ? "Queued" :
                suspended.ContainsKey(item.Id) ? "Saved" :
                item.Prerequisites.All(completed.Contains) ? "Available" : "Locked";
        }

        private static IOrderedEnumerable<ResearchItem> SortItems(IEnumerable<ResearchItem> items, long mode,
            Func<ResearchItem, string> getStatus)
        {
            return ResearchConsole.Sort(items, mode, getStatus);
        }

        private static MyGuiControlTable.Cell FittedCell(string text, string tooltip)
        {
            return new MyGuiControlTable.Cell(text, toolTip: tooltip) {
                IsAutoScaleEnabled = true, MinTextScale = 0.6f * (ClientPlugin.Instance?.Display.TextScale ?? 1f),
                Margin = new Thickness { Right = 0.005f } };
        }

        private void ShowDetails()
        {
            var client = ClientPlugin.Instance;
            ResearchItem item;
            status.Text = client.Message;
            details.Clear();
            enroll.Visible = !completedTab.Selected;
            members.Visible = selected != null;
            enroll.Text = "Research";
            if (selected == null || !client.Items.TryGetValue(selected, out item))
            {
                members.Visible = false; enroll.Enabled = false; details.AppendText("Select a technology"); return;
            }
            ResearchJob saved;
            if (ResearchConsole.IsCertification(item))
            {
                details.AppendText(item.Name + "\n" + ResearchConsole.CertificateProgress(item, client.Items, client.Completed) + "\n" +
                    ResearchConsole.CertificateFooter(item, client.Queue, client.Certifications, client.ServerNow, Duration));
                members.Text = "Requirements";
                enroll.Text = client.Suspended.ContainsKey(item.Id) ? "Resume" : "Certify";
                enroll.Visible = !client.Completed.Contains(item.Id);
                enroll.Enabled = client.CanEnroll(item);
                return;
            }
            if (client.Completed.Contains(item.Id))
                details.AppendText(item.Name + "\nResearch complete");
            else if (client.Suspended.TryGetValue(item.Id, out saved))
            {
                enroll.Text = "Resume";
                details.AppendText(item.Name + "\nAlready paid  |  " + Duration(saved.DurationSeconds - saved.ProgressSeconds) + " remaining" +
                    "\n" + Duration(saved.ProgressSeconds) + " research time saved");
            }
            else if (client.Queue.Any(j => j.SkillId == item.Id))
            {
                enroll.Text = "Queued";
                details.AppendText(item.Name + "\nAlready paid  |  " + Duration(item.Seconds));
            }
            else details.AppendText(item.Name + "\n" + item.Credits.ToString("N0") + " SC  |  " + Duration(item.Seconds));
            details.AppendText("\n" + ResearchConsole.Prerequisites(item, client.Items, client.Completed,
                new HashSet<string>(client.Queue.Select(j => j.SkillId))));
            details.AppendText("\nUnlocks " + item.Blocks.Count + (item.Blocks.Count == 1 ? " block" : " block variants"));
            members.Text = "View " + item.Blocks.Count + " variants";
            bool paid = client.Suspended.ContainsKey(item.Id) || client.Queue.Any(j => j.SkillId == item.Id) || client.Completed.Contains(item.Id);
            if (!paid && item.Credits > client.Credits)
            {
                status.Text = "Insufficient Space Credits";
                status.ColorMask = ResearchConsole.Amber.ToVector4();
            }
            else status.ColorMask = ResearchConsole.Muted.ToVector4();
            enroll.Enabled = client.CanEnroll(item);
        }

        private void UpdateQueue()
        {
            var client = ClientPlugin.Instance;
            queue.Refresh(client.Queue, client.Items, client.ServerNow);
            if (selectedView == 3) { certificationList.Refresh(selected, appliedText); ShowDetails(); }
        }
        private static MyGuiControlRadioButton ViewTab(float x, string title)
        {
            // Native pages exclude the outer tab/search header from mouse hit testing.
            int view = title == "Purchased" ? 1 : title == "Completed" ? 2 : title == "Certifications" ? 3 : 0;
            var tab = new ResearchAccentTab(new Vector2(x, -0.29f), new Vector2(0.122f, 0.037f), title, ResearchConsole.ViewColor(view));
            return tab;
        }
        private void SelectView(int view)
        {
            selectedView = view;
            researchTab.Selected = view == 0;
            purchasedTab.Selected = view == 1;
            completedTab.Selected = view == 2;
            certificationsTab.Selected = view == 3;
            selected = null;
            selectedCategory = selectedType = null;
            // Paid and completed libraries start unfiltered and alphabetic.
            if (view != 0)
            {
                selectedTier = -1;
                populating = true;
                kind.SelectItemByKey(2); sort.SelectItemByKey(0);
                search.Text = "";
                populating = false;
            }
            previousSearch = null;
            Populate(false);
        }
        private ResearchAccentCombobox Combo(float x, float y, float width)
        {
            var control = new ResearchAccentCombobox(new Vector2(x, y), new Vector2(width, 0.04f));
            Controls.Add(control); return control;
        }
        private MyGuiControlLabel Label(float x, float y, string text, float scale)
        {
            var control = new MyGuiControlLabel(new Vector2(x, y), text: text, textScale: scale,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            Controls.Add(control); return control;
        }
        private static MyGuiControlButton CreateButton(float x, float y, float width, string text, Action action,
            MyGuiControlButtonStyleEnum style = MyGuiControlButtonStyleEnum.Rectangular)
        {
            // Default has a fixed texture width; native arrows and Rectangular respect compact layouts.
            return new MyGuiControlButton(new Vector2(x, y), visualStyle: style, size: new Vector2(width, 0.037f),
                text: text == null ? null : new StringBuilder(text), textScale: 0.6f, onButtonClick: ignored => action(),
                isAutoscaleEnabled: true, isEllipsisEnabled: true);
        }
        internal static string Duration(double seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return time.TotalDays >= 1 ? (int)time.TotalDays + "d " + time.Hours + "h" :
                time.TotalHours >= 1 ? (int)time.TotalHours + "h " + time.Minutes + "m" :
                time.TotalMinutes >= 1 ? (int)time.TotalMinutes + "m " + time.Seconds + "s" : time.Seconds + "s";
        }
        public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
        {
            var center = GetPositionAbsoluteCenter();
            Paint(center + new Vector2(-0.19f * appliedSize, 0.035f), new Vector2(0.137f * appliedSize, 0.39f), ResearchConsole.Surface * transitionAlpha);
            Paint(center + new Vector2(0.073f * appliedSize, 0.054f), new Vector2(0.366f * appliedSize, 0.347f), ResearchConsole.Surface * transitionAlpha);
            Paint(center + new Vector2(0.073f * appliedSize, -0.166f), new Vector2(0.366f * appliedSize, 0.0014f), ResearchConsole.Cyan * transitionAlpha);
            Paint(center + new Vector2(-0.119f * appliedSize, 0.077f), new Vector2(0.0007f, 0.49f), ResearchConsole.Line * transitionAlpha);
            Paint(center + new Vector2(0, -0.267f), new Vector2(0.51f * appliedSize, 0.001f), ResearchConsole.Line * transitionAlpha);
            base.Draw(transitionAlpha, backgroundTransitionAlpha);
        }
        internal static void Paint(Vector2 center, Vector2 size, Color color)
        {
            MyGuiManager.DrawSpriteBatch("Textures\\GUI\\Blank.dds", center, size, color,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        }
    }
}
