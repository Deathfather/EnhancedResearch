using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using HarmonyLib;
using Sandbox.Game.World;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Game.ModAPI;
using Sandbox.Graphics.GUI;
using System.Text;
using Sandbox.ModAPI;
using VRage.Plugins;
using VRage.Utils;

namespace EnhancedResearch.Client
{
    public sealed class ClientPlugin : IPlugin
    {
        public static ClientPlugin Instance { get; private set; }
        public bool Active { get; private set; }
        public bool Ready { get; private set; }
        internal ResearchDisplaySettings Display { get; private set; } = new ResearchDisplaySettings();
        public readonly Dictionary<string, ResearchItem> Items = new Dictionary<string, ResearchItem>(StringComparer.Ordinal);
        private readonly Dictionary<string, ResearchItem> blockResearch = new Dictionary<string, ResearchItem>(StringComparer.Ordinal);
        public ResearchItem ForBlock(string id)
        {
            ResearchItem item;
            return blockResearch.TryGetValue(id, out item) || Items.TryGetValue(id, out item) ? item : null;
        }
        public readonly HashSet<string> Completed = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, DateTime> Certifications = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        public List<ResearchJob> Queue { get; private set; } = new List<ResearchJob>();
        public readonly Dictionary<string, ResearchJob> Suspended = new Dictionary<string, ResearchJob>(StringComparer.Ordinal);
        public long Credits { get; private set; }
        public ActiveResearchInfo ActiveResearch { get; private set; }
        public string Message { get; private set; } = "Connecting to research service...";
        public string CatalogVersion { get; private set; }
        public int Revision { get; private set; }
        public bool Busy { get { return pending != null; } }
        public DateTime ServerNow { get { return DateTime.UtcNow + clockOffset; } }
        private readonly ConcurrentQueue<ResearchReply> replies = new ConcurrentQueue<ResearchReply>();
        private readonly ConcurrentQueue<CompanionMessage> companionChecks = new ConcurrentQueue<CompanionMessage>();
        private readonly HashSet<string> completionBuffer = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, ResearchJob> suspendedBuffer = new Dictionary<string, ResearchJob>(StringComparer.Ordinal);
        private Harmony harmony;
        private MySession session;
        private bool registered;
        private bool uiBrokerRegistered;
        private bool catalogLoaded;
        private bool menuReady;
        private ResearchRequest pending;
        private DateTime lastSend;
        private DateTime nextPoll;
        private TimeSpan clockOffset;
        private int retryCount;
        private bool pendingSent;
        private string stateVersion;
        private string fetchingStateVersion;

        public void Init(object gameInstance)
        {
            Instance = this;
            Display = ResearchDisplaySettings.Load();
            RegisterUiBroker();
            harmony = new Harmony("EnhancedResearch.Client.v1");
            MenuIntegration.Install(harmony);
            WelderIntegration.Install(harmony);
            ResearchTracker.Install(harmony);
            menuReady = true;
            MyLog.Default.WriteLine("Enhanced Research Pulsar companion initialized; native Workshop content loading enabled.");
        }

        public void Update()
        {
            if (!menuReady) return;
            if (!ReferenceEquals(session, MySession.Static))
            {
                Disconnect();
                session = MySession.Static;
            }
            if (session == null || MyAPIGateway.Multiplayer == null || MyAPIGateway.Session == null) return;
            if (!registered)
            {
                RegisterUiBroker();
                MyAPIGateway.Utilities.SendModMessage(CompanionProtocol.LocalUiChannel, "native-present");
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ResearchProtocol.Channel, Receive);
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(CompanionProtocol.Channel, ReceiveCompanionCheck);
                registered = true;
                nextPoll = DateTime.MinValue;
            }
            CompanionMessage check;
            while (companionChecks.TryDequeue(out check))
                MyAPIGateway.Multiplayer.SendMessageToServer(CompanionProtocol.Channel,
                    ResearchProtocol.Encode(new CompanionMessage { Challenge = check.Challenge }));
            ResearchReply reply;
            while (replies.TryDequeue(out reply)) Accept(reply);
            if (pending != null && !pendingSent && DateTime.UtcNow - lastSend > TimeSpan.FromMilliseconds(80)) SendPending();
            if (pending != null && pendingSent && DateTime.UtcNow - lastSend > TimeSpan.FromSeconds(10))
            {
                if (++retryCount < 4) SendPending();
                else
                {
                    Message = "Research service did not respond. Refresh to reconnect.";
                    pending = null;
                    nextPoll = DateTime.UtcNow.AddSeconds(10);
                    Revision++;
                }
            }
            if (pending == null && DateTime.UtcNow >= nextPoll)
            {
                Send(Active ? catalogLoaded ? "status" : "catalog" : "hello");
                nextPoll = DateTime.UtcNow.AddSeconds(5);
            }
            WelderIntegration.Update();
            if (Ready && Active) ShipWelderControls.Register();
            MenuIntegration.Update();
        }

        private void ReceiveUiQuery(object message)
        {
            if (message as string == "query-native")
                MyAPIGateway.Utilities.SendModMessage(CompanionProtocol.LocalUiChannel, "native-present");
        }
        private void RegisterUiBroker()
        {
            if (uiBrokerRegistered || MyAPIGateway.Utilities == null) return;
            MyAPIGateway.Utilities.RegisterMessageHandler(CompanionProtocol.LocalUiChannel, ReceiveUiQuery);
            MyAPIGateway.Utilities.MessageEnteredSender += Chat;
            uiBrokerRegistered = true;
        }
        private void Chat(ulong sender, string text, ref bool send)
        {
            if (!Active || !string.Equals((text ?? "").Trim(), "/research", StringComparison.OrdinalIgnoreCase)) return;
            send = false;
            if (Ready) MenuIntegration.RequestOpen();
            else MyAPIGateway.Utilities.ShowMessage("Research", "Research is still loading. Please try again shortly.");
        }

        public void Enroll(string id)
        {
            if (Busy || !Ready) return;
            ResearchItem item;
            if (!Items.TryGetValue(id, out item) || !CanEnroll(item)) return;
            Send(Suspended.ContainsKey(id) ? "resume" : "enroll", id);
        }
        public bool CanCancel(string id) { return Ready && !Busy && Queue.Any(j => j.SkillId == id); }
        public void CancelResearch(string id)
        {
            if (!CanCancel(id)) return;
            ResearchItem item;
            if (!Items.TryGetValue(id, out item)) return;
            var affected = new HashSet<string>(StringComparer.Ordinal) { id };
            foreach (var job in Queue)
                if (Items.TryGetValue(job.SkillId, out var queued) && queued.Prerequisites.Any(affected.Contains)) affected.Add(job.SkillId);
            string message = "Remove " + item.Name + " from the research queue?";
            if (affected.Count > 1) message += "\n\nAlso removes " + (affected.Count - 1) + " queued item(s) that depend on it.";
            message += "\n\nPayment and earned research time are kept for every removed item. Resume later at no additional cost.";
            string expected = stateVersion;
            nextPoll = DateTime.UtcNow.AddMinutes(5);
            MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.YES_NO,
                messageText: new StringBuilder(message), messageCaption: new StringBuilder("Cancel research"),
                callback: result => {
                    nextPoll = DateTime.UtcNow.AddSeconds(5);
                    if (result != MyGuiScreenMessageBox.ResultEnum.YES || !CanCancel(id)) return;
                    Send("cancel", id);
                    pending.StateVersion = expected;
                }));
        }
        public bool CanMoveQueue(string id, int direction)
        {
            if (!Ready || Busy || (direction != -1 && direction != 1)) return false;
            int index = Queue.FindIndex(j => j.SkillId == id);
            int target = index + direction;
            if (index < 0 || target < 0 || target >= Queue.Count) return false;
            var order = Queue.Select(j => j.SkillId).ToList();
            order.RemoveAt(index); order.Insert(target, id);
            var reachable = new HashSet<string>(Completed, StringComparer.Ordinal);
            foreach (string skill in order)
            {
                ResearchItem item;
                if (!Items.TryGetValue(skill, out item) || item.Prerequisites.Any(p => !reachable.Contains(p))) return false;
                reachable.Add(skill);
            }
            return true;
        }
        public void MoveQueue(string id, int direction)
        {
            if (!CanMoveQueue(id, direction)) return;
            var order = Queue.Select(j => j.SkillId).ToList();
            int index = order.IndexOf(id);
            order.RemoveAt(index); order.Insert(index + direction, id);
            Send("reorder");
            pending.QueueOrder = order;
        }
        public void PreviewUpgrade()
        {
            if (Busy || !Ready) return;
            var camera = MyAPIGateway.Session.Camera.WorldMatrix;
            var from = camera.Translation;
            var to = from + camera.Forward * 50;
            IHitInfo hit;
            if (!MyAPIGateway.Physics.CastRay(from, to, out hit)) { Message = "No block targeted."; Revision++; return; }
            var grid = hit.HitEntity as IMyCubeGrid;
            if (grid == null) grid = (hit.HitEntity as IMyCubeBlock)?.CubeGrid;
            var position = grid?.RayCastBlocks(from, to);
            if (grid == null || !position.HasValue) { Message = "Target a built block."; Revision++; return; }
            Send("upgrade-preview");
            pending.GridId = grid.EntityId;
            pending.X = position.Value.X; pending.Y = position.Value.Y; pending.Z = position.Value.Z;
        }
        public void ConfigureWelder(long id, int? mode)
        {
            if (Busy || !Ready || !Active)
            {
                if (mode.HasValue) MyAPIGateway.Utilities.ShowNotification("Research service busy; welder mode was not changed.", 2500);
                return;
            }
            Send(mode.HasValue ? "welder-mode" : "welder-status");
            pending.WelderId = id; pending.UpgradeMode = mode ?? 0;
        }
        public void Refresh()
        {
            if (Busy) return;
            if (!Ready) { Items.Clear(); blockResearch.Clear(); catalogLoaded = false; Send("catalog"); }
            else Send("status");
        }
        public bool CanEnroll(ResearchItem item)
        {
            if (!Ready || Busy || Completed.Contains(item.Id) || Queue.Any(j => j.SkillId == item.Id) ||
                (!Suspended.ContainsKey(item.Id) && Credits < item.Credits)) return false;
            return item.Prerequisites.All(p => Completed.Contains(p) || Queue.Any(j => j.SkillId == p));
        }
        public void RequestBuyout(string id)
        {
            if (Ready && !Busy && ActiveResearch != null && ActiveResearch.SkillId == id && ActiveResearch.BuyoutCredits > 0)
                Send("buyout-quote", id);
        }

        private void ShowBuyout(ResearchBuyoutOffer offer, string skillId)
        {
            if (!ResearchText.ValidOffer(offer, skillId, ServerNow)) return;
            string name = Items.TryGetValue(skillId, out var item) ? item.Name : "this technology";
            string cost = offer.Credits.ToString("N0") + " SC";
            if (Credits < offer.Credits)
            {
                Message = "Not enough Space Credits to finish " + name + ". Quote: " + cost + ".";
                Revision++;
                return;
            }
            nextPoll = DateTime.UtcNow.AddSeconds(60);
            MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.YES_NO,
                messageText: new StringBuilder("Finish " + name + " now?\n\nMaximum charge: " + cost + "."),
                messageCaption: new StringBuilder("Confirm Finish Now"), callback: result => {
                    nextPoll = DateTime.UtcNow.AddSeconds(5);
                    if (result != MyGuiScreenMessageBox.ResultEnum.YES || Busy) return;
                    if (!ResearchText.ValidOffer(offer, skillId, ServerNow))
                    {
                        Message = "Quote expired. Select Finish Now for a new quote.";
                        Revision++;
                        return;
                    }
                    Send("buyout-confirm", skillId, confirmation: offer.Token);
                }));
        }

        public void Send(string action, string skill = null, int page = 0, string confirmation = null)
        {
            if (pending != null) return;
            pending = new ResearchRequest { RequestId = Guid.NewGuid().ToString("N"), Action = action,
                SkillId = skill, CatalogVersion = CatalogVersion, Page = page, Confirmation = confirmation };
            pending.StateVersion = page == 0 ? stateVersion : fetchingStateVersion;
            retryCount = 0;
            pendingSent = false;
        }
        private void SendPending()
        {
            lastSend = DateTime.UtcNow;
            pendingSent = true;
            MyAPIGateway.Multiplayer.SendMessageToServer(ResearchProtocol.Channel, ResearchProtocol.Encode(pending));
        }
        private void Receive(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!fromServer || MyAPIGateway.Multiplayer == null || sender != MyAPIGateway.Multiplayer.ServerId) return;
            try { if (replies.Count < 16) replies.Enqueue(ResearchProtocol.Decode<ResearchReply>(data)); }
            catch (Exception error) { MyLog.Default.WriteLine("Enhanced Research rejected response: " + error.Message); }
        }
        private void ReceiveCompanionCheck(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!fromServer || MyAPIGateway.Multiplayer == null || sender != MyAPIGateway.Multiplayer.ServerId ||
                data == null || data.Length == 0 || data.Length > CompanionProtocol.MaximumBytes || companionChecks.Count >= 4) return;
            try
            {
                var check = ResearchProtocol.Decode<CompanionMessage>(data);
                Guid challenge;
                if (Guid.TryParseExact(check.Challenge, "N", out challenge) && challenge != Guid.Empty)
                    companionChecks.Enqueue(check);
            }
            catch (Exception error) { MyLog.Default.WriteLine("Enhanced Research rejected companion check: " + error.Message); }
        }
        private void Accept(ResearchReply reply)
        {
            if (pending == null || reply == null || reply.Version != ResearchProtocol.Version || reply.RequestId != pending.RequestId) return;
            var request = pending;
            string action = pending.Action;
            pending = null;
            pendingSent = false;
            if (!string.IsNullOrEmpty(reply.Error))
            {
                Message = reply.Error;
                if (action.StartsWith("upgrade", StringComparison.Ordinal) || action.StartsWith("welder", StringComparison.Ordinal))
                    MyAPIGateway.Utilities.ShowNotification(reply.Error, 5000, "Red");
                Revision++;
                nextPoll = DateTime.UtcNow.AddSeconds(10);
                return;
            }
            if (reply.ServerUtcTicks <= 0 || reply.ServerUtcTicks > DateTime.MaxValue.Ticks) return;
            clockOffset = new DateTime(reply.ServerUtcTicks, DateTimeKind.Utc) - DateTime.UtcNow;
            Active = true;
            Credits = reply.Credits;
            if (action == "welder-mode" || action == "welder-status") ShipWelderControls.Accept(reply);
            if (action == "welder-mode" || action == "upgrade-confirm" || action == "buyout-confirm")
                MyAPIGateway.Utilities.ShowNotification(reply.Message, 3000);
            if (CatalogVersion != reply.CatalogVersion)
            {
                CatalogVersion = reply.CatalogVersion;
                Items.Clear(); blockResearch.Clear(); Completed.Clear(); Certifications.Clear(); Suspended.Clear(); Queue.Clear(); ActiveResearch = null; Ready = false; catalogLoaded = false; stateVersion = null;
                if (action != "catalog") { Send("catalog"); return; }
            }
            if (action == "upgrade-preview")
            {
                if (reply.UpgradeTargets.Count > 0)
                {
                    var choices = reply.UpgradeTargets.Select(id => {
                        var group = ForBlock(id);
                        MyDefinitionId definitionId;
                        MyCubeBlockDefinition definition;
                        string name = group?.Blocks.FirstOrDefault(b => b.Id == id)?.Name ?? group?.Name;
                        if (name == null && MyDefinitionManager.Static != null && MyDefinitionId.TryParse(id, out definitionId) &&
                            MyDefinitionManager.Static.TryGetCubeBlockDefinition(definitionId, out definition)) name = definition.DisplayNameText;
                        return new ResearchItem { Id = id, Name = name ?? id };
                    }).ToList();
                    if (choices.Count == 0) { Message = "No upgrade targets are available."; return; }
                    Action<string> select = id => {
                        if (Busy) return;
                        Send("upgrade-preview", id);
                        pending.GridId = request.GridId; pending.X = request.X; pending.Y = request.Y; pending.Z = request.Z;
                    };
                    nextPoll = DateTime.UtcNow.AddSeconds(60);
                    if (choices.Count == 1) select(choices[0].Id);
                    else MyGuiSandbox.AddScreen(new UpgradeChoiceScreen(choices, select));
                    return;
                }
                string token = reply.Confirmation;
                Message = "Upgrade preview ready.";
                Revision++;
                nextPoll = DateTime.UtcNow.AddSeconds(60);
                MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.YES_NO,
                    messageText: new StringBuilder(reply.Message), messageCaption: new StringBuilder("Confirm block upgrade"),
                    callback: result => {
                        nextPoll = DateTime.UtcNow.AddSeconds(5);
                        if (result != MyGuiScreenMessageBox.ResultEnum.YES || Busy) return;
                        Send("upgrade-confirm"); pending.Confirmation = token;
                    }));
                return;
            }
            if (action != "catalog" && !catalogLoaded) { Send("catalog"); return; }
            if (action != "catalog") ActiveResearch = reply.ActiveResearch;
            if (action == "buyout-quote")
            {
                Queue = reply.Queue;
                nextPoll = DateTime.UtcNow.AddSeconds(5);
                ShowBuyout(reply.BuyoutOffer, request.SkillId);
                Revision++;
                return;
            }
            if (reply.Unchanged && Ready)
            {
                Queue = reply.Queue;
                nextPoll = DateTime.UtcNow.AddSeconds(5);
                Revision++;
                return;
            }
            if (action == "catalog")
            {
                foreach (var item in reply.Items)
                {
                    ResearchItem existing;
                    if (!Items.TryGetValue(item.Id, out existing)) Items[item.Id] = existing = item;
                    else existing.Blocks.AddRange(item.Blocks.Where(b => !existing.Blocks.Any(e => e.Id == b.Id)));
                    foreach (var block in item.Blocks)
                    {
                        MyCubeBlockDefinition definition;
                        MyDefinitionId definitionId;
                        if (MyDefinitionManager.Static != null && MyDefinitionId.TryParse(block.Id, out definitionId) &&
                            MyDefinitionManager.Static.TryGetCubeBlockDefinition(definitionId, out definition)) block.Name = definition.DisplayNameText;
                        blockResearch[block.Id] = existing;
                    }
                    if (existing.Blocks.Count == 1 && !existing.Id.StartsWith("ResearchGroup/", StringComparison.Ordinal))
                        existing.Name = existing.Blocks[0].Name ?? existing.Name;
                }
                Message = "Loading research " + Math.Min((reply.Page + 1) * ResearchProtocol.PageSize, reply.PageCount * ResearchProtocol.PageSize) + "...";
                Revision++;
                if (reply.Page + 1 < reply.PageCount) Send("catalog", page: reply.Page + 1);
                else { catalogLoaded = true; Send("status"); }
                return;
            }
            if (reply.Page == 0) { completionBuffer.Clear(); suspendedBuffer.Clear(); }
            fetchingStateVersion = reply.StateVersion;
            foreach (string id in reply.Completed) completionBuffer.Add(id);
            foreach (var job in reply.Suspended) suspendedBuffer[job.SkillId] = job;
            Queue = reply.Queue;
            if (reply.Page + 1 < reply.PageCount) { Send("status", page: reply.Page + 1); return; }
            Completed.Clear();
            Completed.UnionWith(completionBuffer);
            foreach (var award in reply.Certifications)
                if (Ready && !Certifications.ContainsKey(award.SkillId))
                {
                    ResearchItem certificate;
                    if (Items.TryGetValue(award.SkillId, out certificate))
                        MyAPIGateway.Utilities?.ShowNotification("CERTIFICATION EARNED: " + certificate.Name + " | T" + certificate.Tier + " research authorised", 10000, "Green");
                }
            Certifications.Clear();
            foreach (var award in reply.Certifications) Certifications[award.SkillId] = award.CompletedUtc;
            Suspended.Clear();
            foreach (var saved in suspendedBuffer) Suspended.Add(saved.Key, saved.Value);
            stateVersion = reply.StateVersion;
            Ready = catalogLoaded && Items.Count > 0;
            Message = reply.Message ?? (Queue.Count == 0 ? "Research queue empty" : "Research in progress");
            Revision++;
            nextPoll = DateTime.UtcNow.AddSeconds(5);
        }

        private void Disconnect()
        {
            if (registered && MyAPIGateway.Multiplayer != null)
            {
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ResearchProtocol.Channel, Receive);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(CompanionProtocol.Channel, ReceiveCompanionCheck);
            }
            registered = false; Active = false; Ready = false; catalogLoaded = false; pending = null; CatalogVersion = null;
            pendingSent = false; stateVersion = null; fetchingStateVersion = null;
            Items.Clear(); blockResearch.Clear(); Completed.Clear(); Certifications.Clear(); Queue.Clear(); ActiveResearch = null; completionBuffer.Clear(); Suspended.Clear(); suspendedBuffer.Clear();
            ResearchReply ignored;
            while (replies.TryDequeue(out ignored)) { }
            CompanionMessage ignoredCheck;
            while (companionChecks.TryDequeue(out ignoredCheck)) { }
            MenuIntegration.Clear();
            WelderIntegration.Clear();
            ShipWelderControls.Clear();
        }
        public void Dispose()
        {
            menuReady = false;
            if (uiBrokerRegistered && MyAPIGateway.Utilities != null)
            {
                MyAPIGateway.Utilities.UnregisterMessageHandler(CompanionProtocol.LocalUiChannel, ReceiveUiQuery);
                MyAPIGateway.Utilities.MessageEnteredSender -= Chat;
            }
            uiBrokerRegistered = false;
            Disconnect();
            harmony?.UnpatchAll("EnhancedResearch.Client.v1");
            Instance = null;
        }
    }
}
