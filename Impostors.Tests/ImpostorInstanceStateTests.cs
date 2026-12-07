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
            Assert.That(new Vector2(F(camera[4]), F(camera[5])), Is.EqualTo(fraction).Using(Vector2EqualityComparer(1e-5f)));

            float projected = material.GetFloat(ImpostorShaderProperties.CaptureRadius) * view.ProjectionScale;
            float pixels = projected / Mathf.Max((view.CameraPosition - center).magnitude, .001f);
            float full = material.GetFloat(ImpostorShaderProperties.DetailFullPixels);
            float reduced = material.GetFloat(ImpostorShaderProperties.DetailReducedPixels);
            Assert.That(F(camera[6]), Is.EqualTo(Mathf.Clamp01((pixels - reduced) / Mathf.Max(full - reduced, .001f))).Within(1e-5f));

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

        /// <summary>The small-proxy material of this renderer's prototype, which reads instance state per pixel.</summary>
        private Material StateMaterial()
        {
            var materials = (System.Collections.Generic.List<Material[]>)typeof(ImpostorWorldRenderer)
                .GetField("_stateMaterials", PRIVATE).GetValue(_renderer);
            return materials[0].Single(m => !m.IsKeywordEnabled(ImpostorShaderKeywords.VERTEX_VIEW));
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

        private static System.Collections.Generic.IEqualityComparer<Vector2> Vector2EqualityComparer(float tolerance)
        {
            return new ToleranceComparer(tolerance);
        }

        private sealed class ToleranceComparer : System.Collections.Generic.IEqualityComparer<Vector2>
        {
            private readonly float _tolerance;

            public ToleranceComparer(float tolerance) => _tolerance = tolerance;

            public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= _tolerance;

            public int GetHashCode(Vector2 value) => 0;
        }
    }
}
