using Impostors.Data;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Impostors
{
    /// <summary>
    /// The strip meshes impostors draw, shared by every prototype and renderer, and the baked volume that bounds an
    /// impostor's reconstructed surface.
    /// </summary>
    // The shared meshes survive entering Play Mode; destroyed ones are rebuilt on their next use.
    [NoAutoStaticsCleanup]
    public static class ImpostorProxy
    {
        private static readonly float Sqrt3 = Mathf.Sqrt(3);
        private const string STRIPS_NAME = "Impostor strips";
        private static readonly Mesh[] SharedStripMeshes = new Mesh[ImpostorStripLayout.CAMERA_LEVELS];

        /// <summary>Projects a point onto the four diagonal axes of the 14-DOP.</summary>
        public static Vector4 Diagonals(Vector3 value)
        {
            return new Vector4(value.x + value.y + value.z, value.x + value.y - value.z, value.x - value.y + value.z,
                -value.x + value.y + value.z);
        }

        /// <summary>
        /// The 14-DOP slabs that enclose <paramref name="points"/>, expanded by <paramref name="padding"/>: the axis-aligned
        /// box, and the extents along the four diagonal axes of <see cref="Diagonals"/>.
        /// </summary>
        public static void VolumeSlabs(Vector3[] points, float padding, out Bounds box, out Vector4 diagonalMin,
            out Vector4 diagonalMax)
        {
            var minimum = Vector3.one * float.PositiveInfinity;
            var maximum = Vector3.one * float.NegativeInfinity;
            diagonalMin = Vector4.one * float.PositiveInfinity;
            diagonalMax = Vector4.one * float.NegativeInfinity;
            foreach (Vector3 point in points)
            {
                minimum = Vector3.Min(minimum, point);
                maximum = Vector3.Max(maximum, point);
                Vector4 diagonal = Diagonals(point);
                diagonalMin = Vector4.Min(diagonalMin, diagonal);
                diagonalMax = Vector4.Max(diagonalMax, diagonal);
            }

            // A diagonal axis is sqrt(3) long, so the same padding moves its slab sqrt(3) times as far.
            var diagonalPadding = Vector4.one * (padding * Sqrt3);
            box = new Bounds();
            box.SetMinMax(minimum - Vector3.one * padding, maximum + Vector3.one * padding);
            diagonalMin -= diagonalPadding;
            diagonalMax += diagonalPadding;
        }

        /// <summary>Gives the shader the baked volume's box, which places the bounding quad and strip cards.</summary>
        public static void ConfigureProxyBounds(Material material, ImpostorDefinition definition)
        {
            material.SetVector(ImpostorShaderProperties.ProxyBoundsMin, definition.Bounds.min);
            material.SetVector(ImpostorShaderProperties.ProxyBoundsMax, definition.Bounds.max);
        }

        /// <summary>
        /// The strip proxy of a camera level, shared by every prototype and renderer: rows are read from each definition's
        /// <see cref="ImpostorDefinition.StripRows"/> in the vertex shader, so the mesh only numbers them. Owned here; never
        /// destroy it. After a domain reload the meshes built before it are found again instead of rebuilt.
        /// </summary>
        public static Mesh SharedStrips(int level)
        {
            Mesh mesh = SharedStripMeshes[level];
            if (mesh)
            {
                return mesh;
            }

            string name = StripsName(level);
            foreach (Mesh existing in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                if (existing.name == name && existing.hideFlags == HideFlags.HideAndDontSave)
                {
                    return SharedStripMeshes[level] = existing;
                }
            }

            mesh = BuildStrips(level);
            mesh.name = name;
            mesh.hideFlags = HideFlags.HideAndDontSave;
            return SharedStripMeshes[level] = mesh;
        }

        private static string StripsName(int level) => STRIPS_NAME + " " + ImpostorStripLayout.ROWS[level];

        /// <summary>
        /// Builds the strip proxy of a camera level (<see cref="ImpostorStripLayout"/>): one quad per row, four vertices each,
        /// which the vertex shader moves onto the row's baked edges. Each corner carries its side in x, its top in y, and in
        /// z the marker plus its row texel and its shadow caster row texel.
        /// </summary>
        public static Mesh BuildStrips(int level)
        {
            int rows = ImpostorStripLayout.ROWS[level];
            int offset = ImpostorStripLayout.OFFSETS[level];
            var vertices = new Vector3[rows * 4];
            var triangles = new int[rows * 12];
            for (int row = 0; row < rows; row++)
            {
                int shadow = level == ImpostorStripLayout.CAMERA_LEVELS - 1 ? ImpostorStripLayout.SHADOW_ONE
                    : row < 4 ? ImpostorStripLayout.SHADOW_FOUR + row : -1;
                float code = ImpostorStripLayout.MARKER + offset + row + (shadow + 1) * ImpostorStripLayout.SHADOW_STRIDE;
                int v = row * 4;
                vertices[v] = new Vector3(0, 0, code);
                vertices[v + 1] = new Vector3(1, 0, code);
                vertices[v + 2] = new Vector3(1, 1, code);
                vertices[v + 3] = new Vector3(0, 1, code);
                // Both windings, like the quad: one always faces the viewer, the other is culled.
                int t = row * 12;
                int[] indices = { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
                for (int i = 0; i < indices.Length; i++)
                {
                    triangles[t + i] = v + indices[i];
                }
            }

            var mesh = new Mesh { name = STRIPS_NAME };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0, false);
            // Positions are only markers; entity bounds drive culling.
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one);
            return mesh;
        }
    }
}
