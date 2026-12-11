using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    /// <summary>
    /// Profiler counters (Render category) for what impostor renderers draw for Game cameras, their shadow passes
    /// included. Unity's Statistics window can't count it: indirect draws keep their instance counts in GPU buffers.
    /// Culling knows every count, so these report the submitted geometry exactly, once per shadow split an instance is
    /// drawn into; small strips whose vertex shader falls back to fewer rows rasterize slightly fewer triangles. Scene view,
    /// preview and picking views are left out. Read them in the Profiler's Impostors module, or in a development Player
    /// with <see cref="ProfilerRecorder"/>.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class ImpostorProfilerCounters
    {
        public const string MESH_LOD_TRIANGLES = "Mesh LOD Triangles";
        public const string MESH_LOD_VERTICES = "Mesh LOD Vertices";
        public const string IMPOSTOR_LOD_TRIANGLES = "Impostor LOD Triangles";
        public const string IMPOSTOR_LOD_VERTICES = "Impostor LOD Vertices";
        public const string MESH_LOD_INSTANCES = "Mesh LOD Instances";
        public const string HIGH_INSTANCES = "High LOD Impostor Instances";
        public const string MEDIUM_INSTANCES = "Medium LOD Impostor Instances";
        public const string LOW_INSTANCES = "Low LOD Impostor Instances";

        private const ProfilerCounterOptions PER_FRAME =
            ProfilerCounterOptions.FlushOnEndOfFrame | ProfilerCounterOptions.ResetToZeroOnFlush;

        private static readonly ProfilerCounterValue<long> MeshLodTriangles = Counter(MESH_LOD_TRIANGLES);
        private static readonly ProfilerCounterValue<long> MeshLodVertices = Counter(MESH_LOD_VERTICES);
        private static readonly ProfilerCounterValue<long> ImpostorLodTriangles = Counter(IMPOSTOR_LOD_TRIANGLES);
        private static readonly ProfilerCounterValue<long> ImpostorLodVertices = Counter(IMPOSTOR_LOD_VERTICES);
        private static readonly ProfilerCounterValue<long> MeshLodInstances = Counter(MESH_LOD_INSTANCES);
        private static readonly ProfilerCounterValue<long> HighInstances = Counter(HIGH_INSTANCES);
        private static readonly ProfilerCounterValue<long> MediumInstances = Counter(MEDIUM_INSTANCES);
        private static readonly ProfilerCounterValue<long> LowInstances = Counter(LOW_INSTANCES);

        private static bool s_hooked;
        private static bool s_gameCamera;

        /// <summary>Whether a view culled now counts: a Game camera's own view or one of its shadow views.</summary>
        internal static bool Counts(BatchCullingViewType viewType)
        {
            return s_gameCamera && viewType is BatchCullingViewType.Camera or BatchCullingViewType.Light;
        }

        internal static void Add(in ImpostorCullingStatistics statistics)
        {
            MeshLodTriangles.Value += statistics.MeshLodTriangles;
            MeshLodVertices.Value += statistics.MeshLodVertices;
            ImpostorLodTriangles.Value += statistics.ImpostorTriangles;
            ImpostorLodVertices.Value += statistics.ImpostorVertices;
            MeshLodInstances.Value += statistics.MeshLodInstances;
            HighInstances.Value += statistics.HighInstances;
            MediumInstances.Value += statistics.MediumInstances;
            LowInstances.Value += statistics.LowInstances;
        }

        /// <summary>Follows the camera URP renders; its views are culled, drawn and collected within its callbacks.</summary>
        internal static void Hook()
        {
            if (s_hooked)
            {
                return;
            }

            s_hooked = true;
            RenderPipelineManager.beginCameraRendering += (_, camera) => s_gameCamera = camera.cameraType == CameraType.Game;
            RenderPipelineManager.endCameraRendering += (_, _) =>
            {
                // Unity has waited for this camera's culling to draw it, so its views are counted in this frame.
                ImpostorWorldRenderer.CollectAllCompletedViews();
                s_gameCamera = false;
            };
        }

        private static ProfilerCounterValue<long> Counter(string name) =>
            new(ProfilerCategory.Render, name, ProfilerMarkerDataUnit.Count, PER_FRAME);
    }
}
