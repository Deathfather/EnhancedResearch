using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace EnhancedWeldersGrinders
{
    public sealed class ConfigurationControl : UserControl
    {
        private readonly SettingsStore store;
        private readonly Action apply;
        private readonly Func<string> status;
        private readonly Dictionary<string, CheckBox> switches = new Dictionary<string, CheckBox>();
        private readonly Dictionary<string, TextBox> numbers = new Dictionary<string, TextBox>();
        private readonly TextBlock message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };

        public ConfigurationControl(SettingsStore store, Action apply, Func<string> status)
        {
            this.store = store; this.apply = apply; this.status = status;
            var root = new StackPanel { Margin = new Thickness(16), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
            root.Children.Add(new TextBlock { Text = "Space Engineers [Enhanced] - Welders & Grinders", FontSize = 20, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
            Section(root, "Ship tools");
            Toggle(root, "Enabled", "Enabled");
            Toggle(root, "BatchWelders", "Batch welder work");
            Toggle(root, "CoordinateWelderGroups", "Coordinate overlapping welders",
                "Automatically assign distinct targets when welders can reach the same work. No saved group is needed. Each tool keeps its native reach, detection and conveyor delivery.");
            Toggle(root, "BatchGrinders", "Batch grinder work");
            Toggle(root, "PreserveAggregateWork", "Compensate work for deferred targets (capped)");
            Number(root, "MaxTargetsPerPulse", "Maximum physical targets per pulse", "1-64");
            Number(root, "MaxBatchWorkMultiplier", "Maximum batch work multiplier", "1-64");
            Number(root, "ProjectionScanIntervalMs", "Projector scan interval (milliseconds)", "0-10,000; 0 = native cadence");
            Number(root, "MaxProjectedBlocksPerPulse", "Maximum projected blocks per pulse", "1-64");
            Section(root, "Base speed");
            Number(root, "WelderSpeedMultiplier", "Welder multiplier", "0.05-32");
            Number(root, "GrinderSpeedMultiplier", "Grinder multiplier", "0.05-32");
            Section(root, "Enhanced tiers");
            Toggle(root, "EnhancedTierScaling", "Scale recognized Enhanced tools by tier");
            Number(root, "TierSpeedMultiplier", "Speed per tier", "1-4; default 1.5");
            Section(root, "Diagnostics");
            Number(root, "DiagnosticsIntervalSeconds", "Log interval (seconds)", "0 = off; up to 3,600");
            var commands = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            var save = new Button { Content = "Save and apply", Padding = new Thickness(12, 6, 12, 6) };
            save.Click += (s, e) => { try { Save(); message.Text = "Settings saved. Apply scheduled for the server thread."; } catch (Exception error) { message.Text = error.Message; } };
            var refresh = new Button { Content = "Reload", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
            refresh.Click += (s, e) => Load();
            commands.Children.Add(save); commands.Children.Add(refresh);
            root.Children.Add(commands); root.Children.Add(message);
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Load();
        }

        private static void Section(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) });

        private void Toggle(Panel parent, string property, string label, string hint = null)
        {
            var box = new CheckBox { Content = label, Margin = new Thickness(0, 4, 0, 4), ToolTip = hint };
            switches.Add(property, box); parent.Children.Add(box);
        }

        private void Number(Panel parent, string property, string label, string hint)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            var box = new TextBox { MinWidth = 90, Padding = new Thickness(5), ToolTip = hint };
            Grid.SetColumn(box, 1); row.Children.Add(box); parent.Children.Add(row); numbers.Add(property, box);
        }

        public void Load()
        {
            try
            {
                var value = store.Load();
                foreach (var entry in switches) entry.Value.IsChecked = (bool)Property(entry.Key).GetValue(value);
                foreach (var entry in numbers) entry.Value.Text = Convert.ToString(Property(entry.Key).GetValue(value), CultureInfo.InvariantCulture);
                message.Text = status();
            }
            catch (Exception error) { message.Text = "Unable to load settings: " + error.Message; }
        }

        public void Save()
        {
            var value = store.Load();
            foreach (var entry in switches) Property(entry.Key).SetValue(value, entry.Value.IsChecked == true);
            foreach (var entry in numbers)
            {
                var property = Property(entry.Key);
                object number;
                try { number = Convert.ChangeType(entry.Value.Text, property.PropertyType, CultureInfo.InvariantCulture); }
                catch (Exception error) when (error is FormatException || error is OverflowException)
                { throw new ArgumentException("Invalid number: " + entry.Key); }
                property.SetValue(value, number);
            }
            store.Save(value);
            apply();
        }

        private static PropertyInfo Property(string name) => typeof(Settings).GetProperty(name);
    }
}
