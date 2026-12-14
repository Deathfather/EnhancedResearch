using System;
using System.Collections.Generic;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Input;
using VRage.Utils;

namespace EnhancedResearch.Workshop
{
    [MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
    public sealed class ResearchSession : MySessionComponentBase
    {
        private readonly WorkshopResearchClient client = new WorkshopResearchClient();
        private readonly Queue<ResearchReply> replies = new Queue<ResearchReply>();
        private readonly Queue<CompanionMessage> challenges = new Queue<CompanionMessage>();
        private readonly object inbox = new object();
        private readonly WorkshopBlockMenu blockMenu = new WorkshopBlockMenu();
        private readonly WorkshopProgressionPreview progressionPreview = new WorkshopProgressionPreview();
        private IResearchWindow window;
        private bool nativePresent, started, registered, changingLocalResearch, originalResearch, announced, unloading;
        private DateTime startup, nextQuery;
        private bool openRequested;
        private string focusRequested;

        public override void Init(MyObjectBuilder_SessionComponent component)
        {
            if (MyAPIGateway.Utilities.IsDedicated) return;
            startup = DateTime.UtcNow;
            started = true;
            MyAPIGateway.Utilities.RegisterMessageHandler(CompanionProtocol.LocalUiChannel, ReceiveLocal);
            MyAPIGateway.Utilities.MessageEnteredSender += Chat;
            QueryNative();
            if (!nativePresent) window = new ModResearchWindow(client);
            MyLog.Default.WriteLine("[Enhanced Research UI] Native ModAPI window initialized; waiting for the server. No client plugin required.");
        }

        private void QueryNative()
        {
            MyAPIGateway.Utilities.SendModMessage(CompanionProtocol.LocalUiChannel, "query-native");
            nextQuery = DateTime.UtcNow.AddSeconds(5);
        }
        private void ReceiveLocal(object message)
        {
            if (message as string != "native-present") return;
            nativePresent = true;
            window?.Suspend();
            UnregisterNetwork();
            blockMenu.Restore();
            progressionPreview.Restore();
            RestoreLocalResearch();
            client.Stop();
            MyLog.Default.WriteLine("[Enhanced Research UI] Native companion detected; Workshop UI is standing by.");
        }

        public override void UpdateBeforeSimulation()
        {
            if (!started || unloading || MyAPIGateway.Session == null || MyAPIGateway.Multiplayer == null) return;
            try
            {
                if (!nativePresent && DateTime.UtcNow >= nextQuery) QueryNative();
                if (nativePresent || window == null) return;
                if (!registered && DateTime.UtcNow - startup > TimeSpan.FromSeconds(3))
                {
                    MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ResearchProtocol.Channel, Receive);
                    MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(CompanionProtocol.Channel, ReceiveChallenge);
                    registered = true;
                }
                if (!registered) return;
                lock (inbox)
                {
                    while (challenges.Count > 0)
                        MyAPIGateway.Multiplayer.SendMessageToServer(CompanionProtocol.Channel,
                            ResearchProtocol.Encode(new CompanionMessage { Challenge = challenges.Dequeue().Challenge }));
                    while (replies.Count > 0) client.Accept(replies.Dequeue());
                }
                client.Tick();
                var character = MyAPIGateway.Session.Player?.Character;
                if (!AllowResearchWindow(character != null && !character.IsDead)) return;
                var gui = MyAPIGateway.Gui;
                bool nativeScreen = gui.IsCursorVisible || gui.ChatEntryVisible;
                bool toolbarOpen = IsToolbarScreen(gui.ActiveGamePlayScreen);
                if (client.Ready && !MyAPIGateway.Multiplayer.IsServer)
                {
                    blockMenu.Apply(client);
                    progressionPreview.Apply(client, !MyAPIGateway.Session.CreativeMode);
                    // The old build-to-unlock model is not authoritative. Enabled flags filter G to learned groups.
                    if (!changingLocalResearch)
                    {
                        originalResearch = MyAPIGateway.Session.SessionSettings.EnableResearch;
                        changingLocalResearch = true;
                    }
                    MyAPIGateway.Session.SessionSettings.EnableResearch = false;
                }
                if (client.Ready && !announced)
                {
                    announced = true;
                    MyAPIGateway.Utilities.ShowNotification("Enhanced Research ready. Alt+R opens research; /research works too.", 7000);
                    MyLog.Default.WriteLine("[Enhanced Research UI] Server catalog loaded: " + client.Items.Count + " definitions. Existing player profile connected.");
                }
                bool shortcut = MyAPIGateway.Input.IsAnyAltKeyPressed() && MyAPIGateway.Input.IsNewKeyPressed(MyKeys.R);
                bool clicked = (window as ModResearchWindow)?.PollToolbarLauncher(gui, toolbarOpen) == true;
                if (clicked || ((!nativeScreen || toolbarOpen) && shortcut)) openRequested = true;
                CheckPlacement(nativeScreen);
                if ((!nativeScreen || toolbarOpen) && openRequested)
                {
                    openRequested = false;
                    MyAPIGateway.CubeBuilder?.Deactivate();
                    if (focusRequested != null) { window.FocusBlock(focusRequested); focusRequested = null; }
                    else window.Toggle();
                }
                window.Tick(toolbarOpen);
            }
            catch (Exception error)
            {
                blockMenu.Restore();
                progressionPreview.Restore();
                MyLog.Default.WriteLine("[Enhanced Research UI] Stopped safely: " + error);
                window?.Suspend();
                UnregisterNetwork(); RestoreLocalResearch(); client.Stop();
                started = false;
                MyAPIGateway.Utilities.ShowNotification("Research UI encountered an error. Reconnect after the server mods finish loading.", 8000, "Red");
            }
        }
        internal static bool IsToolbarScreen(string name)
        {
            return !string.IsNullOrEmpty(name) && (name == "MyGuiScreenCubeBuilder" || name == "CubeBuilder" ||
                name.IndexOf("ToolbarConfig", StringComparison.Ordinal) >= 0);
        }
        internal bool AllowResearchWindow(bool hasLivingCharacter)
        {
            if (hasLivingCharacter) return true;
            openRequested = false;
            focusRequested = null;
            if (window?.Visible == true) window.Suspend();
            return false;
        }

        private void CheckPlacement(bool nativeScreen)
        {
            if (!client.Ready || nativeScreen || window.Visible || MyAPIGateway.CubeBuilder == null || !MyAPIGateway.CubeBuilder.IsActivated) return;
            // Activating a toolbar slot or scrolling its variants is not a placement attempt.
            if (!MyAPIGateway.Input.IsNewGameControlPressed(MyControlsSpace.PRIMARY_TOOL_ACTION)) return;
            var definition = MyCubeBuilder.Static?.CubeBuilderState?.CurrentBlockDefinition;
            if (definition == null) return;
            string id = definition.Id.ToString();
            var item = client.ForBlock(id);
            if (!ResearchText.NeedsResearchPrompt(client.Ready, item != null, item != null && client.Completed.Contains(item.Id), client.CanBypassResearch)) return;
            MyAPIGateway.CubeBuilder.Deactivate();
            client.Message = ResearchText.UnknownTechnology;
            client.Revision++;
            MyAPIGateway.Utilities.ShowNotification(client.Message, 3500, "Red");
            focusRequested = id; openRequested = true;
        }

        private bool Trusted(ulong sender, bool fromServer, byte[] data, int maximum)
        {
            return registered && fromServer && MyAPIGateway.Multiplayer != null && sender == MyAPIGateway.Multiplayer.ServerId &&
                data != null && data.Length > 0 && data.Length <= maximum;
        }
        private void Receive(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!Trusted(sender, fromServer, data, ResearchProtocol.MaximumPacketBytes)) return;
            try
            {
                var reply = ResearchProtocol.Decode<ResearchReply>(data);
                lock (inbox) if (replies.Count < 16) replies.Enqueue(reply);
            }
            catch (Exception error) { MyLog.Default.WriteLine("[Enhanced Research UI] Rejected reply: " + error.Message); }
        }
        private void ReceiveChallenge(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!Trusted(sender, fromServer, data, CompanionProtocol.MaximumBytes)) return;
            try
            {
                var check = ResearchProtocol.Decode<CompanionMessage>(data);
                Guid challenge;
                if (check.Version != 1 || check.ResearchVersion != ResearchProtocol.Version ||
                    !Guid.TryParseExact(check.Challenge, "N", out challenge) || challenge == Guid.Empty) return;
                lock (inbox) if (challenges.Count < 4) challenges.Enqueue(check);
            }
            catch (Exception error) { MyLog.Default.WriteLine("[Enhanced Research UI] Rejected challenge: " + error.Message); }
        }
        private void Chat(ulong sender, string text, ref bool send)
        {
            if (nativePresent || (text ?? "").Trim().ToLowerInvariant() != "/research") return;
            send = false;
            if (window != null) openRequested = true;
            else MyAPIGateway.Utilities.ShowMessage("Research", "Research is still connecting. Let the server mods finish loading.");
        }
        private void RestoreLocalResearch()
        {
            if (changingLocalResearch && MyAPIGateway.Session != null)
                MyAPIGateway.Session.SessionSettings.EnableResearch = originalResearch;
            changingLocalResearch = false;
        }
        private void UnregisterNetwork()
        {
            if (registered && MyAPIGateway.Multiplayer != null)
            {
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ResearchProtocol.Channel, Receive);
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(CompanionProtocol.Channel, ReceiveChallenge);
            }
            registered = false;
            lock (inbox) { replies.Clear(); challenges.Clear(); }
        }
        protected override void UnloadData()
        {
            unloading = true;
            if (!started && MyAPIGateway.Utilities.IsDedicated) return;
            window?.Suspend();
            UnregisterNetwork(); RestoreLocalResearch(); client.Stop();
            blockMenu.Restore();
            progressionPreview.Restore();
            MyAPIGateway.Utilities.UnregisterMessageHandler(CompanionProtocol.LocalUiChannel, ReceiveLocal);
            MyAPIGateway.Utilities.MessageEnteredSender -= Chat;
            window = null;
        }
        public override void Draw()
        {
            if (!started || unloading || nativePresent || MyAPIGateway.Session == null) return;
            var screen = window as ModResearchWindow;
            screen?.DrawHud();
        }
    }
}
