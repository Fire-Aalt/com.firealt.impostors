using System.Linq;
using System.Reflection;
using Impostors.Data;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Impostors.Tests
{
    /// <summary>
    /// Checks the per-instance state that ImpostorInstanceState.compute writes against a CPU port of the shader's per-vertex
    /// view selection, for the camera and the main light, field by field.
    /// </summary>
    public sealed class ImpostorInstanceStateTests
    {
        private const BindingFlags PRIVATE = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags PRIVATE_STATIC = BindingFlags.Static | BindingFlags.NonPublic;
        private const uint PARALLEL = 1u << 30;
        private const uint SUN = 1u << 31;

        private ImpostorDefinition _definition;
        private ImpostorWorldRenderer _renderer;

        [SetUp]
        public void SetUp()
        {
            if (!ImpostorWorldRenderer.SupportsInstanceState)
            {
                Assert.Ignore("Instance state needs compute shaders.");
            }

            _definition = Object.Instantiate(ImpostorTestAssets.Definition());
            _definition.LodData = null;
            _renderer = new ImpostorWorldRenderer();
            // The identity transform makes object space world space, so expectations need no matrices.
            _renderer.SetData(new ImpostorRenderData(new[] { _definition }, new[] { new ImpostorInstance { Scale = 1 } }));
            _renderer.SynchronizeEntities();
        }

        [TearDown]
        public void TearDown()
        {
            _renderer?.Dispose();
            Object.DestroyImmediate(_definition);
        }

        [Test]
        public void PerspectiveCameraStateMatchesPerVertexSelection()
        {
            var view = new InstanceStateView
            {
                CameraPosition = new Vector3(37, 21, -58),
                CameraBack = Vector3.back,
                MainLightDirection = new Vector3(.3f, .8f, .2f).normalized,
                HasMainLight = true,
                ProjectionScale = 1.7f * 1080,
            };
            uint[] camera = Dispatch(view, "_cameraState");
            Material material = StateMaterial();
            float frames = material.GetFloat(ImpostorShaderProperties.Frames);
            Vector3 center = material.GetVector(ImpostorShaderProperties.CaptureCenter);

            Vector3 cameraOS = new Vector3(F(camera[0]), F(camera[1]), F(camera[2]));
            Assert.That(Vector3.Distance(cameraOS, view.CameraPosition), Is.LessThan(1e-4f));
            Assert.That(camera[3] & PARALLEL, Is.Zero);
            SelectCell((view.CameraPosition - center).normalized, frames, out uint cell, out Vector2 fraction);
            Assert.That(camera[3] & 32767u, Is.EqualTo(cell));

            float projected = material.GetFloat(ImpostorShaderProperties.CaptureRadius) * view.ProjectionScale;
            float pixels = projected / Mathf.Max((view.CameraPosition - center).magnitude, .001f);
            float full = material.GetFloat(ImpostorShaderProperties.DetailFullPixels);
            float reduced = material.GetFloat(ImpostorShaderProperties.DetailReducedPixels);
            float detail = Mathf.Clamp01((pixels - reduced) / Mathf.Max(full - reduced, .001f));
            Assert.That(F(camera[6]), Is.EqualTo(detail).Within(1e-5f));

            // The state holds the weights after the per-vertex path's detail focus and Single View pick.
            bool upper = (cell & 16384u) != 0;
            Vector3 expected = FocusViewFrames(CellWeights(fraction, upper), detail);
            if (material.GetFloat(ImpostorShaderProperties.SingleViewAtLowestDetail) > .5f && detail <= 0)
            {
                expected = Heaviest(expected);
            }

            Vector3 stored = CellWeights(new Vector2(F(camera[4]), F(camera[5])), upper);
            Assert.That(Vector3.Distance(stored, expected), Is.LessThan(1e-5f), $"stored {stored}, expected {expected}");

            bool selfShadow = material.IsKeywordEnabled(ImpostorShaderKeywords.SELF_SHADOW_VOLUME);
            Assert.That((camera[3] & SUN) != 0, Is.EqualTo(selfShadow));
            if (selfShadow)
            {
                SelectCell(view.MainLightDirection, frames, out uint sunCell, out _);
                Assert.That((camera[3] >> 15) & 32767u, Is.EqualTo(sunCell));
            }
        }

        [Test]
        public void LightStateFollowsTheSunAtFullDetail()
        {
            var view = new InstanceStateView
            {
                CameraPosition = new Vector3(0, 30, -40),
                CameraBack = Vector3.back,
                MainLightDirection = new Vector3(-.4f, .7f, .1f).normalized,
                HasMainLight = true,
                ProjectionScale = 1080,
            };
            uint[] light = Dispatch(view, "_lightState");
            float frames = StateMaterial().GetFloat(ImpostorShaderProperties.Frames);

            Vector3 rays = new Vector3(F(light[0]), F(light[1]), F(light[2]));
            Assert.That(Vector3.Distance(rays, -view.MainLightDirection), Is.LessThan(1e-6f));
            Assert.That(light[3] & PARALLEL, Is.Not.Zero);
            SelectCell(view.MainLightDirection, frames, out uint cell, out _);
            Assert.That(light[3] & 32767u, Is.EqualTo(cell));
            Assert.That(F(light[6]), Is.EqualTo(1));
        }

        [Test]
        public void OrthographicCameraStoresParallelRays()
        {
            var view = new InstanceStateView
            {
                CameraPosition = new Vector3(0, 100, 0),
                Orthographic = true,
                CameraBack = new Vector3(.1f, 1, -.2f).normalized,
                ProjectionScale = 1080 / 500f,
            };
            uint[] camera = Dispatch(view, "_cameraState");
            Vector3 rays = new Vector3(F(camera[0]), F(camera[1]), F(camera[2]));
            Assert.That(Vector3.Distance(rays, -view.CameraBack), Is.LessThan(1e-6f));
            Assert.That(camera[3] & PARALLEL, Is.Not.Zero);
        }

        /// <summary>Writes every slot of every prototype and reads back the first instance's two records.</summary>
        private uint[] Dispatch(in InstanceStateView view, string bufferField)
        {
            // Without a culled view there are no visible ranges, so request every slot like a direct-draw view would.
            typeof(ImpostorWorldRenderer).GetField("_cameraNeedsAllSlots", PRIVATE).SetValue(_renderer, true);
            typeof(ImpostorWorldRenderer).GetField("_lightNeedsAllSlots", PRIVATE).SetValue(_renderer, true);
            var cmd = new CommandBuffer();
            try
            {
                Assert.That(ImpostorWorldRenderer.DispatchInstanceState(cmd, view), Is.True);
                Graphics.ExecuteCommandBuffer(cmd);
            }
            finally
            {
                cmd.Release();
            }

            var buffer = (GraphicsBuffer)typeof(ImpostorWorldRenderer).GetField(bufferField, PRIVATE_STATIC).GetValue(null);
            int offset = (int)StateMaterial().GetFloat("_ImpostorStateOffset");
            var state = new uint[8];
            buffer.GetData(state, 0, offset * 8, 8);
            return state;
        }

        /// <summary>The steady material of this renderer's prototype, which reads instance state.</summary>
        private Material StateMaterial()
        {
            var materials = (System.Collections.Generic.List<Material[]>)typeof(ImpostorWorldRenderer)
                .GetField("_stateMaterials", PRIVATE).GetValue(_renderer);
            return materials[0][0];
        }

        private static float F(uint bits) => System.BitConverter.Int32BitsToSingle((int)bits);

        /// <summary>CPU port of ImpostorViewSelection.hlsl's ImpostorSelectCell, packed like ImpostorPackCell.</summary>
        private static void SelectCell(Vector3 direction, float framesPerAxis, out uint packed, out Vector2 fraction)
        {
            direction.y = Mathf.Max(direction.y, .00001f);
            direction /= Mathf.Abs(direction.x) + Mathf.Abs(direction.y) + Mathf.Abs(direction.z);
            var encoded = new Vector2(Mathf.Clamp01((direction.x + direction.z) * .5f + .5f),
                Mathf.Clamp01((direction.x - direction.z) * .5f + .5f));
            Vector2 grid = encoded * (framesPerAxis - 1);
            var corner = new Vector2(Mathf.Min(Mathf.Floor(grid.x), framesPerAxis - 2), Mathf.Min(Mathf.Floor(grid.y), framesPerAxis - 2));
            fraction = grid - corner;
            float cell = corner.y * framesPerAxis + corner.x;
            packed = ((uint)cell & 16383u) | (fraction.x < fraction.y ? 16384u : 0u);
        }

        // Mirrors of ImpostorViewSelection.hlsl.
        private static Vector3 CellWeights(Vector2 f, bool upper)
            => upper ? new Vector3(1 - f.y, f.x, f.y - f.x) : new Vector3(1 - f.x, f.x - f.y, f.y);

        private static Vector3 FocusViewFrames(Vector3 weights, float detail)
        {
            const float FOCUS = .7f;
            float largest = Mathf.Max(weights.x, Mathf.Max(weights.y, weights.z));
            Vector3 focused = Vector3.Max(weights - Vector3.one * (largest * FOCUS * (1 - detail)), Vector3.zero);
            return focused / (focused.x + focused.y + focused.z);
        }

        private static Vector3 Heaviest(Vector3 w)
        {
            float total = w.x + w.y + w.z;
            return w.x >= w.y && w.x >= w.z ? new Vector3(total, 0, 0) : w.y >= w.z ? new Vector3(0, total, 0) : new Vector3(0, 0, total);
        }
    }
}
