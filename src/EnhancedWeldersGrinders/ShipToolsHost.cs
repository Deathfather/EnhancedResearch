using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using HarmonyLib;
using NLog;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game.World;
using Torch.API.Session;

namespace EnhancedWeldersGrinders
{
    public sealed class ShipToolsHost : IDisposable
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private readonly string storagePath;
        private bool initialized;
        private volatile bool disposed;
        private Harmony harmony;
        private readonly SettingsStore store;
        private ConfigurationControl control;
        private volatile bool loaded;
        private bool patched;
        private int reload;
        private int updateQueued;
        private DateTime nextMetrics;
        private DateTime nextMaintenance;
        private DateTime nextProfileFlush;
        private QueueProfiles profiles;
        private ToolPolicies policies;
        private PlayerToolService players;
        private VanillaTerminalBridge terminal;
        private volatile string status = "Waiting for a world.";

        /// <summary>Owns the existing ship-tool module without registering a Torch plugin.</summary>
        public ShipToolsHost(string storagePath)
        {
            if (string.IsNullOrWhiteSpace(storagePath)) throw new ArgumentException("A ship-tool storage path is required.", nameof(storagePath));
            this.storagePath = Path.GetFullPath(storagePath);
            store = new SettingsStore(Path.Combine(this.storagePath, "EnhancedWeldersGrinders.Settings.xml"));
        }

        /// <summary>Installs the same native work and Research guards as the standalone plugin.</summary>
        public void Initialize()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ShipToolsHost));
            if (initialized) return;
            initialized = true;
            harmony = new Harmony(NativePatches.Owner);
            try
            {
                NativePatches.Install(harmony);
                patched = true;
            }
            catch (Exception error)
            {
                status = ResearchPatches.Installed ? "Tool optimizations unavailable; Research guards remain active. See Torch log." :
                    "Tool hooks unavailable, including Research guards. Stop the server and review the Torch log.";
                Log.Error(error, status);
            }
        }

        public UserControl GetControl()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ShipToolsHost));
            return control ?? (control = new ConfigurationControl(store, () => Interlocked.Exchange(ref reload, 1), () => status));
        }

        /// <summary>The owning plugin forwards its existing session notifications here.</summary>
        public void SessionChanged(ITorchSession session, TorchSessionState state)
        {
            if (disposed) return;
            if (!initialized) throw new InvalidOperationException("Initialize the ship-tool host before forwarding session changes.");
            if (state == TorchSessionState.Loaded)
            {
                if (loaded) return;
                loaded = true;
                profiles = new QueueProfiles(storagePath, Path.GetFullPath(MySession.Static.CurrentPath).ToUpperInvariant());
                policies = new ToolPolicies(storagePath, Path.GetFullPath(MySession.Static.CurrentPath).ToUpperInvariant());
                ApplySettings();
                terminal = new VanillaTerminalBridge(() => NativePatches.Runtime);
                players = new PlayerToolService(() => NativePatches.Runtime) { TerminalBridge = terminal };
                players.Start();
            }
            if (state == TorchSessionState.Unloading || state == TorchSessionState.Unloaded)
            {
                loaded = false;
                players?.Dispose(); players = null;
                terminal?.Dispose(); terminal = null;
                SaveProfiles(); profiles = null; policies = null;
                NativePatches.Runtime = null;
                status = "Waiting for a world.";
            }
        }

        private void ApplySettings()
        {
            if (!patched) return;
            var previous = NativePatches.Runtime;
            try
            {
                var settings = store.Load();
                profiles?.Load(); policies?.Load();
                var runtime = new ToolRuntime(settings, MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>());
                runtime.Profiles = profiles; runtime.Policies = policies;
                NativePatches.Runtime = runtime;
                NativePatches.RuntimeFailure = null;
                nextMetrics = DateTime.UtcNow.AddSeconds(settings.DiagnosticsIntervalSeconds);
                status = settings.Enabled ? "Active. " + runtime.TieredDefinitions + " tiered tool definitions; native reach, saved priorities and paint filters." : "Disabled. Native tools are unchanged.";
                Log.Info(status);
            }
            catch (Exception error)
            {
                // A preference failure must not resume unfiltered native grinding.
                if (previous != null) NativePatches.Runtime = previous;
                else NativePatches.Runtime = new ToolRuntime(new Settings(), MyDefinitionManager.Static.GetAllDefinitions().OfType<MyCubeBlockDefinition>())
                    { SuspendedReason = "Preferences could not load. Repair the settings/profile file or backup, then save/apply in Torch." };
                status = previous != null ? "Configuration failed to reload; previous tool preferences remain active. See Torch log." :
                    "Work suspended because preferences could not load. Tools remain armed. See Torch log.";
                Log.Error(error, status);
            }
        }

        public void Update()
        {
            if (disposed || !loaded) return;
            var game = MySandboxGame.Static;
            if (game == null) return;
            if (game.UpdateThread == Thread.CurrentThread) { UpdateOnGameThread(); return; }
            if (Interlocked.CompareExchange(ref updateQueued, 1, 0) != 0) return;
            try { game.Invoke(() => { Interlocked.Exchange(ref updateQueued, 0); if (loaded) UpdateOnGameThread(); }, "Enhanced ship-tool maintenance"); }
            catch (Exception error) { Interlocked.Exchange(ref updateQueued, 0); Log.Debug(error, "Ship-tool update deferred during a session transition."); }
        }

        private void UpdateOnGameThread()
        {
            if (Interlocked.Exchange(ref reload, 0) != 0 && loaded) ApplySettings();
            if (loaded)
            {
                players?.Update();
                terminal?.Update();
                if (DateTime.UtcNow >= nextProfileFlush)
                {
                    nextProfileFlush = DateTime.UtcNow.AddSeconds(2);
                    NativePatches.Runtime?.PruneCoordination();
                    SaveProfiles(false);
                }
                if (DateTime.UtcNow >= nextMaintenance)
                {
                    nextMaintenance = DateTime.UtcNow.AddMinutes(1);
                    profiles?.Prune(DateTime.UtcNow); policies?.Prune(DateTime.UtcNow);
                    SaveProfiles();
                }
            }
            if (NativePatches.RuntimeFailure != null) status = "A tool activation was skipped after an error. See Torch log; save/apply to clear.";
            var runtime = NativePatches.Runtime;
            if (runtime == null || runtime.Settings.DiagnosticsIntervalSeconds == 0 || DateTime.UtcNow < nextMetrics) return;
            Log.Info(runtime.Metrics());
            nextMetrics = DateTime.UtcNow.AddSeconds(runtime.Settings.DiagnosticsIntervalSeconds);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            loaded = false;
            try
            {
                players?.Dispose(); terminal?.Dispose(); SaveProfiles();
            }
            finally
            {
                players = null; terminal = null; profiles = null; policies = null;
                NativePatches.Runtime = null;
                harmony?.UnpatchAll(NativePatches.Owner);
            }
        }

        private void SaveProfiles(bool force = true)
        {
            try
            {
                if (force) { profiles?.Save(); policies?.Save(); }
                else { profiles?.FlushDue(DateTime.UtcNow); policies?.FlushDue(DateTime.UtcNow); }
            }
            catch (Exception error) { Log.Error(error, "Could not persist ship-tool preferences. No game-world save was requested."); }
        }
    }
}
