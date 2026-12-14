using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace EnhancedWeldersGrinders
{
    internal struct BoneSignature
    {
        internal bool Available;
        internal ulong First, Second;
        internal bool ChangedFrom(BoneSignature before) => Available && before.Available &&
            (First != before.First || Second != before.Second);
    }

    /// <summary>Bounded, read-only evidence of native bone changes during one pulse.</summary>
    internal static class ToolBoneObservation
    {
        private static readonly FieldInfo SkeletonField = typeof(MyCubeGrid).GetField("Skeleton", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo BonesField = SkeletonField?.FieldType.GetField("Bones", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo OffsetsField = SkeletonField?.FieldType.GetField("BoneOffsets", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly Vector3I[] Offsets = OffsetsField?.GetValue(null) as Vector3I[];

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float Number;
            [FieldOffset(0)] public uint Bits;
        }

        internal static BoneSignature Capture(MySlimBlock block)
        {
            var grid = block?.CubeGrid;
            object skeleton = grid == null ? null : SkeletonField?.GetValue(grid);
            var bones = skeleton == null ? null : BonesField?.GetValue(skeleton) as ConcurrentDictionary<Vector3I, Vector3>;
            if (bones == null || Offsets == null || Offsets.Length != 27) return default(BoneSignature);
            ulong first = 14695981039346656037UL, second = 7809847782465536322UL;
            Vector3I origin = block.Position * 2;
            foreach (Vector3I offset in Offsets)
            {
                Vector3 value;
                bool found = bones.TryGetValue(origin + offset, out value);
                Mix(ref first, ref second, found ? 1U : 0U);
                if (!found) continue;
                Mix(ref first, ref second, new FloatBits { Number = value.X }.Bits);
                Mix(ref first, ref second, new FloatBits { Number = value.Y }.Bits);
                Mix(ref first, ref second, new FloatBits { Number = value.Z }.Bits);
            }
            // Two independent integer hashes avoid allocating an array for
            // each target. Presence bits distinguish an absent native bone
            // from an explicit zero offset. No deformation calculation or
            // cache-refresh API is invoked: those can mutate native bones.
            return new BoneSignature { Available = true, First = first, Second = second };
        }

        private static void Mix(ref ulong first, ref ulong second, uint bits)
        {
            unchecked
            {
                first = (first ^ bits) * 1099511628211UL;
                second ^= bits + 0x9e3779b9UL + (second << 6) + (second >> 2);
            }
        }
    }
}
