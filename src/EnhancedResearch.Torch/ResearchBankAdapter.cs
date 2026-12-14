using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using EnhancedResearch.Core;
using NLog;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;

namespace EnhancedResearch.Torch
{
    internal sealed class ResearchBankAdapter : IResearchBank
    {
        private static readonly object SnapshotGate = new object();
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private static bool changingBank;
        private static bool ambiguousBank;
        private static int snapshotsInProgress;

        public void EnsureAvailable()
        {
            lock (SnapshotGate)
            {
                if (ambiguousBank) throw new InvalidOperationException("Ambiguous native bank failure. Stop without saving and restore/restart before research resumes.");
                if (snapshotsInProgress != 0) throw new InvalidOperationException("World checkpoint is being copied. Try again shortly.");
            }
            if (MyAsyncSaving.InProgress) throw new InvalidOperationException("A scheduled world save is in progress. Try again shortly.");
        }

        public long IdentityFor(ulong steamId) { return MySession.Static.Players.TryGetIdentityId(steamId); }
        public long Balance(long identityId) { return MyBankingSystem.GetBalance(identityId); }

        public PaymentCheckpoint ReadCheckpoint(ulong steamId)
        {
            string value;
            return MyAPIGateway.Utilities.GetVariable(Key(steamId), out value) ? StateFiles.Parse<PaymentCheckpoint>(value) : null;
        }

        public PlayerProgress ReadLegacyCheckpoint(ulong steamId)
        {
            string value;
            return MyAPIGateway.Utilities.GetVariable("EnhancedResearch.PaymentCheckpoint.v1." + steamId, out value)
                ? StateFiles.Parse<PlayerProgress>(value) : null;
        }

        public void DebitAndCheckpoint(long identityId, long credits, PaymentCheckpoint checkpoint)
        {
            EnsureAvailable();
            if (identityId <= 0 || IdentityFor(checkpoint.SteamId) != identityId || credits < 0)
                throw new InvalidOperationException("Invalid research bank identity/charge.");
            string marker = StateFiles.Format(checkpoint);
            lock (SnapshotGate)
            {
                if (changingBank || snapshotsInProgress != 0) throw new InvalidOperationException("Reentrant research bank change rejected.");
                long before = Balance(identityId);
                if (before < credits) throw new InvalidOperationException("Insufficient Space Credits.");
                changingBank = true;
                try
                {
                    if (credits != 0)
                    {
                        bool changed;
                        try { changed = MyBankingSystem.ChangeBalance(identityId, -credits); }
                        catch
                        {
                            // A native event subscriber can throw after the debit. Stamp it if the outcome is certain.
                            long after = Balance(identityId);
                            if (after == before - credits) StoreMarker(checkpoint.SteamId, marker);
                            else if (after != before) Poison();
                            throw;
                        }
                        if (!changed) throw new InvalidOperationException("The game bank rejected the charge; the recorded request can be recovered/retried.");
                    }
                    StoreMarker(checkpoint.SteamId, marker);
                    Log.Info("Player JSON purchase ledger: Steam ID {0}, {1} receipts, debit {2} SC, balance {3}.",
                        checkpoint.SteamId, checkpoint.PaymentCount, credits, Balance(identityId));
                }
                finally { changingBank = false; }
            }
        }

        private static void StoreMarker(ulong steamId, string marker)
        {
            try { MyAPIGateway.Utilities.SetVariable(Key(steamId), marker); }
            catch { Poison(); throw; }
        }

        private static void Poison()
        {
            ambiguousBank = true;
            Log.Fatal("Native bank debit/checkpoint outcome is ambiguous. World snapshots blocked to preserve the last consistent bank checkpoint. Stop without saving, retain player JSON, and investigate before restart.");
        }

        // Also covers manual/synchronous saves and join snapshots. The lock is held only while a checkpoint is copied.
        internal static void CheckpointPrefix(ref bool __state)
        {
            Monitor.Enter(SnapshotGate);
            if (changingBank || ambiguousBank)
            {
                Monitor.Exit(SnapshotGate);
                throw new IOException("Cannot snapshot the world during an incomplete research bank transaction.");
            }
            snapshotsInProgress++;
            __state = true;
        }

        internal static Exception CheckpointFinalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                snapshotsInProgress--;
                Monitor.Exit(SnapshotGate);
            }
            return __exception;
        }

        internal static void CheckpointPostfix(MyObjectBuilder_Checkpoint __result)
        {
            // Keen retains the live variables dictionary in snapshots. Freeze our immutable string markers
            // together with the bank snapshot before an asynchronous save or join download can serialize it.
            var variables = __result?.ScriptManagerData?.variables;
            if (variables?.Dictionary != null)
                variables.Dictionary = new Dictionary<string, object>(variables.Dictionary);
        }

        internal static void Reset() { lock (SnapshotGate) { changingBank = false; ambiguousBank = false; snapshotsInProgress = 0; } }
        private static string Key(ulong steamId) { return "EnhancedResearch.PaymentLedger.v2." + steamId; }
    }
}
