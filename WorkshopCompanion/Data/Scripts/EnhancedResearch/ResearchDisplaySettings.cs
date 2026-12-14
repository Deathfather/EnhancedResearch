using System;
using EnhancedResearch.Core;
using Sandbox.ModAPI;
using VRage;
using VRage.Utils;

namespace EnhancedResearch.Display
{
    public sealed class ResearchDisplaySettings
    {
        public float TextScale { get; set; } = 1f;
        public float WindowWidth { get; set; } = 1080f;
        public float WindowHeight { get; set; } = 710f;
        public float NativeSize { get; set; } = 1f;

        public void Validate()
        {
            TextScale = Limit(TextScale, 0.8f, 1.2f, 1f);
            WindowWidth = Limit(WindowWidth, 840f, 1600f, 1080f);
            WindowHeight = Limit(WindowHeight, 560f, 1000f, 710f);
            NativeSize = Limit(NativeSize, 0.85f, 1f, 1f);
        }
        private static float Limit(float value, float min, float max, float fallback)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? fallback : Math.Max(min, Math.Min(max, value));
        }
        public static ResearchDisplaySettings Load()
        {
            try
            {
                if (MyAPIGateway.Utilities.FileExistsInLocalStorage("Display.xml", typeof(ResearchDisplaySettings)))
                    using (var reader = MyAPIGateway.Utilities.ReadFileInLocalStorage("Display.xml", typeof(ResearchDisplaySettings)))
                    {
                        var settings = MyAPIGateway.Utilities.SerializeFromXML<ResearchDisplaySettings>(reader.ReadToEnd());
                        if (settings != null) { settings.Validate(); return settings; }
                    }
            }
            catch (Exception error) { MyLog.Default.WriteLine("[Enhanced Research] Display settings could not load: " + error.Message); }
            return new ResearchDisplaySettings();
        }
        public void Save()
        {
            Validate();
            try
            {
                using (var writer = MyAPIGateway.Utilities.WriteFileInLocalStorage("Display.xml", typeof(ResearchDisplaySettings)))
                    writer.Write(MyAPIGateway.Utilities.SerializeToXML(this));
            }
            catch (Exception error) { MyLog.Default.WriteLine("[Enhanced Research] Display settings could not save: " + error.Message); }
        }
    }

    public static class ResearchText
    {
        public const string IdlePrompt = "Press Alt+R to research new technology";
        public static string Duration(double seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return time.TotalDays >= 1 ? (int)time.TotalDays + "d " + time.Hours + "h" : time.TotalHours >= 1 ?
                (int)time.TotalHours + "h " + time.Minutes + "m" : time.TotalMinutes >= 1 ?
                (int)time.TotalMinutes + "m " + time.Seconds + "s" : time.Seconds + "s";
        }
        public static string UnknownTechnology
        {
            get
            {
                const string key = "NotificationBlockNotResearched";
                string text = MyTexts.GetString(MyStringId.GetOrCompute(key));
                return string.IsNullOrEmpty(text) || text == key ? "Unknown technology. You have to research it first." : text;
            }
        }

        public static bool BypassPrompts(bool administrator, bool creativeWorld, bool localCreativeTools, bool serverCreativeTools)
        {
            // In survival, the public copy/paste flag is the live Creative Tools toggle. In creative
            // worlds it can instead be a world setting, so only the server's explicit tools flag is used.
            return administrator && (creativeWorld ? serverCreativeTools : localCreativeTools);
        }

        public static bool NeedsResearchPrompt(bool ready, bool managed, bool learned, bool creativeTools)
        {
            return ready && managed && !learned && !creativeTools;
        }

        public static string TechnologyCount(int count)
        {
            return count + (count == 1 ? " technology" : " technologies");
        }

        public static string TrackerText(ResearchJob active, string name, DateTime serverNow, Func<double, string> duration)
        {
            if (active == null) return IdlePrompt;
            double elapsed = active.StartedUtc == default(DateTime) ? 0 : Math.Max(0, (serverNow - active.StartedUtc).TotalSeconds);
            double remaining = Math.Max(0, active.DurationSeconds - active.ProgressSeconds - elapsed);
            return name + "  |  " + duration(remaining) + " remaining";
        }

        public static string BoostBadge(ActiveResearchInfo active, string skillId, bool training)
        {
            return training && active != null && active.SkillId == skillId && active.Rate > 1 && active.Rate <= 100 ?
                active.Rate.ToString("0.##") + "x Online Boost" : null;
        }

        public static string TrackerBadge(ActiveResearchInfo active, ResearchJob job, DateTime now)
        {
            if (job == null || job.StartedUtc == default(DateTime)) return null;
            return BoostBadge(active, job.SkillId, TrackerSecondsLeft(job, now) > 0);
        }

        public const float TrackerHudY = .951f;
        public const float TrackerBoostY = .930f;
        // Center between the right edge of the suit panel and the hotbar's left controls.
        public const float TrackerSlotCenter = .2805f;
        public const float TrackerSlotWidth = .077f;

        public static string CompactTrackerText(ResearchJob active, DateTime serverNow)
        {
            if (active == null) return "Alt+R: Research";
            double remaining = TrackerSecondsLeft(active, serverNow);
            return remaining > 0 ? "Research: " + Duration(remaining) : "Research syncing";
        }

        public static double TrackerSecondsLeft(ResearchJob active, DateTime serverNow)
        {
            double elapsed = active.StartedUtc == default(DateTime) ? 0 : Math.Max(0, (serverNow - active.StartedUtc).TotalSeconds);
            return Math.Max(0, active.DurationSeconds - active.ProgressSeconds - elapsed);
        }

        public static void TrackerSlot(float width, float height, out float center, out float slotWidth)
        {
            // Keep the tracker alongside the HUD's centered 16:9 layout on wide displays.
            float referenceWidth = Math.Min(width, height * (16f / 9f));
            center = (width - referenceWidth) * .5f + referenceWidth * TrackerSlotCenter;
            slotWidth = referenceWidth * TrackerSlotWidth;
        }

        public static string FinishButton(long credits) { return "Finish Now | " + credits.ToString("N0") + " SC"; }

        public static bool ValidOffer(ResearchBuyoutOffer offer, string skillId, DateTime now)
        {
            return offer != null && offer.SkillId == skillId && offer.Credits > 0 &&
                !string.IsNullOrEmpty(offer.Token) && offer.ExpiresUtcTicks > now.Ticks;
        }
    }

    public static class ResearchHelp
    {
        public const string Standard = "The server lists research for the blocks installed in this world. Choose a category or search for a block. View variants shows everything included in one purchase.\n\n" +
            "Research costs Space Credits. Only the first item trains, including while you are offline. Purchased shows active, queued and paused research. Resume keeps your paid time and progress.\n\n" +
            "The server sets training speed and prices. Blocks without Computers normally take half as long; Prototech takes 50% longer instead. When available, Finish Now shows the price before you confirm.";
        public const string Text = "Research uses Space Credits and real elapsed time, including offline time. Building gives no research progress.\n\n" +
            "Choose a tier across the top, then a category in the left rail. Expand categories for functional subcategories. Search filters immediately; View variants lists every block in the selected shared unlock.\n\n" +
            "When the server enables Engineering gates, Certifications shows Engineering I, II and III, their requirements, saved research and permanent earned dates. Complete every normal previous-tier technology, then research the certification to open the next tier. Quantum is optional.\n\n" +
            "Only the first item in your queue trains. Use the arrows to change priorities without losing earned time.\n\n" +
            "You can queue T0, T1, T2 and T3 in order. A prerequisite must be completed or earlier in the queue. Removing a prerequisite also pauses its dependent research.\n\n" +
            "Cancel keeps payment and earned time. Find technologies under Purchased, and certifications under Certifications, to resume free after restoring prerequisites. Completed contains learned block research.\n\n" +
            "A shared research group unlocks every listed variant together. Standard and Quantum remain separate. Each tier costs 1.5x time and credits; equivalent Quantum research costs 8x by default. Server settings may change these values.\n\n" +
            "The server sets the quotes you see. On servers with construction-based timing, Prototech takes 50% longer. Other blocks with known recipes and no Computers take half the usual time. Computer-equipped blocks, unknown recipes, and certifications keep their usual times.\n\n" +
            "Groups add their block times together. Already-paid research keeps its original duration and earned progress. An online boost changes your training speed, not the quoted base time.\n\n" +
            "On updated servers, atmospheric, ion, hydrogen and dark energy propulsion are separate technologies. For a planetary starter ship, look for Small-grid Atmospheric Thrusters. Ground rovers have their own wheels and suspension research, separate from rotors and hinges.\n\n" +
            "Flight & Navigation lists actual ship controls. Passenger seats, bathrooms, and decorative console furniture have separate research under Living & Survival or Decorative.\n\n" +
            "Admin rank does not unlock research. Only an admin with Creative Tools enabled can bypass it; switching those tools off restores normal restrictions.";
    }
}
