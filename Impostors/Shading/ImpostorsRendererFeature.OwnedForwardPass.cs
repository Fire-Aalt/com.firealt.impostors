using Impostors.Data;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Impostors
{
    public sealed partial class ImpostorsRendererFeature
    {
        /// <summary>
        /// Shades impostors into the camera target, after URP's opaque pass. In that pass impostors export per-pixel depth, so
        /// every proxy fragment would run the shader, even those of trees far behind the visible surface. This pass tests Less
        /// Equal against the final depth and writes neither depth nor depth export, so the hardware rejects every proxy behind
        /// the visible surface before shading. The owner IDs then keep only the pixels each tree won in the depth pass.
        /// </summary>
        [NoAutoStaticsCleanup]
        private sealed class OwnedForwardPass : ScriptableRenderPass
        {
            private const string FILL_PASS_NAME = "Impostors Fill Depth";
            private const string PASS_NAME = "Impostors Owned Forward";
            // Far more than depth changes across half a pixel of a proxy that faces the camera.
            private const float MSAA_DEPTH_SLACK = .001f;
            private static readonly ShaderTagId ShaderTag = new(ImpostorShaderPasses.OWNED_FORWARD_LIGHT_MODE);
            private static readonly int FillOwnerId = Shader.PropertyToID("_ImpostorFillOwnerId");
            private static readonly int OwnedTarget = Shader.PropertyToID("_ImpostorOwnedTarget");

            private PrepassHandoffPass _handoff;
            private DepthPass _depth;
            private Material _material;

            public void Setup(PrepassHandoffPass handoff, DepthPass depth, Material material)
            {
                _handoff = handoff;
                _depth = depth;
                _material = material;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                if (!_handoff.ShadesOwned)
                {
                    return;
                }

                var resources = frameData.Get<UniversalResourceData>();
                var camera = frameData.Get<UniversalCameraData>();
                var rendering = frameData.Get<UniversalRenderingData>();
                var lights = frameData.Get<UniversalLightData>();
                if (_handoff.Owned != PrepassOwnership.Primed)
                {
                    AddFillDepthPass(graph, resources);
                }

                // Pixels belong to one tree each, so draw order only matters for the hardware depth test, which reads the
                // final depth: no sorting.
                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(ShaderTag, rendering, camera, lights,
                    SortingCriteria.None);
                var filtering = new FilteringSettings(RenderQueueRange.opaque);

                using IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass(PASS_NAME, out PassData data);
                data.Renderers = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
                // All samples of a pixel take its tree, as its depth did.
                data.Target = camera.cameraTargetDescriptor.msaaSamples > 1 ? new Vector4(.5f, MSAA_DEPTH_SLACK) : Vector4.zero;
                builder.UseRendererList(data.Renderers);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                // Shadow maps, ambient occlusion and the owner IDs arrive as globals.
                builder.UseAllGlobalTextures(true);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalVector(OwnedTarget, pass.Target);
                    context.cmd.DrawRendererList(pass.Renderers);
                });
            }

            /// <summary>Writes impostor depth into a depth attachment that URP's prepass didn't fill.</summary>
            private void AddFillDepthPass(RenderGraph graph, UniversalResourceData resources)
            {
                using IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass(FILL_PASS_NAME, out FillData data);
                data.Depth = resources.cameraDepthTexture;
                data.Owners = _depth.Owners;
                data.Material = _material;
                builder.UseTexture(data.Depth);
                builder.UseTexture(data.Owners);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (FillData pass, RasterGraphContext context) =>
                {
                    pass.Material.SetTexture(FillOwnerId, pass.Owners);
                    Blitter.BlitTexture(context.cmd, pass.Depth, new Vector4(1, 1, 0, 0), pass.Material, DepthShaderPasses.FILL_DEPTH);
                });
            }

            private sealed class FillData
            {
                public TextureHandle Depth;
                public TextureHandle Owners;
                public Material Material;
            }

            private sealed class PassData
            {
                public RendererListHandle Renderers;
                public Vector4 Target;
            }
        }
    }
}
