using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EnhancedResearch.Core;
using EnhancedResearch.Display;
using VRageMath;

namespace EnhancedResearch.Client
{
    internal static class ResearchConsole
    {
        internal static readonly Color Background = new Color(18, 23, 27);
        internal static readonly Color Surface = new Color(25, 32, 37);
        internal static readonly Color Raised = new Color(32, 42, 48);
        internal static readonly Color Line = new Color(56, 75, 83);
        internal static readonly Color Text = new Color(225, 235, 239);
        internal static readonly Color Muted = new Color(145, 164, 174);
        internal static readonly Color Cyan = new Color(103, 209, 228);
        internal static readonly Color Mint = new Color(151, 231, 211);
        internal static readonly Color Amber = new Color(231, 186, 111);
        internal static readonly Color Selected = new Color(39, 70, 80);
        internal static readonly Color CategoryBar = new Color(66, 122, 134);
        internal static readonly Color Gold = new Color(231, 206, 131);
        internal static readonly Color Quantum = new Color(146, 220, 222);
        internal static readonly Color OnlineBoost = new Color(113, 239, 184);
        internal static readonly Color IdleTracker = Color.Lerp(Muted, Text, .35f);
        internal static readonly Color HudTextShadow = new Color(0, 0, 0, 225);
        internal static Color TierColor(int tier)
        {
            switch (tier)
            {
                case 0: return new Color(185, 206, 212);
                case 1: return new Color(117, 214, 122);
                case 2: return new Color(79, 148, 255);
                case 3: return new Color(211, 138, 246);
                default: return Text;
            }
        }
        internal static Color ViewColor(int view)
        {
            return view == 1 ? Amber : view == 2 ? Mint : view == 3 ? Gold : Cyan;
        }
        internal static Color TimerColor(ResearchItem item)
        {
            if (item == null || item.Tier == 0 && !IsCertification(item)) return AccentText(Cyan);
            return IsCertification(item) ? Gold : Color.Lerp(TierColor(item.Tier), Text, .18f);
        }
        internal static Color TrackerColor(ResearchJob job, ResearchItem item, DateTime now)
        {
            if (job == null) return IdleTracker;
            return ResearchText.TrackerSecondsLeft(job, now) <= 0 ? Amber : TimerColor(item);
        }
        internal static Color QueueStatusColor(bool boosted, QueueTiming timing)
        {
            return boosted ? OnlineBoost : timing.AwaitingServer || timing.Paused ? Amber : timing.Training ? Text : Muted;
        }
        internal static Color VariantColor(long variant) { return variant == 1 ? Quantum : variant == 0 ? Cyan : Text; }
        internal static Color SortColor(long sort) { return sort < 2 ? Cyan : sort < 4 ? Amber : sort < 6 ? Mint : new Color(203, 170, 226); }
        internal static Color ControlFill(Color accent, bool selected, bool hover = false)
        {
            return Color.Lerp(Raised, accent, hover ? selected ? 0.18f : 0.12f : selected ? 0.15f : 0.055f);
        }
        internal static Color AccentText(Color accent, bool selected = false)
        {
            return Color.Lerp(accent, Text, selected ? 0.45f : 0.12f);
        }
        internal static Color CategoryColor(string category)
        {
            switch (category)
            {
                case "Armor": return new Color(156, 192, 220);
                case "Atmosphere": return new Color(112, 215, 204);
                case "Decorative": return new Color(222, 162, 212);
                case "Economy": return Amber;
                case "Flight & Navigation": return new Color(126, 180, 255);
                case "Gravity": return new Color(191, 166, 239);
                case "Living & Survival": return new Color(156, 216, 149);
                case "Logistics": return new Color(120, 208, 225);
                case "Mechanical": return new Color(227, 169, 132);
                case "Power": return new Color(225, 213, 143);
                case "Production": return new Color(232, 181, 120);
                case "Tools & Construction": return new Color(209, 191, 142);
                case "Weapons & Defense": return new Color(231, 151, 158);
                case "Automation": return new Color(162, 196, 238);
                case "Communications": return new Color(153, 205, 224);
                case "Structure": return new Color(178, 199, 210);
                case "Lighting": return new Color(230, 221, 174);
                default: return Text;
            }
        }
        internal static readonly string[] SortNames = { "Name A-Z", "Name Z-A", "Shortest time", "Longest time",
            "Status A-Z", "Status Z-A", "Type A-Z", "Type Z-A" };

        internal static bool IsCertification(ResearchItem item) { return item.Category == "Engineering Certification"; }
        internal static string Rank(IEnumerable<ResearchItem> items, ISet<string> completed)
        {
            var certificates = items.Where(IsCertification).ToArray();
            if (certificates.Length == 0) return "TECHNOLOGY RESEARCH";
            int rank = certificates.Where(i => completed.Contains(i.Id)).Select(i => i.Tier).DefaultIfEmpty(0).Max();
            return rank == 0 ? "BASE ENGINEERING  |  T0" : "CERTIFIED " + ResearchBrowser.TierName(rank).ToUpperInvariant();
        }
        internal static string CertificateProgress(ResearchItem item, IDictionary<string, ResearchItem> items, ISet<string> completed)
        {
            var required = item.Prerequisites.Where(id => items.ContainsKey(id) && !IsCertification(items[id])).ToArray();
            return required.Count(completed.Contains) + " / " + required.Length + " T" + (item.Tier - 1) + " technologies complete";
        }
        internal static string CertificateStatus(ResearchItem item, ISet<string> completed, IEnumerable<ResearchJob> queue, bool saved)
        {
            if (completed.Contains(item.Id)) return "CERTIFIED";
            var jobs = queue.ToArray();
            var own = jobs.FirstOrDefault(j => j.SkillId == item.Id);
            if (own != null) return own.StartedUtc == default(DateTime) ? "QUEUED" : "IN RESEARCH";
            if (saved) return "SAVED";
            if (item.Prerequisites.All(completed.Contains)) return "AVAILABLE";
            var reachable = new HashSet<string>(completed);
            reachable.UnionWith(jobs.Select(j => j.SkillId));
            return item.Prerequisites.All(reachable.Contains) ? "READY TO QUEUE" : "LOCKED";
        }
        internal static string CertificateFooter(ResearchItem item, IEnumerable<ResearchJob> queue, IDictionary<string, DateTime> awards,
            DateTime now, Func<double, string> duration)
        {
            DateTime earned;
            if (awards.TryGetValue(item.Id, out earned)) return "CERTIFIED  " + earned.ToLocalTime().ToString("MMM d, yyyy  HH:mm");
            var job = queue.FirstOrDefault(j => j.SkillId == item.Id);
            if (job != null)
            {
                double remaining = job.DurationSeconds - job.ProgressSeconds - (job.StartedUtc == default(DateTime) ? 0 : Math.Max(0, (now - job.StartedUtc).TotalSeconds));
                return job.StartedUtc == default(DateTime) ? "Queued  |  " + duration(remaining) + " to research" : "Certification in " + duration(remaining);
            }
            return item.Credits.ToString("N0") + " SC  |  " + duration(item.Seconds) + "  |  Authorises T" + item.Tier + " research";
        }
        internal sealed class QueueTiming
        {
            public DateTime FinishUtc { get; set; }
            public double RemainingSeconds { get; set; }
            public bool Paused { get; set; }
            public bool Training { get; set; }
            public bool AwaitingServer { get; set; }
        }
        internal static IReadOnlyList<QueueTiming> CalculateTimings(IReadOnlyList<ResearchJob> jobs, DateTime now)
        {
            var result = new List<QueueTiming>(jobs.Count);
            DateTime finish = now;
            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                bool started = i == 0 && job.StartedUtc != default(DateTime);
                DateTime start = started ? job.StartedUtc : finish;
                double outstanding = Math.Max(0, job.DurationSeconds - job.ProgressSeconds);
                finish = start.AddSeconds(outstanding);
                result.Add(new QueueTiming { FinishUtc = finish,
                    RemainingSeconds = started ? Math.Max(0, (finish - now).TotalSeconds) : outstanding,
                    Paused = !started && job.ProgressSeconds > 0, Training = started && now < finish,
                    AwaitingServer = started && finish <= now });
            }
            return result;
        }
        internal static List<string> Requirements(ResearchItem item, IDictionary<string, ResearchItem> items, ISet<string> completed)
        {
            return item.Prerequisites.Select(id => items.ContainsKey(id) ?
                (completed.Contains(id) ? "Complete  |  " : "Required  |  ") + items[id].Name : "Required technology")
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal sealed class NavigationEntry
        {
            public string Key, Name, Category, Type;
            public int Depth, Count;
            public bool Expanded, HasChildren;
        }

        internal static List<NavigationEntry> Navigation(IEnumerable<ResearchItem> items, ISet<string> expanded)
        {
            var result = new List<NavigationEntry>();
            foreach (var category in items.GroupBy(ResearchBrowser.Category).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var types = category.GroupBy(FamilyKey).OrderBy(g => FamilyName(g.Key), StringComparer.CurrentCultureIgnoreCase).ToArray();
                bool open = expanded.Contains(category.Key);
                result.Add(new NavigationEntry { Key = category.Key, Category = category.Key, Name = category.Key,
                    Count = category.Count(), Expanded = open, HasChildren = types.Length > 1 });
                if (open && types.Length > 1)
                    foreach (var type in types)
                        result.Add(new NavigationEntry { Key = category.Key + "/" + type.Key, Category = category.Key,
                            Type = type.Key, Name = FamilyName(type.Key), Depth = 1, Count = type.Count() });
            }
            return result;
        }

        internal static bool InCategory(ResearchItem item, string category, string type)
        {
            return (category == null || ResearchBrowser.Category(item) == category) && (type == null || FamilyKey(item) == type);
        }

        private static string FamilyKey(ResearchItem item)
        {
            return ResearchBrowser.AuditedCategory(item) == null ? item.Category ?? "" : "AuditedVariants";
        }

        internal static IOrderedEnumerable<ResearchItem> Sort(IEnumerable<ResearchItem> items, long mode, Func<ResearchItem, string> status)
        {
            var names = StringComparer.CurrentCultureIgnoreCase;
            switch (mode)
            {
                case 1: return items.OrderByDescending(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                case 2: return items.OrderBy(i => i.Seconds).ThenBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                case 3: return items.OrderByDescending(i => i.Seconds).ThenBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                case 4: return items.OrderBy(status, names).ThenBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                case 5: return items.OrderByDescending(status, names).ThenBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                case 6: return items.OrderBy(i => i.Category, names).ThenBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                case 7: return items.OrderByDescending(i => i.Category, names).ThenBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
                default: return items.OrderBy(i => i.Name, names).ThenBy(i => i.Id, StringComparer.Ordinal);
            }
        }

        internal static Color StateColor(string status)
        {
            return status == "Locked" ? Amber : status == "Complete" || status == "Training" ? Mint :
                status == "Queued" || status == "Saved" ? Cyan : Text;
        }

        internal static string Prerequisites(ResearchItem item, IDictionary<string, ResearchItem> items, ISet<string> completed,
            ISet<string> queued)
        {
            if (item.Prerequisites.Count == 0) return "No prerequisites";
            return string.Join("\n", item.Prerequisites.Select(id => {
                ResearchItem required;
                string name = items.TryGetValue(id, out required) ? required.Name : "Prerequisite technology";
                return (completed.Contains(id) ? "Complete: " : queued.Contains(id) ? "Queued: " : "Requires: ") + name;
            }));
        }

        internal static List<string> Members(ResearchItem item)
        {
            return item.Blocks.Select(b => string.IsNullOrWhiteSpace(b.Name) ? item.Name : b.Name)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static string FamilyName(string type)
        {
            switch (type)
            {
                case "ShipWelder": return "Ship Welders";
                case "ShipGrinder": return "Ship Grinders";
                case "Refinery": return "Refineries";
                case "Assembler": return "Assemblers";
                case "Thrust": return "Thrusters";
                case "CubeBlock": return "Block Variants";
                case "AuditedVariants": return "Block Families";
                case "MyProgrammableBlock": return "Programmable Blocks";
                case "LCDPanelsBlock": return "Display Consoles";
                case "Gyro": return "Gyroscopes";
            }
            if (string.IsNullOrEmpty(type)) return "Other Variants";
            var text = new StringBuilder();
            foreach (char c in type)
            {
                if (char.IsUpper(c) && text.Length > 0 && !char.IsUpper(text[text.Length - 1])) text.Append(' ');
                text.Append(c);
            }
            return text.ToString();
        }
    }
}
