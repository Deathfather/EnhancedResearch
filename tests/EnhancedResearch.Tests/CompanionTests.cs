using System;
using EnhancedResearch.Core;

internal static class CompanionTests
{
    public static void Run(Action<bool, string> check)
    {
        var policy = new CompanionPolicy();
        var session = new CompanionSession(policy, 0);
        CompanionMessage Reply(CompanionSession target) => new CompanionMessage { Challenge = target.Challenge };
        check(!session.Allowed(0), "unverified clients cannot build, regardless of saved research");
        check(session.Poll(0) == CompanionAction.Challenge && session.Poll(1) == CompanionAction.None,
            "companion probes are bounded, not sent every simulation frame");
        check(!session.Accept(new CompanionMessage { Challenge = "invalid" }, 1), "wrong challenge cannot admit a client");
        var wrong = Reply(session); wrong.Version++;
        check(!session.Accept(wrong, 2) && session.Incompatible && !session.Allowed(2), "incompatible companion cannot enter");
        wrong = Reply(session); wrong.ResearchVersion++;
        check(!session.Accept(wrong, 2), "research protocol mismatch cannot enter");
        wrong = Reply(session); wrong.PluginId = "another-plugin";
        check(!session.Accept(wrong, 2), "unrelated plugin identity cannot enter");
        session.ObserveReady(5);
        check((session.Poll(19) & CompanionAction.Notice) == 0 &&
            (session.Poll(20) & CompanionAction.Notice) != 0, "instruction dialog waits for loaded player and handshake grace");
        check((session.Poll(21) & CompanionAction.Notice) == 0, "instruction dialog does not stack every tick");
        check(session.Accept(Reply(session), 22) && session.Allowed(22) && !session.Incompatible,
            "compatible companion response admits the connected player");
        check(session.Allowed(111) && !session.Allowed(112), "missing heartbeat removes construction access at its deadline");
        check((session.Poll(112) & CompanionAction.Notice) != 0 && session.RemainingSeconds(112) == 120,
            "lost companion gets instructions and bounded reconnect grace");
        check(session.Accept(Reply(session), 115) && session.Allowed(200), "delayed companion can recover before disconnect");
        check((session.Poll(325) & CompanionAction.Disconnect) != 0 && !session.Allowed(325),
            "stopped companion is eventually disconnected");
        check(!session.Accept(Reply(session), 326), "late response cannot undo a scheduled kick");
        check(session.Poll(326) == CompanionAction.None && session.Poll(335) == CompanionAction.Disconnect,
            "failed kick retries are bounded and keep the connection denied");
        var rejoin = new CompanionSession(policy, 400);
        check(rejoin.Challenge != session.Challenge && !rejoin.Accept(Reply(session), 401),
            "reconnect gets a new challenge; previous connection response cannot grant access");
        check(rejoin.Accept(Reply(rejoin), 402) && rejoin.Allowed(402), "fresh compatible reconnect succeeds");
        var missing = new CompanionSession(policy, 0); missing.ObserveReady(10);
        check((missing.Poll(129) & CompanionAction.Disconnect) == 0 &&
            (missing.Poll(130) & CompanionAction.Disconnect) != 0, "missing plugin is removed after loaded-player grace");
        var loading = new CompanionSession(policy, 0);
        check((loading.Poll(500) & (CompanionAction.Notice | CompanionAction.Disconnect)) == 0,
            "slow downloads do not consume loaded-player grace or show premature dialog");
        check((loading.Poll(900) & CompanionAction.Disconnect) != 0, "loading-only connections cannot wait forever");
        var nearlyLoaded = new CompanionSession(policy, 0); nearlyLoaded.ObserveReady(899);
        check(nearlyLoaded.RemainingSeconds(899) == 1, "late readiness cannot extend the maximum unverified connection time");
        check(!nearlyLoaded.Accept(Reply(nearlyLoaded), 901), "late handshake cannot race the disconnect deadline before the next poll");
        var optional = new CompanionSession(new CompanionPolicy { Required = false }, 0);
        check(optional.Allowed(10000) && optional.Poll(10000) == CompanionAction.None, "operator can opt out without probes or kicks");
        var second = new CompanionSession(policy, 400);
        check(!second.Allowed(402) && !second.Accept(Reply(rejoin), 402), "one player's companion response cannot admit another player");
        string instructions = policy.Instructions(105, false);
        check(instructions.Contains("https://github.com/SpaceGT/Pulsar") && instructions.Contains("not publicly listed") &&
            instructions.Contains("close Space Engineers") && instructions.Contains("105") && instructions.Contains("not a ban"),
            "unlisted companion instructions include the Pulsar link, restart guidance, countdown, and no false public listing");
        policy.PubliclyListed = true; policy.PluginGuideUrl = "https://example.org/install"; policy.SupportUrl = "https://example.org/support";
        instructions = policy.Instructions(30, true);
        check(instructions.Contains("click +") && instructions.Contains(policy.PluginGuideUrl) && instructions.Contains(policy.SupportUrl) &&
            instructions.Contains("incompatible"), "public instructions lead players through adding and enabling companion plus operator links");
        foreach (string url in new[] { "file://example.org/test", "javascript:alert(1)", "https://user:pass@example.org", "https://example.org\nInjected", "https://example.org/a b" })
        {
            bool rejected = false;
            try { new CompanionPolicy { PluginGuideUrl = url }.Validate(); } catch (ArgumentException) { rejected = true; }
            check(rejected, "unsafe installation URL rejected: " + url.Replace('\n', ' '));
        }
        bool badTimeout = false;
        try { new CompanionPolicy { JoinGraceSeconds = 1 }.Validate(); } catch (ArgumentException) { badTimeout = true; }
        check(badTimeout, "operator cannot accidentally configure a one-second join kick");
        var message = ResearchProtocol.Decode<CompanionMessage>(ResearchProtocol.Encode(Reply(rejoin)));
        check(message.Challenge == rejoin.Challenge && message.PluginId == CompanionProtocol.PluginId &&
            ResearchProtocol.Encode(message).Length < CompanionProtocol.MaximumBytes, "companion handshake survives serialization within its small packet limit");
        var pluginOnly = new CompanionSession(new CompanionPolicy(), 0);
        var workshopReply = new CompanionMessage { Challenge = pluginOnly.Challenge, PluginId = CompanionProtocol.WorkshopUiId };
        check(!pluginOnly.Accept(workshopReply, 1) && !pluginOnly.Allowed(1), "Workshop UI is denied unless the operator permits it");
        var workshopPolicy = new CompanionPolicy { AllowWorkshopUi = true };
        var workshopSession = new CompanionSession(workshopPolicy, 0);
        workshopReply.Challenge = workshopSession.Challenge;
        check(workshopSession.Accept(workshopReply, 1) && workshopSession.Allowed(1), "permitted Workshop UI admits a player without Pulsar");
        check(!workshopSession.Allowed(91), "Workshop UI requires the same live heartbeat as the native companion");
        workshopReply.Version++;
        check(!workshopSession.Accept(workshopReply, 92), "Workshop UI cannot bypass protocol compatibility");
        var nativeSession = new CompanionSession(workshopPolicy, 0);
        check(nativeSession.Accept(Reply(nativeSession), 1), "native companion still works when Workshop UI is permitted");
        check(workshopPolicy.Instructions(60, false).Contains("Pulsar is optional"), "Workshop admission guidance does not falsely require Pulsar");
    }
}
