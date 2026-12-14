using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace EnhancedResearch.Torch
{
    internal sealed class ConfigurationControl : UserControl
    {
        private readonly ServerSettingsStore store;
        private readonly TabControl tabs = new TabControl();
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly Button save = new Button { Content = "Save settings", MinWidth = 110, Padding = new Thickness(12, 5, 12, 5) };
        private readonly List<TextBox> numbers = new List<TextBox>();
        private ServerSettings draft;
        private TextBox freeBlocks;
        private TextBox enhancedSources;
        private DataGrid overrides;
        private ObservableCollection<BaselineOverride> overrideRows;

        public ConfigurationControl(ServerSettingsStore store)
        {
            this.store = store;
            var root = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
            var heading = new TextBlock { Text = "Space Engineers [Enhanced] - Research", FontSize = 18, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
            var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(save);
            var reload = new Button { Content = "Reload", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5) };
            actions.Children.Add(reload); footer.Children.Add(actions); footer.Children.Add(status);
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            root.Children.Add(tabs); Content = root;
            save.Click += (sender, args) => Save();
            reload.Click += (sender, args) => {
                if (MessageBox.Show("Discard unsaved changes and reload the settings file?", "Space Engineers [Enhanced] - Research",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) Load();
            };
            Load();
        }

        private void Load()
        {
            try
            {
                draft = store.Load();
                tabs.Items.Clear(); numbers.Clear();
                var timing = Section("Vanilla & Other Mods");
                Note(timing, "Works without Enhanced. These base values price researched blocks using construction time and components. Unrelated mods get standalone research.");
                Heading(timing, "Research time");
                var grouping = new CheckBox { Content = "Shared unlocks using research groups (restart required)", Margin = new Thickness(0, 6, 0, 12) };
                grouping.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "SharedResearchGroups"));
                timing.Children.Add(grouping);
                var armorFree = new CheckBox { Content = new TextBlock { Text = "Exempt vanilla armor and matching variants (legacy catalog policy)",
                    TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 6, 0, 6) };
                armorFree.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "ExemptArmor"));
                timing.Children.Add(armorFree);
                var vanillaArmor = new CheckBox { Content = "Keep exact vanilla light and heavy armor free",
                    Margin = new Thickness(0, 6, 0, 6) };
                vanillaArmor.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "FreeVanillaArmor"));
                timing.Children.Add(vanillaArmor);
                var starterInfrastructure = new CheckBox { Content = "Keep basic infrastructure free at the start",
                    Margin = new Thickness(0, 6, 0, 6), ToolTip = "T0 interior walls, O2 generators, landing gear, wind turbines, algae farms, food processors and solar panels." };
                starterInfrastructure.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "FreeStarterInfrastructure"));
                timing.Children.Add(starterInfrastructure);
                var tieredArmor = new CheckBox { Content = new TextBlock { Text = "Research tiered armor in Light Armor and Heavy Armor bundles",
                    TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 6, 0, 6) };
                tieredArmor.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "ResearchTieredArmor"));
                timing.Children.Add(tieredArmor);
                var vanillaFree = new CheckBox { Content = new TextBlock { Text = "Also exempt every block that vanilla leaves unlocked (optional)",
                    TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 6, 0, 12) };
                vanillaFree.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "RespectVanillaResearch"));
                timing.Children.Add(vanillaFree);
                Note(timing, "Exact vanilla armor can be exempted without removing tiered armor research. Armor uses one Light Armor and one Heavy Armor purchase per researched tier; Quantum stays separate. Legacy exemptions still apply if enabled. Bundles require shared unlocks. Restart required.");
                Number(timing, "Base research time (seconds)", draft.Timing, "BaseSeconds");
                Number(timing, "Seconds per build second", draft.Timing, "SecondsPerBuildSecond");
                Number(timing, "Seconds per material-value root", draft.Timing, "SecondsPerMaterialRoot");
                Number(timing, "Base time rounding (seconds)", draft.Timing, "BaseTimeStepSeconds");
                Number(timing, "Minimum base time (seconds)", draft.Timing, "MinimumSeconds");
                Number(timing, "Maximum base time (seconds)", draft.Timing, "MaximumSeconds");
                Number(timing, "Queue limit", draft.Timing, "QueueLimit");
                Number(timing, "Online research speed (multiplier)", draft, "OnlineResearchMultiplier");
                Number(timing, "Keep online speed after disconnect (seconds)", draft, "OfflineResearchGraceSeconds");
                Heading(timing, "Engineering certifications");
                var certifications = new CheckBox { Content = "Require full previous-tier normal research and an Engineering certification",
                    Margin = new Thickness(0, 6, 0, 6) };
                certifications.SetBinding(CheckBox.IsCheckedProperty, Bind(draft.Engineering, "Enabled"));
                timing.Children.Add(certifications);
                Note(timing, "Certifications use the same single queue and offline clock. Quantum is optional. Time starts at Engineering I; prices use a T0 baseline with the tier multiplier applied for T1-T3. Changing gates on an existing catalog requires a planned profile migration or test reset. Restart required.");
                Number(timing, "Engineering I research time (seconds)", draft.Engineering, "BaseSeconds");
                Number(timing, "Certification T0 pricing baseline (SC)", draft.Engineering, "BaseCredits");
                var pricing = timing;
                Heading(pricing, "Space Credits");
                var buyout = new CheckBox { Content = "Allow players to buy out the active technology (not certifications)", Margin = new Thickness(0, 6, 0, 6) };
                buyout.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "AllowResearchBuyout"));
                pricing.Children.Add(buyout);
                Number(pricing, "Base research price (SC)", draft.Pricing, "BaseCredits");
                Number(pricing, "Component value fraction", draft.Pricing, "ComponentValueFraction");
                Number(pricing, "SC per build second", draft.Pricing, "CreditsPerBuildSecond");
                Number(pricing, "Base price rounding (SC)", draft.Pricing, "BaseCreditStep");
                Number(timing, "Unpriced component value (SC/kg)", draft, "UnpricedComponentCreditsPerKg");
                var enhanced = Section("Enhanced");
                Note(enhanced, "Vanilla worlds use stock blocks. Other mods use standard research. Only installed Enhanced content can supply tiers and Quantum variants.");
                var integration = new CheckBox { Content = "Detect Enhanced tiers and Quantum variants", Margin = new Thickness(0, 6, 0, 12) };
                integration.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "EnableEnhancedIntegration"));
                enhanced.Children.Add(integration);
                Number(enhanced, "Time multiplier per tier", draft.Timing, "TierMultiplier");
                Number(enhanced, "Quantum time multiplier", draft.Timing, "QuantumMultiplier");
                Number(enhanced, "SC multiplier per tier", draft.Pricing, "TierMultiplier");
                Number(enhanced, "Quantum SC multiplier", draft.Pricing, "QuantumMultiplier");
                Number(enhanced, "Fallback component tier multiplier", draft, "ComponentFallbackTierMultiplier");
                Note(enhanced, "Each tier scales the matching base block. Quantum scales its same-tier normal counterpart and remains an optional terminal branch.");
                enhancedSources = new TextBox { Text = string.Join(Environment.NewLine, draft.EnhancedModSources), AcceptsReturn = true,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontFamily = new FontFamily("Consolas"), Height = 160, Margin = new Thickness(0, 8, 0, 0) };
                enhancedSources.ToolTip = "One source per line: Steam/ID, mod.io/ID or local/folder name. Only add content that follows Enhanced's naming rules.";
                enhanced.Children.Add(new Expander { Header = "Recognized Enhanced sources", Content = enhancedSources });
                var upgrades = Section("Upgrades");
                Note(upgrades, "Requires an exact supported tier chain. Vanilla and unrelated standalone blocks do not receive guessed upgrade targets.");
                var enabled = new CheckBox { Content = "Enable in-place upgrades (experimental)", Margin = new Thickness(0, 6, 0, 12) };
                enabled.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "EnableUpgrades"));
                upgrades.Children.Add(enabled);
                Number(upgrades, "Maximum upgrade distance (metres)", draft, "UpgradeDistanceMeters");
                var ship = new CheckBox { Content = "Allow ship-welder upgrade modes", Margin = new Thickness(0, 6, 0, 12) };
                ship.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "EnableShipWelderUpgrades"));
                upgrades.Children.Add(ship);
                Number(upgrades, "Minimum ship upgrade interval (seconds)", draft, "UpgradeIntervalSeconds");
                var gridCargo = new CheckBox { Content = new TextBlock { Text = "Allow same-grid cargo for handheld upgrades without conveyor ports", TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 6, 0, 12) };
                gridCargo.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "AllowGridCargoForNonConveyorBlocks"));
                upgrades.Children.Add(gridCargo);
                Note(upgrades, "Upgrade costs and refunds use accessible cargo, never the player's bag. Ship welders use their own conveyor network. Modes reset on restart; each target is upgraded once per arming. Occupied or attached blocks must be made safe first.");
                freeBlocks = new TextBox { Text = string.Join(Environment.NewLine, draft.ExemptDefinitions), AcceptsReturn = true,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontFamily = new FontFamily("Consolas"), Margin = new Thickness(8), MinHeight = 120 };
                freeBlocks.ToolTip = "Free block definition IDs, one MyObjectBuilder_Type/Subtype per line.";
                tabs.Items.Add(new TabItem { Header = "Free blocks", Content = freeBlocks });
                overrideRows = new ObservableCollection<BaselineOverride>(draft.BaselineOverrides);
                overrides = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = true, CanUserDeleteRows = true,
                    ItemsSource = overrideRows, Margin = new Thickness(8), MinHeight = 120, RowHeaderWidth = 20 };
                overrides.Columns.Add(Column("Base definition ID", "DefinitionId", 3));
                overrides.Columns.Add(Column("Seconds", "BaseSeconds", 1));
                overrides.Columns.Add(Column("SC", "BaseCredits", 1));
                overrides.ToolTip = "Vanilla/modded block or Enhanced T0 baseline. Blank values keep the algorithm. Overrides for absent blocks remain inactive.";
                tabs.Items.Add(new TabItem { Header = "Overrides", Content = overrides });
                var companion = Section("Client requirement");
                Note(companion, "Require a working Research interface. The native Pulsar plugin is accepted; the optional Workshop interface can also be allowed. Checks do not write player profiles or save the world.");
                var required = new CheckBox { Content = "Require a working Enhanced Research interface", Margin = new Thickness(0, 6, 0, 12) };
                required.SetBinding(CheckBox.IsCheckedProperty, Bind(draft.Companion, "Required"));
                companion.Children.Add(required);
                var workshop = new CheckBox { Content = "Allow Workshop Research UI without Pulsar", Margin = new Thickness(0, 6, 0, 12) };
                workshop.SetBinding(CheckBox.IsCheckedProperty, Bind(draft.Companion, "AllowWorkshopUi"));
                companion.Children.Add(workshop);
                var autoLoad = new CheckBox { Content = new TextBlock { Text = "Load missing Research and ship-tool interfaces from Steam Workshop at startup", TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 6, 0, 12) };
                autoLoad.SetBinding(CheckBox.IsCheckedProperty, Bind(draft, "AutoLoadWorkshopInterfaces"));
                companion.Children.Add(autoLoad);
                Number(companion, "Join grace (seconds)", draft.Companion, "JoinGraceSeconds");
                Number(companion, "Maximum loading wait (seconds)", draft.Companion, "LoadingTimeoutSeconds");
                Number(companion, "Lost companion timeout (seconds)", draft.Companion, "HeartbeatTimeoutSeconds");
                Text(companion, "Pulsar installation URL", draft.Companion, "PulsarUrl");
                Text(companion, "Plugin installation guide URL (optional)", draft.Companion, "PluginGuideUrl");
                Text(companion, "Support / Discord URL (optional)", draft.Companion, "SupportUrl");
                var listed = new CheckBox { Content = "Plugin is publicly listed in Pulsar", Margin = new Thickness(0, 6, 0, 12) };
                listed.SetBinding(CheckBox.IsCheckedProperty, Bind(draft.Companion, "PubliclyListed"));
                companion.Children.Add(listed);
                Note(companion, "Enable public listing only when the companion is available in Pulsar. Players can reconnect after installation. A companion response checks compatibility, not the integrity of the client.");
                save.IsEnabled = true;
                status.Text = "Changes apply after server restart. Balance or catalog changes require progression migration; purchased timers remain unchanged.";
                status.ToolTip = store.Path;
            }
            catch (Exception error)
            {
                save.IsEnabled = false;
                status.Text = "Cannot load configuration: " + error.GetBaseException().Message;
            }
        }

        internal void SaveDraft()
        {
            foreach (var input in numbers) input.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            if (!overrides.CommitEdit(DataGridEditingUnit.Cell, true) || !overrides.CommitEdit(DataGridEditingUnit.Row, true) ||
                numbers.Any(Validation.GetHasError) || HasErrors(overrides))
                throw new ArgumentException("Correct the highlighted numeric value before saving.");
            draft.ExemptDefinitions = freeBlocks.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(id => id.Trim()).Where(id => id.Length > 0).ToArray();
            draft.EnhancedModSources = enhancedSources.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(id => id.Trim()).Where(id => id.Length > 0).ToArray();
            draft.BaselineOverrides = overrideRows.ToList();
            store.Save(draft);
            status.Text = "Saved for next server restart. Existing purchases and timers were not changed. Balance/catalog changes still require progression migration.";
        }

        private void Save()
        {
            try { SaveDraft(); }
            catch (Exception error) { status.Text = "Not saved: " + error.GetBaseException().Message; }
        }

        private StackPanel Section(string name)
        {
            var content = new StackPanel { Margin = new Thickness(10) };
            tabs.Items.Add(new TabItem { Header = name, Content = new ScrollViewer {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content } });
            return content;
        }

        private static void Note(Panel panel, string text)
        {
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        }

        private static void Heading(Panel panel, string text)
        {
            panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 8) });
        }

        private void Number(Panel section, string caption, object source, string property)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            var label = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0) };
            var input = new TextBox { Padding = new Thickness(5, 3, 5, 3), VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = caption, Tag = property };
            input.SetBinding(TextBox.TextProperty, Bind(source, property));
            Grid.SetColumn(input, 1); row.Children.Add(label); row.Children.Add(input); section.Children.Add(row); numbers.Add(input);
        }

        private static Binding Bind(object source, string path)
        {
            return new Binding(path) { Source = source, Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, ValidatesOnExceptions = true };
        }

        private static void Text(Panel section, string caption, object source, string property)
        {
            section.Children.Add(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) });
            var input = new TextBox { Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(0, 0, 0, 12), ToolTip = caption };
            input.SetBinding(TextBox.TextProperty, Bind(source, property));
            section.Children.Add(input);
        }

        private static DataGridTextColumn Column(string title, string path, double width)
        {
            return new DataGridTextColumn { Header = title, Width = new DataGridLength(width, DataGridLengthUnitType.Star),
                Binding = new Binding(path) { Mode = BindingMode.TwoWay, ValidatesOnExceptions = true } };
        }

        private static bool HasErrors(DependencyObject control)
        {
            if (Validation.GetHasError(control)) return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(control); i++)
                if (HasErrors(VisualTreeHelper.GetChild(control, i))) return true;
            return false;
        }
    }
}
