using System;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.ModAPI;

namespace EnhancedResearch.ShipTools
{
    // UI and authenticated requests only. Torch retains all work, permissions,
    // inventory, scheduling and persistence. Nothing runs on the server here.
    [MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
    public sealed class ToolSession : MySessionComponentBase
    {
        internal static ToolSession Instance;
        internal readonly TerminalSelection Selection = new TerminalSelection();
        private readonly TerminalEdit edit = new TerminalEdit();
        internal ToolSnapshot Snapshot;
        internal string Notice = "";
        internal string SelectedTarget = "";
        internal const string NoReplyNotice = "No server reply - check the plugin version";
        private long tick, nextStatus, receivedTick, requestId, nextEdit;
        private long replyFloor = 1, acceptedReplyId, monitoringSince = -1, lastReplyTick = -1;
        private ToolSnapshot deferredReply;
        private bool registered, checkedLegacy, legacyLoaded;
        internal bool IsOpen => MyAPIGateway.Gui != null && MyAPIGateway.Gui.GetCurrentScreen == MyTerminalPageEnum.ControlPanel;
        internal bool Fresh => Snapshot != null && acceptedReplyId >= replyFloor && tick - receivedTick <= 180 &&
            TerminalSelection.Matches(Snapshot, Selection.Ids);
        internal bool CanEdit => Fresh && Snapshot.Managed && string.IsNullOrEmpty(Snapshot.Error) &&
            Selection.Valid && !Selection.IsPending && tick >= nextEdit;

        public override void UpdateBeforeSimulation()
        {
            if (MyAPIGateway.Session == null || MyAPIGateway.Multiplayer == null || MyAPIGateway.Utilities == null ||
                MyAPIGateway.Multiplayer.IsServer || MyAPIGateway.Utilities.IsDedicated) return;
            // Older servers also mount the separate terminal UI on this same channel.
            if (!checkedLegacy)
            {
                var mods = MyAPIGateway.Session.Mods;
                if (mods == null) return;
                foreach (var mod in mods)
                    if (mod.PublishedFileId == 3820977263UL)
                    {
                        legacyLoaded = true;
                        break;
                    }
                checkedLegacy = true;
            }
            if (legacyLoaded || (!registered && MyAPIGateway.TerminalControls == null)) return;
            tick++;
            if (!registered)
            {
                Instance = this;
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ToolProtocol.Channel, Receive);
                ToolTerminal.Register(); registered = true;
            }
            if (!IsOpen)
            {
                Selection.Clear(); edit.Clear(); Snapshot = null; Notice = SelectedTarget = "";
                ResetReplyEpoch(); nextStatus = tick;
                return;
            }
            if (tick == nextEdit) ToolTerminal.RefreshButtons();
            if (Selection.Commit(tick))
            {
                Snapshot = null; SelectedTarget = ""; Notice = ""; edit.Clear(); nextStatus = tick;
                ResetReplyEpoch();
                ToolTerminal.Refresh();
            }
            if (!Selection.IsPending && deferredReply != null)
            {
                ToolSnapshot deferred = deferredReply; deferredReply = null;
                Apply(deferred);
            }
            if (edit.Ready(tick))
            {
                ToolRequest request = !Selection.IsPending && Fresh ? edit.Take(Selection.Ids, Snapshot.Revision) : null;
                edit.Clear();
                if (request != null)
                {
                    Send(request); nextEdit = tick + 12; nextStatus = tick + 60;
                    ToolTerminal.RefreshButtons();
                }
                else { Notice = "Selection changed. Refresh the group and try again."; nextStatus = tick; ToolTerminal.Refresh(); }
            }
            if (Selection.Valid && !Selection.IsPending && tick >= nextStatus)
            {
                var request = new ToolRequest { ToolId = Selection.Ids[0], Action = "status" };
                if (Selection.Ids.Count > 1) request.ToolIds.AddRange(Selection.Ids);
                Send(request); nextStatus = tick + 60;
            }
            if (Selection.Valid && !Fresh && monitoringSince >= 0 &&
                tick - Math.Max(monitoringSince, lastReplyTick) >= 300 && Notice != NoReplyNotice)
            {
                Notice = NoReplyNotice;
                ToolTerminal.Refresh();
            }
        }

        internal void Observe(IMyTerminalBlock block)
        {
            // Native terminal construction can enumerate the first selection
            // before the GUI's current-page property has caught up. Observing
            // is harmless; Update discards it unless the control panel is open.
            if (block == null) return;
            Selection.Observe(block.EntityId, block is IMyShipWelder ? ToolKind.Welder :
                block is IMyShipGrinder ? ToolKind.Grinder : ToolKind.Other, tick);
        }

        internal void Collect(IMyTerminalBlock block, string action, int direction = 0, bool needsTarget = false)
        {
            if (!CanEdit || block == null || !Selection.Contains(block.EntityId) ||
                (needsTarget && string.IsNullOrEmpty(SelectedTarget))) return;
            edit.Collect(block.EntityId, action, needsTarget ? SelectedTarget : "", direction, Snapshot.Revision, tick);
        }

        private void Send(ToolRequest request)
        {
            request.RequestId = ++requestId;
            if (request.Action != "status")
            {
                // A reply to a status request sent before this edit must never
                // restore editability with the previous queue revision.
                replyFloor = request.RequestId; deferredReply = null;
                monitoringSince = tick; lastReplyTick = -1; Notice = "";
            }
            if (monitoringSince < 0) monitoringSince = tick;
            MyAPIGateway.Multiplayer.SendMessageToServer(ToolProtocol.Channel, ToolProtocol.Encode(request));
        }

        private void Receive(ushort channel, byte[] bytes, ulong sender, bool fromServer)
        {
            if (!registered || channel != ToolProtocol.Channel || !fromServer || MyAPIGateway.Multiplayer == null ||
                sender != MyAPIGateway.Multiplayer.ServerId || bytes == null || bytes.Length == 0 ||
                bytes.Length > ToolProtocol.MaximumPacketBytes) return;
            // The public dispatcher keeps UI state and callbacks on the game thread.
            MyAPIGateway.Utilities.InvokeOnGameThread(() => Accept(bytes));
        }

        internal void Accept(byte[] bytes)
        {
            if (!registered || !IsOpen) return;
            ToolSnapshot state;
            try { state = ToolProtocol.DecodeSnapshot(bytes); }
            catch (Exception) { return; }
            if (!EligibleReply(state) || !TerminalSelection.Matches(state, Selection.Ids)) return;
            if (Selection.IsPending)
            {
                // Preserve one newest reply through the native enumeration.
                // A changed selection moves replyFloor before this is applied.
                if (deferredReply == null || state.RequestId > deferredReply.RequestId) deferredReply = state;
                return;
            }
            Apply(state);
        }

        private bool EligibleReply(ToolSnapshot state) => state.RequestId >= replyFloor &&
            state.RequestId <= requestId && state.RequestId > acceptedReplyId;

        private void Apply(ToolSnapshot state)
        {
            if (!EligibleReply(state) || !TerminalSelection.Matches(state, Selection.Ids)) return;
            Snapshot = state; acceptedReplyId = state.RequestId; receivedTick = lastReplyTick = tick; Notice = "";
            bool selectedPresent = false;
            for (int i = 0; i < state.Targets.Count; i++)
                if (state.Targets[i].Key == SelectedTarget) { selectedPresent = true; break; }
            if (!selectedPresent) SelectedTarget = "";
            ToolTerminal.Refresh();
        }

        private void ResetReplyEpoch()
        {
            // Sent IDs are monotonic, so a floor separates selection generations
            // with constant storage instead of an ever-growing request table.
            replyFloor = requestId + 1; deferredReply = null;
            monitoringSince = lastReplyTick = -1;
        }

        protected override void UnloadData()
        {
            if (registered)
            {
                if (MyAPIGateway.Multiplayer != null)
                    MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ToolProtocol.Channel, Receive);
                ToolTerminal.Clear();
            }
            registered = false; Selection.Clear(); edit.Clear(); Snapshot = null;
            ResetReplyEpoch();
            if (Instance == this) Instance = null;
        }
    }
}
