using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    public sealed unsafe partial class ImpostorWorldRenderer
    {
        /// <summary>
        /// Assigns each draw bin its visible and command ranges, allocates the BRG output and publishes the view's
        /// statistics. Chooses indirect output only when this frame's counts fit the buffers prepared from earlier frames.
        /// </summary>
        [BurstCompile]
        [NoAutoStaticsCleanup]
        private struct PrefixDrawBinsJob : IJob
        {
            private const int ALIGNMENT = 16;
            private static readonly ProfilerMarker Marker = new("Impostors.BuildCommands");

            [ReadOnly] public NativeList<DrawBinKey> Keys;
            [ReadOnly] public NativeArray<RenderLod> Lods;
            [ReadOnly] public NativeList<DrawWorkItem> WorkItems;

            [NativeDisableContainerSafetyRestriction] public NativeArray<CullingWorker> Workers;
            [NativeDisableUnsafePtrRestriction] public BatchCullingOutputDrawCommands* Output;
            [NativeDisableUnsafePtrRestriction] public IndirectDrawTarget* Target;
            public NativeArray<DrawBinOutput> Bins;
            public NativeArray<ImpostorCullingStatistics> Statistics;
            public BatchFilterSettings Filter;
            public int MainThreadGrowths;
            public int ViewType;
#if UNITY_EDITOR
            public bool Picking;
#endif

            public void Execute()
            {
                using ProfilerMarker.AutoScope scope = Marker.Auto();
                AssignRanges(out int visible, out int commands, out ImpostorCullingStatistics geometry);
                bool indirect = Target->Available && visible <= Target->VisibleCapacity
                    && commands <= Target->ArgumentCapacity && WorkItems.Length <= Target->OperationCapacity;
                Target->Indirect = indirect;
                Target->VisibleCount = visible;
                Target->CommandCount = commands;
                Target->VisibleOutput = visible > 0 ? Allocate<int>(visible) : null;
                AllocateOutput(indirect, visible, commands);
                Statistics[0] = SumStatistics(visible, commands, geometry);
            }

            private void AssignRanges(out int visible, out int commands, out ImpostorCullingStatistics geometry)
            {
                visible = 0;
                commands = 0;
                geometry = default;
                for (int i = 0; i < Keys.Length; i++)
                {
                    DrawBinOutput bin = Bins[i];
                    bin.VisibleOffset = visible;
                    bin.CommandOffset = commands;
                    visible += bin.Count;
                    RenderLod level = Lods[Keys[i].Lod];
                    CountGeometry(ref geometry, level, bin.Count, Keys[i].Splits);
                    int parts = level.PartCount;
#if UNITY_EDITOR
                    // Picking IDs belong to draw commands, so every picked instance gets its own commands.
                    commands += Picking ? bin.Count * parts : parts;
#else
                    commands += parts;
#endif
                    Bins[i] = bin;
                }
            }

            private void AllocateOutput(bool indirect, int visible, int commands)
            {
                // Capacity comes from earlier frames, so a view that outgrows it draws directly for one frame.
                if (indirect)
                {
                    Output->indirectDrawCommands = commands > 0 ? Allocate<BatchDrawCommandIndirect>(commands) : null;
                    Output->indirectDrawCommandCount = commands;
                }
                else
                {
                    Output->visibleInstances = Target->VisibleOutput;
                    Output->visibleInstanceCount = visible;
                    Output->drawCommands = commands > 0 ? Allocate<BatchDrawCommand>(commands) : null;
                    Output->drawCommandCount = commands;
                }

                int ranges = commands > 0 ? 1 : 0;
                Output->drawRanges = ranges > 0 ? Allocate<BatchDrawRange>(ranges) : null;
                Output->drawRangeCount = ranges;
#if UNITY_EDITOR
                Output->drawCommandPickingEntityIds = Picking && commands > 0 ? Allocate<EntityId>(commands) : null;
#endif
                Output->instanceSortingPositions = null;
                Output->instanceSortingPositionFloatCount = 0;
                if (commands > 0)
                {
                    Output->drawRanges[0] = new BatchDrawRange
                    {
                        drawCommandsType = indirect ? BatchDrawCommandType.Indirect : BatchDrawCommandType.Direct,
                        drawCommandsBegin = 0,
                        drawCommandsCount = (uint)commands,
                        filterSettings = Filter,
                    };
                }
            }

            private static void CountGeometry(ref ImpostorCullingStatistics geometry, RenderLod level, int count, ushort splits)
            {
                switch (level.Representation)
                {
                    case RenderRepresentation.MeshLod: geometry.MeshLodInstances += count; break;
                    case RenderRepresentation.ImpostorHigh: geometry.HighInstances += count; break;
                    case RenderRepresentation.ImpostorMedium: geometry.MediumInstances += count; break;
                    default: geometry.LowInstances += count; break;
                }

                // A shadow draw renders each instance into every split its mask names.
                long draws = (long)count * math.max(1, math.countbits((uint)splits));
                if (level.Representation == RenderRepresentation.MeshLod)
                {
                    geometry.MeshLodTriangles += draws * level.Triangles;
                    geometry.MeshLodVertices += draws * level.Vertices;
                }
                else
                {
                    geometry.ImpostorTriangles += draws * level.Triangles;
                    geometry.ImpostorVertices += draws * level.Vertices;
                }
            }

            private ImpostorCullingStatistics SumStatistics(int visible, int commands, ImpostorCullingStatistics geometry)
            {
                var statistics = new ImpostorCullingStatistics
                {
                    MeshLodInstances = geometry.MeshLodInstances,
                    HighInstances = geometry.HighInstances,
                    MediumInstances = geometry.MediumInstances,
                    LowInstances = geometry.LowInstances,
                    MeshLodTriangles = geometry.MeshLodTriangles,
                    MeshLodVertices = geometry.MeshLodVertices,
                    ImpostorTriangles = geometry.ImpostorTriangles,
                    ImpostorVertices = geometry.ImpostorVertices,
                    VisibleEntries = visible,
                    DrawCommands = commands,
                    DrawBins = Keys.Length,
                    ScratchGrowths = MainThreadGrowths,
                    ViewType = ViewType,
                };
                var workers = (CullingWorker*)Workers.GetUnsafePtr();
                for (int i = 0; i < Workers.Length; i++)
                {
                    CullingWorker worker = workers[i];
                    statistics.VisibleInstances += worker.Visible;
                    statistics.InsideChunks += worker.InsideChunks;
                    statistics.PartialChunks += worker.PartialChunks;
                    statistics.RejectedChunks += worker.RejectedChunks;
                    statistics.UniformChunks += worker.UniformChunks;
                    statistics.MixedChunks += worker.MixedChunks;
                    statistics.FadingInstances += worker.FadingInstances;
                    statistics.ScratchGrowths += worker.Growths;
                }

                return statistics;
            }

            /// <summary>
            /// Allocates TempJob memory. Unity frees BRG output after drawing. An indirect view's visible list is not
            /// BRG output, so <see cref="CommitIndirectView"/> frees it.
            /// </summary>
            private static T* Allocate<T>(int count) where T : unmanaged
            {
                return (T*)UnsafeUtility.Malloc((long)count * sizeof(T), ALIGNMENT, Allocator.TempJob);
            }
        }
    }
}
