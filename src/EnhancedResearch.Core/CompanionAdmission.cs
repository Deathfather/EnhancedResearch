using System;

namespace EnhancedResearch.Core
{
    public sealed class CompanionPolicy
    {
        public bool Required { get; set; } = true;
        public int JoinGraceSeconds { get; set; } = 120;
        public int LoadingTimeoutSeconds { get; set; } = 900;
        public int HeartbeatTimeoutSeconds { get; set; } = 90;
        public string SupportUrl { get; set; } = "";

        public void Validate()
        {
            if (JoinGraceSeconds < 30 || JoinGraceSeconds > 600 || LoadingTimeoutSeconds < JoinGraceSeconds ||
                LoadingTimeoutSeconds > 3600 || HeartbeatTimeoutSeconds < 60 || HeartbeatTimeoutSeconds > 600)
                throw new ArgumentException("Companion grace must be 30-600 seconds, loading timeout grace-3600, and heartbeat timeout 60-600.");
            ValidateUrl(SupportUrl);
        }

        private static void ValidateUrl(string value)
        {
            if (value == "") return;
            Uri uri;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 500 || value != value.Trim() ||
                value.IndexOfAny(new[] { '\r', '\n', '\t', ' ' }) >= 0 ||
                !Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" ||
                string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("Support links must be HTTPS web addresses (no credentials or spaces).");
        }

        public string Instructions(int remainingSeconds, bool incompatible)
        {
            return (incompatible ? "The Research Workshop mod is incompatible with this server." :
                "Waiting for the Research Workshop mod.") +
                "\n\nLet Steam finish downloading the server mods, then reconnect. Your research is saved." +
                "\n\nBuilding is paused until Research connects. Disconnect in about " +
                Math.Max(0, remainingSeconds) + " seconds." +
                (string.IsNullOrEmpty(SupportUrl) ? "" : "\n\nSupport: " + SupportUrl);
        }
    }

    public static class CompanionProtocol
    {
        public const ushort Channel = 48762;
        public const int Version = 1;
        public const int MaximumBytes = 2048;
        public const string WorkshopUiId = "EnhancedResearch.WorkshopUI.v1";
    }

    public sealed class CompanionMessage
    {
        public int Version { get; set; } = CompanionProtocol.Version;
        public int ResearchVersion { get; set; } = ResearchProtocol.Version;
        public string PluginId { get; set; } = "";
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
                message.PluginId != CompanionProtocol.WorkshopUiId)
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
