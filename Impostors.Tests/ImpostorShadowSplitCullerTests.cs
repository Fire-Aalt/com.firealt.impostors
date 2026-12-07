using System.Reflection;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors.Tests
{
    public sealed class ImpostorShadowSplitCullerTests
    {
        private static readonly Vector3 Extents = Vector3.one;

        // Light shining straight down: light-space x and y are world x and z, and depth along the light is -y.
        // Cascade 0 covers a 10 m sphere at the origin, cascade 1 a 40 m sphere 30 m further along z.
        [TestCase(200, 0, 0, 0, TestName = "OutsideEveryCascadeCircle")]
        [TestCase(0, 0, 60, 2, TestName = "InsideOnlyTheFarCascadeCircle")]
        [TestCase(0, 0, 0, 1, TestName = "FullyCoveredByTheNearCascade")]
        [TestCase(0, -50, 0, 0, TestName = "BehindEveryCascadeAlongTheLight")]
        [TestCase(0, 50, 0, 3, TestName = "AboveTheNearCascadeShadowsBoth")]
        public void CastersOnlyReachCascadesTheyCanShadow(float x, float y, float z, int expected)
        {
            ShadowProjection projection = QualitySettings.shadowProjection;
            QualitySettings.shadowProjection = ShadowProjection.StableFit;
            try
            {
                AssertCascades(x, y, z, expected);
            }
            finally
            {
                QualitySettings.shadowProjection = projection;
            }
        }

        private static void AssertCascades(float x, float y, float z, int expected)
        {
            using var splits = new NativeArray<CullingSplit>(new[]
            {
                new CullingSplit { sphereCenter = Vector3.zero, sphereRadius = 10, cascadeBlendCullingFactor = 1 },
                new CullingSplit { sphereCenter = new Vector3(0, 0, 30), sphereRadius = 40, cascadeBlendCullingFactor = 1 },
            }, Allocator.Temp);
            // No receiver planes: shadows have no length, so a caster's shadow is its own bounding sphere.
            using var planes = new NativeArray<Plane>(0, Allocator.Temp);
            object context = default(BatchCullingContext);
            Set(context, nameof(BatchCullingContext.viewType), BatchCullingViewType.Light);
            Set(context, nameof(BatchCullingContext.cullingSplits), splits);
            Set(context, nameof(BatchCullingContext.cullingPlanes), planes);
            Set(context, nameof(BatchCullingContext.localToWorldMatrix),
                Matrix4x4.TRS(Vector3.zero, Quaternion.LookRotation(Vector3.down, Vector3.forward), Vector3.one));

            ImpostorShadowSplitCuller culler = ImpostorShadowSplitCuller.Create((BatchCullingContext)context);

            Assert.That(culler.Enabled, Is.True);
            Assert.That(culler.Cull(new Vector3(x, y, z), Extents), Is.EqualTo(expected));
        }

        [Test]
        public void CameraViewsAreNotCulled()
        {
            object context = default(BatchCullingContext);
            Set(context, nameof(BatchCullingContext.viewType), BatchCullingViewType.Camera);

            ImpostorShadowSplitCuller culler = ImpostorShadowSplitCuller.Create((BatchCullingContext)context);

            Assert.That(culler.Enabled, Is.False);
            Assert.That(culler.Cull(Vector3.zero, Extents), Is.EqualTo(ushort.MaxValue));
        }

        private static void Set(object target, string field, object value)
            => target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .SetValue(target, value);
    }
}
