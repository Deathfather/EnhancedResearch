using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using NLog;
using Sandbox.Game.Entities;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.Entities.Blocks;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;

namespace EnhancedWeldersGrinders
{
    /// <summary>Server-authoritative status and priority requests. All game access runs in Update.</summary>
    internal sealed class PlayerToolService : IDisposable
    {
        private sealed class Pending
        {
            public ulong Sender;
            public ToolRequest Request;
            public string ChatAction, Argument;
            public Action<string> Respond;
        }
        private sealed class Rate
        {
            public DateTime Updated;
            public double Tokens = 4;
        }
        private sealed class Selection
        {
            public DateTime Updated;
            public long ToolId;
            public readonly List<long> ToolIds = new List<long>();
            public string GroupName;
            public readonly List<long> Listed = new List<long>();
            public ToolSnapshot Snapshot;
        }
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        internal static volatile PlayerToolService Current;
        private readonly Func<ToolRuntime> runtime;
        private readonly Func<DateTime> utcNow;
        private readonly object lifecycle = new object();
        private readonly object gate = new object();
        private readonly Queue<Pending> pending = new Queue<Pending>();
        private readonly Dictionary<ulong, Rate> rates = new Dictionary<ulong, Rate>();
        private readonly Dictionary<ulong, Selection> selections = new Dictionary<ulong, Selection>();
        private DateTime nextPrune, nextNetworkAttempt;
        private bool registered;
        private volatile bool disposed;
        private IMyMultiplayer multiplayer;
        private int updateQueued, chatAwaitingIdentity;
        public VanillaTerminalBridge TerminalBridge { get; set; }

        public PlayerToolService(Func<ToolRuntime> runtime, Func<DateTime> utcNow = null)
        { this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime)); this.utcNow = utcNow ?? (() => DateTime.UtcNow); }

        public void Start()
        {
            lock (lifecycle)
            {
                if (registered || disposed) return;
                Current = this;
                nextNetworkAttempt = DateTime.UtcNow.AddSeconds(5);
                var gateway = MyAPIGateway.Multiplayer;
                if (gateway == null) return;
                try
                {
                    gateway.RegisterSecureMessageHandler(ToolProtocol.Channel, Receive);
                    multiplayer = gateway; registered = true;
                }
                catch (Exception error) { Log.Warn(error, "Optional ship-tool client interface could not register; vanilla chat controls remain available."); }
            }
        }

        private bool Enqueue(Pending request)
        {
            lock (gate)
            {
                if (disposed || request.Sender == 0 || pending.Count >= 128) return false;
                DateTime now = utcNow();
                Rate rate;
                if (!rates.TryGetValue(request.Sender, out rate))
                {
                    if (rates.Count >= 1024) return false;
                    rate = new Rate { Updated = now }; rates.Add(request.Sender, rate);
                }
                rate.Tokens = Math.Min(4, rate.Tokens + Math.Max(0, (now - rate.Updated).TotalSeconds) * 4);
                rate.Updated = now;
                if (rate.Tokens < 1) return false;
                rate.Tokens--; pending.Enqueue(request); return true;
            }
        }

        private void Receive(ushort channel, byte[] bytes, ulong sender, bool fromServer)
        {
            // Sender is supplied by the secure transport, never by a payload field.
            if (fromServer || sender == 0 || bytes == null || bytes.Length > 2048) return;
            try { Enqueue(new Pending { Sender = sender, Request = ToolProtocol.DecodeRequest(bytes) }); }
            catch (ArgumentException) { }
        }

        public void EnqueueChat(ulong sender, string action, string argument, Action<string> respond)
        {
            if (!Enqueue(new Pending { Sender = sender, ChatAction = action, Argument = argument ?? string.Empty, Respond = respond }))
                respond("Please wait a moment before another ship-tool request.");
        }

        public void EnqueueChat(CommandContext context, string action, string argument)
        {
            if (disposed) { context.Respond("The ship-tool interface is not available yet."); return; }
            // Torch's Player property resolves the live session. Resolve it only after dispatching
            // to the game thread; command methods themselves may run on Torch's command worker.
            if (Interlocked.Increment(ref chatAwaitingIdentity) > 128)
            { Interlocked.Decrement(ref chatAwaitingIdentity); context.Respond("Please wait a moment before another ship-tool request."); return; }
            int reservation = 1;
            Action release = () => { if (Interlocked.Exchange(ref reservation, 0) == 1) Interlocked.Decrement(ref chatAwaitingIdentity); };
            try
            {
                context.Torch.Invoke(() =>
                {
                    try
                    {
                        lock (lifecycle)
                        {
                            if (disposed) return;
                            var player = context.Player;
                            if (player == null) { context.Respond("Join the world as a player to use the ship-tool interface."); return; }
                            EnqueueChat(player.SteamUserId, action, argument, text => context.Respond(text, "Ship tools"));
                        }
                    }
                    finally { release(); }
                }, "Enhanced ship-tool command identity");
            }
            catch { release(); throw; }
        }

        public void Update()
        {
            if (disposed) return;
            var game = Sandbox.MySandboxGame.Static;
            if (game == null) return;
            if (game.UpdateThread == Thread.CurrentThread) { UpdateOnGameThread(); return; }
            if (Interlocked.CompareExchange(ref updateQueued, 1, 0) != 0) return;
            try { game.Invoke(() => { Interlocked.Exchange(ref updateQueued, 0); UpdateOnGameThread(); }, "Enhanced ship-tool player interface"); }
            catch (Exception error) { Interlocked.Exchange(ref updateQueued, 0); Log.Debug(error, "Ship-tool interface update was not scheduled during a game transition."); }
        }

        private void UpdateOnGameThread()
        {
            lock (lifecycle)
            {
                if (disposed) return;
                if (!registered && DateTime.UtcNow >= nextNetworkAttempt) Start();
                if (DateTime.UtcNow >= nextPrune)
                {
                    nextPrune = DateTime.UtcNow.AddMinutes(1);
                    lock (gate)
                        foreach (var id in rates.Where(x => DateTime.UtcNow - x.Value.Updated > TimeSpan.FromMinutes(2)).Select(x => x.Key).ToArray()) rates.Remove(id);
                    foreach (var id in selections.Where(x => DateTime.UtcNow - x.Value.Updated > TimeSpan.FromMinutes(10)).Select(x => x.Key).ToArray()) selections.Remove(id);
                }
                for (int i = 0; i < 4; i++)
                {
                    Pending request;
                    lock (gate) { if (pending.Count == 0) break; request = pending.Dequeue(); }
                    if (request.Request != null) HandleNetwork(request);
                    else HandleChat(request);
                }
            }
        }

        private static MyPlayer Player(ulong sender)
        {
            MyPlayer player;
            // A connected identity is required even for administrators.
            if (MySession.Static == null) throw new InvalidOperationException("The world is not ready.");
            if (!MySession.Static.Players.TryGetPlayerBySteamId(sender, out player) || player?.Identity == null)
                throw new InvalidOperationException("A connected player is required.");
            return player;
        }

        private static MyShipToolBase Accessible(MyPlayer player, long id, ToolRuntime current)
        {
            MyEntity entity;
            if (!MyEntities.TryGetEntityById(id, out entity) || entity.Closed || entity.MarkedForClose || !(entity is MyShipToolBase))
                throw new InvalidOperationException("This ship tool is no longer available.");
            var tool = (MyShipToolBase)entity;
            if (!((Sandbox.ModAPI.IMyTerminalBlock)tool).HasPlayerAccess(player.Identity.IdentityId))
                throw new InvalidOperationException("You do not have access to this ship tool.");
            if (!current.Handles(tool)) throw new InvalidOperationException("This tool is not managed by Space Engineers [Enhanced] - Welders & Grinders.");
            return tool;
        }

        // Resolve and authorize the entire selection before any profile or panel mutation.
        // Saved chat selections and untrusted network IDs use exactly the same validation.
        private static List<MyShipToolBase> AccessibleSelection(MyPlayer player, IEnumerable<long> ids, ToolRuntime current)
        {
            var members = ids.ToArray();
            ValidateSelectionIds(members);
            var tools = members.Select(id => Accessible(player, id, current)).OrderBy(tool => tool.EntityId).ToList();
            bool welding = tools[0] is MyShipWelder;
            if (tools.Any(tool => (tool is MyShipWelder) != welding))
                throw new InvalidOperationException("Select welders together or grinders together. Mixed selections are not supported.");
            return tools;
        }

        internal static void ValidateSelectionIds(IReadOnlyList<long> ids)
        {
            if (ids == null || ids.Count < 1 || ids.Count > ToolProtocol.MaximumGroupTools)
                throw new InvalidOperationException("Select between 1 and 32 ship tools.");
            var unique = new HashSet<long>();
            foreach (long id in ids)
                if (id == 0 || !unique.Add(id)) throw new InvalidOperationException("Select each ship tool only once.");
        }

        internal static List<long> ParseSelection(string argument, IReadOnlyList<long> listed)
        {
            var parts = (argument ?? string.Empty).Split(',');
            if (parts.Length < 1 || parts.Length > ToolProtocol.MaximumGroupTools)
                throw new InvalidOperationException("Select between 1 and 32 ship tools.");
            var ids = new List<long>();
            foreach (string part in parts)
            {
                long value;
                if (!long.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                    throw new InvalidOperationException("Use !shiptools select <list number or tool ID>, or !shiptools select 1,2,3.");
                ids.Add(value >= 1 && value <= listed.Count ? listed[(int)value - 1] : value);
            }
            ValidateSelectionIds(ids);
            return ids;
        }

        private static List<MyShipToolBase> NamedGroup(MyPlayer player, MyShipToolBase anchor, string name, ToolRuntime current)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 160)
                throw new InvalidOperationException("Use !shiptools group <terminal group name> on the selected tool's grid.");
            var terminal = MyAPIGateway.TerminalActionsHelper?.GetTerminalSystemForGrid(anchor.CubeGrid);
            var group = terminal?.GetBlockGroupWithName(name);
            if (group == null) throw new InvalidOperationException("That terminal group was not found on the selected tool's grid.");
            var blocks = new List<Sandbox.ModAPI.IMyTerminalBlock>();
            int members = 0;
            group.GetBlocks(blocks, block => ++members <= ToolProtocol.MaximumGroupTools);
            if (members > ToolProtocol.MaximumGroupTools)
                throw new InvalidOperationException("The terminal group has more than 32 blocks. Use a smaller ship-tool group.");
            if (blocks.Any(block => !(block is MyShipToolBase)))
                throw new InvalidOperationException("The terminal group must contain only managed welders or only managed grinders.");
            return AccessibleSelection(player, blocks.Select(block => block.EntityId), current);
        }

        private static ToolSnapshot Snapshot(ToolRuntime current, IReadOnlyList<MyShipToolBase> tools)
        { return tools.Count == 1 ? current.GetSnapshot(tools[0]) : current.GetGroupSnapshot(tools); }

        private static bool Move(ToolRuntime current, IReadOnlyList<MyShipToolBase> tools, string key, int direction, long revision)
        { return tools.Count == 1 ? current.MovePriority(tools[0], key, direction, revision) : current.MoveGroupPriority(tools, key, direction, revision); }

        private static bool Reset(ToolRuntime current, IReadOnlyList<MyShipToolBase> tools, long revision)
        { return tools.Count == 1 ? current.ResetPriorities(tools[0], revision) : current.ResetGroupPriorities(tools, revision); }

        private static bool Ignore(ToolRuntime current, IReadOnlyList<MyShipToolBase> tools, string key, bool ignored, long revision)
        { return tools.Count == 1 ? current.SetIgnored(tools[0], key, ignored, revision) : current.SetGroupIgnored(tools, key, ignored, revision); }

        private static bool ColorFilter(ToolRuntime current, IReadOnlyList<MyShipToolBase> tools, string mode, string key, long revision)
        { return tools.Count == 1 ? current.SetColorFilter(tools[0], mode, key, revision) : current.SetGroupColorFilter(tools, mode, key, revision); }

        private void HandleNetwork(Pending pendingRequest)
        {
            var request = pendingRequest.Request;
            var reply = new ToolSnapshot { RequestId = request.RequestId, ToolId = request.ToolId };
            reply.ToolIds.AddRange(request.ToolIds);
            try
            {
                var player = Player(pendingRequest.Sender);
                var current = runtime();
                if (current == null) throw new InvalidOperationException("Enhanced ship tools are unavailable.");
                if (request.Action == "nearby")
                {
                    Vector3D position = player.GetPosition();
                    foreach (var tool in current.KnownTools().Where(t => t != null && !t.Closed && !t.MarkedForClose &&
                        Vector3D.DistanceSquared(t.PositionComp.GetPosition(), position) <= 200 * 200)
                        .OrderBy(t => Vector3D.DistanceSquared(t.PositionComp.GetPosition(), position)).Take(ToolProtocol.MaximumNearby))
                    {
                        // Only generic effect state is shared for other players' tools, never target or inventory metadata.
                        reply.Nearby.Add(current.GetVisualState(tool));
                    }
                }
                else
                {
                    var tools = AccessibleSelection(player, request.ToolIds.Count == 0 ? new[] { request.ToolId } : (IEnumerable<long>)request.ToolIds, current);
                    if (request.Action == "move" && !Move(current, tools, request.TargetKey, request.Direction, request.Revision))
                        throw new InvalidOperationException("The queue changed. Refresh it before moving a target.");
                    if (request.Action == "reset" && !Reset(current, tools, request.Revision))
                        throw new InvalidOperationException("The queue changed. Refresh it before clearing priorities.");
                    if ((request.Action == "ignore" || request.Action == "allow") &&
                        !Ignore(current, tools, request.TargetKey, request.Action == "ignore", request.Revision))
                        throw new InvalidOperationException("The targets changed. Refresh them before changing exclusions.");
                    if (request.Action == "color" && !ColorFilter(current, tools,
                        request.Direction == 0 ? "all" : request.Direction == 1 ? "only" : "except", request.TargetKey, request.Revision))
                        throw new InvalidOperationException("The targets changed. Refresh them before changing the paint filter.");
                    reply = Snapshot(current, tools); reply.RequestId = request.RequestId;
                    // The wire anchor remains the caller's primary selected block; member order is canonical.
                    reply.ToolId = request.ToolId;
                }
            }
            catch (InvalidOperationException error) { reply.Error = error.Message; }
            catch (Exception error) { reply.Error = "This request could not be completed. Try refreshing."; Log.Warn(error, "Ship-tool player request failed."); }
            try { MyAPIGateway.Multiplayer.SendMessageTo(ToolProtocol.Channel, ToolProtocol.Encode(reply, request.WireVersion), pendingRequest.Sender); }
            catch (Exception error) { Log.Debug(error, "Ship-tool reply could not be delivered."); }
        }

        private void HandleChat(Pending request)
        {
            try
            {
                var player = Player(request.Sender);
                var current = runtime();
                if (current == null) throw new InvalidOperationException("Enhanced ship tools are unavailable.");
                Selection selection;
                if (!selections.TryGetValue(request.Sender, out selection))
                {
                    if (selections.Count >= 256) throw new InvalidOperationException("The ship-tool interface is busy. Try again shortly.");
                    selection = new Selection(); selections.Add(request.Sender, selection);
                }
                selection.Updated = DateTime.UtcNow;
                if (request.ChatAction == "list")
                {
                    selection.Listed.Clear();
                    var tools = Discover(current, player).Take(16).ToArray();
                    if (tools.Length == 0) { request.Respond("No accessible managed ship tools found within 200 m. You may select an owned tool by its entity ID."); return; }
                    var text = new StringBuilder("Nearby ship tools:");
                    foreach (var tool in tools)
                    {
                        selection.Listed.Add(tool.EntityId);
                        text.Append("\n").Append(selection.Listed.Count).Append(". ").Append(Clean(tool.CustomName.ToString())).Append(" — ").Append(Clean(tool.CubeGrid.DisplayName));
                    }
                    text.Append("\nUse !shiptools select <number> or !shiptools select 1,2,3, then !shiptools queue."); request.Respond(text.ToString()); return;
                }
                if (request.ChatAction == "select")
                {
                    var ids = ParseSelection(request.Argument, selection.Listed);
                    var tools = AccessibleSelection(player, ids, current);
                    var snapshot = Snapshot(current, tools);
                    selection.ToolId = ids[0]; selection.ToolIds.Clear(); selection.ToolIds.AddRange(ids); selection.GroupName = null;
                    selection.Snapshot = snapshot;
                    request.Respond("Selected " + Clean(selection.Snapshot.Name) + ". " + StatusText(selection.Snapshot)); return;
                }
                if (selection.ToolId == 0) throw new InvalidOperationException("Use !shiptools list, then !shiptools select <number>.");
                var selectedTool = Accessible(player, selection.ToolId, current);
                if (request.ChatAction == "group")
                {
                    var groupTools = NamedGroup(player, selectedTool, request.Argument, current);
                    var snapshot = Snapshot(current, groupTools);
                    selection.ToolIds.Clear(); selection.ToolIds.AddRange(groupTools.Select(tool => tool.EntityId));
                    selection.GroupName = request.Argument; selection.Snapshot = snapshot;
                    request.Respond("Selected terminal group " + Clean(selection.GroupName) + ". " + StatusText(snapshot)); return;
                }
                // A named group is resolved afresh so changed membership invalidates the cached revision.
                var selectedTools = selection.GroupName == null ? AccessibleSelection(player, selection.ToolIds.Count == 0 ?
                    new[] { selection.ToolId } : (IEnumerable<long>)selection.ToolIds, current) : NamedGroup(player, selectedTool, selection.GroupName, current);
                if (selection.GroupName != null && !selection.ToolIds.OrderBy(id => id).SequenceEqual(selectedTools.Select(tool => tool.EntityId)) &&
                    request.ChatAction != "queue" && request.ChatAction != "status" && request.ChatAction != "terminal")
                    throw new InvalidOperationException("The terminal group's members changed. Use !shiptools queue to refresh the group before editing.");
                if (request.ChatAction == "terminal")
                {
                    if (TerminalBridge == null) throw new InvalidOperationException("The terminal status panel is unavailable.");
                    if (string.Equals(request.Argument, "on", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var tool in selectedTools) TerminalBridge.Enable(tool);
                        request.Respond("Terminal status panels enabled. Each tool's Custom Data controls that individual tool; chat commands control the selected group.");
                    }
                    else if (string.Equals(request.Argument, "off", StringComparison.OrdinalIgnoreCase))
                    { foreach (var tool in selectedTools) TerminalBridge.Disable(tool); request.Respond("Terminal status panels disabled."); }
                    else throw new InvalidOperationException("Use !shiptools terminal on or !shiptools terminal off.");
                    return;
                }
                if (request.ChatAction == "ignore" || request.ChatAction == "allow" || request.ChatAction == "color")
                {
                    var snapshot = selection.Snapshot ?? Snapshot(current, selectedTools);
                    string mode = request.ChatAction, indexText = request.Argument, key = string.Empty;
                    if (request.ChatAction == "color")
                    {
                        var parts = request.Argument.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        mode = parts.Length > 0 ? parts[0].ToLowerInvariant() : string.Empty;
                        if (mode != "all" && mode != "only" && mode != "except")
                            throw new InvalidOperationException("Use !shiptools color all, color only <target number>, or color except <target number>.");
                        indexText = parts.Length > 1 ? parts[1] : string.Empty;
                    }
                    if (mode != "all")
                    {
                        int index;
                        if (!int.TryParse(indexText, out index) || index < 1 || index > snapshot.Targets.Count)
                            throw new InvalidOperationException("Use !shiptools queue, then choose a listed target number.");
                        key = snapshot.Targets[index - 1].Key;
                    }
                    bool accepted = request.ChatAction == "color" ? ColorFilter(current, selectedTools, mode, key, snapshot.Revision) :
                        Ignore(current, selectedTools, key, request.ChatAction == "ignore", snapshot.Revision);
                    if (!accepted) throw new InvalidOperationException("The targets changed. Use !shiptools queue to refresh them.");
                    selection.Snapshot = Snapshot(current, selectedTools);
                    request.Respond("Tool filters updated. " + Clean(selection.Snapshot.PolicySummary)); return;
                }
                if (request.ChatAction == "up" || request.ChatAction == "down" || request.ChatAction == "first")
                {
                    int index;
                    var snapshot = selection.Snapshot;
                    if (snapshot == null || !int.TryParse(request.Argument, out index) || index < 1 || index > snapshot.Targets.Count)
                        throw new InvalidOperationException("Use !shiptools queue, then !shiptools up/down/first <target number>.");
                    int direction = request.ChatAction == "up" ? -1 : request.ChatAction == "down" ? 1 : int.MinValue;
                    if (!Move(current, selectedTools, snapshot.Targets[index - 1].Key, direction, snapshot.Revision))
                        throw new InvalidOperationException("The queue changed. Use !shiptools queue to refresh it.");
                    selection.Snapshot = Snapshot(current, selectedTools); request.Respond("Priorities updated. " + QueueText(selection.Snapshot, 1)); return;
                }
                if (request.ChatAction == "reset")
                {
                    long revision = selection.Snapshot?.Revision ?? Snapshot(current, selectedTools).Revision;
                    if (!Reset(current, selectedTools, revision)) throw new InvalidOperationException("The queue changed. Use !shiptools queue to refresh it.");
                    selection.Snapshot = Snapshot(current, selectedTools); request.Respond("Priorities cleared. Native eligible targets continue automatically."); return;
                }
                selection.Snapshot = Snapshot(current, selectedTools);
                selection.ToolIds.Clear(); selection.ToolIds.AddRange(selectedTools.Select(tool => tool.EntityId));
                if (request.ChatAction == "queue")
                {
                    int page = 1;
                    if (request.Argument.Length != 0 && (!int.TryParse(request.Argument, out page) || page < 1 || page > 8))
                        throw new InvalidOperationException("Use !shiptools queue [page 1–8].");
                    request.Respond(QueueText(selection.Snapshot, page));
                }
                else request.Respond(StatusText(selection.Snapshot));
            }
            catch (InvalidOperationException error) { request.Respond(error.Message); }
            catch (Exception error) { Log.Warn(error, "Ship-tool chat request failed."); request.Respond("This request could not be completed. Try refreshing."); }
        }

        private static IEnumerable<MyShipToolBase> Discover(ToolRuntime current, MyPlayer player)
        {
            var position = player.GetPosition(); var sphere = new BoundingSphereD(position, 200);
            var found = new Dictionary<long, MyShipToolBase>();
            foreach (var tool in current.KnownTools()) if (tool != null && !tool.Closed && !tool.MarkedForClose) found[tool.EntityId] = tool;
            // Explicit player discovery also finds disabled/never-pulsed tools. Work remains bounded.
            var entities = MyEntities.GetTopMostEntitiesInSphere(ref sphere);
            try
            {
                int inspected = 0;
                foreach (var grid in entities.OfType<MyCubeGrid>().Take(64))
                {
                    foreach (var block in grid.GetFatBlocks())
                    {
                        if (++inspected > 4096) break;
                        var tool = block as MyShipToolBase;
                        if (tool != null) found[tool.EntityId] = tool;
                    }
                    if (inspected > 4096) break;
                }
            }
            finally { entities.Clear(); }
            return found.Values.Where(t => Vector3D.DistanceSquared(t.PositionComp.GetPosition(), position) <= 200 * 200 &&
                    current.Handles(t) && ((Sandbox.ModAPI.IMyTerminalBlock)t).HasPlayerAccess(player.Identity.IdentityId))
                .OrderBy(t => Vector3D.DistanceSquared(t.PositionComp.GetPosition(), position));
        }

        private static string StatusText(ToolSnapshot snapshot)
        {
            var text = new StringBuilder(Clean(snapshot.Name)).Append(": ").Append(Clean(snapshot.Status));
            if (snapshot.Current.Length > 0) text.Append("\nCurrent: ").Append(Clean(snapshot.Current));
            if (snapshot.Waiting.Length > 0) text.Append("\n").Append(Clean(snapshot.Waiting));
            if (snapshot.PolicySummary.Length > 0) text.Append("\n").Append(Clean(snapshot.PolicySummary));
            if (snapshot.ToolIds.Count > 1) text.Append("\nSelected tools keep their individual native reach.");
            else text.Append("\nNative reach: ").Append(snapshot.Radius.ToString("0.##", CultureInfo.InvariantCulture)).Append(" m radius.");
            return text.ToString();
        }
        private static string QueueText(ToolSnapshot snapshot, int page)
        {
            if (snapshot.Targets.Count == 0) return StatusText(snapshot) + "\nNo queued targets are currently visible.";
            int pages = (snapshot.Targets.Count + 7) / 8; page = Math.Min(page, pages);
            var text = new StringBuilder(Clean(snapshot.Name)).Append(" — queue ").Append(page).Append("/").Append(pages);
            for (int i = (page - 1) * 8; i < Math.Min(page * 8, snapshot.Targets.Count); i++)
            {
                var target = snapshot.Targets[i]; text.Append("\n").Append(i + 1).Append(". ").Append(Clean(target.Name));
                if (target.Priority > 0) text.Append(" [priority ").Append(target.Priority).Append("]");
                if (target.Detail.Length > 0) text.Append(" — ").Append(Clean(target.Detail));
            }
            text.Append("\nUse !shiptools up/down/first <target number>; ignore/allow <target number>; color all/only/except [target number]."); return text.ToString();
        }
        private static string Clean(string value)
        { return new string((value ?? string.Empty).Take(320).Select(c => char.IsControl(c) ? ' ' : c).ToArray()); }

        public void Dispose()
        {
            lock (lifecycle)
            {
                lock (gate) { disposed = true; pending.Clear(); rates.Clear(); }
                try { if (registered) multiplayer?.UnregisterSecureMessageHandler(ToolProtocol.Channel, Receive); }
                catch (Exception error) { Log.Debug(error, "Ship-tool optional network handler was unavailable during unload."); }
                registered = false; multiplayer = null; selections.Clear();
                if (Current == this) Current = null;
            }
        }
    }

    [Category("shiptools")]
#if PROGRESSION_HOSTED_SHIP_TOOLS
    internal sealed class ShipToolsCommands : CommandModule
#else
    public sealed class ShipToolsCommands : CommandModule
#endif
    {
        private void Submit(string action, string argument = "")
        {
            var context = Context;
            var service = PlayerToolService.Current;
            if (service == null) { context.Respond("The ship-tool interface is not available yet."); return; }
            service.EnqueueChat(context, action, argument);
        }
        [Command("list", "List accessible Enhanced ship tools within 200 m.")]
        [Permission(MyPromoteLevel.None)]
        public void List() => Submit("list");
        [Command("select", "Select up to 32 ship tools by list numbers or entity IDs separated with commas.")]
        [Permission(MyPromoteLevel.None)]
        public void Select(string tool) => Submit("select", tool);
        [Command("group", "Select a native terminal group on the selected tool's grid.")]
        [Permission(MyPromoteLevel.None)]
        public void Group(string name) => Submit("group", name);
        [Command("status", "Show the selected tool's current work and waiting reason.")]
        [Permission(MyPromoteLevel.None)]
        public void Status() => Submit("status");
        [Command("queue", "Show the selected welder's build/repair targets.")]
        [Permission(MyPromoteLevel.None)]
        public void Queue(string page = "1") => Submit("queue", page);
        [Command("terminal", "Enable or disable the selected tool's vanilla Custom Data status panel.")]
        [Permission(MyPromoteLevel.None)]
        public void Terminal(string value) => Submit("terminal", value);
        [Command("up", "Move a queued welder target one place earlier.")]
        [Permission(MyPromoteLevel.None)]
        public void Up(string target) => Submit("up", target);
        [Command("down", "Move a queued welder target one place later.")]
        [Permission(MyPromoteLevel.None)]
        public void Down(string target) => Submit("down", target);
        [Command("first", "Prioritize a queued welder target first.")]
        [Permission(MyPromoteLevel.None)]
        public void First(string target) => Submit("first", target);
        [Command("reset", "Clear saved target priorities on the selected welder.")]
        [Permission(MyPromoteLevel.None)]
        public void Reset() => Submit("reset");
        [Command("ignore", "Exclude a listed target from this ship tool's work.")]
        [Permission(MyPromoteLevel.None)]
        public void Ignore(string target) => Submit("ignore", target);
        [Command("allow", "Remove a listed target's explicit exclusion.")]
        [Permission(MyPromoteLevel.None)]
        public void Allow(string target) => Submit("allow", target);
        [Command("color", "Filter work by a listed target's exact paint: all, only or except.")]
        [Permission(MyPromoteLevel.None)]
        public void Color(string mode, string target = "") => Submit("color", mode + " " + target);
    }
}
