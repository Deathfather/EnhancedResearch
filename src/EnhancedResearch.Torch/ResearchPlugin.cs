using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnhancedResearch.Core;
using EnhancedResearch.Shared;
using EnhancedWeldersGrinders;
using HarmonyLib;
using NLog;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Torch;
using Torch.API;
using Torch.API.Session;
using Torch.API.Plugins;
using Torch.API.Managers;
using Torch.Commands;
using System.Windows.Controls;
using VRage.Game;
using VRage.GameServices;
using VRage.Network;
using Sandbox.Game.Entities;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace EnhancedResearch.Torch
{
    public sealed class ResearchPlugin : TorchPluginBase, IWpfPlugin
    {
        internal static ResearchPlugin Instance;
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private readonly ConcurrentQueue<Tuple<ulong, ResearchRequest>> requests = new ConcurrentQueue<Tuple<ulong, ResearchRequest>>();
        private readonly Dictionary<ulong, DateTime> lastMessage = new Dictionary<ulong, DateTime>();
        private readonly object messageGate = new object();
        private ITorchSessionManager sessions;
        private Harmony harmony;
        internal CatalogBuilder Catalog;
        internal PaidResearchService Research;
        private PlayerResearchRepository repository;
        private ResearchEngine engine;
        private ResearchPresenceClock presence;
        private MyMultiplayerBase trainingMultiplayer;
        private readonly ConcurrentQueue<ulong> trainingWarmups = new ConcurrentQueue<ulong>();
        private DateTime nextTrainingUpdate;
        private Task trainingCheckpoint;
        private bool networkRegistered;
        private bool loadingFailed;
        private ServerSettings settings;
        private UpgradeService upgrades;
        internal ShipWelderUpgrades ShipWelders;
        private CompanionAccess companion;
        private UserControl configurationControl;
        private ShipToolsHost shipTools;
        private static readonly Guid StandaloneShipToolsId = new Guid("9e566c17-06dc-4cae-a024-f39c34b1f723");
        private readonly Dictionary<ulong, PendingQueueEdit> pendingQueueEdits = new Dictionary<ulong, PendingQueueEdit>();
        private readonly Dictionary<ulong, BuyoutQuote> buyoutQuotes = new Dictionary<ulong, BuyoutQuote>();

        private sealed class BuyoutQuote
        {
            public ResearchBuyoutOffer Offer;
            public string StateVersion;
            public string RequestId;
            public long IdentityId;
        }

        private sealed class PendingQueueEdit
        {
            public ResearchRequest Request;
            public Task<PlayerProgress> Save;
        }

        public UserControl GetControl()
        {
            // Torch calls this on its UI thread; never create WPF controls during server Init.
            if (configurationControl != null) return configurationControl;
            var researchControl = new ConfigurationControl(
                new ServerSettingsStore(Path.Combine(StoragePath, "EnhancedResearch.Settings.xml")));
            if (shipTools == null) return configurationControl = researchControl;
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Research", Content = researchControl });
            tabs.Items.Add(new TabItem { Header = "Welders & Grinders", Content = shipTools.GetControl() });
            return configurationControl = new UserControl { Content = tabs };
        }

        public override void Init(ITorchBase torch)
        {
            base.Init(torch);
            Instance = this;
            IsReloadable = false;
            var startup = new ServerSettingsStore(Path.Combine(StoragePath, "EnhancedResearch.Settings.xml")).Load();
            WorkshopInterfaces.Configure(startup);
            sessions = (ITorchSessionManager)torch.Managers.GetManager(typeof(ITorchSessionManager));
            sessions.SessionStateChanged += SessionChanged;
            harmony = new Harmony("EnhancedResearch.Server.v1");
            InstallPatches(harmony);
            var plugins = (IPluginManager)torch.Managers.GetManager(typeof(IPluginManager));
            if (plugins?.Plugins.ContainsKey(StandaloneShipToolsId) == true)
                Log.Warn("Using the installed Welders & Grinders plugin. Embedded ship tools will start when the separate plugin is removed.");
            else
            {
                shipTools = new ShipToolsHost(StoragePath);
                shipTools.Initialize();
            }
            Log.Info("Enhanced Research initialized; native Workshop content loading enabled; waiting for world.");
        }

        private static void InstallPatches(Harmony harmony)
        {
            WorkshopInterfaces.Install(harmony);
            ShipWelderUpgrades.Install(harmony);
            harmony.Patch(AccessTools.Method(typeof(MySession), "GetCheckpoint", new[] { typeof(string), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(ResearchBankAdapter), "CheckpointPrefix"),
                postfix: new HarmonyMethod(typeof(ResearchBankAdapter), "CheckpointPostfix"),
                finalizer: new HarmonyMethod(typeof(ResearchBankAdapter), "CheckpointFinalizer"));
            harmony.Patch(AccessTools.Method(typeof(MyReplicationServer), "OnClientReady",
                new[] { typeof(Endpoint), typeof(ClientReadyDataMsg).MakeByRefType() }),
                postfix: new HarmonyMethod(typeof(ResearchPlugin), nameof(CompanionReadyPostfix)));
            var canUse = AccessTools.Method(typeof(MySessionComponentResearch), "CanUse", new[] { typeof(long), typeof(MyDefinitionId) });
            harmony.Patch(canUse, prefix: new HarmonyMethod(typeof(ResearchPlugin), nameof(CanUsePrefix)));
            harmony.Patch(AccessTools.Method(typeof(MySessionComponentResearch), "OnBlockBuilt"),
                prefix: new HarmonyMethod(typeof(ResearchPlugin), nameof(BlockBuiltPrefix)));
            harmony.Patch(AccessTools.Method(typeof(MyCubeGrid), "BuildBlocksRequest"),
                prefix: new HarmonyMethod(typeof(ResearchPlugin), nameof(BatchBuildPrefix)));
            harmony.Patch(AccessTools.Method(typeof(MyCubeGrid), "BuildBlocksAreaRequest"),
                prefix: new HarmonyMethod(typeof(ResearchPlugin), nameof(AreaBuildPrefix)));
            harmony.Patch(AccessTools.Method(typeof(MyCubeGrid), "BuildBlockRequestInternal"),
                prefix: new HarmonyMethod(typeof(ResearchPlugin), nameof(SingleBuildPrefix)));
        }

        private void SessionChanged(ITorchSession session, TorchSessionState state)
        {
            if (state == TorchSessionState.Loaded)
            {
                try
                {
                    MySession.Static.Settings.EnableResearch = true;
                    string config = Path.Combine(StoragePath, "EnhancedResearch.Settings.xml");
                    settings = File.Exists(config) ? StateFiles.Read<ServerSettings>(config) : new ServerSettings();
                    settings.Validate();
                    companion = new CompanionAccess(settings.Companion);
                    if (!File.Exists(config)) StateFiles.Write(config, settings);
                    Catalog = new CatalogBuilder(settings);
                    if (settings.OnlineResearchMultiplier != 1)
                        presence = new ResearchPresenceClock(settings.OnlineResearchMultiplier, settings.OfflineResearchGraceSeconds);
                    engine = new ResearchEngine(Catalog.Catalog, settings.Timing, Catalog.PreviousEngine, presence);
                    string root = Path.Combine(MySession.Static.CurrentPath, "EnhancedResearch");
                    var publishedCatalogs = new PublishedCatalogHistory(root, Catalog.Catalog.Version);
                    if (Catalog.PreviousEngine != null)
                        StateFiles.Write(Path.Combine(root, "CatalogBeforeGroups.xml"), new CatalogSnapshot {
                            Version = Catalog.PreviousEngine.Catalog.Version, Timing = settings.Timing, Pricing = settings.Pricing,
                            Skills = Catalog.PreviousEngine.Catalog.Skills.ToList() });
                    StateFiles.Write(Path.Combine(root, "CatalogSnapshot.xml"), new CatalogSnapshot {
                        Version = Catalog.Catalog.Version, Timing = settings.Timing, Pricing = settings.Pricing, Skills = Catalog.Catalog.Skills.ToList() });
                    repository = PlayerResearchRepository.WithPublishedCatalogHistory(Path.Combine(root, "Players"), engine,
                        publishedCatalogs.Find);
                    Research = new PaidResearchService(engine, repository);
                    StartPresence();
                    upgrades = new UpgradeService(Catalog, Research, settings);
                    ShipWelders = new ShipWelderUpgrades(upgrades, Research, settings, CompanionAllowed);
                    MySession.Static.Settings.EnableResearch = true;
                    MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ResearchProtocol.Channel, Receive);
                    networkRegistered = true;
                    Log.Info("Enhanced Research ready: {0} research entries covering {1} blocks, catalog {2}. Construction gives no progress.",
                        Catalog.Items.Count, Catalog.Items.Sum(i => i.Blocks.Count), Catalog.Catalog.Version);
                    Log.Info("Enhanced integration: {0}; {1} recognized source definitions. All other blocks use standalone base research.",
                        settings.EnableEnhancedIntegration ? "auto-detect" : "disabled", Catalog.EnhancedDefinitionCount);
                    Log.Info("Research multipliers: each tier {0}x time / {1}x SC; Quantum {2}x time / {3}x SC. {4} Quantum definitions.",
                        settings.Timing.TierMultiplier, settings.Pricing.TierMultiplier, settings.Timing.QuantumMultiplier,
                        settings.Pricing.QuantumMultiplier, Catalog.Items.Count(i => i.Quantum));
                    Log.Info("Research uses T0 construction effort as baseline; PCU is diagnostic only. {0} installed blocks are free across their tier families.",
                        Catalog.Definitions.Keys.Count(Catalog.FreeDefinitions.Contains));
                    Log.Info("Queue edits use background per-player atomic storage; reordering never saves the world.");
                    Log.Info("Research purchases use Players/<SteamID>/profile.json with a durable payment journal; purchases never request a world save.");
                    Log.Info("Research speed: {0}x online and for {1}s after disconnect, then 1x offline.",
                        settings.OnlineResearchMultiplier, settings.OfflineResearchGraceSeconds);
                    foreach (string component in Catalog.FallbackComponents)
                        Log.Warn("Research component value estimate (missing economy price/recipe): {0}", component);
                    foreach (string branch in Catalog.StandaloneBranches)
                        Log.Warn("Standalone research branch: {0}", branch);
                    foreach (string warning in Catalog.CompatibilityWarnings) Log.Warn("Research compatibility: {0}", warning);
                }
                catch (Exception error)
                {
                    loadingFailed = true;
                    Log.Error(error, "Enhanced Research did not initialize. Player research/build checks fail closed.");
                }
            }
            try
            {
                shipTools?.SessionChanged(session, state);
                if (shipTools != null && state == TorchSessionState.Loaded)
                {
                    var commands = (CommandManager)session.Managers.GetManager(typeof(CommandManager));
                    commands?.RegisterCommandModule(typeof(ShipToolsCommands), this);
                }
            }
            finally
            {
                if (state == TorchSessionState.Unloading || state == TorchSessionState.Unloaded) Unload();
            }
        }

        private void Receive(ushort channel, byte[] bytes, ulong sender, bool fromServer)
        {
            if (fromServer || sender == 0 || bytes == null || bytes.Length > ResearchProtocol.MaximumPacketBytes) return;
            lock (messageGate)
            {
                DateTime previous;
                if (lastMessage.TryGetValue(sender, out previous) && DateTime.UtcNow - previous < TimeSpan.FromMilliseconds(40)) return;
                if (requests.Count > 128) return;
                lastMessage[sender] = DateTime.UtcNow;
            }
            try
            {
                var request = ResearchProtocol.Decode<ResearchRequest>(bytes);
                Guid id;
                if (request.Version != ResearchProtocol.Version || !Guid.TryParseExact(request.RequestId, "N", out id) ||
                    id == Guid.Empty || (request.SkillId != null && request.SkillId.Length > 1024)) return;
                requests.Enqueue(Tuple.Create(sender, request));
            }
            catch (Exception error) { Log.Warn("Rejected malformed research packet: {0}", error.Message); }
        }

        public override void Update()
        {
            try { shipTools?.Update(); }
            catch (Exception error) { Log.Error(error, "Welders & Grinders update failed."); }
            companion?.Update();
            if (Research == null) return;
            CompleteQueueEdits();
            Tuple<ulong, ResearchRequest> request;
            for (int i = 0; i < 4 && requests.TryDequeue(out request); i++)
            {
                Handle(request.Item1, request.Item2);
                // Keep simultaneous buyers from stacking multiple durable purchases into one simulation tick.
                if (request.Item2.Action == "enroll" || request.Item2.Action == "buyout-confirm") break;
            }
            UpdateTraining();
            ShipWelders?.Update();
        }

        private void StartPresence()
        {
            if (presence == null) return;
            trainingMultiplayer = MyMultiplayer.Static;
            trainingMultiplayer.ClientJoined += TrainingJoined;
            trainingMultiplayer.ClientLeft += TrainingLeft;
            foreach (var id in trainingMultiplayer.Members.ToArray())
            {
                TrainingJoined(id, null);
                QueueTrainingWarmup(id);
            }
        }

        private void TrainingJoined(ulong id, string name)
        {
            if (id != 0 && id != trainingMultiplayer?.ServerId) presence?.Join(id, DateTime.UtcNow);
        }

        private void TrainingLeft(ulong id, MyChatMemberStateChangeEnum change)
        {
            presence?.Leave(id, DateTime.UtcNow);
        }

        private void QueueTrainingWarmup(ulong id)
        {
            if (presence != null && id != 0 && id != trainingMultiplayer?.ServerId && trainingWarmups.Count < 256)
                trainingWarmups.Enqueue(id);
        }

        private void UpdateTraining()
        {
            if (presence == null) return;
            DateTime now = DateTime.UtcNow;
            if (now < nextTrainingUpdate) return;
            nextTrainingUpdate = now.AddSeconds(1);
            if (trainingWarmups.TryDequeue(out ulong id))
            {
                try
                {
                    if (MySession.Static.Players.TryGetPlayerBySteamId(id)?.Identity != null && repository.HasSavedProfile(id))
                        Research.Read(id);
                }
                catch (Exception error) { Log.Debug(error, "Research clock will load on the next normal request for Steam ID {0}.", id); }
            }
            if (trainingCheckpoint != null && !trainingCheckpoint.IsCompleted) return;
            if (trainingCheckpoint?.IsFaulted == true)
                Log.Warn(trainingCheckpoint.Exception, "Could not checkpoint boosted research; queued work has not been discarded.");
            trainingCheckpoint = null;
            try { trainingCheckpoint = repository.CheckpointTrainingAsync(); }
            catch (Exception error) { Log.Warn(error, "Could not schedule an accelerated research checkpoint."); }
        }

        private void Handle(ulong sender, ResearchRequest request)
        {
            var player = MySession.Static.Players.TryGetPlayerBySteamId(sender);
            if (player == null || player.Identity == null) return;
            PendingQueueEdit pendingEdit;
            if (pendingQueueEdits.TryGetValue(sender, out pendingEdit) && pendingEdit.Request.RequestId == request.RequestId)
                return;
            var reply = CreateReply(request);
            try
            {
                if (!CompanionAllowed(sender)) throw new InvalidOperationException(settings.Companion.AllowWorkshopUi ?
                    "Waiting for your Research interface. Let the server mods load, or enable the native companion and reconnect." :
                    "Enable the required Enhanced Research companion in Pulsar and reconnect.");
                if (request.Action == "status")
                {
                    Research.FillStatus(sender, request, reply, presence, settings.AllowResearchBuyout);
                    try { reply.Credits = MyBankingSystem.GetBalance(player.Identity.IdentityId); }
                    catch
                    {
                        // The v3 error reply has no progress payload when the balance lookup fails.
                        reply = CreateReply(request);
                        throw;
                    }
                    SendReply(sender, reply);
                    return;
                }
                var progress = Research.Read(sender);
                if (request.Action == "catalog")
                {
                    reply.PageCount = Catalog.Pages.Count;
                    if (request.Page < 0 || request.Page >= reply.PageCount) throw new ArgumentException("Invalid catalog page.");
                    reply.Page = request.Page;
                    reply.Items = Catalog.Pages[request.Page];
                }
                else if (request.Action == "enroll")
                {
                    if (request.CatalogVersion != Catalog.Catalog.Version) throw new InvalidOperationException("Research catalog changed. Reconnect.");
                    progress = Research.Enroll(sender, player.Identity.IdentityId, request.SkillId, request.RequestId);
                    reply.Message = "Research queued.";
                }
                else if (request.Action == "buyout-quote" || request.Action == "buyout-confirm")
                {
                    if (request.CatalogVersion != Catalog.Catalog.Version) throw new InvalidOperationException("Research catalog changed. Reconnect.");
                    if (string.IsNullOrEmpty(request.SkillId)) throw new ArgumentException("Select the active technology first.");
                    RequireBuyout(sender);
                    long identity = player.Identity.IdentityId;
                    if (request.Action == "buyout-quote") reply.BuyoutOffer = QuoteBuyout(sender, identity, progress, request.SkillId, request.RequestId);
                    else
                    {
                        reply.Message = ConfirmBuyout(sender, identity, request.Confirmation, request.SkillId);
                        progress = Research.Read(sender);
                    }
                }
                else if (request.Action == "upgrade-preview") upgrades.Preview(sender, request, reply);
                else if (request.Action == "welder-mode" || request.Action == "welder-status") ShipWelders.Handle(sender, request, reply);
                else if (request.Action == "reorder" || request.Action == "cancel" || request.Action == "resume")
                {
                    if (request.CatalogVersion != Catalog.Catalog.Version) throw new InvalidOperationException("Research catalog changed. Reconnect.");
                    if (pendingQueueEdits.ContainsKey(sender)) throw new InvalidOperationException("Your queue is being saved. Try again shortly.");
                    pendingQueueEdits.Add(sender, new PendingQueueEdit { Request = request,
                        Save = request.Action == "cancel" ? Research.CancelAsync(sender, request.StateVersion, request.SkillId) :
                            request.Action == "resume" ? Research.ResumeAsync(sender, request.StateVersion, request.SkillId) :
                            Research.ReorderAsync(sender, request.StateVersion, request.QueueOrder) });
                    return;
                }
                else if (request.Action == "upgrade-confirm")
                {
                    upgrades.Execute(sender, request.Confirmation);
                    reply.Message = "Upgrade completed; original components refunded to connected cargo.";
                }
                else if (request.Action != "hello") throw new ArgumentException("Unknown research action.");
                reply.Credits = MyBankingSystem.GetBalance(player.Identity.IdentityId);
                // Completed IDs are paged independently so even a fully researched catalog stays under the network limit.
                if (request.Action != "catalog")
                {
                    FillProgress(reply, request, progress);
                }
            }
            catch (Exception error)
            {
                reply.Error = error.Message;
                Log.Warn(error, "Research request failed for Steam ID {0} ({1}).", sender, request.Action);
            }
            SendReply(sender, reply);
        }

        private ResearchReply CreateReply(ResearchRequest request)
        {
            return new ResearchReply { RequestId = request.RequestId, Action = request.Action,
                CatalogVersion = Catalog.Catalog.Version, ServerUtcTicks = DateTime.UtcNow.Ticks };
        }

        private void CompleteQueueEdits()
        {
            foreach (var entry in pendingQueueEdits.Where(p => p.Value.Save.IsCompleted).Take(4).ToArray())
            {
                pendingQueueEdits.Remove(entry.Key);
                var pending = entry.Value;
                var reply = new ResearchReply { RequestId = pending.Request.RequestId, Action = pending.Request.Action,
                    CatalogVersion = Catalog.Catalog.Version };
                try
                {
                    var progress = pending.Save.GetAwaiter().GetResult();
                    var player = MySession.Static.Players.TryGetPlayerBySteamId(entry.Key);
                    if (player == null || player.Identity == null) continue;
                    reply.Credits = MyBankingSystem.GetBalance(player.Identity.IdentityId);
                    reply.Message = pending.Request.Action == "cancel" ? "Research removed from queue; payment and progress saved." :
                        pending.Request.Action == "resume" ? "Research resumed; no additional charge." : "Queue updated; saved research time retained.";
                    FillProgress(reply, pending.Request, progress);
                    Log.Debug("Saved queue revision {0} for Steam ID {1} ({2}).", progress.QueueRevision, entry.Key, pending.Request.Action);
                }
                catch (Exception error)
                {
                    reply.Error = pending.Save.IsFaulted ? "Queue was not changed: " + error.Message :
                        "Queue saved, but confirmation failed. Refresh: " + error.Message;
                    Log.Warn(error, "Research queue write/response failed for Steam ID {0}.", entry.Key);
                }
                SendReply(entry.Key, reply);
            }
        }

        internal string Buyout(ulong steamId, long identityId, string token)
        {
            RequireBuyout(steamId);
            if (token != null) return ConfirmBuyout(steamId, identityId, token, null);
            var offer = QuoteBuyout(steamId, identityId, Research.Read(steamId), null, null);
            return "Finish " + Catalog.Catalog.Get(offer.SkillId).Name + " for up to " + offer.Credits.ToString("N0") +
                " SC. Confirm with !research confirm " + offer.Token + " before the quote expires.";
        }

        private void RequireBuyout(ulong steamId)
        {
            if (Research == null || loadingFailed || !settings.AllowResearchBuyout)
                throw new InvalidOperationException("Space Credit research buyouts are not available on this server.");
            if (!CompanionAllowed(steamId)) throw new InvalidOperationException("Open Research or reconnect once your Research interface has loaded.");
            if (pendingQueueEdits.ContainsKey(steamId)) throw new InvalidOperationException("Your queue is being saved. Try again shortly.");
        }

        private ResearchBuyoutOffer QuoteBuyout(ulong steamId, long identityId, PlayerProgress progress, string expectedSkill, string requestId)
        {
            var active = progress.Queue.FirstOrDefault();
            if (active == null || (expectedSkill != null && active.SkillId != expectedSkill))
                throw new InvalidOperationException("The active research changed. Request a new quote.");
            var state = ResearchStateVersion.For(progress);
            DateTime now = DateTime.UtcNow;
            if (requestId != null && buyoutQuotes.TryGetValue(steamId, out var previous) && previous.RequestId == requestId &&
                previous.IdentityId == identityId && previous.StateVersion == state && previous.Offer.SkillId == active.SkillId && previous.Offer.ExpiresUtcTicks > now.Ticks)
                return previous.Offer;
            long cost = Research.QuoteFinish(steamId, active.SkillId);
            foreach (ulong expired in buyoutQuotes.Where(p => p.Value.Offer.ExpiresUtcTicks <= now.Ticks).Select(p => p.Key).ToArray())
                buyoutQuotes.Remove(expired);
            var offer = new ResearchBuyoutOffer { Token = Guid.NewGuid().ToString("N"), SkillId = active.SkillId, Credits = cost,
                ExpiresUtcTicks = now.AddSeconds(60).Ticks };
            buyoutQuotes[steamId] = new BuyoutQuote { Offer = offer, StateVersion = state, IdentityId = identityId, RequestId = requestId };
            return offer;
        }

        private string ConfirmBuyout(ulong steamId, long identityId, string token, string expectedSkill)
        {
            if (!buyoutQuotes.TryGetValue(steamId, out var quote) || quote.IdentityId != identityId || quote.Offer.Token != token ||
                (expectedSkill != null && quote.Offer.SkillId != expectedSkill) || DateTime.UtcNow.Ticks >= quote.Offer.ExpiresUtcTicks)
            {
                throw new InvalidOperationException("That quote is no longer valid. Request a new Finish Now quote.");
            }
            var offer = quote.Offer;
            // Keep the token until expiry; the payment journal makes retransmitted confirmations idempotent.
            long charged = Research.FinishActive(steamId, identityId, offer.SkillId, quote.StateVersion, offer.Token, offer.Credits);
            return Catalog.Catalog.Get(offer.SkillId).Name + " finished for " + charged.ToString("N0") + " SC.";
        }

        internal static void ReportBuyoutFailure(Exception error) => Log.Warn(error, "Could not finish the research buyout.");

        private void FillProgress(ResearchReply reply, ResearchRequest request, PlayerProgress progress)
        {
            ResearchProgressReply.Fill(reply, request, progress, engine, presence, settings.AllowResearchBuyout, DateTime.UtcNow);
        }

        private static void SendReply(ulong sender, ResearchReply reply)
        {
            reply.ServerUtcTicks = DateTime.UtcNow.Ticks;
            reply.CreativeResearchBypass = EnhancedResearch.Shared.ResearchAdminAccess.CanBypassResearch(sender);
            try { MyAPIGateway.Multiplayer.SendMessageTo(ResearchProtocol.Channel, ResearchProtocol.Encode(reply), sender); }
            catch (Exception error) { Log.Warn(error, "Could not send research response."); }
        }

        private static bool CanUsePrefix(long identityId, MyDefinitionId id, ref bool __result)
        {
            var self = Instance;
            if (self == null || (self.Research == null && !self.loadingFailed)) return true;
            __result = false;
            try
            {
                ulong steamId = MySession.Static.Players.TryGetSteamId(identityId);
                if (!MyEventContext.Current.IsLocallyInvoked && MyEventContext.Current.Sender.Value != 0)
                    steamId = MyEventContext.Current.Sender.Value;
                // NPCs do not share a human player's research account.
                __result = steamId == 0 || (self.CompanionAllowed(steamId) && self.Research != null && self.Research.CanUse(steamId, DefinitionIds.Key(id)));
            }
            catch (Exception error) { Log.Error(error, "Research authorization failed."); }
            return false;
        }

        internal bool CanAuthorizeTools => Research != null && !loadingFailed;

        internal bool AuthorizeIdentity(long identityId, MyDefinitionId id)
        {
            if (!CanAuthorizeTools || identityId <= 0) return false;
            try
            {
                var players = MySession.Static?.Players;
                if (players == null || players.TryGetIdentity(identityId) == null) return false;
                ulong steamId = players.TryGetSteamId(identityId);
                // Missing/offline mappings must never become a blanket research exemption.
                // The native identity must exist and be positively classified as an NPC.
                if (steamId == 0) return players.IdentityIsNpc(identityId);
                var research = Research;
                return CanAuthorizeTools && CompanionAllowed(steamId) && research != null && research.CanUse(steamId, DefinitionIds.Key(id));
            }
            catch (Exception error)
            {
                Log.Error(error, "Explicit research authorization failed for identity {0}.", identityId);
                return false;
            }
        }

        private static bool BlockBuiltPrefix() { return Instance == null || (Instance.Research == null && !Instance.loadingFailed); }
        private static bool Authorize(ulong sender, MyDefinitionId id)
        {
            var self = Instance;
            if (self == null || (self.Research == null && !self.loadingFailed)) return true;
            if (sender == 0) return true;
            try { return self.CompanionAllowed(sender) && self.Research != null && self.Research.CanUse(sender, DefinitionIds.Key(id)); }
            catch (Exception error) { Log.Error(error, "Build request denied: research unavailable."); return false; }
        }
        private static bool BatchBuildPrefix(HashSet<MyCubeGrid.MyBlockLocation> locations)
        {
            if (MyEventContext.Current.IsLocallyInvoked) return true;
            return locations != null && locations.All(l => Authorize(MyEventContext.Current.Sender.Value, l.BlockDefinition));
        }
        private static bool AreaBuildPrefix(MyCubeGrid.MyBlockBuildArea area)
        {
            return MyEventContext.Current.IsLocallyInvoked || Authorize(MyEventContext.Current.Sender.Value, area.DefinitionId);
        }
        private static bool SingleBuildPrefix(MyCubeGrid.MyBlockLocation location, ulong sender)
        {
            return Authorize(MyEventContext.Current.IsLocallyInvoked ? sender : MyEventContext.Current.Sender.Value, location.BlockDefinition);
        }

        private bool CompanionAllowed(ulong sender)
        {
            return companion != null ? companion.Allowed(sender) : settings?.Companion?.Required == false;
        }

        private static void CompanionReadyPostfix(Endpoint endpointId)
        {
            if (endpointId.Index != 0) return;
            var current = Instance;
            current?.companion?.Ready(endpointId.Id.Value);
            current?.QueueTrainingWarmup(endpointId.Id.Value);
        }

        private void Unload()
        {
            if (trainingMultiplayer != null)
            {
                trainingMultiplayer.ClientJoined -= TrainingJoined;
                trainingMultiplayer.ClientLeft -= TrainingLeft;
            }
            trainingMultiplayer = null;
            presence = null;
            nextTrainingUpdate = default(DateTime);
            while (trainingWarmups.TryDequeue(out _)) { }
            companion?.Dispose();
            companion = null;
            if (networkRegistered && MyAPIGateway.Multiplayer != null)
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ResearchProtocol.Channel, Receive);
            networkRegistered = false;
            try { repository?.Dispose(); }
            catch (Exception error) { Log.Error(error, "Could not flush accelerated research progress at world shutdown."); }
            engine = null;
            trainingCheckpoint = null;
            pendingQueueEdits.Clear();
            buyoutQuotes.Clear();
            repository = null; Research = null; Catalog = null; upgrades = null; ShipWelders = null; loadingFailed = false;
            ResearchBankAdapter.Reset();
            Tuple<ulong, ResearchRequest> ignored;
            while (requests.TryDequeue(out ignored)) { }
            lock (messageGate) lastMessage.Clear();
        }
        public override void Dispose()
        {
            if (sessions != null) sessions.SessionStateChanged -= SessionChanged;
            try { shipTools?.Dispose(); }
            finally
            {
                Unload();
                harmony?.UnpatchAll("EnhancedResearch.Server.v1");
                Instance = null;
                base.Dispose();
            }
        }
    }
}
