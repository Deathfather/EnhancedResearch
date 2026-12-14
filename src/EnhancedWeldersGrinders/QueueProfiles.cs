using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace EnhancedWeldersGrinders
{
    /// <summary>A value identity only; never keeps a grid, block, inventory or player alive.</summary>
    public struct QueueTargetKey : IEquatable<QueueTargetKey>
    {
        private readonly string value;
        private QueueTargetKey(string value) { this.value = value; }
        public bool IsValid => value != null;
        public bool IsProjected => IsValid && value[0] == 'P';
        public string Kind => IsProjected ? "Projected" : "Physical";
        public long EntityId => long.Parse(Parts[1], CultureInfo.InvariantCulture);
        public int X => int.Parse(Parts[IsProjected ? 3 : 2], CultureInfo.InvariantCulture);
        public int Y => int.Parse(Parts[IsProjected ? 4 : 3], CultureInfo.InvariantCulture);
        public int Z => int.Parse(Parts[IsProjected ? 5 : 4], CultureInfo.InvariantCulture);
        public string DefinitionId => Parts[IsProjected ? 6 : 5];
        public string BlueprintFingerprint => IsProjected ? Parts[2] : null;
        private string[] Parts
        {
            get { if (!IsValid) throw new InvalidOperationException("The target identity is empty."); return value.Split('|'); }
        }
        public override string ToString() => value ?? "";
        public bool Equals(QueueTargetKey other) => string.Equals(value, other.value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is QueueTargetKey && Equals((QueueTargetKey)obj);
        public override int GetHashCode() => value == null ? 0 : StringComparer.Ordinal.GetHashCode(value);

        public static QueueTargetKey Physical(long gridId, int x, int y, int z, string definitionId)
        {
            return Create("B", gridId, null, x, y, z, definitionId);
        }

        /// <param name="blueprintFingerprint">Stable SHA-256 hex of the projected blueprint, not its transient grid entity id.</param>
        public static QueueTargetKey Projected(long projectorId, string blueprintFingerprint, int x, int y, int z, string definitionId)
        {
            return Create("P", projectorId, blueprintFingerprint, x, y, z, definitionId);
        }

        private static QueueTargetKey Create(string kind, long entity, string blueprint, int x, int y, int z, string definition)
        {
            if (entity == 0) throw new ArgumentException("A live grid or projector identity is required.", nameof(entity));
            if (!ValidDefinition(definition)) throw new ArgumentException("A complete bounded definition identity is required.", nameof(definition));
            if (kind == "P" && !ValidFingerprint(blueprint)) throw new ArgumentException("A stable SHA-256 blueprint fingerprint is required.", nameof(blueprint));
            string prefix = kind + "|" + entity.ToString(CultureInfo.InvariantCulture) + "|";
            if (kind == "P") prefix += blueprint.ToLowerInvariant() + "|";
            return new QueueTargetKey(prefix + x.ToString(CultureInfo.InvariantCulture) + "|" +
                y.ToString(CultureInfo.InvariantCulture) + "|" + z.ToString(CultureInfo.InvariantCulture) + "|" + definition);
        }

        public static bool TryParse(string value, out QueueTargetKey result)
        {
            result = default(QueueTargetKey);
            if (string.IsNullOrEmpty(value) || value.Length > 400) return false;
            string[] parts = value.Split('|');
            bool projected = parts[0] == "P";
            if ((!projected && parts[0] != "B") || parts.Length != (projected ? 7 : 6)) return false;
            long entity;
            int x, y, z, offset = projected ? 3 : 2;
            if (!long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out entity) || entity == 0 ||
                !int.TryParse(parts[offset], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out x) ||
                !int.TryParse(parts[offset + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out y) ||
                !int.TryParse(parts[offset + 2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out z) ||
                !ValidDefinition(parts[offset + 3]) || (projected && !ValidFingerprint(parts[2]))) return false;
            result = Create(parts[0], entity, projected ? parts[2] : null, x, y, z, parts[offset + 3]);
            // A single canonical spelling also rejects whitespace, leading zeroes and signed zero.
            if (!string.Equals(result.value, value, StringComparison.Ordinal)) { result = default(QueueTargetKey); return false; }
            return true;
        }

        public static QueueTargetKey Parse(string value)
        {
            QueueTargetKey key;
            if (!TryParse(value, out key)) throw new ArgumentException("Invalid queue target identity.", nameof(value));
            return key;
        }

        private static bool ValidDefinition(string definition)
        {
            if (string.IsNullOrWhiteSpace(definition) || definition.Length > 256 || !definition.StartsWith("MyObjectBuilder_", StringComparison.Ordinal)) return false;
            int slash = definition.IndexOf('/');
            if (slash <= 15 || slash == definition.Length - 1 || slash != definition.LastIndexOf('/')) return false;
            foreach (char c in definition) if (char.IsControl(c) || c == '|') return false;
            return true;
        }

        private static bool ValidFingerprint(string fingerprint)
        {
            if (fingerprint == null || fingerprint.Length != 64) return false;
            foreach (char c in fingerprint) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }
    }

    /// <summary>
    /// Explicit per-welder preferences only. Live candidate detection and eligibility remain native.
    /// Finished/removed targets are forgotten immediately when reported. Out-of-range and temporarily
    /// blocked targets retain their order for seven days since last observed; no entity references survive a call.
    /// </summary>
    public sealed class QueueProfiles
    {
        public const int MaximumTools = 4096;
        public const int MaximumPrioritiesPerTool = 128;
        public const int MaximumTotalPriorities = 65536;
        public const int MaximumObservationKeys = 32768;
        public const int MaximumGroupTools = 32;
        public const int MaximumGroupVisibleTargets = 64;
        public static readonly TimeSpan OutOfRangeRetention = TimeSpan.FromDays(7);
        public static readonly TimeSpan InactiveToolRetention = TimeSpan.FromDays(30);
        private const long MaximumFileBytes = 64L * 1024 * 1024;
        private readonly object gate = new object();
        private readonly string world;
        private Dictionary<long, Profile> profiles = new Dictionary<long, Profile>();
        private int totalPriorities;
        private bool dirty;
        private DateTime lastSaveUtc;
        public string StoragePath { get; private set; }
        public bool RecoveredFromBackup { get; private set; }
        public bool HasChanges { get { lock (gate) return dirty; } }
        public int ToolCount { get { lock (gate) return profiles.Count; } }
        public int TotalPriorities { get { lock (gate) return totalPriorities; } }

        private sealed class Entry
        {
            public QueueTargetKey Key;
            public DateTime LastObserved;
        }

        private sealed class Profile
        {
            public DateTime LastObserved;
            public DateTime LastJournalRefresh;
            public readonly List<Entry> Entries = new List<Entry>();
            public readonly Dictionary<QueueTargetKey, int> Ranks = new Dictionary<QueueTargetKey, int>();
            public void Reindex()
            {
                Ranks.Clear();
                for (int i = 0; i < Entries.Count; i++) Ranks.Add(Entries[i].Key, i);
            }
        }

        public QueueProfiles(string storageDirectory, string worldIdentity)
        {
            if (string.IsNullOrWhiteSpace(storageDirectory)) throw new ArgumentException("A profile storage directory is required.", nameof(storageDirectory));
            world = WorldFingerprint(worldIdentity);
            StoragePath = Path.Combine(Path.GetFullPath(storageDirectory), "EnhancedWeldersGrinders.Queues." + world + ".xml");
        }

        public static string WorldFingerprint(string worldIdentity)
        {
            if (string.IsNullOrWhiteSpace(worldIdentity) || worldIdentity.Length > 4096) throw new ArgumentException("A stable world identity is required.", nameof(worldIdentity));
            foreach (char c in worldIdentity) if (char.IsControl(c)) throw new ArgumentException("World identity contains a control character.", nameof(worldIdentity));
            using (var sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(worldIdentity));
                var text = new StringBuilder(64);
                foreach (byte b in bytes) text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        /// <summary>Reads only this world's partition. A corrupt primary can recover the last atomic backup.</summary>
        public void Load()
        {
            lock (gate)
            {
                Dictionary<long, Profile> loaded;
                bool recovered = false;
                if (!File.Exists(StoragePath))
                {
                    if (!File.Exists(StoragePath + ".bak")) { profiles.Clear(); totalPriorities = 0; dirty = false; RecoveredFromBackup = false; return; }
                    loaded = Read(StoragePath + ".bak"); recovered = true;
                }
                else
                {
                    try { loaded = Read(StoragePath); }
                    catch (Exception error) when (error is InvalidDataException || error is XmlException)
                    {
                        if (!File.Exists(StoragePath + ".bak")) throw;
                        loaded = Read(StoragePath + ".bak"); recovered = true;
                    }
                }
                profiles = loaded;
                totalPriorities = 0;
                foreach (var item in profiles.Values) totalPriorities += item.Entries.Count;
                RecoveredFromBackup = recovered;
                dirty = recovered;
            }
        }

        public QueueTargetKey[] Snapshot(long toolId)
        {
            RequireTool(toolId);
            lock (gate)
            {
                Profile profile;
                if (!profiles.TryGetValue(toolId, out profile)) return new QueueTargetKey[0];
                var result = new QueueTargetKey[profile.Entries.Count];
                for (int i = 0; i < result.Length; i++) result[i] = profile.Entries[i].Key;
                return result;
            }
        }

        public bool HasPriorities(long toolId)
        {
            RequireTool(toolId);
            lock (gate)
            {
                Profile profile;
                return profiles.TryGetValue(toolId, out profile) && profile.Entries.Count != 0;
            }
        }

        /// <summary>
        /// Replaces the currently visible order as one transaction. Saved identities outside that view
        /// follow it in their existing relative order; a limit or validation failure changes nothing.
        /// </summary>
        public bool Reorder(long toolId, IReadOnlyList<QueueTargetKey> visibleOrder, DateTime nowUtc)
        {
            RequireTool(toolId); RequireUtc(nowUtc);
            return ReorderCore(new[] { toolId }, CopyVisibleOrder(visibleOrder, MaximumPrioritiesPerTool), nowUtc);
        }

        /// <summary>
        /// Applies one visible order to every selected welder, including identities outside an individual
        /// welder's current reach. Scheduling still uses only its native candidates. All input and storage
        /// limits are checked before any profile changes; no disk or game-world save is requested here.
        /// </summary>
        public bool ReorderMany(IReadOnlyList<long> toolIds, IReadOnlyList<QueueTargetKey> visibleOrder, DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            return ReorderCore(CopyGroupTools(toolIds), CopyVisibleOrder(visibleOrder, MaximumGroupVisibleTargets), nowUtc);
        }

        private static List<QueueTargetKey> CopyVisibleOrder(IReadOnlyList<QueueTargetKey> visibleOrder, int maximum)
        {
            if (visibleOrder == null) throw new ArgumentNullException(nameof(visibleOrder));
            if (visibleOrder.Count > maximum) throw new ArgumentException("The visible queue exceeds its " + maximum + "-target limit.", nameof(visibleOrder));
            // Validate and copy before acquiring/mutating any saved profile.
            var visible = new List<QueueTargetKey>(visibleOrder.Count);
            var unique = new HashSet<QueueTargetKey>();
            for (int i = 0; i < visibleOrder.Count; i++)
            {
                QueueTargetKey key = visibleOrder[i]; RequireKey(key);
                if (!unique.Add(key)) throw new ArgumentException("The visible queue contains a duplicate target.", nameof(visibleOrder));
                visible.Add(key);
            }
            return visible;
        }

        private bool ReorderCore(long[] toolIds, List<QueueTargetKey> visible, DateTime nowUtc)
        {
            lock (gate)
            {
                var unique = new HashSet<QueueTargetKey>(visible);
                var staged = new Dictionary<long, Profile>();
                int addedTools = 0, addedPriorities = 0;
                foreach (long toolId in toolIds)
                {
                    Profile previous;
                    profiles.TryGetValue(toolId, out previous);
                    var ordered = new List<Entry>(visible.Count + (previous == null ? 0 : previous.Entries.Count));
                    foreach (QueueTargetKey key in visible) ordered.Add(new Entry { Key = key, LastObserved = nowUtc });
                    if (previous != null)
                        foreach (Entry entry in previous.Entries)
                            if (!unique.Contains(entry.Key)) ordered.Add(new Entry { Key = entry.Key, LastObserved = entry.LastObserved });
                    if (ordered.Count > MaximumPrioritiesPerTool)
                        throw new InvalidOperationException("Visible targets and saved out-of-range priorities exceed a selected welder's 128-priority limit. Clear priorities first.");
                    int previousCount = previous == null ? 0 : previous.Entries.Count;
                    bool changed = previousCount != ordered.Count;
                    if (!changed && previous != null)
                        for (int i = 0; i < ordered.Count; i++)
                            if (!previous.Entries[i].Key.Equals(ordered[i].Key)) { changed = true; break; }
                    if (!changed) continue;
                    var replacement = new Profile { LastObserved = nowUtc, LastJournalRefresh = nowUtc };
                    replacement.Entries.AddRange(ordered); replacement.Reindex();
                    staged.Add(toolId, replacement);
                    addedPriorities += ordered.Count - previousCount;
                    if (previous == null) addedTools++;
                }
                if ((long)totalPriorities + addedPriorities > MaximumTotalPriorities)
                    throw new InvalidOperationException("The server's saved welder priority limit has been reached.");
                if (profiles.Count + addedTools > MaximumTools)
                    throw new InvalidOperationException("The server's saved welder limit has been reached.");
                if (staged.Count == 0) return false;
                foreach (var item in staged) profiles[item.Key] = item.Value;
                totalPriorities += addedPriorities; dirty = true;
                return true;
            }
        }

        public int Priority(long toolId, QueueTargetKey key)
        {
            RequireTool(toolId); RequireKey(key);
            lock (gate)
            {
                Profile profile; int index;
                return profiles.TryGetValue(toolId, out profile) && profile.Ranks.TryGetValue(key, out index) ? index : int.MaxValue;
            }
        }

        /// <returns>False for an existing priority; capacity errors leave the profile unchanged.</returns>
        public bool Pin(long toolId, QueueTargetKey key, DateTime nowUtc)
        {
            RequireTool(toolId); RequireKey(key); RequireUtc(nowUtc);
            lock (gate)
            {
                Profile profile;
                if (profiles.TryGetValue(toolId, out profile) && profile.Ranks.ContainsKey(key)) return false;
                if (totalPriorities >= MaximumTotalPriorities) throw new InvalidOperationException("The server's saved welder priority limit has been reached.");
                if (profile == null)
                {
                    if (profiles.Count >= MaximumTools) throw new InvalidOperationException("The server's saved welder limit has been reached.");
                    profile = new Profile();
                    profiles.Add(toolId, profile);
                }
                if (profile.Entries.Count >= MaximumPrioritiesPerTool) throw new InvalidOperationException("This welder already has 128 priorities.");
                profile.Entries.Add(new Entry { Key = key, LastObserved = nowUtc });
                profile.LastObserved = nowUtc;
                profile.LastJournalRefresh = nowUtc;
                profile.Reindex(); totalPriorities++; dirty = true;
                return true;
            }
        }

        public bool Unpin(long toolId, QueueTargetKey key)
        {
            RequireTool(toolId); RequireKey(key);
            lock (gate)
            {
                Profile profile; int index;
                if (!profiles.TryGetValue(toolId, out profile) || !profile.Ranks.TryGetValue(key, out index)) return false;
                profile.Entries.RemoveAt(index); profile.Reindex(); totalPriorities--; dirty = true;
                if (profile.Entries.Count == 0) profiles.Remove(toolId);
                return true;
            }
        }

        /// <summary>Moves an existing priority by a signed number of positions, clamping at either end.</summary>
        public bool Move(long toolId, QueueTargetKey key, int delta, DateTime nowUtc)
        {
            RequireTool(toolId); RequireKey(key); RequireUtc(nowUtc);
            lock (gate)
            {
                Profile profile; int index;
                if (!profiles.TryGetValue(toolId, out profile) || !profile.Ranks.TryGetValue(key, out index)) return false;
                int destination = (int)Math.Max(0L, Math.Min(profile.Entries.Count - 1L, (long)index + delta));
                if (destination == index) return false;
                Entry entry = profile.Entries[index];
                profile.Entries.RemoveAt(index); profile.Entries.Insert(destination, entry);
                profile.LastObserved = nowUtc; profile.Reindex(); dirty = true;
                return true;
            }
        }

        public bool Clear(long toolId)
        {
            RequireTool(toolId);
            lock (gate)
            {
                Profile profile;
                if (!profiles.TryGetValue(toolId, out profile)) return false;
                totalPriorities -= profile.Entries.Count;
                profiles.Remove(toolId); dirty = true; return true;
            }
        }

        /// <summary>Clears only selected welders after validating the entire bounded selection.</summary>
        public bool ClearMany(IReadOnlyList<long> toolIds)
        {
            long[] selected = CopyGroupTools(toolIds);
            lock (gate)
            {
                bool changed = false;
                foreach (long toolId in selected)
                {
                    Profile profile;
                    if (!profiles.TryGetValue(toolId, out profile)) continue;
                    totalPriorities -= profile.Entries.Count;
                    profiles.Remove(toolId); changed = true;
                }
                if (changed) dirty = true;
                return changed;
            }
        }

        /// <summary>Temporary ineligibility does not unpin a target. Only report positively known finished/removed identities.</summary>
        public void Observe(long toolId, IEnumerable<QueueTargetKey> inRange, IEnumerable<QueueTargetKey> finishedOrRemoved, DateTime nowUtc)
        {
            RequireTool(toolId); RequireUtc(nowUtc);
            var seen = BoundedSet(inRange, nameof(inRange));
            var finished = BoundedSet(finishedOrRemoved, nameof(finishedOrRemoved));
            lock (gate)
            {
                Profile profile;
                if (!profiles.TryGetValue(toolId, out profile)) return;
                profile.LastObserved = nowUtc;
                if (nowUtc - profile.LastJournalRefresh >= TimeSpan.FromMinutes(1))
                { profile.LastJournalRefresh = nowUtc; dirty = true; }
                bool changed = false;
                for (int i = profile.Entries.Count - 1; i >= 0; i--)
                {
                    Entry entry = profile.Entries[i];
                    if (finished.Contains(entry.Key) || (!seen.Contains(entry.Key) && nowUtc - entry.LastObserved >= OutOfRangeRetention))
                    { profile.Entries.RemoveAt(i); totalPriorities--; changed = true; }
                    else if (seen.Contains(entry.Key))
                    {
                        entry.LastObserved = nowUtc;
                    }
                }
                if (changed) { profile.Reindex(); dirty = true; }
                if (profile.Entries.Count == 0) profiles.Remove(toolId);
            }
        }

        /// <summary>Bounded maintenance, suitable for a slow server-thread tick rather than every tool pulse.</summary>
        public void Prune(DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            lock (gate)
            {
                var removeTools = new List<long>();
                foreach (var item in profiles)
                {
                    Profile profile = item.Value;
                    if (nowUtc - profile.LastObserved >= InactiveToolRetention)
                    { totalPriorities -= profile.Entries.Count; removeTools.Add(item.Key); dirty = true; continue; }
                    int removed = profile.Entries.RemoveAll(entry => nowUtc - entry.LastObserved >= OutOfRangeRetention);
                    if (removed > 0) { totalPriorities -= removed; profile.Reindex(); dirty = true; }
                    if (profile.Entries.Count == 0) removeTools.Add(item.Key);
                }
                foreach (long tool in removeTools) profiles.Remove(tool);
            }
        }

        /// <summary>
        /// Selects pinned candidates in their explicit order, then rotates other candidates. The caller's
        /// native candidate list must be deterministic. canAttempt can defer a temporarily blocked pin
        /// while other native candidates run; it never changes the saved preference or moves materials.
        /// </summary>
        public List<T> Select<T>(long toolId, IReadOnlyList<T> nativeCandidates, Func<T, QueueTargetKey> key,
            int count, ref int cursor, Func<T, bool> canAttempt = null)
        {
            RequireTool(toolId);
            if (nativeCandidates == null) throw new ArgumentNullException(nameof(nativeCandidates));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (count < 0 || count > MaximumPrioritiesPerTool) throw new ArgumentOutOfRangeException(nameof(count));
            var result = new List<T>(Math.Min(count, nativeCandidates.Count));
            if (count == 0) return result;
            Dictionary<QueueTargetKey, int> ranks;
            lock (gate)
            {
                Profile profile;
                ranks = profiles.TryGetValue(toolId, out profile) ? new Dictionary<QueueTargetKey, int>(profile.Ranks) : new Dictionary<QueueTargetKey, int>();
            }
            var prioritized = new SortedDictionary<int, T>();
            var ordinary = new List<T>();
            var identities = new HashSet<QueueTargetKey>();
            for (int i = 0; i < nativeCandidates.Count; i++)
            {
                T candidate = nativeCandidates[i];
                QueueTargetKey identity = key(candidate); RequireKey(identity);
                if (!identities.Add(identity) || (canAttempt != null && !canAttempt(candidate))) continue;
                int rank;
                if (ranks.TryGetValue(identity, out rank)) prioritized.Add(rank, candidate);
                else ordinary.Add(candidate);
            }
            foreach (T candidate in prioritized.Values) { if (result.Count == count) break; result.Add(candidate); }
            int start = ordinary.Count == 0 ? 0 : (int)((uint)cursor % (uint)ordinary.Count);
            int take = Math.Min(count - result.Count, ordinary.Count);
            for (int i = 0; i < take; i++) result.Add(ordinary[(start + i) % ordinary.Count]);
            cursor = ordinary.Count == 0 ? 0 : (start + take) % ordinary.Count;
            return result;
        }

        /// <summary>Atomic separate-file persistence; never calls any game or world-save API.</summary>
        public void Save()
        {
            lock (gate)
            {
                if (!dirty) return;
                Directory.CreateDirectory(Path.GetDirectoryName(StoragePath));
                string temp = StoragePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        using (var output = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false), CloseOutput = false }))
                        {
                            output.WriteStartElement("QueueProfiles");
                            output.WriteAttributeString("Version", "1"); output.WriteAttributeString("World", world);
                            var ids = new List<long>(profiles.Keys); ids.Sort();
                            foreach (long tool in ids)
                            {
                                Profile profile = profiles[tool];
                                output.WriteStartElement("Tool");
                                output.WriteAttributeString("Id", tool.ToString(CultureInfo.InvariantCulture));
                                output.WriteAttributeString("LastObservedUtcTicks", profile.LastObserved.Ticks.ToString(CultureInfo.InvariantCulture));
                                foreach (Entry entry in profile.Entries)
                                {
                                    output.WriteStartElement("Priority"); output.WriteAttributeString("Target", entry.Key.ToString());
                                    output.WriteAttributeString("LastObservedUtcTicks", entry.LastObserved.Ticks.ToString(CultureInfo.InvariantCulture));
                                    output.WriteEndElement();
                                }
                                output.WriteEndElement();
                            }
                            output.WriteEndElement();
                        }
                        stream.Flush(true);
                    }
                    // Keep the known-good backup if the primary was corrupt at load time.
                    if (File.Exists(StoragePath)) File.Replace(temp, StoragePath, RecoveredFromBackup ? null : StoragePath + ".bak");
                    else File.Move(temp, StoragePath);
                    dirty = false; RecoveredFromBackup = false; lastSaveUtc = DateTime.UtcNow;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        public bool FlushDue(DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            lock (gate)
            {
                if (!dirty || nowUtc - lastSaveUtc < TimeSpan.FromSeconds(2)) return false;
                Save(); return true;
            }
        }

        private Dictionary<long, Profile> Read(string path)
        {
            if (new FileInfo(path).Length > MaximumFileBytes) throw new InvalidDataException("Welder priority file exceeds its size limit.");
            var result = new Dictionary<long, Profile>();
            int total = 0;
            using (var input = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumFileBytes, IgnoreWhitespace = true, IgnoreComments = true }))
            {
                input.MoveToContent();
                if (input.Name != "QueueProfiles" || input.GetAttribute("Version") != "1" || input.GetAttribute("World") != world)
                    throw new InvalidDataException("Welder priorities belong to another world or unsupported format.");
                if (input.IsEmptyElement) { input.Read(); return result; }
                input.ReadStartElement("QueueProfiles");
                while (input.MoveToContent() == XmlNodeType.Element)
                {
                    if (input.Name != "Tool" || result.Count >= MaximumTools) throw new InvalidDataException("Invalid or excessive welder profile entries.");
                    long tool;
                    if (!long.TryParse(input.GetAttribute("Id"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out tool) || tool == 0 || result.ContainsKey(tool))
                        throw new InvalidDataException("Invalid or duplicate welder profile identity.");
                    var profile = new Profile { LastObserved = ReadTime(input.GetAttribute("LastObservedUtcTicks")), LastJournalRefresh = DateTime.UtcNow };
                    result.Add(tool, profile);
                    if (input.IsEmptyElement) { input.Read(); continue; }
                    input.ReadStartElement("Tool");
                    while (input.MoveToContent() == XmlNodeType.Element)
                    {
                        if (input.Name != "Priority" || profile.Entries.Count >= MaximumPrioritiesPerTool || total >= MaximumTotalPriorities)
                            throw new InvalidDataException("Invalid or excessive welder priorities.");
                        QueueTargetKey identity;
                        if (!QueueTargetKey.TryParse(input.GetAttribute("Target"), out identity) || profile.Ranks.ContainsKey(identity))
                            throw new InvalidDataException("Invalid or duplicate welder priority target.");
                        DateTime seen = ReadTime(input.GetAttribute("LastObservedUtcTicks"));
                        profile.Ranks.Add(identity, profile.Entries.Count); profile.Entries.Add(new Entry { Key = identity, LastObserved = seen }); total++;
                        if (!input.IsEmptyElement) throw new InvalidDataException("Welder priority entries cannot contain content.");
                        input.Read();
                    }
                    input.ReadEndElement();
                }
                input.ReadEndElement();
                if (input.MoveToContent() != XmlNodeType.None) throw new InvalidDataException("Unexpected trailing profile content.");
            }
            return result;
        }

        private static DateTime ReadTime(string text)
        {
            long ticks;
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks)
                throw new InvalidDataException("Invalid welder priority timestamp.");
            DateTime result = new DateTime(ticks, DateTimeKind.Utc);
            // Host clocks may move backwards. Future timestamps must not pin stale entries forever.
            return result > DateTime.UtcNow ? DateTime.UtcNow : result;
        }

        private static HashSet<QueueTargetKey> BoundedSet(IEnumerable<QueueTargetKey> keys, string parameter)
        {
            var result = new HashSet<QueueTargetKey>();
            if (keys == null) return result;
            int scanned = 0;
            foreach (QueueTargetKey key in keys)
            {
                if (++scanned > MaximumObservationKeys) throw new ArgumentException("Too many observed queue targets.", parameter);
                RequireKey(key); result.Add(key);
            }
            return result;
        }

        internal static long[] CopyGroupTools(IReadOnlyList<long> toolIds)
        {
            if (toolIds == null) throw new ArgumentNullException(nameof(toolIds));
            if (toolIds.Count == 0 || toolIds.Count > MaximumGroupTools)
                throw new ArgumentException("Select between 1 and 32 ship tools.", nameof(toolIds));
            var result = new long[toolIds.Count];
            var unique = new HashSet<long>();
            for (int i = 0; i < result.Length; i++)
            {
                long id = toolIds[i]; RequireTool(id);
                if (!unique.Add(id)) throw new ArgumentException("The ship-tool selection contains a duplicate.", nameof(toolIds));
                result[i] = id;
            }
            return result;
        }

        private static void RequireTool(long toolId) { if (toolId == 0) throw new ArgumentException("A live welder identity is required.", nameof(toolId)); }
        private static void RequireKey(QueueTargetKey key) { if (!key.IsValid) throw new ArgumentException("A valid queue target is required.", nameof(key)); }
        private static void RequireUtc(DateTime nowUtc)
        { if (nowUtc.Kind != DateTimeKind.Utc || nowUtc.Ticks == 0) throw new ArgumentException("A UTC timestamp is required.", nameof(nowUtc)); }
    }
}
