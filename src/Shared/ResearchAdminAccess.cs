using Sandbox.Game.World;

namespace EnhancedResearch.Shared
{
    internal static class ResearchAdminAccess
    {
        internal static bool CanBypassResearch(ulong steamId)
        {
            return steamId != 0 && MySession.Static != null && MySession.Static.IsUserAdmin(steamId) &&
                MySession.Static.CreativeToolsEnabled(steamId);
        }

        internal static bool CanLocalBypassResearch()
        {
            var player = MySession.Static?.LocalHumanPlayer;
            return player != null && CanBypassResearch(player.Id.SteamId);
        }
    }
}
