using VRage.Game;

namespace EnhancedResearch.Torch
{
    /// <summary>
    /// Versioned server-side research authorization for trusted integrations. Call on the game thread
    /// with an authoritative actor identity, never an identity supplied unchecked by a client. This
    /// API neither substitutes a network sender nor borrows another owner's or faction's research.
    /// </summary>
    public static class ResearchAuthorizationApi
    {
        public const int Version = 1;

        /// <summary>False while Research is absent, starting, unloading or failed to initialize.</summary>
        public static bool IsReady
        {
            get { var plugin = ResearchPlugin.Instance; return plugin != null && plugin.CanAuthorizeTools; }
        }

        /// <summary>
        /// Evaluates current authoritative unlocks and the existing admission/admin policy. Unknown
        /// or unowned identities fail closed; only a verified native NPC may use the NPC exemption.
        /// </summary>
        public static bool CanUse(long identityId, MyDefinitionId definition)
        {
            var plugin = ResearchPlugin.Instance;
            return plugin != null && plugin.AuthorizeIdentity(identityId, definition);
        }
    }
}
