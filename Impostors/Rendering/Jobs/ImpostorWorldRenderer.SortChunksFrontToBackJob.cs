using Impostors.Data;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;

namespace Impostors
{
    public sealed unsafe partial class ImpostorWorldRenderer
    {
        /// <summary>
        /// Writes each chunk's sort key: the top 16 bits of its squared distance, which order like the distance with
        /// about 0.4% resolution. Reading a chunk's bounds touches its header, so the reads run in parallel.
        /// </summary>
        [BurstCompile]
        [NoAutoStaticsCleanup]
        private struct ChunkDistanceKeysJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<ArchetypeChunk> Chunks;
            [ReadOnly] public ComponentTypeHandle<RenderChunk> ChunkType;
            [WriteOnly] public NativeArray<ushort> Keys;
            public float3 Origin;

            public void Execute(int index)
            {
                float3 center = Chunks[index].GetChunkComponentData(ref ChunkType).Bounds.Center;
                Keys[index] = (ushort)(math.asuint(math.distancesq(center, Origin)) >> 16);
            }
        }

        /// <summary>
        /// Orders a camera view's chunks nearest first with a stable two-pass radix sort of their distance keys. Later
        /// stages preserve this order within each draw bin, and impostors drawn nearest first let the depth pass's
        /// software early depth test skip what they hide; Unity does not sort opaque draws by distance.
        /// </summary>
        [BurstCompile]
        [NoAutoStaticsCleanup]
        private struct SortChunksFrontToBackJob : IJob
        {
            private const int RADIX = 256;
            private static readonly ProfilerMarker Marker = new("Impostors.SortChunks");

            [ReadOnly] public NativeArray<ushort> Keys;
            public NativeArray<ArchetypeChunk> Chunks;

            public void Execute()
            {
                using ProfilerMarker.AutoScope scope = Marker.Auto();
                int count = Chunks.Length;
                var order = new NativeArray<int>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var swap = new NativeArray<int>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                for (int i = 0; i < count; i++)
                {
                    order[i] = i;
                }

                Pass(order, swap, 0);
                Pass(swap, order, 8);
                var sorted = new NativeArray<ArchetypeChunk>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                for (int i = 0; i < count; i++)
                {
                    sorted[i] = Chunks[order[i]];
                }

                Chunks.CopyFrom(sorted);
            }

            private void Pass(NativeArray<int> source, NativeArray<int> destination, int shift)
            {
                int* offsets = stackalloc int[RADIX];
                UnsafeUtility.MemClear(offsets, RADIX * sizeof(int));
                for (int i = 0; i < source.Length; i++)
                {
                    offsets[(Keys[source[i]] >> shift) & (RADIX - 1)]++;
                }

                int total = 0;
                for (int digit = 0; digit < RADIX; digit++)
                {
                    int digitCount = offsets[digit];
                    offsets[digit] = total;
                    total += digitCount;
                }

                for (int i = 0; i < source.Length; i++)
                {
                    int index = source[i];
                    destination[offsets[(Keys[index] >> shift) & (RADIX - 1)]++] = index;
                }
            }
        }
    }
}
