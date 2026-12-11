using Unity.Profiling;
using Unity.Profiling.Editor;

namespace Impostors.Editor
{
    /// <summary>
    /// The Profiler's Impostors module: geometry and instances that impostor renderers draw for Game cameras, shadow passes
    /// included (<see cref="ImpostorProfilerCounters"/>), which the Statistics window can't count for indirect draws.
    /// </summary>
    [System.Serializable]
    [ProfilerModuleMetadata("Impostors")]
    public sealed class ImpostorsProfilerModule : ProfilerModule
    {
        private static readonly ProfilerCounterDescriptor[] Counters =
        {
            new(ImpostorProfilerCounters.MESH_LOD_TRIANGLES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.MESH_LOD_VERTICES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.IMPOSTOR_LOD_TRIANGLES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.IMPOSTOR_LOD_VERTICES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.MESH_LOD_INSTANCES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.HIGH_INSTANCES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.MEDIUM_INSTANCES, ProfilerCategory.Render),
            new(ImpostorProfilerCounters.LOW_INSTANCES, ProfilerCategory.Render),
        };

        public ImpostorsProfilerModule() : base(Counters)
        {
        }
    }
}
