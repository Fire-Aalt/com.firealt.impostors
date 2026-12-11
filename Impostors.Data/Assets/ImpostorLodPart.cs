using System;
using UnityEngine;

namespace Impostors.Data
{
    [Serializable]
    public struct ImpostorLodPart
    {
        public Mesh Mesh;
        public Material Material;
        public int SubmeshIndex;

        /// <summary>
        /// Distinct vertices the submesh's draw transforms, counted in the Editor where every mesh can be read
        /// (<see cref="ImpostorMeshCounts"/>). 0 when not counted yet; the renderer then counts it itself where it can.
        /// </summary>
        public int VertexCount;
    }
}
