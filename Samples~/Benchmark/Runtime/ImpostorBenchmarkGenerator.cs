using System;
using Impostors.Data;
using UnityEngine;

namespace Impostors.Samples.Benchmark
{
    /// <summary>Placement shape of a benchmark population.</summary>
    public enum ImpostorBenchmarkTerrain
    {
        /// <summary>A gently curved strip valley on a jittered grid, prototypes alternating.</summary>
        Valley,

        /// <summary>
        /// A round pit: an open clearing at the centre, then walls that steepen towards the rim, so a camera at the bottom
        /// sees trees rising on every side. Prototypes are chosen at random.
        /// </summary>
        Pit,
    }

    public static class ImpostorBenchmarkGenerator
    {
        public const float Spacing = 8;
        public const int MaximumInstanceCount = (int.MaxValue - 64) / 128;
        private const int PlacementSeed = 24101987;

        /// <summary>Radius of the treeless clearing at the bottom of the pit, where the bottom camera stands.</summary>
        public const float PitClearingRadius = 150;

        /// <summary>Wall slope where the trees start, rising by this many metres per metre outwards.</summary>
        public const float PitBaseSlope = .3f;

        /// <summary>
        /// Quadratic term of the wall height. With a million trees the rim lies about 4.5 km out and 2.6 km up: about 30
        /// degrees above the horizon from the bottom camera, with a 42 degree slope at the rim.
        /// </summary>
        public const float PitCurvature = 6.76e-5f;

        /// <summary>Largest offset of a pit tree from its grid cell centre, in metres. Breaks up grid corridors seen from the centre.</summary>
        private const float PitJitter = 3;

        public static ImpostorInstance[] CreateInstances(int dimensionX, int dimensionY, int prototypeCount)
            => CreateInstances(ImpostorBenchmarkTerrain.Valley, dimensionX, dimensionY, prototypeCount);

        public static ImpostorInstance[] CreateInstances(ImpostorBenchmarkTerrain terrain, int dimensionX, int dimensionY, int prototypeCount)
        {
            Validate(dimensionX, dimensionY, prototypeCount);
            var instances = new ImpostorInstance[dimensionX * dimensionY];
            int cursor = 0;
            foreach (var instance in EnumerateInstances(terrain, dimensionX, dimensionY, prototypeCount)) instances[cursor++] = instance;
            return instances;
        }

        public static System.Collections.Generic.IEnumerable<ImpostorInstance> EnumerateInstances(int dimensionX, int dimensionY, int prototypeCount)
            => EnumerateInstances(ImpostorBenchmarkTerrain.Valley, dimensionX, dimensionY, prototypeCount);

        public static System.Collections.Generic.IEnumerable<ImpostorInstance> EnumerateInstances(ImpostorBenchmarkTerrain terrain,
            int dimensionX, int dimensionY, int prototypeCount)
        {
            Validate(dimensionX, dimensionY, prototypeCount);
            return terrain == ImpostorBenchmarkTerrain.Pit
                ? EnumeratePit(dimensionX * dimensionY, prototypeCount)
                : EnumerateValley(dimensionX, dimensionY, prototypeCount);
        }

        private static void Validate(int dimensionX, int dimensionY, int prototypeCount)
        {
            long count = (long)dimensionX * dimensionY;
            if (dimensionX < 1 || dimensionY < 1 || count > MaximumInstanceCount || prototypeCount < 1)
                throw new ArgumentOutOfRangeException(nameof(dimensionX), "Use positive dimensions within the supported population limit and at least one prototype.");
        }

        private static System.Collections.Generic.IEnumerable<ImpostorInstance> EnumerateValley(int dimensionX, int dimensionY, int prototypeCount)
        {
            var random = new System.Random(PlacementSeed);
            for (int y = 0; y < dimensionY; y++)
            {
                for (int x = 0; x < dimensionX; x++)
                {
                    int index = y * dimensionX + x;
                    float px = (x - (dimensionX - 1) * 0.5f) * Spacing + (float)random.NextDouble() * 2 - 1;
                    float pz = (y - (dimensionY - 1) * 0.5f) * Spacing + (float)random.NextDouble() * 2 - 1;
                    // Preserve the established transform sequence after removing tint and identity draws.
                    random.NextDouble();
                    random.Next();
                    yield return new ImpostorInstance
                    {
                        Prototype = index % prototypeCount,
                        Position = new Vector3(px, Height(px, pz), pz),
                        Yaw = (float)random.NextDouble() * 360,
                        Scale = 1,
                    };
                }
            }
        }

        // Trees sit on a jittered grid of Spacing cells. The `count` cells nearest the centre outside the clearing are kept,
        // so the population is an exact disc at the same density as the valley. Every value comes from a hash of the cell,
        // which keeps placements deterministic and independent of the selection order.
        private static System.Collections.Generic.IEnumerable<ImpostorInstance> EnumeratePit(int count, int prototypeCount)
        {
            float radius = PitRadius(count) + 2 * Spacing;
            int cells = Mathf.CeilToInt(radius / Spacing);
            int side = 2 * cells + 1;
            var keys = new System.Collections.Generic.List<float>(Mathf.CeilToInt(Mathf.PI * cells * cells * 1.05f));
            var ids = new System.Collections.Generic.List<int>(keys.Capacity);
            for (int z = -cells; z <= cells; z++)
            {
                for (int x = -cells; x <= cells; x++)
                {
                    Vector2 p = PitCellPosition(x, z);
                    float r = p.magnitude;
                    if (r < PitClearingRadius || r > radius)
                        continue;
                    keys.Add(r);
                    ids.Add((z + cells) * side + x + cells);
                }
            }

            float[] keyArray = keys.ToArray();
            int[] idArray = ids.ToArray();
            if (idArray.Length < count)
                throw new InvalidOperationException("Pit candidate area is too small for the requested population.");
            Array.Sort(keyArray, idArray);
            for (int i = 0; i < count; i++)
            {
                int x = idArray[i] % side - cells, z = idArray[i] / side - cells;
                Vector2 p = PitCellPosition(x, z);
                uint hash = Hash(x, z, 3);
                yield return new ImpostorInstance
                {
                    Prototype = (int)(hash % (uint)prototypeCount),
                    Position = new Vector3(p.x, PitHeight(p.x, p.y), p.y),
                    Yaw = Hash(x, z, 4) * (360f / 4294967296f),
                    Scale = 1,
                };
            }
        }

        private static Vector2 PitCellPosition(int x, int z)
        {
            float jx = Hash(x, z, 1) * (2f / 4294967296f) - 1, jz = Hash(x, z, 2) * (2f / 4294967296f) - 1;
            return new Vector2(x * Spacing + jx * PitJitter, z * Spacing + jz * PitJitter);
        }

        private static uint Hash(int x, int z, uint channel)
        {
            uint h = (uint)x * 0x8da6b343u ^ (uint)z * 0xd8163841u ^ channel * 0xcb1ab31fu ^ (uint)PlacementSeed;
            h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
            return h;
        }

        /// <summary>Outer radius of a pit holding <paramref name="count"/> trees at the valley's density.</summary>
        public static float PitRadius(int count)
            => Mathf.Sqrt(PitClearingRadius * PitClearingRadius + count * Spacing * Spacing / Mathf.PI);

        /// <summary>Ground height of the pit: flat inside the clearing, then a wall that steepens outwards.</summary>
        public static float PitHeight(float x, float z)
        {
            float wall = Mathf.Max(0, Mathf.Sqrt(x * x + z * z) - PitClearingRadius);
            return wall * (PitBaseSlope + PitCurvature * wall);
        }

        public static float Height(ImpostorBenchmarkTerrain terrain, float x, float z)
            => terrain == ImpostorBenchmarkTerrain.Pit ? PitHeight(x, z) : Height(x, z);

        public static float Height(float x, float z) => 16 * Mathf.Pow(Mathf.Abs(x) / 1700, 1.5f) + z * 0.004f + Mathf.Sin(z * 0.006f) * 2;
    }
}
