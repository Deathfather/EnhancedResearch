using System;
using System.Collections.Generic;
using System.Text;
using EnhancedResearch.Core;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Utils;
using VRage.ModAPI;

namespace EnhancedResearch.Client
{
    internal static class ShipWelderControls
    {
        private static IMyTerminalControlCombobox mode;
        private static IMyTerminalAction toggle;
        private static readonly Dictionary<long, int> modes = new Dictionary<long, int>();
        private static readonly Dictionary<long, DateTime> requests = new Dictionary<long, DateTime>();
        private static readonly string[] labels = { "Off (normal welding)", "Next tier block", "Quantum block", "Quantum block (Speed)", "Quantum block (Hybrid)", "Quantum block (Hybrid Speed)" };

        public static void Register()
        {
            if (mode != null || MyAPIGateway.TerminalControls == null) return;
            mode = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlCombobox, IMyShipWelder>("EnhancedResearch.UpgradeMode");
            mode.Title = MyStringId.GetOrCompute("Block upgrade target");
            mode.Tooltip = MyStringId.GetOrCompute("Chooses which block variant to install using connected cargo. Welder speed follows its own tier automatically. One upgrade per target per arming.");
            mode.SupportsMultipleBlocks = false;
            mode.Visible = block => ClientPlugin.Instance?.Active == true;
            mode.Enabled = block => ClientPlugin.Instance?.Ready == true && !ClientPlugin.Instance.Busy;
            mode.ComboBoxContent = list => {
                for (int i = 0; i < labels.Length; i++) list.Add(new MyTerminalControlComboBoxItem { Key = i, Value = MyStringId.GetOrCompute(labels[i]) });
            };
            mode.Getter = block => Read(block.EntityId);
            mode.Setter = (block, value) => ClientPlugin.Instance.ConfigureWelder(block.EntityId, (int)value);
            MyAPIGateway.TerminalControls.AddControl<IMyShipWelder>(mode);
            toggle = MyAPIGateway.TerminalControls.CreateAction<IMyShipWelder>("EnhancedResearch.ToggleUpgrade");
            toggle.Name = new StringBuilder("Toggle block upgrades");
            toggle.Icon = @"Textures\GUI\Icons\Actions\Toggle.dds";
            toggle.Enabled = block => ClientPlugin.Instance?.Ready == true && ClientPlugin.Instance.Active;
            toggle.Action = block => ClientPlugin.Instance.ConfigureWelder(block.EntityId, -1);
            toggle.Writer = (block, text) => text.Append(labels[Read(block.EntityId)]);
            MyAPIGateway.TerminalControls.AddAction<IMyShipWelder>(toggle);
        }

        private static int Read(long id)
        {
            DateTime last;
            if ((!requests.TryGetValue(id, out last) || DateTime.UtcNow - last > TimeSpan.FromSeconds(5)) && ClientPlugin.Instance?.Busy == false)
            { requests[id] = DateTime.UtcNow; ClientPlugin.Instance.ConfigureWelder(id, null); }
            int value;
            return modes.TryGetValue(id, out value) ? value : 0;
        }

        public static void Accept(ResearchReply reply)
        {
            if (reply.UpgradeMode < 0 || reply.UpgradeMode >= labels.Length) return;
            modes[reply.WelderId] = reply.UpgradeMode;
            requests[reply.WelderId] = DateTime.UtcNow;
            mode?.UpdateVisual();
        }

        public static void Clear()
        {
            if (MyAPIGateway.TerminalControls != null)
            {
                if (mode != null) MyAPIGateway.TerminalControls.RemoveControl<IMyShipWelder>(mode);
                if (toggle != null) MyAPIGateway.TerminalControls.RemoveAction<IMyShipWelder>(toggle);
            }
            mode = null; toggle = null; modes.Clear(); requests.Clear();
        }
    }
}
