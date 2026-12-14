using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace EnhancedWeldersGrinders
{
    public enum ToolColorMode { All, Only, Except }
    public struct ToolColorFilter
    {
        public ToolColorMode Mode;
        public uint PackedColor;
        public bool Allows(uint color) => Mode == ToolColorMode.All || (Mode == ToolColorMode.Only ? color == PackedColor : color != PackedColor);
    }

    /// <summary>Value-only per-tool exclusions and exact native packed paint filters. No game-save or inventory API.</summary>
    public sealed class ToolPolicies
    {
        public const int MaximumTools = 4096, MaximumIgnoredPerTool = 128, MaximumTotalIgnored = 65536;
        public static readonly TimeSpan InactiveRetention = TimeSpan.FromDays(30);
        private const long MaximumFileBytes = 64L * 1024 * 1024;
        private sealed class Profile
        {
            public ToolColorFilter Color;
            public DateTime LastUsed, LastJournal;
            public readonly HashSet<QueueTargetKey> Ignored = new HashSet<QueueTargetKey>();
            public bool Empty => Color.Mode == ToolColorMode.All && Ignored.Count == 0;
        }
        private readonly object gate = new object();
        private readonly string world;
        private Dictionary<long, Profile> profiles = new Dictionary<long, Profile>();
        private bool dirty, recovered;
        private int totalIgnored;
        private DateTime lastSave;
        public string StoragePath { get; private set; }
        public bool RecoveredFromBackup { get { lock (gate) return recovered; } }
        public bool HasChanges { get { lock (gate) return dirty; } }
        public int ToolCount { get { lock (gate) return profiles.Count; } }
        public int TotalIgnored { get { lock (gate) return totalIgnored; } }

        public ToolPolicies(string storageDirectory, string worldIdentity)
        {
            if (string.IsNullOrWhiteSpace(storageDirectory)) throw new ArgumentException("A policy storage directory is required.", nameof(storageDirectory));
            world = QueueProfiles.WorldFingerprint(worldIdentity);
            StoragePath = Path.Combine(Path.GetFullPath(storageDirectory), "EnhancedWeldersGrinders.Policies." + world + ".xml");
        }

        public bool IsIgnored(long toolId, QueueTargetKey key)
        {
            RequireTool(toolId); RequireKey(key);
            lock (gate) { Profile profile; return profiles.TryGetValue(toolId, out profile) && profile.Ignored.Contains(key); }
        }

        public QueueTargetKey[] Ignored(long toolId)
        {
            RequireTool(toolId);
            lock (gate)
            {
                Profile profile;
                if (!profiles.TryGetValue(toolId, out profile)) return new QueueTargetKey[0];
                var result = new QueueTargetKey[profile.Ignored.Count]; profile.Ignored.CopyTo(result); return result;
            }
        }

        public bool HasIgnoredTargets(long toolId) => IgnoredCount(toolId) != 0;

        public int IgnoredCount(long toolId)
        {
            RequireTool(toolId);
            lock (gate) { Profile profile; return profiles.TryGetValue(toolId, out profile) ? profile.Ignored.Count : 0; }
        }

        public ToolColorFilter ColorFilter(long toolId)
        {
            RequireTool(toolId);
            lock (gate) { Profile profile; return profiles.TryGetValue(toolId, out profile) ? profile.Color : default(ToolColorFilter); }
        }

        public bool Allows(long toolId, QueueTargetKey key, uint packedColor)
        {
            RequireTool(toolId); RequireKey(key);
            lock (gate)
            {
                Profile profile;
                return !profiles.TryGetValue(toolId, out profile) || (!profile.Ignored.Contains(key) && profile.Color.Allows(packedColor));
            }
        }

        public bool SetIgnored(long toolId, QueueTargetKey key, bool ignored, DateTime nowUtc)
        {
            RequireTool(toolId); RequireKey(key); RequireUtc(nowUtc);
            lock (gate)
            {
                Profile profile;
                bool exists = profiles.TryGetValue(toolId, out profile);
                if (!ignored)
                {
                    if (!exists || !profile.Ignored.Remove(key)) return false;
                    totalIgnored--; profile.LastUsed = nowUtc; dirty = true;
                    if (profile.Empty) profiles.Remove(toolId); return true;
                }
                if (exists && profile.Ignored.Contains(key)) return false;
                if (totalIgnored >= MaximumTotalIgnored) throw new InvalidOperationException("The server's ignored-target limit has been reached.");
                if (exists && profile.Ignored.Count >= MaximumIgnoredPerTool) throw new InvalidOperationException("This ship tool already has 128 ignored targets.");
                profile = GetOrCreate(toolId, nowUtc);
                profile.Ignored.Add(key); profile.LastUsed = nowUtc; totalIgnored++; dirty = true; return true;
            }
        }

        /// <summary>Changes one target exclusion for an entire bounded selection, or changes nothing.</summary>
        public bool SetIgnoredMany(IReadOnlyList<long> toolIds, QueueTargetKey key, bool ignored, DateTime nowUtc)
        {
            RequireKey(key); RequireUtc(nowUtc);
            long[] selected = QueueProfiles.CopyGroupTools(toolIds);
            lock (gate)
            {
                var staged = new Dictionary<long, Profile>();
                foreach (long toolId in selected)
                {
                    Profile previous;
                    profiles.TryGetValue(toolId, out previous);
                    bool wasIgnored = previous != null && previous.Ignored.Contains(key);
                    if (wasIgnored == ignored) continue;
                    var replacement = CopyProfile(previous, nowUtc);
                    if (ignored) replacement.Ignored.Add(key);
                    else replacement.Ignored.Remove(key);
                    staged.Add(toolId, replacement.Empty ? null : replacement);
                }
                return CommitMany(staged);
            }
        }

        public bool SetColorFilter(long toolId, ToolColorMode mode, uint packedColor, DateTime nowUtc)
        {
            RequireTool(toolId); RequireUtc(nowUtc);
            if (mode < ToolColorMode.All || mode > ToolColorMode.Except) throw new ArgumentException("Unknown paint filter mode.", nameof(mode));
            if (mode == ToolColorMode.All) packedColor = 0;
            lock (gate)
            {
                Profile profile;
                bool exists = profiles.TryGetValue(toolId, out profile);
                if ((!exists && mode == ToolColorMode.All) || (exists && profile.Color.Mode == mode && profile.Color.PackedColor == packedColor)) return false;
                profile = GetOrCreate(toolId, nowUtc);
                profile.Color = new ToolColorFilter { Mode = mode, PackedColor = packedColor }; profile.LastUsed = nowUtc; dirty = true;
                if (profile.Empty) profiles.Remove(toolId); return true;
            }
        }

        /// <summary>Copies the same sampled native paint rule to every selected tool as one transaction.</summary>
        public bool SetColorFilterMany(IReadOnlyList<long> toolIds, ToolColorMode mode, uint packedColor, DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            if (mode < ToolColorMode.All || mode > ToolColorMode.Except) throw new ArgumentException("Unknown paint filter mode.", nameof(mode));
            if (mode == ToolColorMode.All) packedColor = 0;
            long[] selected = QueueProfiles.CopyGroupTools(toolIds);
            lock (gate)
            {
                var staged = new Dictionary<long, Profile>();
                foreach (long toolId in selected)
                {
                    Profile previous;
                    profiles.TryGetValue(toolId, out previous);
                    if ((previous == null && mode == ToolColorMode.All) ||
                        (previous != null && previous.Color.Mode == mode && previous.Color.PackedColor == packedColor)) continue;
                    var replacement = CopyProfile(previous, nowUtc);
                    replacement.Color = new ToolColorFilter { Mode = mode, PackedColor = packedColor };
                    staged.Add(toolId, replacement.Empty ? null : replacement);
                }
                return CommitMany(staged);
            }
        }

        private static Profile CopyProfile(Profile previous, DateTime nowUtc)
        {
            var result = new Profile { LastUsed = nowUtc, LastJournal = previous == null ? nowUtc : previous.LastJournal };
            if (previous != null) { result.Color = previous.Color; result.Ignored.UnionWith(previous.Ignored); }
            return result;
        }

        // Called only under gate after staging every selected profile. Capacity errors cannot partly
        // change a group; persistence remains the caller's bounded FlushDue operation.
        private bool CommitMany(Dictionary<long, Profile> staged)
        {
            int nextTools = profiles.Count, nextIgnored = totalIgnored;
            foreach (var item in staged)
            {
                Profile previous;
                if (profiles.TryGetValue(item.Key, out previous)) { nextTools--; nextIgnored -= previous.Ignored.Count; }
                Profile replacement = item.Value;
                if (replacement == null) continue;
                if (replacement.Ignored.Count > MaximumIgnoredPerTool)
                    throw new InvalidOperationException("A selected ship tool already has 128 ignored targets.");
                nextTools++; nextIgnored += replacement.Ignored.Count;
            }
            if (nextTools > MaximumTools) throw new InvalidOperationException("The server's ship-tool policy limit has been reached.");
            if (nextIgnored > MaximumTotalIgnored) throw new InvalidOperationException("The server's ignored-target limit has been reached.");
            if (staged.Count == 0) return false;
            foreach (var item in staged)
                if (item.Value == null) profiles.Remove(item.Key);
                else profiles[item.Key] = item.Value;
            totalIgnored = nextIgnored; dirty = true;
            return true;
        }

        public bool ResetColorFilter(long toolId, DateTime nowUtc) => SetColorFilter(toolId, ToolColorMode.All, 0, nowUtc);

        public void Observe(long toolId, DateTime nowUtc)
        {
            RequireTool(toolId); RequireUtc(nowUtc);
            lock (gate)
            {
                Profile profile;
                if (!profiles.TryGetValue(toolId, out profile)) return;
                profile.LastUsed = nowUtc;
                if (nowUtc - profile.LastJournal >= TimeSpan.FromMinutes(1)) { profile.LastJournal = nowUtc; dirty = true; }
            }
        }

        public void Prune(DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            lock (gate)
            {
                var removed = new List<long>();
                foreach (var item in profiles)
                    if (nowUtc - item.Value.LastUsed >= InactiveRetention) { removed.Add(item.Key); totalIgnored -= item.Value.Ignored.Count; }
                foreach (long id in removed) profiles.Remove(id);
                if (removed.Count != 0) dirty = true;
            }
        }

        private Profile GetOrCreate(long toolId, DateTime nowUtc)
        {
            Profile profile;
            if (profiles.TryGetValue(toolId, out profile)) return profile;
            if (profiles.Count >= MaximumTools) throw new InvalidOperationException("The server's ship-tool policy limit has been reached.");
            profile = new Profile { LastUsed = nowUtc, LastJournal = nowUtc }; profiles.Add(toolId, profile); return profile;
        }

        public void Load()
        {
            lock (gate)
            {
                Dictionary<long, Profile> loaded;
                bool backup = false;
                if (!File.Exists(StoragePath))
                {
                    if (!File.Exists(StoragePath + ".bak")) { profiles.Clear(); totalIgnored = 0; recovered = false; dirty = false; return; }
                    loaded = Read(StoragePath + ".bak"); backup = true;
                }
                else
                {
                    try { loaded = Read(StoragePath); }
                    catch (Exception error) when (error is InvalidDataException || error is XmlException)
                    {
                        if (!File.Exists(StoragePath + ".bak")) throw;
                        loaded = Read(StoragePath + ".bak"); backup = true;
                    }
                }
                profiles = loaded; totalIgnored = 0;
                foreach (var profile in profiles.Values) totalIgnored += profile.Ignored.Count;
                dirty = backup; recovered = backup;
            }
        }

        public bool FlushDue(DateTime nowUtc)
        {
            RequireUtc(nowUtc);
            lock (gate)
            {
                if (!dirty || nowUtc - lastSave < TimeSpan.FromSeconds(2)) return false;
                Save(); return true;
            }
        }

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
                            output.WriteStartElement("ToolPolicies"); output.WriteAttributeString("Version", "1"); output.WriteAttributeString("World", world);
                            var ids = new List<long>(profiles.Keys); ids.Sort();
                            foreach (long toolId in ids)
                            {
                                Profile profile = profiles[toolId]; output.WriteStartElement("Tool");
                                output.WriteAttributeString("Id", toolId.ToString(CultureInfo.InvariantCulture));
                                output.WriteAttributeString("LastUsedUtcTicks", profile.LastUsed.Ticks.ToString(CultureInfo.InvariantCulture));
                                output.WriteAttributeString("ColorMode", ((int)profile.Color.Mode).ToString(CultureInfo.InvariantCulture));
                                output.WriteAttributeString("PackedColor", profile.Color.PackedColor.ToString(CultureInfo.InvariantCulture));
                                var keys = new List<string>(); foreach (var key in profile.Ignored) keys.Add(key.ToString()); keys.Sort(StringComparer.Ordinal);
                                foreach (string key in keys) { output.WriteStartElement("Ignore"); output.WriteAttributeString("Target", key); output.WriteEndElement(); }
                                output.WriteEndElement();
                            }
                            output.WriteEndElement();
                        }
                        stream.Flush(true);
                    }
                    if (File.Exists(StoragePath)) File.Replace(temp, StoragePath, recovered ? null : StoragePath + ".bak");
                    else File.Move(temp, StoragePath);
                    dirty = false; recovered = false; lastSave = DateTime.UtcNow;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        private Dictionary<long, Profile> Read(string path)
        {
            if (new FileInfo(path).Length > MaximumFileBytes) throw new InvalidDataException("Ship-tool policy file is too large.");
            var result = new Dictionary<long, Profile>(); int total = 0;
            using (var input = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumFileBytes, IgnoreWhitespace = true, IgnoreComments = true }))
            {
                input.MoveToContent();
                if (input.Name != "ToolPolicies" || input.GetAttribute("Version") != "1" || input.GetAttribute("World") != world)
                    throw new InvalidDataException("Ship-tool policies belong to another world or unsupported format.");
                if (input.IsEmptyElement) { input.Read(); RequireEnd(input); return result; }
                input.ReadStartElement("ToolPolicies");
                while (input.MoveToContent() == XmlNodeType.Element)
                {
                    if (input.Name != "Tool" || result.Count >= MaximumTools) throw new InvalidDataException("Invalid or excessive ship-tool policies.");
                    long toolId, ticks; int mode; uint color;
                    if (!long.TryParse(input.GetAttribute("Id"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out toolId) || toolId == 0 || result.ContainsKey(toolId) ||
                        !long.TryParse(input.GetAttribute("LastUsedUtcTicks"), NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks ||
                        !int.TryParse(input.GetAttribute("ColorMode"), NumberStyles.None, CultureInfo.InvariantCulture, out mode) || mode < 0 || mode > 2 ||
                        !uint.TryParse(input.GetAttribute("PackedColor"), NumberStyles.None, CultureInfo.InvariantCulture, out color) || (mode == 0 && color != 0))
                        throw new InvalidDataException("Invalid ship-tool policy fields.");
                    var seen = new DateTime(ticks, DateTimeKind.Utc); if (seen > DateTime.UtcNow) seen = DateTime.UtcNow;
                    var profile = new Profile { LastUsed = seen, LastJournal = DateTime.UtcNow, Color = new ToolColorFilter { Mode = (ToolColorMode)mode, PackedColor = color } };
                    result.Add(toolId, profile);
                    if (input.IsEmptyElement) { input.Read(); continue; }
                    input.ReadStartElement("Tool");
                    while (input.MoveToContent() == XmlNodeType.Element)
                    {
                        QueueTargetKey key;
                        if (input.Name != "Ignore" || profile.Ignored.Count >= MaximumIgnoredPerTool || total >= MaximumTotalIgnored ||
                            !QueueTargetKey.TryParse(input.GetAttribute("Target"), out key) || !profile.Ignored.Add(key) || !input.IsEmptyElement)
                            throw new InvalidDataException("Invalid or excessive ignored ship-tool targets.");
                        total++; input.Read();
                    }
                    input.ReadEndElement();
                }
                input.ReadEndElement(); RequireEnd(input);
            }
            return result;
        }
        private static void RequireEnd(XmlReader input)
        { if (input.MoveToContent() != XmlNodeType.None) throw new InvalidDataException("Unexpected trailing ship-tool policy content."); }
        private static void RequireTool(long toolId)
        { if (toolId == 0) throw new ArgumentException("A live ship-tool identity is required.", nameof(toolId)); }
        private static void RequireKey(QueueTargetKey key)
        { if (!key.IsValid) throw new ArgumentException("A valid target identity is required.", nameof(key)); }
        private static void RequireUtc(DateTime value)
        { if (value.Kind != DateTimeKind.Utc || value.Ticks == 0) throw new ArgumentException("A UTC timestamp is required.", nameof(value)); }
    }
}
