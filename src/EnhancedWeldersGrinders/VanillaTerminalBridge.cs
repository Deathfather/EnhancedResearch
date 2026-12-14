using System;
using System.Collections.Generic;
using System.Threading;
using NLog;
using Sandbox.Game.Entities;
using Sandbox.Game.Weapons;
using VRage.Game.Entity;

namespace EnhancedWeldersGrinders
{
    /// <summary>
    /// Optional vanilla Custom Data panel. Every method runs on the server game thread. Native
    /// MyTerminalBlock.OnCustomDataChanged is validated by Access | Ownership before a client's edit
    /// reaches this text. Commands use the last server-rendered row mapping, never edited row labels.
    /// No custom networking, game-world save, component movement or block Enabled changes are used.
    /// </summary>
    internal sealed class VanillaTerminalBridge : IDisposable
    {
        private sealed class Entry
        {
            public long ToolId;
            public int Page = 1;
            public DateTime NextRefresh;
            public ToolSnapshot Snapshot;
            public string Result = string.Empty;
            public LinkedListNode<long> Node;
        }

        public const int MaximumRegistrations = 4096;
        public const int MaximumToolsPerTick = 32;
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private readonly Func<ToolRuntime> runtime;
        private readonly object lifecycle = new object();
        private readonly Dictionary<long, Entry> entries = new Dictionary<long, Entry>();
        private readonly LinkedList<long> scheduled = new LinkedList<long>();
        private int discoveryOffset;
        private volatile bool disposed;
        private int updateQueued;
        private DateTime nextFailureLog;

        public VanillaTerminalBridge(Func<ToolRuntime> runtime)
        { this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime)); }

        public void Enable(MyShipToolBase tool)
        {
            lock (lifecycle)
            {
                if (disposed) throw new InvalidOperationException("The ship-tool terminal panel is unavailable.");
                RequireGameThread();
                EnableOnGameThread(tool);
            }
        }

        private void EnableOnGameThread(MyShipToolBase tool)
        {
            if (disposed) throw new InvalidOperationException("The ship-tool terminal panel is unavailable.");
            ToolRuntime current = runtime();
            if (current == null || tool == null || tool.Closed || tool.MarkedForClose || tool.EntityId == 0 || !current.Handles(tool))
                throw new InvalidOperationException("This ship tool is not currently managed by Enhanced ship tools.");
            TerminalOwnedSection section; string error;
            if (!VanillaTerminalData.TryRead(tool.CustomData, out section, out error)) throw new InvalidOperationException(error);
            Entry entry;
            bool isNew = !entries.TryGetValue(tool.EntityId, out entry);
            if (!isNew && DateTime.UtcNow < entry.NextRefresh) return;
            if (isNew)
            {
                if (entries.Count >= MaximumRegistrations) throw new InvalidOperationException("The server's live ship-tool panel limit has been reached.");
                entry = new Entry { ToolId = tool.EntityId };
            }
            // Enabling or reconnecting never executes a command left in an old panel.
            entry.Result = section.Found ? "Panel refreshed. Enter a command to change the queue or filters." : "Live panel enabled.";
            Publish(tool, entry, current, section);
            if (isNew) { entry.Node = scheduled.AddLast(entry.ToolId); entries.Add(entry.ToolId, entry); }
        }

        public void Disable(MyShipToolBase tool)
        {
            lock (lifecycle)
            {
                if (disposed) throw new InvalidOperationException("The ship-tool terminal panel is unavailable.");
                RequireGameThread();
                if (tool == null) throw new ArgumentNullException(nameof(tool));
                TerminalOwnedSection section; string error;
                if (!VanillaTerminalData.TryRead(tool.CustomData, out section, out error)) throw new InvalidOperationException(error);
                if (section.Found) tool.CustomData = section.Unrelated;
                Remove(tool.EntityId);
            }
        }

        public void Update()
        {
            if (disposed) return;
            var game = Sandbox.MySandboxGame.Static;
            if (game == null) return;
            if (game.UpdateThread == Thread.CurrentThread)
            {
                lock (lifecycle) { if (!disposed) RunSafeOnGameThread(); }
                return;
            }
            if (Interlocked.CompareExchange(ref updateQueued, 1, 0) != 0) return;
            try
            {
                game.Invoke(() =>
                {
                    Interlocked.Exchange(ref updateQueued, 0);
                    lock (lifecycle)
                    {
                        // Dispose can run while an invocation waits in the game's queue. It must
                        // never reconnect a panel or access an entity after the session unloads.
                        if (disposed) return;
                        var currentGame = Sandbox.MySandboxGame.Static;
                        if (currentGame == null || currentGame.UpdateThread != Thread.CurrentThread) return;
                        RunSafeOnGameThread();
                    }
                }, "Enhanced ship-tool vanilla terminal");
            }
            catch (Exception error)
            {
                Interlocked.Exchange(ref updateQueued, 0);
                if (!disposed) Log.Debug(error, "Vanilla ship-tool panel update could not be queued during session transition.");
            }
        }

        private void RunSafeOnGameThread()
        {
            try { UpdateOnGameThread(); }
            catch (Exception error)
            {
                if (DateTime.UtcNow < nextFailureLog) return;
                nextFailureLog = DateTime.UtcNow.AddSeconds(10);
                Log.Warn(error, "Vanilla ship-tool panel refresh failed; native tool work is unchanged.");
            }
        }

        private void UpdateOnGameThread()
        {
            if (disposed) return;
            ToolRuntime current = runtime();
            if (current == null) return;
            // Half the budget can rediscover saved opt-ins among already-known tools after a restart.
            int activeBudget = Math.Min(16, scheduled.Count);
            for (int i = 0; i < activeBudget && scheduled.First != null; i++)
            {
                var node = scheduled.First; scheduled.RemoveFirst(); scheduled.AddLast(node);
                Entry entry;
                if (!entries.TryGetValue(node.Value, out entry)) continue;
                if (DateTime.UtcNow < entry.NextRefresh) continue;
                MyEntity entity;
                if (!MyEntities.TryGetEntityById(entry.ToolId, out entity) || !(entity is MyShipToolBase) || entity.Closed || entity.MarkedForClose)
                { Remove(entry.ToolId); continue; }
                try { Refresh((MyShipToolBase)entity, entry, current); }
                catch (Exception error)
                {
                    // A malformed/oversized user document is left intact and never retried each tick.
                    Remove(entry.ToolId);
                    Log.Warn(error, "Vanilla ship-tool panel stopped for entity {0}; its Custom Data was preserved.", entry.ToolId);
                }
            }
            Discover(current, MaximumToolsPerTick - activeBudget);
        }

        private void Refresh(MyShipToolBase tool, Entry entry, ToolRuntime current)
        {
            TerminalOwnedSection section; string error;
            if (!VanillaTerminalData.TryRead(tool.CustomData, out section, out error)) throw new InvalidOperationException(error);
            if (!section.Found) { Remove(tool.EntityId); return; }
            TerminalCommand command;
            if (!TerminalCommand.TryParse(section.Body, out command, out error)) entry.Result = error;
            else if (command != null)
            {
                ToolTarget target;
                if (!command.TryResolve(entry.Snapshot, out target, out error)) entry.Result = error;
                else if (!current.Handles(tool)) entry.Result = "Tool enhancements are disabled. Queue and filter changes are unavailable.";
                else Execute(tool, entry, current, command, target);
            }
            Publish(tool, entry, current, section);
        }

        private static void Execute(MyShipToolBase tool, Entry entry, ToolRuntime current, TerminalCommand command, ToolTarget target)
        {
            bool changed = true;
            try
            {
                switch (command.Action)
                {
                    case "page": entry.Page = command.Row; entry.Result = "Queue page updated."; return;
                    case "refresh": entry.Result = "Queue refreshed."; return;
                    case "first":
                    case "up":
                    case "down":
                        int direction = command.Action == "first" ? int.MinValue : command.Action == "up" ? -1 : 1;
                        changed = current.MovePriority(tool, target.Key, direction, command.Revision);
                        entry.Result = "Build/repair priority updated."; break;
                    case "reset":
                        changed = current.ResetPriorities(tool, command.Revision);
                        entry.Result = "Build/repair priorities cleared."; break;
                    case "ignore":
                    case "allow":
                        bool ignored = command.Action == "ignore";
                        changed = current.SetIgnored(tool, target.Key, ignored, command.Revision);
                        entry.Result = ignored ? "This target is skipped by this tool." : "This target is allowed by this tool's target list."; break;
                    case "color":
                        changed = current.SetColorFilter(tool, command.ColorMode, target == null ? string.Empty : target.Key, command.Revision);
                        entry.Result = command.ColorMode == "all" ? "Color filter cleared." : "Color filter updated from the selected target."; break;
                }
                if (!changed) entry.Result = "The queue changed. Review the refreshed queue and enter the command again.";
            }
            catch (InvalidOperationException error) { entry.Result = error.Message; }
            catch (ArgumentException error) { entry.Result = error.Message; }
        }

        private static void Publish(MyShipToolBase tool, Entry entry, ToolRuntime current, TerminalOwnedSection section)
        {
            ToolSnapshot snapshot = current.GetSnapshot(tool);
            int pages = Math.Max(1, (snapshot.Targets.Count + VanillaTerminalData.RowsPerPage - 1) / VanillaTerminalData.RowsPerPage);
            entry.Page = Math.Max(1, Math.Min(entry.Page, pages));
            string text = VanillaTerminalData.Replace(section, VanillaTerminalData.Render(snapshot, entry.Page, entry.Result));
            if (!string.Equals(tool.CustomData, text, StringComparison.Ordinal)) tool.CustomData = text;
            entry.Snapshot = snapshot;
            entry.NextRefresh = DateTime.UtcNow.AddSeconds(2);
        }

        private void Discover(ToolRuntime current, int budget)
        {
            int index = 0, inspected = 0;
            bool finished = true;
            foreach (MyShipToolBase tool in current.KnownTools())
            {
                if (++index <= discoveryOffset) continue;
                discoveryOffset = index;
                inspected++;
                if (tool != null && !tool.Closed && !tool.MarkedForClose && !entries.ContainsKey(tool.EntityId))
                {
                    string data = tool.CustomData;
                    if (data != null && data.Length <= VanillaTerminalData.MaximumCustomDataChars && data.IndexOf(VanillaTerminalData.Begin, StringComparison.Ordinal) >= 0)
                    {
                        try { EnableOnGameThread(tool); }
                        catch (InvalidOperationException) { }
                    }
                }
                if (inspected >= budget || index >= MaximumRegistrations) { finished = false; break; }
            }
            if (finished || discoveryOffset >= MaximumRegistrations) discoveryOffset = 0;
        }

        private void Remove(long toolId)
        {
            Entry entry;
            if (!entries.TryGetValue(toolId, out entry)) return;
            scheduled.Remove(entry.Node); entries.Remove(toolId);
        }

        public void Dispose()
        {
            lock (lifecycle)
            {
                disposed = true;
                Interlocked.Exchange(ref updateQueued, 0);
                entries.Clear(); scheduled.Clear();
                // Opted-in text remains readable in the block, ready to reconnect on the next plugin session.
            }
        }

        private static void RequireGameThread()
        {
            var game = Sandbox.MySandboxGame.Static;
            if (game == null || game.UpdateThread != Thread.CurrentThread)
                throw new InvalidOperationException("The ship-tool terminal panel is waiting for the game thread.");
        }
    }
}
