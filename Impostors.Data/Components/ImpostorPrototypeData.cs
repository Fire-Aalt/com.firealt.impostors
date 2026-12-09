using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;

namespace Impostors.Data
{
    /// <summary>Blob root that binds entities to one registered prototype of a renderer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ImpostorPrototypeData
    {
        public int Index;
        public RenderBounds Bounds;
        public float3 ReferencePoint;
        public float Size;
        public int FirstLod;
        public int LodCount;
        /// <summary>
        /// Game camera far thinning: x and y the distances between which instances disappear, each at its own stable
        /// random distance, z the share kept beyond y. y is 0 when the prototype is never thinned. Mirrors
        /// <see cref="ImpostorDefinition.FarThinningDistances"/> and <see cref="ImpostorDefinition.FarThinningRemaining"/>.
        /// </summary>
        public float3 FarThinning;

#if UNITY_EDITOR
        public FixedString32Bytes SourcePrefabName;
#endif
    }
}
