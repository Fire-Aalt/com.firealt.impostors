using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Impostors.Data;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Impostors.Editor
{
    /// <remarks>
    /// Bakes strip proxy rows (<see cref="ImpostorStripLayout"/>) from a finished bake. For every blend triangle of the
    /// view grid, BakeStrips.compute marks where the runtime shader can draw anything on the camera-facing card, over
    /// dense view directions inside the triangle, the camera distances and screen sizes each level is drawn at, and every
    /// mip, depth mip and detail those sizes select. This pass widens the marked extents by bounds on what the sampling
    /// can miss, then cuts them into rows by dynamic programming over the pixel-shader lanes the rows would launch.
    ///
    /// Bounds the runtime relies on (and checks in the vertex shader, which falls back to coarser rows or the bounding
    /// quad outside them): screens at least <see cref="MINIMUM_SCREEN_PIXELS"/> tall, a vertical field of view of at most
    /// <see cref="MAXIMUM_FIELD_OF_VIEW"/> degrees at each level's distance, and views at most
    /// <see cref="LOWEST_ELEVATION_DEGREES"/> below the horizon.
    /// </remarks>
    public static class ImpostorStripBaker
    {
        private const string COMPUTE = "Impostors.Editor/Shaders/BakeStrips.compute";
        private const string KERNEL = "Evaluate";
        private const string SUFFIX = " Strips";
        private const int THREADS = 8;
        private const int EXTRA_WORDS = 3;

        /// <summary>The card spans this many capture radii each way; perspective shrinks, so nothing lies outside.</summary>
        private const float CARD_EXTENT = 1.15f;
        public const float MINIMUM_SCREEN_PIXELS = 480;
        private const float REFERENCE_SCREEN_PIXELS = 648;
        public const float MAXIMUM_FIELD_OF_VIEW = 75;
        public const float LOWEST_ELEVATION_DEGREES = -50;
        private const float SAMPLE_SPACING = 1.5f * Mathf.Deg2Rad;
        private const int MINIMUM_SUBDIVISIONS = 4;
        private const int MAXIMUM_SUBDIVISIONS = 40;

        /// <summary>Largest change of a perspective ray's angle between two sampled camera distances, in radians.</summary>
        private const float TILT_STEP = .02f;
        private const int MAXIMUM_DISTANCES = 16;

        /// <summary>The nearest camera distance any level is baked for, in capture radii.</summary>
        private const float NEAREST_DISTANCE = 4;

        // Extra lanes a strip launches per pixel of its width: its diagonal and its row boundary shade the 2x2 quads along
        // them twice (Documentation/ImpostorsHistory/StripProxyResearch.md).
        private const float OVERSHADE_LANES = 3.5f;
        // What one row of a strip mesh costs every instance drawn with it, whether the row is used or collapsed, in the
        // lanes of the cost model: four vertices through the strip vertex shader in the depth, colour and shadow passes,
        // and two triangles through setup. The impostor fragment shader is far heavier than the strip vertex shader, so a
        // row costs a few lanes, against the tens of lanes an extra row boundary costs at the pines' level sizes.
        private const float GEOMETRY_LANES_PER_ROW = 4;
        private const float SHADOW_TARGET_PIXELS_FOUR = 64;
        private const float SHADOW_TARGET_PIXELS_ONE = 16;

        // Coverage below this can never pass: colour passes on MSAA targets keep sharpened coverage down to half way from the
        // cutoff to the nearer of 0 and 1 (ImpostorSharpenCoverage).
        private static float SharpenedThreshold(float cutoff) => cutoff - .5f * Mathf.Min(cutoff, 1 - cutoff) - .001f;

        // Shadow casters clip at the cutoff.
        private static float ClipThreshold(float cutoff) => cutoff - .001f;

        /// <summary>Set to collect per-triangle diagnostics during the next bake.</summary>
        public static System.Text.StringBuilder Diagnostics;

        private struct Level
        {
            public int Rows;
            public int Offset;
            public float MinimumPixels;
            public float InverseDistance;
            public float FixedDetail;
            public float TargetPixels;
            public float Threshold;

            /// <summary>Camera set index, or -1 for a shadow set.</summary>
            public int Set;
        }

        private struct Job
        {
            public Vector3Int Frames;
            public int Triangle;
            public int DirectionOffset;
            public int DirectionCount;
            public float HalfSpacing;
            public Vector3 ReferenceUp;
        }

        /// <summary>
        /// Bakes the strip rows of <paramref name="definition"/>. Part of every impostor bake (ImpostorAuthoring.Rebake):
        /// a definition without rows is invalid. Stored as a sub-asset when the definition is an asset.
        /// </summary>
        public static void Bake(ImpostorDefinition definition)
        {
            if (!definition || !definition.BaseColor || !definition.Depth || !definition.Material || !definition.HasBakedCapture)
            {
                throw new ArgumentException("A complete bake is required.");
            }

            var compute = ImpostorPackageAssets.Load<ComputeShader>(COMPUTE);
            int kernel = compute.FindKernel(KERNEL);
            if (!compute.IsSupported(kernel))
            {
                throw new InvalidOperationException(COMPUTE + " does not compile on this device; no strips were baked.");
            }

            int frames = definition.Frames;
            int triangles = ImpostorStripLayout.Triangles(frames);
            float radius = definition.Radius;
            float size = definition.LodData != null ? definition.LodData.Size
                : Mathf.Max(definition.Bounds.size.x, Mathf.Max(definition.Bounds.size.y, definition.Bounds.size.z));
            float impostorHeight = ImpostorScreenHeight(definition.LodData);
            ConfigureCompute(compute, kernel, definition, out Bounds box);
            float support = MaximumSupport(box, definition.Center) / radius;
            float sharpened = SharpenedThreshold(definition.Cutoff), clip = ClipThreshold(definition.Cutoff);

            var levels = new List<Level>();
            var screenHeights = Vector4.zero;
            var pixels = Vector4.zero;
            var distances = Vector4.zero;
            int levelMask = 0;
            float diameterPerScreen = 2 * radius / size;
            float nearestFactor = .5f / Mathf.Tan(MAXIMUM_FIELD_OF_VIEW * .5f * Mathf.Deg2Rad);
            for (int i = 0; i < ImpostorStripLayout.CAMERA_LEVELS; i++)
            {
                float low = ImpostorStripLayout.SCREEN_HEIGHTS[i];
                float high = Mathf.Min(i == 0 ? float.PositiveInfinity : ImpostorStripLayout.SCREEN_HEIGHTS[i - 1], impostorHeight);
                if (low >= impostorHeight && i < ImpostorStripLayout.CAMERA_LEVELS - 1)
                {
                    continue;
                }

                // A level drawn up to screen height h is never nearer than size * factor / h at the widest field of view.
                float inverseDistance = Mathf.Min(radius * high / (size * nearestFactor), 1 / NEAREST_DISTANCE);
                float minimumPixels = low * MINIMUM_SCREEN_PIXELS * diameterPerScreen;
                levelMask |= 1 << i;
                screenHeights[i] = low;
                pixels[i] = minimumPixels;
                distances[i] = 1 / inverseDistance;
                var level = new Level
                {
                    Rows = ImpostorStripLayout.ROWS[i],
                    Offset = ImpostorStripLayout.OFFSETS[i],
                    MinimumPixels = minimumPixels,
                    InverseDistance = inverseDistance,
                    FixedDetail = -1,
                    TargetPixels = Mathf.Sqrt(Mathf.Max(low, .02f) * Mathf.Min(high, 1)) * REFERENCE_SCREEN_PIXELS
                        * diameterPerScreen,
                    Threshold = sharpened,
                    Set = i,
                };
                levels.Add(level);
            }

            levels.Add(new Level { Rows = 4, Offset = ImpostorStripLayout.SHADOW_FOUR, FixedDetail = 1, TargetPixels = SHADOW_TARGET_PIXELS_FOUR, Threshold = clip, Set = -1 });
            levels.Add(new Level { Rows = 1, Offset = ImpostorStripLayout.SHADOW_ONE, FixedDetail = 1, TargetPixels = SHADOW_TARGET_PIXELS_ONE, Threshold = clip, Set = -1 });
            var rowCounts = Vector3Int.zero;

            var directions = new List<Vector4>();
            var jobs = new List<Job>();
            for (int below = 0; below < 2; below++)
            {
                for (int triangle = 0; triangle < triangles; triangle++)
                {
                    Job job = CreateJob(frames, triangle, below == 1, directions);
                    if (job.DirectionCount > 0)
                    {
                        job.Triangle += below * triangles;
                        jobs.Add(job);
                    }
                }
            }

            int gridSize = Mathf.CeilToInt(CARD_EXTENT * definition.BaseColor.width / THREADS) * THREADS;
            int stride = gridSize * 2 + EXTRA_WORDS;
            var texels = new ushort[ImpostorStripLayout.TEXELS * triangles * 2 * 4];
            CollapseAll(texels);
            using var directionBuffer = new ComputeBuffer(directions.Count, 16);
            directionBuffer.SetData(directions);
            using var extentBuffer = new ComputeBuffer(jobs.Count * stride, sizeof(uint));
            var initial = new uint[jobs.Count * stride];
            var extents = new uint[initial.Length];
            compute.SetBuffer(kernel, "_Directions", directionBuffer);
            compute.SetBuffer(kernel, "_Extents", extentBuffer);
            compute.SetInt("_GridSize", gridSize);
            compute.SetFloat("_CardExtent", CARD_EXTENT);
            var lowsPerJob = new float[jobs.Count][];
            var highsPerJob = new float[jobs.Count][];
            var weights = new float[jobs.Count];
            for (int j = 0; j < jobs.Count; j++)
            {
                lowsPerJob[j] = new float[gridSize];
                highsPerJob[j] = new float[gridSize];
                weights[j] = ViewWeight(jobs[j], directions);
            }

            for (int l = 0; l < levels.Count; l++)
            {
                Level level = levels[l];
                if (level.Set < 0 && level.Rows > 1)
                {
                    // Every mesh of two or more rows draws the multi-row shadow set on its first rows, so the set never has
                    // more rows than the smallest of those meshes.
                    int smallest = int.MaxValue;
                    for (int s = 0; s < ImpostorStripLayout.CAMERA_LEVELS; s++)
                    {
                        if (rowCounts[s] > 1)
                        {
                            smallest = Mathf.Min(smallest, rowCounts[s]);
                        }
                    }

                    if (smallest == int.MaxValue)
                    {
                        continue;
                    }

                    level.Rows = Mathf.Min(level.Rows, smallest);
                }

                EditorUtility.DisplayProgressBar("Baking strips", definition.name, l / (float)levels.Count);
                float[] inverseDistances = InverseDistances(level.InverseDistance, support, out float distanceStep);
                var packed = new Vector4[16];
                for (int i = 0; i < inverseDistances.Length; i++)
                {
                    packed[i >> 2][i & 3] = inverseDistances[i];
                }

                compute.SetVectorArray("_InverseDistances", packed);
                compute.SetInt("_DistanceCount", inverseDistances.Length);
                compute.SetFloat("_MinimumPixels", level.MinimumPixels);
                compute.SetFloat("_FixedDetail", level.FixedDetail);
                compute.SetFloat("_Threshold", level.Threshold);
                for (int i = 0; i < initial.Length; i++)
                {
                    int local = i % stride;
                    initial[i] = local < gridSize * 2 && local % 2 == 0 ? uint.MaxValue : 0;
                }

                extentBuffer.SetData(initial);
                for (int j = 0; j < jobs.Count; j++)
                {
                    Job job = jobs[j];
                    compute.SetInts("_TriangleFrames", job.Frames.x, job.Frames.y, job.Frames.z, 0);
                    compute.SetVector("_ReferenceUp", job.ReferenceUp);
                    compute.SetInt("_DirectionOffset", job.DirectionOffset);
                    compute.SetInt("_DirectionCount", job.DirectionCount);
                    compute.SetInt("_ExtentsOffset", j * stride);
                    compute.Dispatch(kernel, gridSize / THREADS, gridSize / THREADS, job.DirectionCount);
                }

                extentBuffer.GetData(extents);
                Parallel.For(0, jobs.Count, j =>
                {
                    Widen(extents, j * stride, gridSize, jobs[j], inverseDistances, distanceStep, support,
                        lowsPerJob[j], highsPerJob[j]);
                });

                if (level.Set >= 0)
                {
                    level.Rows = ChooseRows(lowsPerJob, highsPerJob, weights, gridSize, level);
                    rowCounts[level.Set] = level.Rows;
                }

                Parallel.For(0, jobs.Count, j => Cut(lowsPerJob[j], highsPerJob[j], gridSize, level, texels, jobs[j].Triangle));
            }

            EditorUtility.ClearProgressBar();
            for (int triangle = 0; triangle < triangles; triangle++)
            {
                CopyMissingBelow(texels, triangle, triangles, jobs);
            }

            Store(definition, texels, triangles, levelMask, rowCounts, screenHeights, pixels, distances);
        }

        /// <summary>
        /// How much a blend triangle's rows count when choosing a mesh's row count: its share of view directions, which are
        /// sampled at even spacing, weighted by the cosine of its elevation, since trees are mostly seen from the side.
        /// </summary>
        private static float ViewWeight(Job job, List<Vector4> directions)
        {
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < job.DirectionCount; i++)
            {
                sum += (Vector3)directions[job.DirectionOffset + i];
            }

            float elevation = Mathf.Asin(Mathf.Clamp(sum.normalized.y, -1, 1));
            return job.DirectionCount * Mathf.Max(Mathf.Cos(elevation), .05f);
        }

        /// <summary>
        /// The row count of the level's mesh: the fewest expected lanes per instance, counting the best cut of every blend
        /// triangle into at most that many rows and the geometry of every row, used or collapsed.
        /// </summary>
        private static int ChooseRows(float[][] lows, float[][] highs, float[] weights, int gridSize, Level level)
        {
            var totals = new double[level.Rows + 1];
            double weightSum = 0;
            var curves = new float[lows.Length][];
            Parallel.For(0, lows.Length, j => curves[j] = BestCosts(lows[j], highs[j], gridSize, level.Rows, level.TargetPixels));
            for (int j = 0; j < lows.Length; j++)
            {
                weightSum += weights[j];
                for (int k = 1; k <= level.Rows; k++)
                {
                    totals[k] += weights[j] * curves[j][k];
                }
            }

            int best = 1;
            double bestCost = double.PositiveInfinity;
            var line = Diagnostics != null ? new System.Text.StringBuilder() : null;
            for (int k = 1; k <= level.Rows; k++)
            {
                double cost = totals[k] / System.Math.Max(weightSum, 1e-9) + GEOMETRY_LANES_PER_ROW * k;
                line?.Append($" {k}:{cost:F1}");
                if (cost < bestCost - 1e-6)
                {
                    bestCost = cost;
                    best = k;
                }
            }

            Diagnostics?.Append($"set {level.Set} (up to {level.Rows} rows, {level.TargetPixels:F1} px): lanes per instance{line} -> {best}\n");
            return best;
        }

        /// <summary>Screen height below which the definition draws only impostors: where its last mesh level fades out.</summary>
        private static float ImpostorScreenHeight(ImpostorLodData profile)
        {
            if (profile?.MeshLevels == null || profile.MeshLevels.Length == 0)
            {
                return 1;
            }

            int last = profile.MeshLevels.Length - 1;
            float previous = last == 0 ? 1 : profile.MeshLevels[last - 1].TransitionScreenHeight;
            ImpostorMeshLod level = profile.MeshLevels[last];
            return Mathf.Lerp(level.TransitionScreenHeight, previous, level.FadeWidth);
        }

        private static void ConfigureCompute(ComputeShader compute, int kernel, ImpostorDefinition definition, out Bounds box)
        {
            box = definition.Bounds;
            compute.SetVector("_ProxyBoundsMin", box.min);
            compute.SetVector("_ProxyBoundsMax", box.max);
            compute.SetVector("_ProxyDiagonalMin", definition.DiagonalMin);
            compute.SetVector("_ProxyDiagonalMax", definition.DiagonalMax);

            Material material = definition.Material;
            compute.SetTexture(kernel, ImpostorShaderProperties.BaseArray, definition.BaseColor);
            compute.SetTexture(kernel, ImpostorShaderProperties.DepthArray, definition.Depth);
            compute.SetTexture(kernel, ImpostorShaderProperties.FrameRectangles,
                definition.FrameRectangles ? definition.FrameRectangles : Texture2D.whiteTexture);
            compute.SetInt(ImpostorShaderProperties.HasFrameRectangles, definition.FrameRectangles ? 1 : 0);
            compute.SetVector(ImpostorShaderProperties.CaptureCenter, definition.Center);
            compute.SetFloat(ImpostorShaderProperties.CaptureRadius, definition.Radius);
            compute.SetFloat(ImpostorShaderProperties.Frames, definition.Frames);
            compute.SetFloat(ImpostorShaderProperties.Border, definition.Border / (float)definition.Resolution);
            compute.SetFloat(ImpostorShaderProperties.DetailFullPixels, material.GetFloat(ImpostorShaderProperties.DetailFullPixels));
            compute.SetFloat(ImpostorShaderProperties.DetailReducedPixels, material.GetFloat(ImpostorShaderProperties.DetailReducedPixels));
        }

        private static float MaximumSupport(Bounds box, Vector3 center)
        {
            Vector3 offset = box.center - center;
            return offset.magnitude + box.extents.magnitude;
        }

        /// <summary>Camera distances from parallel views to the level's nearest, close enough that rays tilt little between.</summary>
        private static float[] InverseDistances(float nearest, float support, out float step)
        {
            if (nearest <= 0)
            {
                step = 0;
                return new[] { 0f };
            }

            float tilt = CARD_EXTENT * nearest / Mathf.Max(1 - support * nearest, .1f);
            int count = Mathf.Clamp(Mathf.CeilToInt(tilt / TILT_STEP) + 1, 2, MAXIMUM_DISTANCES);
            var values = new float[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = nearest * i / (count - 1);
            }

            step = nearest / (count - 1);
            return values;
        }

        private static Vector3 Direction(Vector2 grid, int frames)
        {
            Vector2 p = grid / (frames - 1) * 2 - Vector2.one;
            float x = (p.x + p.y) * .5f, z = (p.x - p.y) * .5f;
            return new Vector3(x, 1 - Mathf.Abs(x) - Mathf.Abs(z), z).normalized;
        }

        /// <summary>
        /// Up axis of a blend triangle's card basis, mirrored by ImpostorStripReferenceUp in ImpostorCore.hlsl: FrameBasis up
        /// of the triangle's centroid view. Projected onto each view's card, it turns little across the triangle, where
        /// FrameBasis itself spins around the view axis near the zenith.
        /// </summary>
        private static Vector3 ReferenceUp(int cx, int cy, bool upper, int frames)
        {
            Vector2 centroid = upper ? new Vector2(cx + 1 / 3f, cy + 2 / 3f) : new Vector2(cx + 2 / 3f, cy + 1 / 3f);
            Vector3 d = Direction(centroid, frames);
            Vector3 right = Vector3.Cross(d, Mathf.Abs(d.y) > .999f ? Vector3.forward : Vector3.up).normalized;
            return Vector3.Cross(right, d);
        }

        private static float Elevation(Vector3 direction) => Mathf.Asin(Mathf.Clamp(direction.y, -1, 1));

        private static float Angle(Vector3 a, Vector3 b) => Mathf.Acos(Mathf.Clamp(Vector3.Dot(a, b), -1, 1));

        /// <summary>
        /// Sample directions of one blend triangle: a barycentric grid inside it, or for the second block, the directions
        /// below the horizon that select it (only the grid's boundary triangles; others get none).
        /// </summary>
        private static Job CreateJob(int frames, int triangle, bool below, List<Vector4> directions)
        {
            int cells = frames - 1;
            int cell = triangle / 2;
            bool upper = triangle % 2 == 1;
            int cx = cell % cells, cy = cell / cells;
            int frame = cy * frames + cx;
            var job = new Job
            {
                Frames = upper ? new Vector3Int(frame, frame + frames + 1, frame + frames) : new Vector3Int(frame, frame + 1, frame + frames + 1),
                Triangle = triangle,
                DirectionOffset = directions.Count,
            };
            Vector2 a = new(cx, cy);
            Vector2 b = upper ? new Vector2(cx + 1, cy + 1) : new Vector2(cx + 1, cy);
            Vector2 c = upper ? new Vector2(cx, cy + 1) : new Vector2(cx + 1, cy + 1);
            job.ReferenceUp = ReferenceUp(cx, cy, upper, frames);
            if (below)
            {
                return CreateBelowJob(job, frames, a, b, c, directions);
            }

            Vector3 da = Direction(a, frames), db = Direction(b, frames), dc = Direction(c, frames);
            float longest = Mathf.Max(Angle(da, db), Mathf.Max(Angle(db, dc), Angle(dc, da)));
            int n = Mathf.Clamp(Mathf.CeilToInt(longest / SAMPLE_SPACING), MINIMUM_SUBDIVISIONS, MAXIMUM_SUBDIVISIONS);
            float half = 0;
            for (int i = 0; i <= n; i++)
            {
                for (int j = 0; j <= n - i; j++)
                {
                    Vector3 d = Point(i, j);
                    directions.Add(d);
                    if (i + j < n)
                    {
                        half = Mathf.Max(half, Mathf.Max(Angle(d, Point(i + 1, j)),
                            Mathf.Max(Angle(d, Point(i, j + 1)), Angle(Point(i + 1, j), Point(i, j + 1)))));
                    }
                }
            }

            job.DirectionCount = directions.Count - job.DirectionOffset;
            // Every point of a sub-triangle lies within its circumradius of a corner: edge / sqrt(3) when equilateral.
            job.HalfSpacing = half * .6f;
            return job;

            Vector3 Point(int i, int j) => Direction(a + (b - a) * (i / (float)n) + (c - a) * (j / (float)n), frames);
        }

        private static Job CreateBelowJob(Job job, int frames, Vector2 a, Vector2 b, Vector2 c, List<Vector4> directions)
        {
            int last = frames - 1;
            var edges = new List<(Vector2, Vector2)>();
            AddBoundaryEdge(a, b);
            AddBoundaryEdge(b, c);
            AddBoundaryEdge(c, a);
            if (edges.Count == 0)
            {
                return job;
            }

            float lowest = LOWEST_ELEVATION_DEGREES * Mathf.Deg2Rad;
            int steps = Mathf.CeilToInt(-lowest / SAMPLE_SPACING);
            float half = 0;
            foreach ((Vector2 from, Vector2 to) in edges)
            {
                Vector3 horizonFrom = Horizon(Direction(from, frames)), horizonTo = Horizon(Direction(to, frames));
                int n = Mathf.Clamp(Mathf.CeilToInt(Angle(horizonFrom, horizonTo) / SAMPLE_SPACING), MINIMUM_SUBDIVISIONS,
                    MAXIMUM_SUBDIVISIONS);
                for (int i = 0; i <= n; i++)
                {
                    Vector3 horizon = Horizon(Direction(Vector2.Lerp(from, to, i / (float)n), frames));
                    for (int k = 0; k <= steps; k++)
                    {
                        float elevation = lowest * k / steps;
                        Vector3 d = horizon * Mathf.Cos(elevation) + Vector3.up * Mathf.Sin(elevation);
                        directions.Add(d);
                    }
                }

                half = Mathf.Max(half, Mathf.Max(Angle(horizonFrom, horizonTo) / n, -lowest / steps));
            }

            job.DirectionCount = directions.Count - job.DirectionOffset;
            // Square cells: every point lies within half a diagonal of a corner.
            job.HalfSpacing = half * .71f;
            return job;

            void AddBoundaryEdge(Vector2 from, Vector2 to)
            {
                bool vertical = Mathf.Approximately(from.x, to.x) && (Mathf.Approximately(from.x, 0) || Mathf.Approximately(from.x, last));
                bool horizontal = Mathf.Approximately(from.y, to.y) && (Mathf.Approximately(from.y, 0) || Mathf.Approximately(from.y, last));
                if (vertical || horizontal)
                {
                    edges.Add((from, to));
                }
            }

            static Vector3 Horizon(Vector3 d) => new Vector3(d.x, 0, d.z).normalized;
        }

        /// <summary>
        /// Turns one job's marked card rows into conservative extents: each marked grid point stands for its cell, sampled
        /// views stand for the views between them, and sampled camera distances for the distances between them.
        /// Returns the disk radius for disk jobs.
        /// </summary>
        private static void Widen(uint[] extents, int offset, int gridSize, Job job, float[] inverseDistances,
            float distanceStep, float support, float[] lows, float[] highs)
        {
            float cell = 2 * CARD_EXTENT / gridSize;
            float cardRadius = Mathf.Sqrt(BitConverter.Int32BitsToSingle((int)extents[offset + gridSize * 2]));
            float depth = BitConverter.Int32BitsToSingle((int)extents[offset + gridSize * 2 + 1]);
            // Between sampled views a point moves by its view depth times the turn. Between sampled distances, perspective rays tilt by up to distanceStep
            // times the card radius, and the picture shrinks towards the card center by up to support * distanceStep.
            // These steps are small, so a point moves along the straight segment between its sampled positions: its x
            // stays between theirs, which the marked rows already include, and it passes the rows between theirs. Rows
            // therefore take the extents of every row within the step's reach; only the grid cell widens them sideways.
            float nearest = inverseDistances[^1];
            float tilt = distanceStep * CARD_EXTENT / Mathf.Max(1 - support * nearest, .1f);
            // The card basis follows the view with a projected fixed up axis, which turns by at most about half the view's turn
            // across a triangle; points move by their card radius times that.
            float motion = job.HalfSpacing * (depth + .5f * cardRadius)
                + .5f * (tilt * depth + support * distanceStep * CARD_EXTENT);
            float margin = motion + cell;
            int rows = Mathf.CeilToInt(margin / cell);
            var sourceLows = new float[gridSize];
            var sourceHighs = new float[gridSize];
            for (int y = 0; y < gridSize; y++)
            {
                uint first = extents[offset + y * 2], last = extents[offset + y * 2 + 1];
                sourceLows[y] = first <= last ? ((first + .5f) / gridSize * 2 - 1) * CARD_EXTENT : float.PositiveInfinity;
                sourceHighs[y] = first <= last ? ((last + .5f) / gridSize * 2 - 1) * CARD_EXTENT : float.NegativeInfinity;
            }

            for (int y = 0; y < gridSize; y++)
            {
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                for (int s = Mathf.Max(0, y - rows); s <= Mathf.Min(gridSize - 1, y + rows); s++)
                {
                    low = Mathf.Min(low, sourceLows[s]);
                    high = Mathf.Max(high, sourceHighs[s]);
                }

                lows[y] = low - cell;
                highs[y] = high + cell;
            }

        }

        /// <summary>
        /// Lanes of the best cut of the extents into at most k rows, for every k up to <paramref name="maxRows"/> (index k;
        /// all 0 for empty extents).
        /// </summary>
        private static float[] BestCosts(float[] lows, float[] highs, int gridSize, int maxRows, float targetPixels)
        {
            var best = new float[maxRows + 1];
            if (!Partition(lows, highs, gridSize, maxRows, targetPixels, out _, out int count, out float[,] cost, out _))
            {
                return best;
            }

            best[0] = float.PositiveInfinity;
            for (int k = 1; k <= maxRows; k++)
            {
                best[k] = Mathf.Min(best[k - 1], k < cost.GetLength(0) ? cost[k, count] : float.PositiveInfinity);
            }

            return best;
        }

        /// <summary>
        /// Least lanes of every cut of the occupied fine rows into k rows (cost[k, j]: the first j fine rows in k rows), and
        /// where each last row starts. Returns false when no fine row is occupied.
        /// </summary>
        private static bool Partition(float[] lows, float[] highs, int gridSize, int maxRows, float targetPixels,
            out int first, out int count, out float[,] cost, out int[,] from)
        {
            float cell = 2 * CARD_EXTENT / gridSize;
            first = 0;
            int last = gridSize - 1;
            while (first <= last && !(lows[first] <= highs[first]))
            {
                first++;
            }

            while (last >= first && !(lows[last] <= highs[last]))
            {
                last--;
            }

            count = last - first + 1;
            cost = null;
            from = null;
            if (count <= 0)
            {
                return false;
            }

            int rows = Mathf.Min(maxRows, count);
            float pixelsPerUnit = targetPixels * .5f;
            cost = new float[rows + 1, count + 1];
            from = new int[rows + 1, count + 1];
            for (int k = 0; k <= rows; k++)
            {
                for (int j = 0; j <= count; j++)
                {
                    cost[k, j] = float.PositiveInfinity;
                }
            }

            cost[0, 0] = 0;
            for (int k = 1; k <= rows; k++)
            {
                for (int j = 1; j <= count; j++)
                {
                    float low = float.PositiveInfinity, high = float.NegativeInfinity;
                    for (int i = j - 1; i >= 0; i--)
                    {
                        low = Mathf.Min(low, lows[first + i]);
                        high = Mathf.Max(high, highs[first + i]);
                        if (float.IsPositiveInfinity(cost[k - 1, i]))
                        {
                            continue;
                        }

                        float value = cost[k - 1, i] + RowLanes(j - i, low, high);
                        if (value < cost[k, j])
                        {
                            cost[k, j] = value;
                            from[k, j] = i;
                        }
                    }
                }
            }

            return true;

            float RowLanes(int fineRows, float low, float high)
            {
                if (!(low <= high))
                {
                    return 0;
                }

                float height = fineRows * cell * pixelsPerUnit, width = (high - low) * pixelsPerUnit;
                return (height + 1) * (width + 1) + OVERSHADE_LANES * width;
            }
        }

        /// <summary>Cuts extents into at most the level's rows with least estimated lanes and writes them.</summary>
        private static void Cut(float[] lows, float[] highs, int gridSize, Level level, ushort[] texels, int triangle)
        {
            int baseIndex = (triangle * ImpostorStripLayout.TEXELS + level.Offset) * 4;
            if (!Partition(lows, highs, gridSize, level.Rows, level.TargetPixels, out int first, out int count,
                    out float[,] cost, out int[,] from))
            {
                return;
            }

            int rows = cost.GetLength(0) - 1;
            int best = 1;
            for (int k = 2; k <= rows; k++)
            {
                if (cost[k, count] < cost[best, count])
                {
                    best = k;
                }
            }

            int end = count;
            for (int k = best; k >= 1; k--)
            {
                int start = from[k, end];
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                for (int i = start; i < end; i++)
                {
                    low = Mathf.Min(low, lows[first + i]);
                    high = Mathf.Max(high, highs[first + i]);
                }

                if (low <= high)
                {
                    float bottom = ((first + start) / (float)gridSize * 2 - 1) * CARD_EXTENT;
                    float top = ((first + end) / (float)gridSize * 2 - 1) * CARD_EXTENT;
                    int index = baseIndex + (k - 1) * 4;
                    texels[index] = Half(low, false);
                    texels[index + 1] = Half(high, true);
                    texels[index + 2] = Half(bottom, false);
                    texels[index + 3] = Half(top, true);
                }

                end = start;
            }
        }

        /// <summary>Rounds to half precision away from the inside: down for lower bounds, up for upper bounds.</summary>
        private static ushort Half(float value, bool up)
        {
            float magnitude = Math.Abs(value);
            ushort half = TruncatedHalf(magnitude);
            bool larger = value >= 0 ? up : !up;
            if (larger && HalfToFloat(half) < magnitude && half < 0x7bff)
            {
                half++;
            }

            return (ushort)(half | (value < 0 ? 0x8000 : 0));
        }

        /// <summary>The largest half-precision magnitude not above <paramref name="magnitude"/>. Thread safe.</summary>
        private static ushort TruncatedHalf(float magnitude)
        {
            const float SMALLEST = 5.9604645e-8f;
            if (magnitude < SMALLEST)
            {
                return 0;
            }

            int bits = BitConverter.SingleToInt32Bits(magnitude);
            int exponent = ((bits >> 23) & 0xff) - 127;
            if (exponent < -14)
            {
                return (ushort)Math.Min(0x3ff, (int)(magnitude / SMALLEST));
            }

            if (exponent > 15)
            {
                return 0x7bff;
            }

            return (ushort)(((exponent + 15) << 10) | ((bits & 0x7fffff) >> 13));
        }

        private static float HalfToFloat(ushort half)
        {
            int exponent = (half >> 10) & 0x1f;
            int mantissa = half & 0x3ff;
            float magnitude = exponent == 0 ? mantissa * 5.9604645e-8f : (1 + mantissa / 1024f) * (float)Math.Pow(2, exponent - 15);
            return (half & 0x8000) != 0 ? -magnitude : magnitude;
        }

        private static void CollapseAll(ushort[] texels)
        {
            ushort one = Half(1, false), minusOne = Half(-1, false), zero = 0;
            for (int i = 0; i < texels.Length; i += 4)
            {
                texels[i] = one;
                texels[i + 1] = minusOne;
                texels[i + 2] = zero;
                texels[i + 3] = zero;
            }
        }

        /// <summary>Triangles off the grid's boundary are never selected from below the horizon; keep their rows anyway.</summary>
        private static void CopyMissingBelow(ushort[] texels, int triangle, int triangles, List<Job> jobs)
        {
            foreach (Job job in jobs)
            {
                if (job.Triangle == triangle + triangles)
                {
                    return;
                }
            }

            int length = ImpostorStripLayout.TEXELS * 4;
            Array.Copy(texels, triangle * length, texels, (triangle + triangles) * length, length);
        }

        private static void Store(ImpostorDefinition definition, ushort[] texels, int triangles, int levelMask,
            Vector3Int rowCounts, Vector4 screenHeights, Vector4 pixels, Vector4 distances)
        {
            // A texture already stored with the definition is rewritten in place, so references to it, such as the bake's
            // artifact list, stay valid.
            Texture2D previous = definition.StripRows;
            bool reuse = previous && AssetDatabase.Contains(definition)
                && AssetDatabase.GetAssetPath(previous) == AssetDatabase.GetAssetPath(definition);
            Texture2D texture;
            if (reuse)
            {
                texture = previous;
                texture.Reinitialize(ImpostorStripLayout.TEXELS, triangles * 2, TextureFormat.RGBAHalf, false);
            }
            else
            {
                texture = new Texture2D(ImpostorStripLayout.TEXELS, triangles * 2, TextureFormat.RGBAHalf, false, true)
                {
                    name = definition.name + SUFFIX,
                };
            }

            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixelData(texels, 0);
            texture.Apply(false, false);
            if (!reuse && AssetDatabase.Contains(definition))
            {
                AssetDatabase.AddObjectToAsset(texture, definition);
            }

            EditorUtility.SetDirty(texture);

            definition.StripRows = texture;
            definition.StripVersion = ImpostorStripLayout.VERSION;
            definition.StripSourceHash = definition.ContentHash;
            definition.StripLevels = levelMask;
            definition.StripRowCounts = rowCounts;
            definition.StripScreenHeights = screenHeights;
            Material material = definition.Material;
            material.SetTexture(ImpostorShaderProperties.StripRows, texture);
            material.SetVector(ImpostorShaderProperties.StripPixels, pixels);
            material.SetVector(ImpostorShaderProperties.StripDistances, distances);
            material.SetVector(ImpostorShaderProperties.StripRowCounts, new Vector4(rowCounts.x, rowCounts.y, rowCounts.z));
            material.SetFloat(ImpostorShaderProperties.StripElevation, Mathf.Sin(LOWEST_ELEVATION_DEGREES * Mathf.Deg2Rad));
            EditorUtility.SetDirty(definition);
            EditorUtility.SetDirty(material);
            if (previous && previous != texture && AssetDatabase.Contains(previous))
            {
                AssetDatabase.RemoveObjectFromAsset(previous);
                Object.DestroyImmediate(previous, true);
            }

            if (AssetDatabase.Contains(definition))
            {
                AssetDatabase.SaveAssetIfDirty(definition);
            }
        }
    }
}
