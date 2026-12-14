using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Runtime.Serialization;
using EnhancedResearch.ShipTools;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Game.ModAPI;
using VRage.ModAPI;

internal static class SessionChecks
{
    private sealed class InterfaceProxy : RealProxy
    {
        internal readonly Dictionary<string, object> Properties = new Dictionary<string, object>();
        private readonly Func<IMethodCallMessage, object> invoke;
        internal InterfaceProxy(Type type, Func<IMethodCallMessage, object> handler) : base(type) { invoke = handler; }
        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            object value;
            if (call.MethodName.StartsWith("set_"))
            { Properties[call.MethodName.Substring(4)] = call.Args[0]; value = null; }
            else if (call.MethodName.StartsWith("get_") && Properties.TryGetValue(call.MethodName.Substring(4), out value)) { }
            else value = invoke == null ? null : invoke(call);
            var method = (MethodInfo)call.MethodBase;
            if (value == null && method.ReturnType != typeof(void) && method.ReturnType.IsValueType)
                value = Activator.CreateInstance(method.ReturnType);
            return new ReturnMessage(value, null, 0, call.LogicalCallContext, call);
        }
    }

    internal static T Proxy<T>(Func<IMethodCallMessage, object> call = null) where T : class =>
        (T)new InterfaceProxy(typeof(T), call).GetTransparentProxy();

    internal static void Run(Action<bool, string> check)
    {
        NativeFactory(check);
        var originalSession = MyAPIGateway.Session;
        var originalGui = MyAPIGateway.Gui;
        var originalMultiplayer = MyAPIGateway.Multiplayer;
        var originalUtilities = MyAPIGateway.Utilities;
        var originalControls = MyAPIGateway.TerminalControls;
        bool server = false, dedicated = false;
        MyTerminalPageEnum screen = MyTerminalPageEnum.None;
        int mainDispatches = 0, registrations = 0, unregisters = 0, buttonUpdates = 0, listUpdates = 0;
        var requests = new List<ToolRequest>();
        var created = new Dictionary<string, IMyTerminalControl>();
        var controlProxies = new Dictionary<string, InterfaceProxy>();
        var proxies = new List<InterfaceProxy>();
        CustomControlGetDelegate observe = null;
        Action<ushort, byte[], ulong, bool> receive = null;
        ToolSession session = null;
        try
        {
            var mods = new List<VRage.Game.MyObjectBuilder_Checkpoint.ModItem>();
            MyAPIGateway.Session = Proxy<IMySession>(call => call.MethodName == "get_Mods" ? mods : null);
            MyAPIGateway.Gui = Proxy<IMyGui>(call => call.MethodName == "get_GetCurrentScreen" ? (object)screen : null);
            MyAPIGateway.Utilities = Proxy<IMyUtilities>(call =>
            {
                if (call.MethodName == "get_IsDedicated") return dedicated;
                if (call.MethodName == "InvokeOnGameThread") { mainDispatches++; ((Action)call.Args[0])(); return null; }
                throw new Exception("Unexpected utility call: " + call.MethodName);
            });
            MyAPIGateway.Multiplayer = Proxy<IMyMultiplayer>(call =>
            {
                if (call.MethodName == "get_IsServer") return server;
                if (call.MethodName == "get_ServerId") return 999UL;
                if (call.MethodName == "RegisterSecureMessageHandler")
                { receive = (Action<ushort, byte[], ulong, bool>)call.Args[1]; registrations++; return null; }
                if (call.MethodName == "UnregisterSecureMessageHandler") { unregisters++; return null; }
                if (call.MethodName == "SendMessageToServer")
                { requests.Add(ToolProtocol.DecodeRequest((byte[])call.Args[1])); return true; }
                throw new Exception("Unexpected multiplayer call: " + call.MethodName);
            });
            MyAPIGateway.TerminalControls = Proxy<IMyTerminalControls>(call =>
            {
                if (call.MethodName == "CreateControl")
                {
                    Type controlType = ((MethodInfo)call.MethodBase).GetGenericArguments()[0];
                    var proxy = new InterfaceProxy(controlType, controlCall =>
                    {
                        if (controlCall.MethodName == "UpdateVisual")
                        {
                            if (controlType == typeof(IMyTerminalControlButton)) buttonUpdates++;
                            if (controlType == typeof(IMyTerminalControlListbox)) listUpdates++;
                        }
                        return null;
                    });
                    var control = (IMyTerminalControl)proxy.GetTransparentProxy();
                    created.Add((string)call.Args[0], control); controlProxies.Add((string)call.Args[0], proxy);
                    proxies.Add(proxy); return control;
                }
                if (call.MethodName == "add_CustomControlGetter") { observe += (CustomControlGetDelegate)call.Args[0]; return null; }
                if (call.MethodName == "remove_CustomControlGetter") { observe -= (CustomControlGetDelegate)call.Args[0]; return null; }
                throw new Exception("Unexpected terminal call: " + call.MethodName);
            });
            session = new ToolSession();
            server = true; session.UpdateBeforeSimulation();
            check(registrations == 0 && created.Count == 0 && requests.Count == 0, "Workshop component is inert on the server");
            server = false; dedicated = true; session.UpdateBeforeSimulation();
            check(registrations == 0, "dedicated runtime never installs client controls");
            dedicated = false;
            mods.Add(new VRage.Game.MyObjectBuilder_Checkpoint.ModItem(3820977263UL, "Steam"));
            var legacy = new ToolSession();
            legacy.UpdateBeforeSimulation();
            legacy.UpdateBeforeSimulation();
            check(registrations == 0 && created.Count == 0, "old tools item keeps its controls without a duplicate handler");
            mods.Clear();
            var terminal = MyAPIGateway.TerminalControls;
            MyAPIGateway.TerminalControls = null;
            session.UpdateBeforeSimulation();
            check(registrations == 0, "wait for the native terminal before registering a channel");
            MyAPIGateway.TerminalControls = terminal;
            session.UpdateBeforeSimulation();
            check(registrations == 1 && created.Count == 13 && observe != null && receive != null,
                "client registers only its secure channel and existing-tool terminal controls");
            check(proxies.TrueForAll(proxy => proxy.Properties.ContainsKey("SupportsMultipleBlocks") &&
                (bool)proxy.Properties["SupportsMultipleBlocks"]), "every UI control supports native multi-selection");
            for (int i = 0; i < 180; i++) session.UpdateBeforeSimulation();
            check(requests.Count == 0, "closed terminal causes no polling or nearby entity queries");
            var hiddenBlock = Proxy<IMyShipWelder>(call => call.MethodName == "get_EntityId" ? (object)99L : null);
            observe(hiddenBlock, new List<IMyTerminalControl>()); session.UpdateBeforeSimulation();
            check(!session.Selection.Valid && !session.Selection.IsPending && requests.Count == 0,
                "control discovery outside the control panel is discarded without traffic");
            screen = MyTerminalPageEnum.ControlPanel;
            var blocks = new List<IMyTerminalBlock>();
            for (long id = 10; id > 0; id--)
            {
                long toolId = id;
                var block = Proxy<IMyShipWelder>(call => call.MethodName == "get_EntityId" ? (object)toolId : null);
                blocks.Add(block); var items = new List<IMyTerminalControl>(); observe(block, items);
                check(items.Count == created.Count, "native selection receives the shared controls for tool " + id);
            }
            check(requests.Count == 0, "control enumeration itself does not send per-tool requests");
            session.UpdateBeforeSimulation();
            check(requests.Count == 1 && requests[0].Action == "status" && requests[0].ToolIds.Count == 10,
                "ten native selection callbacks produce one shared status query");
            for (int i = 0; i < 59; i++) session.UpdateBeforeSimulation();
            check(requests.Count == 1, "unchanged open selection is polled at most once per sixty updates");
            session.UpdateBeforeSimulation();
            check(requests.Count == 2, "selected terminal group refreshes once per second of simulation");
            var reply = new ToolSnapshot { RequestId = requests[1].RequestId, ToolId = 1, Revision = 300, Managed = true };
            for (long id = 1; id <= 10; id++) reply.ToolIds.Add(id);
            reply.Targets.Add(new ToolTarget { Key = "target-a", Name = "Armor block" });
            receive(ToolProtocol.Channel, ToolProtocol.Encode(reply), 999, false);
            check(session.Snapshot == null && mainDispatches == 0, "client-origin packets never reach UI state");
            receive(ToolProtocol.Channel, ToolProtocol.Encode(reply), 998, true);
            receive(48761, ToolProtocol.Encode(reply), 999, true);
            check(session.Snapshot == null && mainDispatches == 0, "wrong server or channel cannot supply a tool snapshot");
            var wrong = new ToolSnapshot { RequestId = reply.RequestId, ToolId = 1, Managed = true };
            wrong.ToolIds.AddRange(new long[] { 1, 2 });
            receive(ToolProtocol.Channel, ToolProtocol.Encode(wrong), 999, true);
            check(session.Snapshot == null, "server reply for another selection is ignored");
            receive(ToolProtocol.Channel, ToolProtocol.Encode(reply), 999, true);
            check(session.Fresh && session.CanEdit && session.Snapshot.Targets.Count == 1 && mainDispatches == 2,
                "authenticated matching reply is applied on the public game-thread dispatcher");
            receive(ToolProtocol.Channel, new byte[] { 255 }, 999, true);
            check(session.Snapshot.Revision == 300, "malformed packets preserve the previous valid display");
            int previousButtonUpdates = buttonUpdates, previousListUpdates = listUpdates;
            var chooseTarget = (Delegate)controlProxies["EnhancedShipTools.World.Targets"].Properties["ItemSelected"];
            chooseTarget.DynamicInvoke(blocks[0], new List<MyTerminalControlListBoxItem>
            { new MyTerminalControlListBoxItem(VRage.Utils.MyStringId.NullOrEmpty, VRage.Utils.MyStringId.NullOrEmpty, "target-a") });
            check(session.SelectedTarget == "target-a" && buttonUpdates == previousButtonUpdates + 9 && listUpdates == previousListUpdates,
                "target selection refreshes buttons immediately without recursively rebuilding the target list");
            var first = (IMyTerminalControlButton)created["EnhancedShipTools.World.First"];
            for (int i = 0; i < blocks.Count; i++) first.Action(blocks[i]);
            check(requests.Count == 2, "native group button collects all callbacks without immediate edits");
            session.UpdateBeforeSimulation();
            check(requests.Count == 3 && requests[2].Action == "move" && requests[2].Direction == int.MinValue &&
                requests[2].ToolIds.Count == 10 && requests[2].Revision == 300,
                "native group button sends one server-validated priority operation");
            check(!session.CanEdit, "rapid repeated edits are locally throttled");
            for (int i = 0; i < blocks.Count; i++) first.Action(blocks[i]);
            session.UpdateBeforeSimulation();
            check(requests.Count == 3, "throttled repeated callbacks do not enqueue extra edits");
            previousButtonUpdates = buttonUpdates;
            for (int i = 0; i < 11; i++) session.UpdateBeforeSimulation();
            check(!session.CanEdit && buttonUpdates == previousButtonUpdates + 9,
                "cooldown expiry refreshes buttons but cannot restore unacknowledged pre-edit state");
            reply.RequestId = requests[1].RequestId;
            reply.Revision = 999;
            receive(ToolProtocol.Channel, ToolProtocol.Encode(reply), 999, true);
            check(session.Snapshot.Revision == 300 && !session.CanEdit,
                "pre-edit status reply cannot replace the revision or restore editability");
            reply.RequestId = requests[2].RequestId; reply.Revision = 301;
            receive(ToolProtocol.Channel, ToolProtocol.Encode(reply), 999, true);
            check(session.Fresh && session.CanEdit && session.Snapshot.Revision == 301,
                "matching edit acknowledgement restores editability after the cooldown");
            screen = MyTerminalPageEnum.Inventory; session.UpdateBeforeSimulation();
            check(session.Snapshot == null && !session.Selection.Valid, "leaving control panel clears actionable target data");
            for (int i = 0; i < 180; i++) session.UpdateBeforeSimulation();
            check(requests.Count == 3, "other terminal pages produce no background queries");
            receive(ToolProtocol.Channel, ToolProtocol.Encode(reply), 999, true);
            check(session.Snapshot == null, "closed terminal rejects late replies");

            // Reproduce a consistently slow server: several newer status polls
            // have already been sent when its first legitimate reply arrives.
            screen = MyTerminalPageEnum.ControlPanel;
            for (int i = 0; i < blocks.Count; i++) observe(blocks[i], new List<IMyTerminalControl>());
            session.UpdateBeforeSimulation();
            int lagStart = requests.Count - 1;
            for (int i = 0; i < 120; i++) session.UpdateBeforeSimulation();
            check(requests.Count == lagStart + 3, "slow-server regression has three overlapping once-per-second status polls");
            ToolSnapshot delayed = Reply(requests[lagStart], 400);
            receive(ToolProtocol.Channel, ToolProtocol.Encode(delayed), 999, true);
            check(session.Fresh && session.CanEdit && session.Snapshot.Revision == 400,
                "a matching reply delayed beyond two poll intervals still populates the menu");
            ToolSnapshot newest = Reply(requests[lagStart + 2], 402);
            receive(ToolProtocol.Channel, ToolProtocol.Encode(newest), 999, true);
            receive(ToolProtocol.Channel, ToolProtocol.Encode(Reply(requests[lagStart + 1], 401)), 999, true);
            check(session.Snapshot.Revision == 402, "out-of-order replies older than the accepted reply cannot roll the menu back");
            newest.Revision = 999;
            receive(ToolProtocol.Channel, ToolProtocol.Encode(newest), 999, true);
            check(session.Snapshot.Revision == 402, "duplicate request replies cannot replace already accepted state");
            newest.RequestId = requests[requests.Count - 1].RequestId + 100;
            receive(ToolProtocol.Channel, ToolProtocol.Encode(newest), 999, true);
            check(session.Snapshot.Revision == 402, "unsent future request IDs are rejected");

            for (int i = 0; i < 60; i++) session.UpdateBeforeSimulation();
            ToolSnapshot duringEnumeration = Reply(requests[requests.Count - 1], 403);
            for (int i = 0; i < blocks.Count; i++) observe(blocks[i], new List<IMyTerminalControl>());
            receive(ToolProtocol.Channel, ToolProtocol.Encode(duringEnumeration), 999, true);
            check(session.Selection.IsPending && session.Snapshot.Revision == 402,
                "reply during native selection enumeration waits instead of applying halfway through");
            session.UpdateBeforeSimulation();
            check(session.Fresh && session.Snapshot.Revision == 403,
                "the newest deferred reply survives an unchanged native selection refresh");

            // Change the selection generation while preserving the same member
            // IDs. Membership alone must not let an old reopening reply through.
            for (int i = 0; i < 59; i++) session.UpdateBeforeSimulation();
            ToolSnapshot previousOpening = Reply(requests[requests.Count - 1], 404);
            screen = MyTerminalPageEnum.Inventory; session.UpdateBeforeSimulation();
            screen = MyTerminalPageEnum.ControlPanel;
            for (int i = 0; i < blocks.Count; i++) observe(blocks[i], new List<IMyTerminalControl>());
            session.UpdateBeforeSimulation();
            receive(ToolProtocol.Channel, ToolProtocol.Encode(previousOpening), 999, true);
            check(session.Snapshot == null && !session.CanEdit,
                "previous opening cannot populate a new selection generation with identical members");
            receive(ToolProtocol.Channel, ToolProtocol.Encode(Reply(requests[requests.Count - 1], 405)), 999, true);
            check(session.Fresh && session.Snapshot.Revision == 405, "the current selection generation accepts its own reply");

            // A changed selection also invalidates the one-slot deferred reply.
            for (int i = 0; i < 60; i++) session.UpdateBeforeSimulation();
            ToolSnapshot beforeChange = Reply(requests[requests.Count - 1], 406);
            observe(blocks[0], new List<IMyTerminalControl>());
            receive(ToolProtocol.Channel, ToolProtocol.Encode(beforeChange), 999, true);
            session.UpdateBeforeSimulation();
            check(session.Selection.Ids.Count == 1 && session.Snapshot == null,
                "changed selection discards a reply deferred during its native enumeration");

            // Missing/old server plugins get an actionable timeout, while the
            // same bounded polling continues and late valid replies can recover.
            screen = MyTerminalPageEnum.Inventory; session.UpdateBeforeSimulation();
            screen = MyTerminalPageEnum.ControlPanel;
            for (int i = 0; i < blocks.Count; i++) observe(blocks[i], new List<IMyTerminalControl>());
            int timeoutStart = requests.Count;
            session.UpdateBeforeSimulation();
            for (int i = 0; i < 299; i++) session.UpdateBeforeSimulation();
            check(session.Notice.Length == 0, "a brief unanswered poll does not prematurely report a missing server plugin");
            session.UpdateBeforeSimulation();
            check(session.Notice == ToolSession.NoReplyNotice && !session.CanEdit && requests.Count == timeoutStart + 6,
                "five unanswered seconds show a plugin-version hint while retries remain once per second");
            var targetRows = new List<MyTerminalControlListBoxItem>();
            ((Delegate)controlProxies["EnhancedShipTools.World.Targets"].Properties["ListContent"])
                .DynamicInvoke(blocks[0], targetRows, new List<MyTerminalControlListBoxItem>());
            check(targetRows.Count == 1 && targetRows[0].Text.ToString() == ToolSession.NoReplyNotice &&
                targetRows[0].Tooltip.ToString().Contains("matching"),
                "target list itself shows the matching-server hint instead of waiting indefinitely");
            receive(ToolProtocol.Channel, ToolProtocol.Encode(Reply(requests[timeoutStart], 500)), 999, true);
            check(session.Fresh && session.CanEdit && session.Notice.Length == 0 && session.Snapshot.Revision == 500,
                "a late valid reply recovers from the timeout without reopening the menu");
            typeof(ToolSession).GetMethod("UnloadData", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(session, null);
            check(unregisters == 1 && observe == null && ToolSession.Instance == null, "world unload removes message and UI subscriptions");
            session = null;
        }
        finally
        {
            if (session != null) typeof(ToolSession).GetMethod("UnloadData", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(session, null);
            MyAPIGateway.Session = originalSession; MyAPIGateway.Gui = originalGui;
            MyAPIGateway.Multiplayer = originalMultiplayer; MyAPIGateway.Utilities = originalUtilities;
            MyAPIGateway.TerminalControls = originalControls;
        }
    }

    private static ToolSnapshot Reply(ToolRequest request, long revision)
    {
        var state = new ToolSnapshot { RequestId = request.RequestId, ToolId = request.ToolId, Revision = revision, Managed = true };
        state.ToolIds.AddRange(request.ToolIds);
        state.Targets.Add(new ToolTarget { Key = "target-a", Name = "Armor block" });
        return state;
    }

    private static void NativeFactory(Action<bool, string> check)
    {
        // Exercise the shipped interface map. Constructing a GUI control itself
        // requires a live renderer, which this offline probe deliberately lacks.
        Type factory = typeof(Sandbox.Game.Weapons.MyShipToolBase).Assembly.GetType("Sandbox.Game.Gui.MyTerminalControls", true);
        object instance = FormatterServices.GetUninitializedObject(factory);
        factory.GetField("m_interfaceCache", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(instance, new Dictionary<Type, Type>());
        factory.GetMethod("ScanAssembly", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(instance, new object[] { typeof(Sandbox.Game.Weapons.MyShipToolBase).Assembly });
        Type produced = (Type)factory.GetMethod("FindTerminalTypeFromInterface", BindingFlags.Instance | BindingFlags.NonPublic)
            .MakeGenericMethod(typeof(IMyShipToolBase)).Invoke(instance, null);
        check(produced == typeof(Sandbox.Game.Weapons.MyShipToolBase),
            "shipped terminal factory maps the public ship-tool interface to the native common tool type");
    }
}
