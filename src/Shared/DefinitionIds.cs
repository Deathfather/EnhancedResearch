using VRage.Game;

namespace EnhancedResearch.Shared
{
    internal static class DefinitionIds
    {
        // MyDefinitionId.ToString() renders an empty subtype as "(null)", not a parseable family key.
        public static string Key(MyDefinitionId id) { return id.TypeId.ToString() + "/" + (id.SubtypeName ?? ""); }
    }
}
