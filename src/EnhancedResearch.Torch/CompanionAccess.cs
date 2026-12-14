using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using EnhancedResearch.Core;
using NLog;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Torch;
using Torch.Mod;
using Torch.Mod.Messages;
using VRage.GameServices;

namespace EnhancedResearch.Torch
{
    internal sealed class CompanionAccess : IDisposable
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private readonly CompanionPolicy policy;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly object gate = new object();
        private readonly Dictionary<ulong, CompanionSession> clients = new Dictionary<ulong, CompanionSession>();
        private readonly Dictionary<ulong, double> lastPacket = new Dictionary<ulong, double>();
        private readonly ConcurrentQueue<Tuple<ulong, CompanionMessage>> responses = new ConcurrentQueue<Tuple<ulong, CompanionMessage>>();
        private readonly MyMultiplayerBase multiplayer;
        private readonly ulong serverId;
        private double nextPoll;
        private bool disposed;

        public CompanionAccess(CompanionPolicy policy)
        {
            policy.Validate();
            this.policy = policy;
            multiplayer = MyMultiplayer.Static;
            if (!policy.Required)
            {
                Log.Info("Research interface requirement disabled: no companion prompts or kicks. Research unlock checks remain active.");
                return;
            }
            serverId = multiplayer.ServerId;
            multiplayer.ClientJoined += Joined;
            multiplayer.ClientLeft += Left;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(CompanionProtocol.Channel, Receive);
            foreach (ulong id in multiplayer.Members.ToArray()) Joined(id, null);
            Log.Info("Research interface required ({0}): {1}s join grace, {2}s loading limit, {3}s heartbeat timeout. No player/admin exemptions.",
                policy.AllowWorkshopUi ? "Workshop or native" : "native companion", policy.JoinGraceSeconds, policy.LoadingTimeoutSeconds, policy.HeartbeatTimeoutSeconds);
        }

        private void Joined(ulong id, string name)
        {
            if (id == 0 || id == serverId) return;
            lock (gate)
                if (!disposed)
                {
                    clients[id] = new CompanionSession(policy, clock.Elapsed.TotalSeconds);
                    lastPacket.Remove(id);
                }
        }

        private void Left(ulong id, MyChatMemberStateChangeEnum state)
        {
            lock (gate) { clients.Remove(id); lastPacket.Remove(id); }
        }

        public bool Allowed(ulong id)
        {
            if (!policy.Required || id == 0 || id == serverId) return true;
            lock (gate)
            {
                CompanionSession client;
                return !disposed && clients.TryGetValue(id, out client) && client.Allowed(clock.Elapsed.TotalSeconds);
            }
        }

        public void Ready(ulong id)
        {
            if (!policy.Required || id == 0 || id == serverId) return;
            lock (gate)
            {
                if (disposed) return;
                CompanionSession client;
                if (!clients.TryGetValue(id, out client) && multiplayer.Members.Contains(id))
                    clients.Add(id, client = new CompanionSession(policy, clock.Elapsed.TotalSeconds));
                client?.ObserveReady(clock.Elapsed.TotalSeconds);
            }
        }

        private void Receive(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (fromServer || sender == 0 || data == null || data.Length == 0 || data.Length > CompanionProtocol.MaximumBytes) return;
            lock (gate)
            {
                if (disposed || !clients.ContainsKey(sender) || responses.Count >= 128) return;
                double now = clock.Elapsed.TotalSeconds, previous;
                if (lastPacket.TryGetValue(sender, out previous) && now - previous < 1) return;
                lastPacket[sender] = now;
                try { responses.Enqueue(Tuple.Create(sender, ResearchProtocol.Decode<CompanionMessage>(data))); }
                catch (Exception error) { Log.Debug("Invalid companion response from {0}: {1}", sender, error.Message); }
            }
        }

        public void Update()
        {
            if (!policy.Required || disposed) return;
            double now = clock.Elapsed.TotalSeconds;
            Tuple<ulong, CompanionMessage> response;
            for (int i = 0; i < 32 && responses.TryDequeue(out response); i++)
            {
                lock (gate)
                {
                    CompanionSession client;
                    if (!clients.TryGetValue(response.Item1, out client)) continue;
                    bool wasAllowed = client.Allowed(now);
                    if (client.Accept(response.Item2, now) && !wasAllowed)
                        Log.Info("Enhanced Research companion verified for Steam ID {0} (protocol {1}).", response.Item1, response.Item2.Version);
                }
            }
            if (now < nextPoll) return;
            nextPoll = now + 1;
            var members = new HashSet<ulong>(multiplayer.Members.Where(id => id != 0 && id != multiplayer.ServerId));
            lock (gate)
            {
                foreach (ulong id in clients.Keys.Where(id => !members.Contains(id)).ToArray())
                { clients.Remove(id); lastPacket.Remove(id); }
                foreach (ulong id in members)
                    if (!clients.ContainsKey(id)) clients.Add(id, new CompanionSession(policy, now));
            }
            foreach (ulong id in members)
            {
                CompanionSession client;
                CompanionAction action;
                lock (gate)
                {
                    if (!clients.TryGetValue(id, out client)) continue;
                    action = client.Poll(now);
                }
                if ((action & CompanionAction.Disconnect) != 0)
                {
                    Log.Warn("Disconnecting Steam ID {0}: required Enhanced Research companion not responding. Research profile unchanged.", id);
                    // add:false avoids Keen's temporary kicked-player list; installation retries may reconnect immediately.
                    try { multiplayer.KickClient(id, true, false); }
                    catch (Exception error) { Log.Error(error, "Companion disconnect failed for {0}; will retry.", id); }
                    continue;
                }
                if ((action & CompanionAction.Challenge) != 0)
                {
                    try { MyAPIGateway.Multiplayer.SendMessageTo(CompanionProtocol.Channel,
                        ResearchProtocol.Encode(new CompanionMessage { Challenge = client.Challenge }), id); }
                    catch (Exception error) { Log.Debug("Could not send companion check to {0}: {1}", id, error.Message); }
                }
                if ((action & CompanionAction.Notice) != 0)
                {
                    try
                    {
                        ModCommunication.SendMessageTo(new DialogMessage("Enhanced Research interface required", "Setup before playing",
                            policy.Instructions(client.RemainingSeconds(now), client.Incompatible)), id);
                        long identity = MySession.Static.Players.TryGetIdentityId(id);
                        if (identity != 0) MyVisualScriptLogicProvider.SendChatMessage(
                            (policy.AllowWorkshopUi ? "Research UI not responding. Reconnect after the server mods finish downloading. Optional Pulsar: " : "Research companion required. Pulsar: ") + policy.PulsarUrl +
                            (string.IsNullOrEmpty(policy.PluginGuideUrl) ? " | Ask the server administrator for the private companion." :
                                " | Plugin guide: " + policy.PluginGuideUrl), "Enhanced Research", identity, "Red");
                        Log.Info("Sent companion installation instructions to Steam ID {0}.", id);
                    }
                    catch (Exception error) { Log.Warn(error, "Could not display companion instructions to {0}; disconnect enforcement remains active.", id); }
                }
            }
        }

        public void Dispose()
        {
            lock (gate) { disposed = true; clients.Clear(); lastPacket.Clear(); }
            if (policy.Required)
            {
                multiplayer.ClientJoined -= Joined;
                multiplayer.ClientLeft -= Left;
                MyAPIGateway.Multiplayer?.UnregisterSecureMessageHandler(CompanionProtocol.Channel, Receive);
            }
            Tuple<ulong, CompanionMessage> ignored;
            while (responses.TryDequeue(out ignored)) { }
        }
    }
}
