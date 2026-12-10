using Impostors.Data;
using Unity.Scripting.LifecycleManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Impostors
{
    public sealed partial class ImpostorsRendererFeature
    {
        /// <summary>
        /// Shades primed impostors after URP's opaque pass while owner IDs are active. URP's primed opaque pass tests Equal,
        /// and impostors export per-pixel depth there, so every proxy fragment ran the shader, even those of trees far
        /// behind the visible surface, only to be skipped by a fetch at the top. This pass tests Less Equal against the final
        /// depth and writes neither depth nor depth export, so the hardware rejects every proxy behind the visible surface
        /// before shading. The owner IDs then keep only the pixels each tree won in the depth pass.
        /// </summary>
        [NoAutoStaticsCleanup]
        private sealed class OwnedForwardPass : ScriptableRenderPass
        {
            private const string PASS_NAME = "Impostors Owned Forward";
            private static readonly ShaderTagId ShaderTag = new(ImpostorShaderPasses.OWNED_FORWARD_LIGHT_MODE);

            private DepthPass _depth;

            public void Setup(DepthPass depth)
            {
                _depth = depth;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                if (!_depth.OwnedForward)
                {
                    return;
                }

                var resources = frameData.Get<UniversalResourceData>();
                var camera = frameData.Get<UniversalCameraData>();
                var rendering = frameData.Get<UniversalRenderingData>();
                var lights = frameData.Get<UniversalLightData>();
                // Pixels belong to one tree each, so draw order only matters for the hardware depth test, which reads the
                // final depth: no sorting.
                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(ShaderTag, rendering, camera, lights,
                    SortingCriteria.None);
                var filtering = new FilteringSettings(RenderQueueRange.opaque);

                using IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass(PASS_NAME, out PassData data);
                data.Renderers = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
                builder.UseRendererList(data.Renderers);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                // Shadow maps, ambient occlusion and the owner IDs arrive as globals.
                builder.UseAllGlobalTextures(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                    context.cmd.DrawRendererList(pass.Renderers));
            }

            private sealed class PassData
            {
                public RendererListHandle Renderers;
            }
        }
    }
}
