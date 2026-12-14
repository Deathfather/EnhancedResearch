using System;
using System.Globalization;
using System.Text;

namespace EnhancedWeldersGrinders
{
    internal sealed class TerminalOwnedSection
    {
        public bool Found;
        public string Prefix = string.Empty, Body = string.Empty, Suffix = string.Empty;
        public string Unrelated => Prefix + Suffix;
    }

    /// <summary>Pure text handling for a user-opted-in, bounded part of vanilla Custom Data.</summary>
    internal static class VanillaTerminalData
    {
        public const string Begin = "[Enhanced Ship Tools]";
        public const string End = "[/Enhanced Ship Tools]";
        public const int MaximumOwnedChars = 8192;
        public const int MaximumUnrelatedChars = 24576;
        public const int MaximumCustomDataChars = MaximumOwnedChars + MaximumUnrelatedChars;
        public const int RowsPerPage = 16;

        public static bool TryRead(string source, out TerminalOwnedSection section, out string error)
        {
            source = source ?? string.Empty;
            section = new TerminalOwnedSection(); error = string.Empty;
            if (source.Length > MaximumCustomDataChars)
            { error = "Custom Data is too large for the live panel. Use ship-tool chat commands instead."; return false; }
            int begin = FindLine(source, Begin, 0), end = FindLine(source, End, 0);
            if (begin < 0 && end < 0)
            {
                if (source.Length > MaximumUnrelatedChars)
                { error = "Existing Custom Data is too large to append the live panel. Use ship-tool chat commands instead."; return false; }
                section.Prefix = source; return true;
            }
            if (begin < 0 || end < begin || FindLine(source, Begin, begin + Begin.Length) >= 0 || FindLine(source, End, end + End.Length) >= 0)
            { error = "The Enhanced Ship Tools panel markers are incomplete or repeated. Remove that panel section and enable it again."; return false; }
            int bodyStart = AfterNewline(source, begin + Begin.Length);
            int ownedStart = begin;
            // Append always adds this separator; removing it restores the previous text exactly.
            if (ownedStart > 0 && source[ownedStart - 1] == '\n')
            { ownedStart--; if (ownedStart > 0 && source[ownedStart - 1] == '\r') ownedStart--; }
            int ownedEnd = AfterNewline(source, end + End.Length);
            if (ownedEnd - ownedStart > MaximumOwnedChars)
            { error = "The Enhanced Ship Tools panel exceeds its text limit. Remove that panel section and enable it again."; return false; }
            section.Found = true;
            section.Prefix = source.Substring(0, ownedStart);
            section.Body = source.Substring(bodyStart, end - bodyStart);
            section.Suffix = source.Substring(ownedEnd);
            if (section.Prefix.Length + section.Suffix.Length > MaximumUnrelatedChars)
            { error = "Existing Custom Data is too large to update the live panel. Use ship-tool chat commands instead."; return false; }
            return true;
        }

        public static string Replace(TerminalOwnedSection section, string body)
        {
            if (section == null) throw new ArgumentNullException(nameof(section));
            if (body == null) throw new ArgumentNullException(nameof(body));
            string owned = "\n" + Begin + "\n" + body.TrimEnd('\r', '\n') + "\n" + End + "\n";
            if (owned.Length > MaximumOwnedChars || section.Prefix.Length + section.Suffix.Length > MaximumUnrelatedChars)
                throw new InvalidOperationException("The live panel text exceeds its limit.");
            return section.Prefix + owned + section.Suffix;
        }

        public static string Render(ToolSnapshot snapshot, int page, string result)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            int pages = Math.Max(1, (snapshot.Targets.Count + RowsPerPage - 1) / RowsPerPage);
            page = Math.Max(1, Math.Min(page, pages));
            var text = new StringBuilder(4096);
            text.Append("Space Engineers [Enhanced] - Welders & Grinders\n");
            text.Append("Status: ").Append(Clean(snapshot.Status, 160)).Append('\n');
            if (!string.IsNullOrWhiteSpace(snapshot.Waiting)) text.Append("Waiting: ").Append(Clean(snapshot.Waiting, 320)).Append('\n');
            text.Append("Reach: native ").Append(snapshot.Radius.ToString("0.##", CultureInfo.InvariantCulture)).Append(" m radius\n");
            if (!string.IsNullOrWhiteSpace(snapshot.PolicySummary)) text.Append("Filter: ").Append(Clean(snapshot.PolicySummary, 320)).Append('\n');
            text.Append("\nQueue: page ").Append(page).Append('/').Append(pages).Append(" (").Append(snapshot.Targets.Count).Append(" visible targets)\n");
            if (snapshot.Targets.Count == 0) text.Append("No work targets are currently visible in native reach.\n");
            for (int i = (page - 1) * RowsPerPage; i < Math.Min(snapshot.Targets.Count, page * RowsPerPage); i++)
            {
                ToolTarget target = snapshot.Targets[i];
                text.Append(i + 1).Append(". ").Append(Clean(target.Name, 96));
                if (target.Priority > 0) text.Append(" [priority ").Append(target.Priority).Append(']');
                if (!string.IsNullOrWhiteSpace(target.Detail)) text.Append(" — ").Append(Clean(target.Detail, 160));
                text.Append('\n');
            }
            text.Append("\nCommand: \nView revision: ").Append(snapshot.Revision.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (!string.IsNullOrWhiteSpace(result)) text.Append("Last result: ").Append(Clean(result, 240)).Append('\n');
            text.Append("\nEnter one command above, then close/save Custom Data.\n")
                .Append("first 3 | up 3 | down 3 | reset\n")
                .Append("ignore 3 | allow 3\n")
                .Append("color all | color only 3 | color except 3\n")
                .Append("page 2 | refresh\n")
                .Append("Numbers refer to the displayed queue. Native reach and access rules still apply.\n")
                .Append("Use !shiptools terminal off to remove this panel.\n");
            return text.ToString();
        }

        internal static string Clean(string value, int maximum)
        {
            if (value == null) return string.Empty;
            int length = Math.Min(value.Length, maximum);
            if (length > 0 && char.IsHighSurrogate(value[length - 1])) length--;
            var result = new StringBuilder(length);
            for (int i = 0; i < length; i++)
            {
                char c = value[i];
                result.Append(char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c);
            }
            return result.ToString();
        }

        private static int FindLine(string source, string marker, int start)
        {
            int position = start;
            while ((position = source.IndexOf(marker, position, StringComparison.Ordinal)) >= 0)
            {
                int after = position + marker.Length;
                if ((position == 0 || source[position - 1] == '\n') && (after == source.Length || source[after] == '\r' || source[after] == '\n')) return position;
                position += marker.Length;
            }
            return -1;
        }

        private static int AfterNewline(string source, int position)
        {
            if (position < source.Length && source[position] == '\r') position++;
            if (position < source.Length && source[position] == '\n') position++;
            return position;
        }
    }

    internal sealed class TerminalCommand
    {
        public string Action = string.Empty, ColorMode = string.Empty;
        public int Row;
        public long Revision;

        public bool TryResolve(ToolSnapshot snapshot, out ToolTarget target, out string error)
        {
            target = null; error = string.Empty;
            if (snapshot == null || snapshot.Revision != Revision)
            { error = "The queue view changed. Review the refreshed queue and enter the command again."; return false; }
            if (Row > 0 && Action != "page")
            {
                if (Row > snapshot.Targets.Count) { error = "That queue number is no longer available. Review the refreshed queue."; return false; }
                // Row text supplied by a player is never used as a target identity.
                target = snapshot.Targets[Row - 1];
            }
            return true;
        }

        public static bool TryParse(string body, out TerminalCommand command, out string error)
        {
            command = null; error = string.Empty;
            if (body == null || body.Length > VanillaTerminalData.MaximumOwnedChars)
            { error = "The panel command is invalid."; return false; }
            string action = null, revision = null;
            foreach (string raw in body.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("Command:", StringComparison.OrdinalIgnoreCase))
                {
                    if (action != null) { error = "Keep one Command line in the panel."; return false; }
                    action = line.Substring(8).Trim();
                }
                else if (line.StartsWith("View revision:", StringComparison.OrdinalIgnoreCase))
                {
                    if (revision != null) { error = "Keep one View revision line in the panel."; return false; }
                    revision = line.Substring(14).Trim();
                }
            }
            if (string.IsNullOrEmpty(action)) return true;
            long view;
            if (action.Length > 96 || !long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out view) || view < 0)
            { error = "The command needs the unchanged View revision. Review the refreshed panel and try again."; return false; }
            string[] parts = action.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var value = new TerminalCommand { Action = parts[0].ToLowerInvariant(), Revision = view };
            if ((value.Action == "refresh" || value.Action == "reset") && parts.Length == 1) { command = value; return true; }
            if (value.Action == "color")
            {
                if (parts.Length >= 2) value.ColorMode = parts[1].ToLowerInvariant();
                if (value.ColorMode == "all" && parts.Length == 2) { command = value; return true; }
                if ((value.ColorMode == "only" || value.ColorMode == "except") && parts.Length == 3 && TryRow(parts[2], out value.Row))
                { command = value; return true; }
            }
            else if ((value.Action == "first" || value.Action == "up" || value.Action == "down" || value.Action == "ignore" || value.Action == "allow" || value.Action == "page") &&
                parts.Length == 2 && TryRow(parts[1], out value.Row))
            {
                if (value.Action != "page" || value.Row <= 4) { command = value; return true; }
            }
            error = "Use first/up/down/ignore/allow <number>, reset, color all/only/except, page <1–4>, or refresh.";
            return false;
        }

        private static bool TryRow(string text, out int row)
        { return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out row) && row >= 1 && row <= ToolProtocol.MaximumTargets; }
    }
}
