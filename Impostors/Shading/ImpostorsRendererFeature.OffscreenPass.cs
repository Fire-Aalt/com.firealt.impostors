using Impostors.Data;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Impostors
{
    public sealed partial class ImpostorsRendererFeature
    {
        /// <summary>Shades impostors into a scaled buffer, then composites it over the camera target with a depth test.</summary>
        [NoAutoStaticsCleanup]
        private sealed class OffscreenPass : ScriptableRenderPass
        {
            private const string SHADE_PASS_NAME = "Impostors Offscreen Shade";
            private const string COMPOSITE_PASS_NAME = "Impostors Offscreen Composite";
            private const string COLOR_NAME = "_ImpostorOffscreenColor";
            private const string DEPTH_NAME = "_ImpostorOffscreenDepth";
            // Selects the composite shader's Texture2DMS sample count.
            private static readonly string[] BufferMsaaKeywords =
                { "_IMPOSTOR_BUFFER_MSAA2", "_IMPOSTOR_BUFFER_MSAA4", "_IMPOSTOR_BUFFER_MSAA8" };

            private const int COMPOSITE_SHADER_PASS = 0;
            private const int PRIMED_COMPOSITE_SHADER_PASS = 2;

            private static readonly ShaderTagId ShaderTag = new(ImpostorShaderPasses.OFFSCREEN_LIGHT_MODE);
            private static readonly int ScaledScreenParams = Shader.PropertyToID("_ScaledScreenParams");
            private static readonly int NativeScreenHeight = Shader.PropertyToID("_ImpostorNativeScreenHeight");
            private static readonly int AlphaToMaskAvailable = Shader.PropertyToID("_AlphaToMaskAvailable");
            private static readonly int ImpostorColor = Shader.PropertyToID("_ImpostorColor");
            private static readonly int ImpostorDepth = Shader.PropertyToID("_ImpostorDepth");
            private static readonly int ImpostorSize = Shader.PropertyToID("_ImpostorSize");
            private static readonly int ImpostorSharpness = Shader.PropertyToID("_ImpostorSharpness");
            private static readonly int CompositeAlphaToMask = Shader.PropertyToID("_ImpostorCompositeAlphaToMask");
            private static readonly int CompositeFullOnly = Shader.PropertyToID("_ImpostorCompositeFullOnly");
            private static readonly int VisibilityTest = Shader.PropertyToID("_ImpostorVisibilityTest");
            private static readonly int VisibilityParams = Shader.PropertyToID("_ImpostorVisibilityParams");

            private PrepassHandoffPass _handoff;
            private float _scale;
            private float _sharpness;
            private int _samples;
            private int _stencilBit;
            private Material _composite;

            public void Setup(PrepassHandoffPass handoff, float scale, float sharpness, int samples, Material composite,
                int stencilBit)
            {
                _handoff = handoff;
                _stencilBit = stencilBit;
                _scale = scale;
                _sharpness = sharpness;
                _samples = SupportedSamples(samples);
                for (int i = 0; i < BufferMsaaKeywords.Length; i++)
                {
                    CoreUtils.SetKeyword(composite, BufferMsaaKeywords[i], _samples == 2 << i);
                }
                // URP then guarantees scene depth by this pass's event, from its prepass or an early copy.
                ConfigureInput(ScriptableRenderPassInput.Depth);
                _composite = composite;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                // Cleared first, so the silhouette pass never composites a buffer this camera did not shade.
                OffscreenFrameData shared = frameData.GetOrCreate<OffscreenFrameData>();
                shared.Reset();
                // Read once: a later camera must not see keys another camera's depth pass wrote.
                VisibilityFrameData keys = frameData.GetOrCreate<VisibilityFrameData>();
                TextureHandle visibility = keys.Keys;
                keys.Reset();
                if (!_handoff.OffscreenActive)
                {
                    return;
                }

                var resources = frameData.Get<UniversalResourceData>();
                var camera = frameData.Get<UniversalCameraData>();
                var rendering = frameData.Get<UniversalRenderingData>();
                var lights = frameData.Get<UniversalLightData>();
                RenderTextureDescriptor native = camera.cameraTargetDescriptor;
                int width = Mathf.Max(1, Mathf.RoundToInt(native.width * _scale));
                int height = Mathf.Max(1, Mathf.RoundToInt(native.height * _scale));
                CreateTargets(graph, native, width, height, out TextureHandle color, out TextureHandle depth);

                // Impostor draws arrive nearest first, by depth bucket and then by chunk. Material sorting would interleave the
                // buckets and waste the early depth test, which DXC's conservative depth output keeps enabled.
                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(ShaderTag, rendering, camera, lights,
                    SortingCriteria.None);
                var filtering = new FilteringSettings(RenderQueueRange.opaque);
                var parameters = new RendererListParams(rendering.cullResults, drawing, filtering);
                AddShadePass(graph, parameters, native, width, height, color, depth, resources.cameraDepthTexture.IsValid(),
                    visibility);
                bool primed = _handoff.PrimedComposite;
                bool targetMsaa = graph.GetTextureDesc(resources.activeColorTexture).msaaSamples != MSAASamples.None;
                AddCompositePass(graph, resources, width, height, color, depth, primed, targetMsaa);
                if (!primed && !targetMsaa)
                {
                    shared.Pending = true;
                    shared.Color = color;
                    shared.Depth = depth;
                    shared.Size = new Vector4(width, height, 0, 0);
                }
            }

            private void CreateTargets(RenderGraph graph, RenderTextureDescriptor native, int width, int height,
                out TextureHandle color, out TextureHandle depth)
            {
                RenderTextureDescriptor colorDescriptor = native;
                colorDescriptor.width = width;
                colorDescriptor.height = height;
                colorDescriptor.msaaSamples = _samples;
                colorDescriptor.bindMS = false;
                colorDescriptor.depthBufferBits = 0;
                colorDescriptor.depthStencilFormat = GraphicsFormat.None;
                color = UniversalRenderer.CreateRenderGraphTexture(graph, colorDescriptor, COLOR_NAME, false, FilterMode.Point);

                RenderTextureDescriptor depthDescriptor = colorDescriptor;
                depthDescriptor.graphicsFormat = GraphicsFormat.None;
                depthDescriptor.depthStencilFormat = GraphicsFormat.D32_SFloat;
                depthDescriptor.bindMS = _samples > 1;
                depth = UniversalRenderer.CreateRenderGraphTexture(graph, depthDescriptor, DEPTH_NAME, false, FilterMode.Point);
            }

            private void AddShadePass(RenderGraph graph, RendererListParams parameters, RenderTextureDescriptor native,
                int width, int height, TextureHandle color, TextureHandle depth, bool sceneDepth, TextureHandle visibility)
            {
                using IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass(SHADE_PASS_NAME, out ShadeData data);
                data.VisibilityTest = visibility.IsValid() ? 1 : 0;
                data.VisibilityParams = new Vector4((float)native.width / width, (float)native.height / height,
                    native.width - 1, native.height - 1);
                if (visibility.IsValid())
                {
                    // Bound as the global the depth pass set after it wrote the keys.
                    builder.UseTexture(visibility);
                }

                data.Renderers = graph.CreateRendererList(parameters);
                data.ScaledParams = new Vector4(width, height, 1 + 1f / width, 1 + 1f / height);
                data.NativeParams = new Vector4(native.width, native.height, 1 + 1f / native.width, 1 + 1f / native.height);
                data.AlphaToMask = native.msaaSamples > 1 ? 1 : 0;
                data.BufferAlphaToMask = _samples > 1 ? 1 : 0;
                data.SceneDepth = sceneDepth ? 1 : 0;
                builder.UseRendererList(data.Renderers);
                builder.SetRenderAttachment(color, 0);
                builder.SetRenderAttachmentDepth(depth);
                builder.UseAllGlobalTextures(true);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (ShadeData pass, RasterGraphContext context) =>
                {
                    RasterCommandBuffer cmd = context.cmd;
                    cmd.ClearRenderTarget(true, true, Color.clear);
                    cmd.SetGlobalFloat(AlphaToMaskAvailable, pass.BufferAlphaToMask);
                    cmd.SetGlobalVector(ScaledScreenParams, pass.ScaledParams);
                    cmd.SetGlobalFloat(NativeScreenHeight, pass.NativeParams.y);
                    cmd.SetGlobalFloat(SceneDepthTest, pass.SceneDepth);
                    cmd.SetGlobalFloat(VisibilityTest, pass.VisibilityTest);
                    cmd.SetGlobalVector(VisibilityParams, pass.VisibilityParams);
                    cmd.DrawRendererList(pass.Renderers);
                    cmd.SetGlobalFloat(VisibilityTest, 0);
                    cmd.SetGlobalFloat(SceneDepthTest, 0);
                    cmd.SetGlobalVector(ScaledScreenParams, pass.NativeParams);
                    cmd.SetGlobalFloat(AlphaToMaskAvailable, pass.AlphaToMask);
                });
            }

            private void AddCompositePass(RenderGraph graph, UniversalResourceData resources, int width, int height,
                TextureHandle color, TextureHandle depth, bool primed, bool targetMsaa)
            {
                using IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass(COMPOSITE_PASS_NAME, out CompositeData data);
                data.Color = color;
                data.Depth = depth;
                data.Size = new Vector4(width, height, 0, 0);
                data.Sharpness = _sharpness;
                data.Material = _composite;
                data.ShaderPass = primed ? PRIMED_COMPOSITE_SHADER_PASS : COMPOSITE_SHADER_PASS;
                data.TargetMsaa = targetMsaa;
                data.StencilRef = primed ? _stencilBit : 0;
                builder.UseTexture(color);
                builder.UseTexture(depth);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                if (primed)
                {
                    // The primed attachment already holds the final depth; only its stencil mask is read.
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                    builder.UseTexture(resources.cameraDepthTexture);
                }
                else
                {
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture);
                }

                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (CompositeData pass, RasterGraphContext context) =>
                {
                    pass.Material.SetTexture(ImpostorColor, pass.Color);
                    pass.Material.SetTexture(ImpostorDepth, pass.Depth);
                    pass.Material.SetVector(ImpostorSize, pass.Size);
                    pass.Material.SetFloat(ImpostorSharpness, pass.Sharpness);
                    pass.Material.SetFloat(ImpostorShaderProperties.StencilRef, pass.StencilRef);
                    // An MSAA camera target turns coverage into samples. A single-sample target would only dither
                    // alpha-to-coverage, so this pass draws its fully covered pixels and SilhouettePass blends the rest.
                    pass.Material.SetFloat(CompositeAlphaToMask, pass.TargetMsaa ? 1 : 0);
                    pass.Material.SetFloat(CompositeFullOnly, pass.TargetMsaa ? 0 : 1);
                    Blitter.BlitTexture(context.cmd, new Vector4(1, 1, 0, 0), pass.Material, pass.ShaderPass);
                });
            }

            /// <summary>The largest supported count not above <paramref name="samples"/>.</summary>
            private static int SupportedSamples(int samples)
            {
                samples = Mathf.ClosestPowerOfTwo(Mathf.Clamp(samples, 1, 8));
                var probe = new RenderTextureDescriptor(16, 16, RenderTextureFormat.ARGB32, 32) { msaaSamples = samples };
                int supported = SystemInfo.GetRenderTextureSupportedMSAASampleCount(probe);
                return Mathf.Min(samples, Mathf.Max(1, supported));
            }

            private sealed class ShadeData
            {
                public RendererListHandle Renderers;
                public Vector4 ScaledParams;
                public Vector4 NativeParams;
                public float AlphaToMask;
                public float BufferAlphaToMask;
                public float SceneDepth;
                public float VisibilityTest;
                public Vector4 VisibilityParams;
            }

            private sealed class CompositeData
            {
                public TextureHandle Color;
                public TextureHandle Depth;
                public Vector4 Size;
                public float Sharpness;
                public Material Material;
                public int ShaderPass;
                public float StencilRef;
                public bool TargetMsaa;
            }
        }

        /// <summary>This camera's offscreen buffer, when its silhouette pixels still need compositing.</summary>
        private sealed class OffscreenFrameData : ContextItem
        {
            public bool Pending;
            public TextureHandle Color;
            public TextureHandle Depth;
            public Vector4 Size;

            public override void Reset()
            {
                Pending = false;
                Color = TextureHandle.nullHandle;
                Depth = TextureHandle.nullHandle;
                Size = Vector4.zero;
            }
        }

        /// <summary>
        /// Blends the partly covered pixels of the offscreen buffer over a single-sample camera target after the skybox.
        /// Composited with the opaques, their depth kept the skybox out, so what the trees left uncovered showed the
        /// camera's clear colour. Fully covered pixels stay with the opaques, where After Opaque ambient occlusion reaches
        /// them.
        /// </summary>
        [NoAutoStaticsCleanup]
        private sealed class SilhouettePass : ScriptableRenderPass
        {
            private const string PASS_NAME = "Impostors Offscreen Silhouettes";
            private const int SHADER_PASS = 3;

            private static readonly int ImpostorColor = Shader.PropertyToID("_ImpostorColor");
            private static readonly int ImpostorDepth = Shader.PropertyToID("_ImpostorDepth");
            private static readonly int ImpostorSize = Shader.PropertyToID("_ImpostorSize");

            private Material _composite;

            public void Setup(Material composite)
            {
                _composite = composite;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                if (!frameData.Contains<OffscreenFrameData>())
                {
                    return;
                }

                OffscreenFrameData shared = frameData.Get<OffscreenFrameData>();
                if (!shared.Pending)
                {
                    return;
                }

                var resources = frameData.Get<UniversalResourceData>();
                using IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass(PASS_NAME, out PassData data);
                data.Color = shared.Color;
                data.Depth = shared.Depth;
                data.Size = shared.Size;
                data.Material = _composite;
                shared.Reset();
                builder.UseTexture(data.Color);
                builder.UseTexture(data.Depth);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                {
                    // Same buffer and settings as the composite with the opaques; the material keeps its sharpness and
                    // sample count keyword.
                    pass.Material.SetTexture(ImpostorColor, pass.Color);
                    pass.Material.SetTexture(ImpostorDepth, pass.Depth);
                    pass.Material.SetVector(ImpostorSize, pass.Size);
                    Blitter.BlitTexture(context.cmd, new Vector4(1, 1, 0, 0), pass.Material, SHADER_PASS);
                });
            }

            private sealed class PassData
            {
                public TextureHandle Color;
                public TextureHandle Depth;
                public Vector4 Size;
                public Material Material;
            }
        }
    }
}
