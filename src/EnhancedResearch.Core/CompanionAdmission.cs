using System;

namespace EnhancedResearch.Core
{
    public sealed class CompanionPolicy
    {
        public bool Required { get; set; } = true;
        public bool AllowWorkshopUi { get; set; } = false;
        public int JoinGraceSeconds { get; set; } = 120;
        public int LoadingTimeoutSeconds { get; set; } = 900;
        public int HeartbeatTimeoutSeconds { get; set; } = 90;
        public string PulsarUrl { get; set; } = "https://github.com/SpaceGT/Pulsar";
        public string PluginGuideUrl { get; set; } = "";
        public string SupportUrl { get; set; } = "";
        public bool PubliclyListed { get; set; } = false;

        public void Validate()
        {
            if (JoinGraceSeconds < 30 || JoinGraceSeconds > 600 || LoadingTimeoutSeconds < JoinGraceSeconds ||
                LoadingTimeoutSeconds > 3600 || HeartbeatTimeoutSeconds < 60 || HeartbeatTimeoutSeconds > 600)
                throw new ArgumentException("Companion grace must be 30-600 seconds, loading timeout grace-3600, and heartbeat timeout 60-600.");
            ValidateUrl(PulsarUrl, false);
            ValidateUrl(PluginGuideUrl, true);
            ValidateUrl(SupportUrl, true);
        }

        private static void ValidateUrl(string value, bool optional)
        {
            if (optional && value == "") return;
            Uri uri;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 500 || value != value.Trim() ||
                value.IndexOfAny(new[] { '\r', '\n', '\t', ' ' }) >= 0 ||
                !Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" ||
                string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("Installation and support links must be HTTPS web addresses (no credentials or spaces).");
        }

        public string Instructions(int remainingSeconds, bool incompatible)
        {
            if (AllowWorkshopUi)
                return "This server needs a working Research interface. The Workshop Research UI loads with the server's mods; Pulsar is optional.\n\n" +
                    "Please reconnect and let Steam finish downloading the server mods. If the Research window does not appear, contact the server administrator." +
                    "\n\nBuilding stays blocked until an interface responds. Your research is safe. Disconnect in about " + Math.Max(0, remainingSeconds) + " seconds." +
                    (string.IsNullOrEmpty(SupportUrl) ? "" : "\n\nSupport: " + SupportUrl) +
                    "\n\nOptional native G-menu interface: " + PulsarUrl +
                    (string.IsNullOrEmpty(PluginGuideUrl) ? "" : "\nResearch plugin: " + PluginGuideUrl);
            return (incompatible ? "Your Enhanced Research companion is outdated or incompatible." :
                "This server requires the Enhanced Research client companion.") +
                "\n\nBuilding is blocked until the companion connects. You will be disconnected in about " +
                Math.Max(0, remainingSeconds) + " seconds. This is not a ban; your research is safe.\n\n" +
                "1. Leave the server and close Space Engineers.\n2. Install Pulsar using its official instructions:\n" + PulsarUrl +
                "\n\n3. " + (PubliclyListed ?
                "Launch through Pulsar. Open Plugins, click + under Plugins, and search for Space Engineers [Enhanced] - Research. Add it, enable it and click Apply." :
                "Get the Enhanced Research companion from the server's installation guide or administrator. It is not publicly listed in Pulsar.") +
                (string.IsNullOrEmpty(PluginGuideUrl) ? "" : "\nPlugin installation guide:\n" + PluginGuideUrl) +
                "\n\n4. Restart the game through Pulsar, then reconnect. Installing Pulsar alone is not enough: the Research companion must be enabled." +
                (string.IsNullOrEmpty(SupportUrl) ? "" : "\n\nNeed help?\n" + SupportUrl) +
                "\n\nKeep a screenshot of these instructions before leaving. Nothing will be downloaded or installed automatically.";
        }
    }

    public static class CompanionProtocol
    {
        public const ushort Channel = 48762;
        public const int Version = 1;
        public const int MaximumBytes = 2048;
        public const string PluginId = "ace2f0f4-9e68-4b78-9455-4f35d5ae883e";
        public const string WorkshopUiId = "EnhancedResearch.WorkshopUI.v1";
        public const long LocalUiChannel = 48762001;
    }

    public sealed class CompanionMessage
    {
        public int Version { get; set; } = CompanionProtocol.Version;
        public int ResearchVersion { get; set; } = ResearchProtocol.Version;
        public string PluginId { get; set; } = CompanionProtocol.PluginId;
        public string Challenge { get; set; }
    }

    [Flags]
    public enum CompanionAction { None = 0, Challenge = 1, Notice = 2, Disconnect = 4 }

    // All times are monotonic elapsed seconds, independent of research's persisted UTC clock.
    public sealed class CompanionSession
    {
        private readonly CompanionPolicy policy;
        private readonly double joined;
        private double? ready;
        private double? lastResponse;
        private double nextChallenge;
        private double nextKick;
        private bool notified;
        private bool disconnected;
        public string Challenge { get; } = Guid.NewGuid().ToString("N");
        public bool Incompatible { get; private set; }

        public CompanionSession(CompanionPolicy policy, double now)
        {
            policy.Validate();
            this.policy = policy;
            joined = now;
            nextChallenge = now;
        }

        public void ObserveReady(double now) { if (!ready.HasValue) ready = now; }

        public bool Allowed(double now)
        {
            return !policy.Required || (!disconnected && lastResponse.HasValue &&
                now - lastResponse.Value < policy.HeartbeatTimeoutSeconds);
        }

        public bool Accept(CompanionMessage message, double now)
        {
            if (disconnected || (!Allowed(now) && now >= Deadline) || message == null || message.Challenge != Challenge) return false;
            if (message.Version != CompanionProtocol.Version || message.ResearchVersion != ResearchProtocol.Version ||
                (message.PluginId != CompanionProtocol.PluginId &&
                    (!policy.AllowWorkshopUi || message.PluginId != CompanionProtocol.WorkshopUiId)))
            {
                Incompatible = true;
                return false;
            }
            lastResponse = now;
            Incompatible = false;
            notified = false;
            return true;
        }

        private double Deadline => lastResponse.HasValue ? lastResponse.Value + policy.HeartbeatTimeoutSeconds + policy.JoinGraceSeconds :
            ready.HasValue ? Math.Min(joined + policy.LoadingTimeoutSeconds, ready.Value + policy.JoinGraceSeconds) :
            joined + policy.LoadingTimeoutSeconds;

        public int RemainingSeconds(double now) { return (int)Math.Max(0, Math.Ceiling(Deadline - now)); }

        public CompanionAction Poll(double now)
        {
            if (!policy.Required) return CompanionAction.None;
            if (disconnected || (!Allowed(now) && now >= Deadline))
            {
                disconnected = true;
                if (now < nextKick) return CompanionAction.None;
                nextKick = now + 10;
                return CompanionAction.Disconnect;
            }
            var action = CompanionAction.None;
            if (now >= nextChallenge)
            {
                nextChallenge = now + 15;
                action |= CompanionAction.Challenge;
            }
            if (!Allowed(now) && ready.HasValue && now - ready.Value >= 15 && !notified)
            {
                notified = true;
                action |= CompanionAction.Notice;
            }
            return action;
        }
    }
}
