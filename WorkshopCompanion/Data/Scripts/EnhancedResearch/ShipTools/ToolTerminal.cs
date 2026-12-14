using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.ModAPI;
using VRage.Utils;

namespace EnhancedResearch.ShipTools
{
    internal static class ToolTerminal
    {
        private static readonly List<IMyTerminalControl> controls = new List<IMyTerminalControl>();

        internal static void Register()
        {
            if (controls.Count != 0 || MyAPIGateway.TerminalControls == null) return;
            var terminal = MyAPIGateway.TerminalControls;
            Add(terminal.CreateControl<IMyTerminalControlSeparator, IMyShipToolBase>("EnhancedShipTools.World.Separator"));
            var label = terminal.CreateControl<IMyTerminalControlLabel, IMyShipToolBase>("EnhancedShipTools.World.Heading");
            label.Label = Text("Enhanced ship tools"); Add(label);
            var status = terminal.CreateControl<IMyTerminalControlListbox, IMyShipToolBase>("EnhancedShipTools.World.Status");
            status.Title = Text("Selection and filters"); status.Tooltip = Text("Settings apply together to every selected tool. Select up to 32 welders or up to 32 grinders.");
            status.VisibleRowsCount = 3; status.Multiselect = false; status.ListContent = Status; Add(status);
            var queue = terminal.CreateControl<IMyTerminalControlListbox, IMyShipToolBase>("EnhancedShipTools.World.Targets");
            queue.Title = Text("Targets and priorities");
            queue.Tooltip = Text("Select a target to prioritize, skip or sample its paint. A group shows a shared list; every tool keeps its own native reach and work checks.");
            queue.VisibleRowsCount = 7; queue.Multiselect = false; queue.ListContent = Targets;
            queue.ItemSelected = (block, items) =>
            {
                var session = ToolSession.Instance;
                if (session == null || !session.Selection.Contains(block.EntityId)) return;
                string key = items.Count > 0 ? items[0].UserData as string ?? "" : "";
                if (key == session.SelectedTarget) return;
                session.SelectedTarget = key;
                // Native listbox selection does not refresh other controls.
                // Only refresh the buttons, avoiding listbox re-entry.
                RefreshButtons();
            };
            Add(queue);
            Button("Earlier", "Move earlier", "Move the selected target earlier for every selected welder.", "move", -1, true, true);
            Button("Later", "Move later", "Move the selected target later for every selected welder.", "move", 1, true, true);
            Button("First", "Make first priority", "Give the selected target first priority for every selected welder.", "move", int.MinValue, true, true);
            Button("Reset", "Clear saved priorities", "Return every selected welder to its automatic rotating order.", "reset", 0, false, true);
            Button("Ignore", "Ignore selected target", "Skip this specific block for every selected tool.", "ignore", 0, true);
            Button("Allow", "Allow selected target", "Remove the selected tools' ignore rule for this block. Paint filters and native checks still apply.", "allow", 0, true);
            Button("OnlyColor", "Work only on selected color", "Allow only the selected target's paint color for every selected tool.", "color", 1, true);
            Button("ExceptColor", "Skip selected color", "Exclude the selected target's paint color for every selected tool.", "color", 2, true);
            Button("AllColors", "Work on all colors", "Clear the paint filter for every selected tool. Individually ignored targets remain ignored.", "color");
            terminal.CustomControlGetter += Observe;
        }

        private static void Add(IMyTerminalControl control)
        {
            control.SupportsMultipleBlocks = true;
            controls.Add(control);
        }

        private static void Button(string id, string title, string tooltip, string action,
            int direction = 0, bool target = false, bool welders = false)
        {
            var button = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyShipToolBase>("EnhancedShipTools.World." + id);
            button.Title = Text(title); button.Tooltip = Text(tooltip);
            button.Visible = block => !welders || block is IMyShipWelder;
            button.Enabled = block =>
            {
                var session = ToolSession.Instance;
                return session != null && session.CanEdit && session.Selection.Contains(block.EntityId) &&
                    (!welders || session.Selection.Kind == ToolKind.Welder) && (!target || session.SelectedTarget.Length > 0);
            };
            button.Action = block => ToolSession.Instance?.Collect(block, action, direction, target);
            Add(button);
        }

        private static void Observe(IMyTerminalBlock block, List<IMyTerminalControl> items)
        {
            ToolSession.Instance?.Observe(block);
            if (!(block is IMyShipWelder) && !(block is IMyShipGrinder)) return;
            // Reuse the same control instances across selected tools so native
            // multi-selection can intersect and dispatch these controls normally.
            for (int i = 0; i < controls.Count; i++) items.Add(controls[i]);
        }

        private static void Status(IMyTerminalBlock block, List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            var session = ToolSession.Instance;
            if (session == null) return;
            if (!session.Selection.Valid || session.Selection.IsPending)
            {
                items.Add(Row(session.Selection.IsPending ? "Reading selection..." : "Select up to 32 welders or 32 grinders", "Mixed tool types and larger selections cannot be changed together."));
                return;
            }
            string name = session.Selection.Ids.Count == 1 ? "1 tool selected" : session.Selection.Ids.Count + " tools selected - shared settings";
            items.Add(Row(name, "Changes apply to the whole selection. Native working reach remains unchanged."));
            if (session.Notice.Length > 0) items.Add(Row(session.Notice, session.Notice));
            else if (!session.Fresh) items.Add(Row("Waiting for server...", "The Research server plugin supplies and validates this list."));
            else if (session.Snapshot.Error.Length > 0) items.Add(Row(session.Snapshot.Error, session.Snapshot.Error));
            else
            {
                items.Add(Row("Filters: " + Empty(session.Snapshot.PolicySummary, "All colors"), session.Snapshot.PolicySummary));
                items.Add(Row(Empty(session.Snapshot.Status, "Ready"), session.Snapshot.Waiting));
            }
        }

        private static void Targets(IMyTerminalBlock block, List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selection)
        {
            var session = ToolSession.Instance;
            if (session == null) return;
            if (!session.Fresh || session.Selection.IsPending)
            {
                items.Add(Row(session.Notice.Length > 0 ? session.Notice : "Waiting for target list...",
                    session.Notice == ToolSession.NoReplyNotice ?
                    "This menu needs the matching Research server plugin. Ask the server administrator to check its installed version. The menu keeps retrying." :
                    "Select welders or grinders together to view their shared targets."));
                return;
            }
            ToolSnapshot state = session.Snapshot;
            if (state.Targets.Count == 0)
            {
                items.Add(Row("No current targets", "Targets come from native tool detection. Selection and priorities do not extend reach."));
                return;
            }
            for (int i = 0; i < state.Targets.Count; i++)
            {
                ToolTarget target = state.Targets[i];
                string name = (i + 1) + ". " + target.Name;
                if (!string.IsNullOrEmpty(target.Detail)) name += " - " + target.Detail;
                var row = new MyTerminalControlListBoxItem(Text(name), Text(target.Detail), target.Key);
                items.Add(row);
                if (target.Key == session.SelectedTarget) selection.Add(row);
            }
        }

        internal static void Refresh()
        {
            for (int i = 0; i < controls.Count; i++) controls[i].UpdateVisual();
        }

        internal static void RefreshButtons()
        {
            for (int i = 0; i < controls.Count; i++)
                if (controls[i] is IMyTerminalControlButton) controls[i].UpdateVisual();
        }

        internal static void Clear()
        {
            if (MyAPIGateway.TerminalControls != null) MyAPIGateway.TerminalControls.CustomControlGetter -= Observe;
            controls.Clear();
        }

        private static MyStringId Text(string value) => MyStringId.GetOrCompute(value ?? "");
        private static string Empty(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;
        private static MyTerminalControlListBoxItem Row(string value, string help) =>
            new MyTerminalControlListBoxItem(Text(value), Text(help), null);
    }
}
