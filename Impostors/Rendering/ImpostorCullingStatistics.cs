using System;

namespace Impostors
{
    [Serializable]
    public struct ImpostorCullingStatistics
    {
        public int VisibleInstances;
        public int VisibleEntries;
        public int DrawCommands;
        public int DrawBins;
        public int RejectedChunks;
        public int InsideChunks;
        public int PartialChunks;
        public int UniformChunks;
        public int MixedChunks;
        public int FadingInstances;
        public int ScratchGrowths;
        public int ViewType;

        /// <summary>Instances drawn with a mesh LOD or each impostor tier; a crossfading instance counts in both.</summary>
        public int MeshLodInstances;
        public int HighInstances;
        public int MediumInstances;
        public int LowInstances;

        /// <summary>Submitted geometry of mesh LODs and impostors, once per instance and shadow split it is drawn into.</summary>
        public long MeshLodTriangles;
        public long MeshLodVertices;
        public long ImpostorTriangles;
        public long ImpostorVertices;
    }
}
