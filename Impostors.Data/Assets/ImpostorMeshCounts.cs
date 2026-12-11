using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors.Data
{
    /// <summary>Geometry counts of one submesh draw, for profiler counters. Works for any index format and layout.</summary>
    public static class ImpostorMeshCounts
    {
        /// <summary>Triangles one draw of the submesh rasterizes: none for lines and points.</summary>
        public static uint Triangles(Mesh mesh, int submesh)
        {
            return mesh.GetTopology(submesh) switch
            {
                MeshTopology.Triangles => mesh.GetIndexCount(submesh) / 3,
                MeshTopology.Quads => mesh.GetIndexCount(submesh) / 4 * 2,
                _ => 0,
            };
        }

        /// <summary>
        /// Distinct vertices the submesh's indices reference, which its draw transforms. Needs the index data: always in
        /// the Editor, and in a Player only for meshes with Read/Write enabled. Returns false where it can't be read.
        /// </summary>
        public static bool TryCountVertices(Mesh mesh, int submesh, out uint vertices)
        {
            vertices = 0;
            if (!mesh || submesh < 0 || submesh >= mesh.subMeshCount || (!Application.isEditor && !mesh.isReadable))
            {
                return false;
            }

            using Mesh.MeshDataArray data = Mesh.AcquireReadOnlyMeshData(mesh);
            Mesh.MeshData meshData = data[0];
            SubMeshDescriptor descriptor = meshData.GetSubMesh(submesh);
            int vertexCount = meshData.vertexCount;
            if (descriptor.indexCount == 0 || vertexCount == 0)
            {
                return true;
            }

            var seen = new NativeBitArray(vertexCount, Allocator.Temp);
            int start = descriptor.indexStart, end = descriptor.indexStart + descriptor.indexCount;
            int baseVertex = descriptor.baseVertex;
            if (meshData.indexFormat == IndexFormat.UInt16)
            {
                NativeArray<ushort> indices = meshData.GetIndexData<ushort>();
                for (int i = start; i < end; i++)
                {
                    Mark(ref seen, indices[i] + baseVertex, ref vertices);
                }
            }
            else
            {
                NativeArray<uint> indices = meshData.GetIndexData<uint>();
                for (int i = start; i < end; i++)
                {
                    Mark(ref seen, (int)indices[i] + baseVertex, ref vertices);
                }
            }

            return true;
        }

        /// <summary>
        /// <see cref="TryCountVertices"/> where the index data can be read; otherwise the submesh's recorded vertex range,
        /// or the whole vertex buffer when the mesh has no range for it.
        /// </summary>
        public static uint Vertices(Mesh mesh, int submesh)
        {
            if (TryCountVertices(mesh, submesh, out uint vertices))
            {
                return vertices;
            }

            int range = mesh.GetSubMesh(submesh).vertexCount;
            return (uint)(range > 0 ? range : mesh.vertexCount);
        }

        private static void Mark(ref NativeBitArray seen, int vertex, ref uint count)
        {
            if (vertex >= 0 && vertex < seen.Length && !seen.IsSet(vertex))
            {
                seen.Set(vertex, true);
                count++;
            }
        }
    }
}
