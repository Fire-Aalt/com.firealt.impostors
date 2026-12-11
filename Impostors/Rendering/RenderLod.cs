using UnityEngine.Rendering;

namespace Impostors
{
    /// <summary>One LOD level of a registered prototype: its batch, its parts and its fade band.</summary>
    public struct RenderLod
    {
        public BatchID Batch;
        public int FirstPart;
        public int PartCount;
        public float TransitionScreenHeight;
        public float FadeWidth;

        /// <summary>What the level draws, for the profiler counters: a mesh LOD or an impostor tier.</summary>
        public RenderRepresentation Representation;

        // Geometry of every part, counted once per drawn instance (ImpostorProfilerCounters).
        public uint Triangles;
        public uint Vertices;
    }

    public enum RenderRepresentation : byte
    {
        MeshLod = 0,
        ImpostorHigh = 1,
        ImpostorMedium = 2,
        ImpostorLow = 3,
    }
}

namespace Impostors
{
    public static class RenderLodGeometry
    {
        /// <summary>Sums the triangles and vertices of the level's registered parts.</summary>
        public static RenderLod WithGeometry(this RenderLod level, System.Collections.Generic.List<RenderPart> parts)
        {
            level.Triangles = 0;
            level.Vertices = 0;
            for (int i = level.FirstPart; i < level.FirstPart + level.PartCount; i++)
            {
                RenderPart part = parts[i];
                level.Triangles += part.Triangles;
                level.Vertices += part.VertexCount;
            }

            return level;
        }
    }
}
