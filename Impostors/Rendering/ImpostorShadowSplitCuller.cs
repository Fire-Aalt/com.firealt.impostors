using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    /// <summary>
    /// Assigns a directional shadow caster only to the cascades it can shadow. A light view's culling planes are shared by
    /// every cascade, so plane tests alone put each caster into all of them. A caster sweeps a cylinder along the light,
    /// which reaches a cascade's receiver sphere only if their circles overlap in light space and the caster is not behind
    /// the sphere. A caster whose whole shadow inside the camera's shadow frustum falls into a cascade's core sphere is
    /// also left out of the later cascades, since the earliest cascade covering a receiver always wins.
    /// Ported from Unity's built-in shadow culling, as Entities Graphics' ReceiverSphereCuller does.
    /// </summary>
    internal struct ImpostorShadowSplitCuller
    {
        public const int MAXIMUM_SPLITS = 4;

        private float4 _centerX, _centerY, _centerZ;
        private float4 _lightCenterX, _lightCenterY, _lightCenterZ;
        private float4 _radius, _coreRadius;
        private float3 _axisX, _axisY, _axisZ;
        private int _splitCount;

        [ReadOnly] private NativeArray<Plane> _receiverPlanes;

        public bool Enabled { get; private set; }

        /// <summary>Enabled only for directional light views with stable cascade spheres, like Unity's own culling.</summary>
        public static ImpostorShadowSplitCuller Create(in BatchCullingContext context)
        {
            var culler = new ImpostorShadowSplitCuller
            {
                _receiverPlanes = context.cullingPlanes.GetSubArray(0, 0),
            };
            int splits = context.cullingSplits.Length;
            if (context.viewType != BatchCullingViewType.Light || splits < 2 || splits > MAXIMUM_SPLITS
                || QualitySettings.shadowProjection != ShadowProjection.StableFit)
            {
                return culler;
            }

            for (int i = 0; i < splits; i++)
            {
                // Point and spot light views have no culling sphere; NaN fails this too.
                if (!(context.cullingSplits[i].sphereRadius > 0))
                {
                    return culler;
                }
            }

            Matrix4x4 light = context.localToWorldMatrix;
            culler._axisX = ((float4)light.GetColumn(0)).xyz;
            culler._axisY = ((float4)light.GetColumn(1)).xyz;
            culler._axisZ = ((float4)light.GetColumn(2)).xyz;
            culler._centerX = culler._centerY = culler._centerZ = float.PositiveInfinity;
            culler._lightCenterX = culler._lightCenterY = culler._lightCenterZ = float.PositiveInfinity;
            for (int i = 0; i < splits; i++)
            {
                CullingSplit split = context.cullingSplits[i];
                float3 center = split.sphereCenter;
                float3 lightSpace = culler.ToLightSpace(center);
                culler._centerX[i] = center.x;
                culler._centerY[i] = center.y;
                culler._centerZ[i] = center.z;
                culler._lightCenterX[i] = lightSpace.x;
                culler._lightCenterY[i] = lightSpace.y;
                culler._lightCenterZ[i] = lightSpace.z;
                culler._radius[i] = split.sphereRadius;
                culler._coreRadius[i] = split.sphereRadius * split.cascadeBlendCullingFactor;
            }

            culler._splitCount = splits;
            culler._receiverPlanes = context.cullingPlanes.GetSubArray(context.receiverPlaneOffset, context.receiverPlaneCount);
            culler.Enabled = true;
            return culler;
        }

        /// <summary>The cascades, as a split mask, whose receivers a caster with these bounds can shadow.</summary>
        public ushort Cull(float3 center, float3 extents)
        {
            if (!Enabled)
            {
                return ushort.MaxValue;
            }

            float casterRadius = math.length(extents);
            float4 combined = casterRadius + _radius;
            float4 combinedSquared = combined * combined;
            float3 lightSpace = ToLightSpace(center);
            float4 dx = lightSpace.x - _lightCenterX, dy = lightSpace.y - _lightCenterY;
            float4 planarSquared = dx * dx + dy * dy;
            bool4 overlap = planarSquared <= combinedSquared;
            // The farthest receiver along the light a caster at this offset can still reach.
            float4 farthest = _lightCenterZ + math.sqrt(math.max(combinedSquared - planarSquared, 0));
            bool4 notBehind = lightSpace.z <= farthest;
            int mask = math.bitmask(overlap & notBehind);

            float length = ShadowLength(center, casterRadius);
            float3 end = center + _axisZ * length;
            bool4 covered = CapsuleInsideSphere(center, end, casterRadius);
            int coveredMask = math.bitmask(covered);
            if (coveredMask != 0)
            {
                // Keep the first fully covering cascade and every cascade before it.
                mask &= ((1 << math.tzcnt(coveredMask)) << 1) - 1;
            }

            return (ushort)(mask & ((1 << _splitCount) - 1));
        }

        private float3 ToLightSpace(float3 position) =>
            new(math.dot(position, _axisX), math.dot(position, _axisY), math.dot(position, _axisZ));

        /// <summary>How far along the light a caster's shadow can reach receivers inside the camera's shadow frustum.</summary>
        private float ShadowLength(float3 center, float casterRadius)
        {
            float nearest = float.PositiveInfinity;
            int plane = -1;
            for (int i = 0; i < _receiverPlanes.Length; i++)
            {
                Plane p = _receiverPlanes[i];
                float3 normal = p.normal;
                float facing = math.dot(_axisZ, normal);
                // Only planes the ray enters through, from the outside.
                if (facing >= -1e-6f)
                {
                    continue;
                }

                float distance = (-math.dot(center, normal) - p.distance) / facing;
                if (distance > 0 && distance < nearest)
                {
                    nearest = distance;
                    plane = i;
                }
            }

            if (plane < 0)
            {
                return 0;
            }

            Plane hit = _receiverPlanes[plane];
            float sine = math.abs(math.dot(center, (float3)hit.normal) + hit.distance) / (nearest + 1e-4f);
            float tangent = sine / math.sqrt(math.max(1 - sine * sine, 1e-8f));
            return nearest + casterRadius / (tangent + 1e-4f);
        }

        private bool4 CapsuleInsideSphere(float3 begin, float3 end, float radius)
        {
            return SphereInside(begin, radius) & SphereInside(end, radius);
        }

        private bool4 SphereInside(float3 center, float radius)
        {
            float4 dx = _centerX - center.x, dy = _centerY - center.y, dz = _centerZ - center.z;
            float4 delta = _coreRadius - radius;
            return radius < _coreRadius & dx * dx + dy * dy + dz * dz < delta * delta;
        }
    }
}
