using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using Sandbox.ModAPI;
using Sandbox.Definitions;
using VRage.Game;

namespace EnhancedResearch.Workshop
{
    internal sealed class WorkshopResearchClient
    {
        public readonly Dictionary<string, ResearchItem> Items = new Dictionary<string, ResearchItem>(StringComparer.Ordinal);
        private readonly Dictionary<string, ResearchItem> blockResearch = new Dictionary<string, ResearchItem>(StringComparer.Ordinal);
        public ResearchItem ForBlock(string id)
        {
            ResearchItem item;
            return blockResearch.TryGetValue(id, out item) || Items.TryGetValue(id, out item) ? item : null;
        }
        public readonly HashSet<string> Completed = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, DateTime> Certifications = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        public readonly Dictionary<string, ResearchJob> Saved = new Dictionary<string, ResearchJob>(StringComparer.Ordinal);
        public List<ResearchJob> Queue = new List<ResearchJob>();
        public long Credits;
        public ActiveResearchInfo ActiveResearch { get; private set; }
        public event Action<ResearchBuyoutOffer> BuyoutOffered;
        public bool CreativeResearchBypass;
        public bool CanBypassResearch
        {
            get
            {
                var session = MyAPIGateway.Session;
                var player = session == null ? null : session.Player;
                return player != null && ResearchText.BypassPrompts(session.IsUserAdmin(player.SteamUserId),
                    session.CreativeMode, session.EnableCopyPaste, CreativeResearchBypass);
            }
        }
        public bool Ready;
        public int HighestTier;
        public bool HasQuantum, HasCertifications;
        public bool Active;
        public int Revision;
        public string Message = "Connecting to Research...";
        public string CatalogVersion;
        public string StateVersion;
        public DateTime ServerNow { get { return DateTime.UtcNow + offset; } }
        public bool Busy { get { return pending != null; } }
        private readonly HashSet<string> learnedBuffer = new HashSet<string>();
        private readonly Dictionary<string, ResearchJob> savedBuffer = new Dictionary<string, ResearchJob>();
        private ResearchRequest pending;
        private DateTime lastSend;
        private DateTime nextPoll;
        private TimeSpan offset;
        private string fetchingVersion;
        private int attempts;
        private bool sent;
        private bool catalogLoaded;

        public void Tick()
        {
            if (pending != null && !sent && DateTime.UtcNow - lastSend > TimeSpan.FromMilliseconds(100)) Transmit();
            if (pending != null && sent && DateTime.UtcNow - lastSend > TimeSpan.FromSeconds(10))
            {
                if (attempts < 3) Transmit();
                else { pending = null; Message = "Research connection lost. Reconnecting..."; nextPoll = DateTime.UtcNow.AddSeconds(5); Revision++; }
            }
            if (pending == null && DateTime.UtcNow >= nextPoll)
            {
                Send(Active ? catalogLoaded ? "status" : "catalog" : "hello");
                nextPoll = DateTime.UtcNow.AddSeconds(5);
            }
        }

        public void Send(string action, string id = null, int page = 0, List<string> order = null, string expectedState = null,
            string confirmation = null)
        {
            if (pending != null) return;
            pending = new ResearchRequest { RequestId = Guid.NewGuid().ToString("N"), Action = action, SkillId = id,
                CatalogVersion = CatalogVersion, StateVersion = expectedState ?? (page == 0 ? StateVersion : fetchingVersion),
                Page = page, QueueOrder = order, Confirmation = confirmation };
            attempts = 0;
            sent = false;
            Revision++;
        }
        private void Transmit()
        {
            lastSend = DateTime.UtcNow; attempts++; sent = true;
            MyAPIGateway.Multiplayer.SendMessageToServer(ResearchProtocol.Channel, ResearchProtocol.Encode(pending));
        }
        public void Refresh()
        {
            if (Busy) return;
            if (!Ready) { Items.Clear(); blockResearch.Clear(); catalogLoaded = false; Send("catalog"); }
            else Send("status");
        }
        public bool CanEnroll(ResearchItem item)
        {
            return Ready && !Busy && !Completed.Contains(item.Id) && !Queue.Any(j => j.SkillId == item.Id) &&
                (Saved.ContainsKey(item.Id) || Credits >= item.Credits) &&
                item.Prerequisites.All(id => Completed.Contains(id) || Queue.Any(j => j.SkillId == id));
        }
        public void Enroll(string id)
        {
            ResearchItem item;
            if (Items.TryGetValue(id, out item) && CanEnroll(item)) Send(Saved.ContainsKey(id) ? "resume" : "enroll", id);
        }

        public void RequestBuyout(string id)
        {
            if (Ready && !Busy && ActiveResearch != null && ActiveResearch.SkillId == id && ActiveResearch.BuyoutCredits > 0)
                Send("buyout-quote", id);
        }

        public bool CanConfirmBuyout(ResearchBuyoutOffer offer)
        {
            return Ready && !Busy && Queue.Count > 0 && ResearchText.ValidOffer(offer, Queue[0].SkillId, ServerNow) && Credits >= offer.Credits;
        }

        public void ConfirmBuyout(ResearchBuyoutOffer offer)
        {
            if (CanConfirmBuyout(offer)) Send("buyout-confirm", offer.SkillId, confirmation: offer.Token);
        }
        public bool CanMove(string id, int direction)
        {
            if (!Ready || Busy || (direction != -1 && direction != 1)) return false;
            int index = Queue.FindIndex(j => j.SkillId == id), target = index + direction;
            if (index < 0 || target < 0 || target >= Queue.Count) return false;
            var order = Queue.Select(j => j.SkillId).ToList();
            order.RemoveAt(index); order.Insert(target, id);
            var reachable = new HashSet<string>(Completed);
            foreach (string skill in order)
            {
                ResearchItem item;
                if (!Items.TryGetValue(skill, out item) || item.Prerequisites.Any(p => !reachable.Contains(p))) return false;
                reachable.Add(skill);
            }
            return true;
        }
        public void Move(string id, int direction)
        {
            if (!CanMove(id, direction)) return;
            var order = Queue.Select(j => j.SkillId).ToList();
            int index = order.IndexOf(id);
            order.RemoveAt(index); order.Insert(index + direction, id);
            Send("reorder", order: order);
        }
        public List<string> AffectedByCancellation(string id)
        {
            var affected = new HashSet<string> { id };
            foreach (var job in Queue)
            {
                ResearchItem item;
                if (Items.TryGetValue(job.SkillId, out item) && item.Prerequisites.Any(affected.Contains)) affected.Add(job.SkillId);
            }
            return Queue.Where(j => affected.Contains(j.SkillId)).Select(j => j.SkillId).ToList();
        }
        public void Cancel(string id, string expected)
        {
            if (Ready && !Busy && Queue.Any(j => j.SkillId == id)) Send("cancel", id, expectedState: expected);
        }
        public string Status(ResearchItem item)
        {
            return Completed.Contains(item.Id) ? "Complete" : Queue.Any(j => j.SkillId == item.Id) ? "Queued" :
                Saved.ContainsKey(item.Id) ? "Saved" : item.Prerequisites.All(Completed.Contains) ? "Available" : "Locked";
        }
        public void Accept(ResearchReply reply)
        {
            if (pending == null || reply == null || reply.Version != ResearchProtocol.Version || reply.RequestId != pending.RequestId) return;
            var request = pending;
            string action = request.Action;
            pending = null; sent = false;
            if (!string.IsNullOrEmpty(reply.Error)) { Message = reply.Error; Revision++; nextPoll = DateTime.UtcNow.AddSeconds(5); return; }
            if (reply.ServerUtcTicks <= 0 || reply.ServerUtcTicks > DateTime.MaxValue.Ticks) return;
            offset = new DateTime(reply.ServerUtcTicks, DateTimeKind.Utc) - DateTime.UtcNow;
            Active = true; Credits = reply.Credits; CreativeResearchBypass = reply.CreativeResearchBypass;
            if (CatalogVersion != reply.CatalogVersion)
            {
                CatalogVersion = reply.CatalogVersion;
                HighestTier = 0;
                HasQuantum = HasCertifications = false;
                Items.Clear(); blockResearch.Clear(); Completed.Clear(); Certifications.Clear(); Saved.Clear(); Queue.Clear(); ActiveResearch = null; Ready = false; catalogLoaded = false; StateVersion = null;
                if (action != "catalog") { Send("catalog"); return; }
            }
            if (action == "catalog")
            {
                foreach (var item in reply.Items)
                {
                    HighestTier = Math.Max(HighestTier, item.Tier);
                    HasQuantum |= item.Quantum;
                    HasCertifications |= item.Category == "Engineering Certification";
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
                Message = "Loading Research " + (reply.Page + 1) + " / " + reply.PageCount;
                Revision++;
                if (reply.Page + 1 < reply.PageCount) Send("catalog", page: reply.Page + 1);
                else { catalogLoaded = true; Send("status"); }
                return;
            }
            if (!catalogLoaded) { Send("catalog"); return; }
            ActiveResearch = reply.ActiveResearch;
            if (action == "buyout-quote")
            {
                Queue = reply.Queue;
                if (ResearchText.ValidOffer(reply.BuyoutOffer, request.SkillId, ServerNow)) BuyoutOffered?.Invoke(reply.BuyoutOffer);
                Revision++; nextPoll = DateTime.UtcNow.AddSeconds(5); return;
            }
            if (action == "buyout-confirm" && !string.IsNullOrEmpty(reply.Message)) MyAPIGateway.Utilities.ShowNotification(reply.Message, 5000);
            if (reply.Unchanged && Ready) { Queue = reply.Queue; Revision++; nextPoll = DateTime.UtcNow.AddSeconds(5); return; }
            if (reply.Page == 0) { learnedBuffer.Clear(); savedBuffer.Clear(); }
            fetchingVersion = reply.StateVersion;
            learnedBuffer.UnionWith(reply.Completed);
            foreach (var job in reply.Suspended) savedBuffer[job.SkillId] = job;
            Queue = reply.Queue;
            if (reply.Page + 1 < reply.PageCount) { Send("status", page: reply.Page + 1); return; }
            Completed.Clear(); Completed.UnionWith(learnedBuffer);
            foreach (var award in reply.Certifications)
                if (Ready && !Certifications.ContainsKey(award.SkillId))
                {
                    ResearchItem certificate;
                    if (Items.TryGetValue(award.SkillId, out certificate))
                        MyAPIGateway.Utilities.ShowNotification("CERTIFICATION EARNED: " + certificate.Name + " | T" + certificate.Tier + " research authorised", 10000, "Green");
                }
            Certifications.Clear();
            foreach (var award in reply.Certifications) Certifications[award.SkillId] = award.CompletedUtc;
            Saved.Clear(); foreach (var pair in savedBuffer) Saved[pair.Key] = pair.Value;
            StateVersion = reply.StateVersion; Ready = catalogLoaded && Items.Count > 0;
            Message = reply.Message ?? (Queue.Count > 0 ? "Research in progress" : "Research queue empty");
            Revision++; nextPoll = DateTime.UtcNow.AddSeconds(5);
        }
        public void Stop()
        {
            pending = null; sent = false; Ready = false; Active = false; CreativeResearchBypass = false; catalogLoaded = false;
            CatalogVersion = StateVersion = fetchingVersion = null;
            HighestTier = 0;
            HasQuantum = HasCertifications = false;
            Items.Clear(); blockResearch.Clear(); Completed.Clear(); Certifications.Clear(); Saved.Clear(); Queue.Clear(); ActiveResearch = null;
            learnedBuffer.Clear(); savedBuffer.Clear(); nextPoll = DateTime.MinValue;
        }
    }
}
