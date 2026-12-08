using System.Collections.Generic;
using Impostors.Data;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Impostors
{
    /// <summary>
    /// Supplies impostor lighting state and optionally shades impostors into a smaller buffer,
    /// which is composited with a depth test so mesh LODs stay at native resolution.
    /// Impostors inside a LOD fade band stay native so their dither complements the mesh LOD's.
    /// </summary>
    [NoAutoStaticsCleanup]
    public sealed partial class ImpostorsRendererFeature : ScriptableRendererFeature
    {
        private const float NATIVE_SCALE = .999f;
        private const float MINIMUM_VISIBILITY_SCALE = .5f;
        private const string COMPOSITE_SHADER_NAME = "Hidden/Impostors/OffscreenComposite";
        private static readonly int ShadowStrength = Shader.PropertyToID("_ImpostorMainLightShadowStrength");

        private const int MAXIMUM_TRACKED_CAMERAS = 32;
        private static readonly Dictionary<Camera, bool> PrepassOwners = new();
        private static Camera _cullingCamera;
        private static RenderPipelineAsset _cullingPipeline;
        private static Vector3 _cullingOrigin;
        private static float _cullingDistance;

        [Tooltip("Resolution of the impostor shading buffer relative to the camera. 1 renders impostors natively in "
            + "URP's opaque pass. Impostors crossfading with a mesh LOD are always native. While URP primes depth, the buffer "
            + "is composited through a stencil mask over native impostor depth, which needs a depth attachment with stencil.")]
        [Range(.1f, 1)]
        public float RenderScale = 1;

        [Tooltip("Bit of URP's user stencil bits (0-3) that marks visible impostors for the offscreen composite while URP "
            + "primes depth. Only written when Render Scale is below 1.")]
        [Range(0, 3)]
        public int PrimedStencilBit = 3;

        [Tooltip("Contrast-adaptive sharpening applied while upscaling the impostor buffer. Has no effect at Render Scale 1.")]
        [Range(0, 1)]
        public float Sharpness = .5f;

        [Tooltip("Antialiases the impostor buffer with 4x MSAA and alpha-to-coverage. Removes stair-stepping on "
            + "silhouettes at a small GPU cost.")]
        [UnityEngine.Serialization.FormerlySerializedAs("Msaa")]
        [SerializeField, HideInInspector]
        private bool _legacyMsaa = true;

        [Tooltip("Antialiases the impostor buffer with MSAA and alpha-to-coverage. Removes stair-stepping on silhouettes. "
            + "Falls back to the highest count the device supports.")]
        public ImpostorBufferMsaa BufferMsaa = ImpostorBufferMsaa.X4;

        [SerializeField, HideInInspector]
        private bool _bufferMsaaMigrated;

        [Tooltip("Draws impostor depth after URP's prepass instead of inside it, skipping pixels hidden behind opaque "
            + "geometry. Impostors write per-pixel depth, so without this hidden impostors are fully shaded wherever the "
            + "graphics API loses conservative depth (e.g. Vulkan).")]
        public bool OccludedDepthRejection = true;

        [Tooltip("Edge length in meters of the square X/Z cells that group impostor instances into chunks. Chunks are "
            + "culled and depth sorted as a whole, so smaller cells cull and order more tightly at the cost of more chunks "
            + "and draw commands. Shared by every impostor renderer; changing it regroups all instances.")]
        [Min(ImpostorSpatialCell.MINIMUM_TILE_SIZE)]
        public float SpatialCellSize = ImpostorSpatialCell.DEFAULT_TILE_SIZE;

        [Tooltip("Splits the impostor depth pass into this many distance bands drawn near to far. Each band skips quads "
            + "hidden behind the nearer bands, at the cost of one depth copy per band. 1 draws all impostors at once.")]
        [Range(1, 8)]
        public int DepthBands = 1;

        [Tooltip("Writes a key per tree next to impostor depth, so the offscreen shade skips the trees that lost each "
            + "pixel instead of reconstructing them. Costs one 32-bit target at camera resolution. Needs Occluded Depth "
            + "Rejection, a depth-normals prepass and a Render Scale of at least 0.5.")]
        public bool VisibilityKeys = true;

        [Tooltip("Distance in meters beyond which camera passes leave out a stable random share of impostors, keeping "
            + "distance / d of them at distance d. Dense far forests overlap so deeply that most of their impostor cost "
            + "is spent on fragments that end up hidden or empty; thinning keeps the canopy closed at a fraction of the "
            + "cost. Thinned trees appear and disappear without a fade as the camera moves, so keep it where trees "
            + "are only a few pixels tall. Shadows are unaffected. 0 disables it.")]
        [Min(0)]
        public float FarThinningDistance;

        [Tooltip("Thinning starts no closer than this many times the camera's height above a tree. A ray that grazes the "
            + "canopy crosses dozens of trees, so leaving some out keeps it closed; seen from above, the canopy is only a "
            + "few trees deep and thinning would open holes. 0 thins by distance alone.")]
        [Min(0)]
        public float FarThinningHeightScale = 10;

        [Tooltip("Experimental. Culls instances hidden behind the previous frames' depth of the Game camera. Saves every "
            + "camera pass for hidden trees, but a tree revealed by fast camera motion can appear one to three frames late.")]
        public bool OcclusionCulling;

        [Tooltip("Impostors whose definition has baked strip rows draw as camera-facing strips cut to the outline of the "
            + "current view, with 16, 8, 4 and 1 rows at the screen heights they were baked for. The hull settings below apply "
            + "to definitions without strips, or to every definition when this is off. Changing it rebuilds live renderers.")]
        public bool StripProxies = true;

        [Tooltip("Plane count of the convex hull a large impostor is drawn as. Low is about 44 triangles, Medium 84 and High "
            + "300 for a conifer; each step down covers a few percent more empty pixels. Changing it rebuilds live renderers.")]
        public ImpostorHullDetail HullDetail = ImpostorHullDetail.Medium;

        [Tooltip("Impostors shorter than this fraction of the screen height draw with a hull one Hull Detail step lower, "
            + "or a 12-triangle box below Low. Small impostors are limited by triangle count, not shading. 0 disables it.")]
        [Range(0, .5f)]
        public float ReducedHullBelow = ImpostorWorldRenderer.DEFAULT_REDUCED_HULL_SCREEN_HEIGHT;

        [Tooltip("Impostors shorter than this fraction of the screen height draw as a single quad facing the camera, which "
            + "covers a few more empty pixels than a hull but costs four vertices. 0 disables it.")]
        [Range(0, .5f)]
        public float QuadBelow = ImpostorWorldRenderer.DEFAULT_QUAD_SCREEN_HEIGHT;

        [SerializeField]
        [HideInInspector]
        private Shader _compositeShader;

        private GlobalKeyword _noAdditionalLights;
        private Material _composite;
        private OffscreenPass _offscreenPass;
        private SilhouettePass _silhouettePass;
        private PrepassHandoffPass _handoffPass;
        private DepthPass _depthPass;
        private SceneDepthResetPass _resetPass;
        private ComputeShader _occlusionShader;
        private InstanceStatePass _instanceStatePass;
        private bool _featureOrderChecked;

        public override void Create()
        {
            ApplyGlobalSettings();
            _featureOrderChecked = false;
            _occlusionShader = Resources.Load<ComputeShader>("ImpostorOcclusion");
            if (!_bufferMsaaMigrated)
            {
                // Assets saved with the former on/off toggle keep its meaning.
                _bufferMsaaMigrated = true;
                BufferMsaa = _legacyMsaa ? ImpostorBufferMsaa.X4 : ImpostorBufferMsaa.Off;
            }

            // Before the main light's shadow caster, which reads the light state.
            _instanceStatePass = new InstanceStatePass { renderPassEvent = RenderPassEvent.BeforeRenderingShadows };
            _noAdditionalLights = GlobalKeyword.Create(ImpostorShaderKeywords.NO_ADDITIONAL_LIGHTS);
            if (!_compositeShader)
            {
                _compositeShader = Shader.Find(COMPOSITE_SHADER_NAME);
            }

            _handoffPass = new PrepassHandoffPass { renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses };
            _depthPass = new DepthPass { renderPassEvent = RenderPassEvent.AfterRenderingPrePasses };
            _resetPass = new SceneDepthResetPass { renderPassEvent = RenderPassEvent.AfterRenderingOpaques };
            _offscreenPass = new OffscreenPass
            {
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques,
                requiresIntermediateTexture = true,
            };
            _silhouettePass = new SilhouettePass
            {
                renderPassEvent = RenderPassEvent.AfterRenderingSkybox,
                requiresIntermediateTexture = true,
            };
        }

        public override void OnCameraPreCull(ScriptableRenderer renderer, in CameraData cameraData)
        {
            _cullingCamera = cameraData.camera;
            _cullingPipeline = GraphicsSettings.currentRenderPipeline;
            _cullingOrigin = cameraData.worldSpaceCameraPos;
            _cullingDistance = cameraData.maxShadowDistance;
            // BRG draws are filtered by material pass when the camera culls, before its passes are added. Ownership is
            // only known once they are recorded, so this uses the camera's previous frame and stays in URP's prepass
            // until a frame proved the feature draws impostor depth for it.
            bool owned = UsesOwnedDepth(cameraData) && PrepassOwners.TryGetValue(cameraData.camera, out bool previous)
                && previous;
            ImpostorWorldRenderer.SetUrpPrepassDraws(!owned);
        }

        /// <summary>Records whether this feature drew impostor depth for a camera, for the camera's next culling.</summary>
        private static void RecordPrepassOwner(Camera camera, bool owned)
        {
            if (!camera)
            {
                return;
            }

            if (PrepassOwners.Count > MAXIMUM_TRACKED_CAMERAS)
            {
                var destroyed = new List<Camera>();
                foreach (Camera key in PrepassOwners.Keys)
                {
                    if (!key)
                    {
                        destroyed.Add(key);
                    }
                }

                foreach (Camera key in destroyed)
                {
                    PrepassOwners.Remove(key);
                }
            }

            PrepassOwners[camera] = owned;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            ApplyGlobalSettings();
            bool occlusion = OcclusionCulling && _occlusionShader && SystemInfo.supportsAsyncGPUReadback;
            if (ImpostorOcclusion.Enabled && !occlusion)
            {
                ImpostorOcclusion.Invalidate();
            }

            ImpostorOcclusion.Enabled = occlusion;
            LightData lights = renderingData.lightData;
            Light main = lights.mainLightIndex >= 0 ? lights.visibleLights[lights.mainLightIndex].light : null;
            // URP enables its Forward+ loop for a sun-only camera too. Select a
            // cheaper stock-PBR variant only when that loop has no work to do.
            Shader.SetKeyword(_noAdditionalLights, lights.additionalLightsCount == 0);
            // One global per camera, shared by every tree. No material updates or extra rendering pass.
            Shader.SetGlobalFloat(ShadowStrength, main ? Mathf.Clamp01(main.shadowStrength) : 0);

            // Every camera of this renderer gets instance state: the impostor passes then skip per-vertex view selection.
            // The reset pass returns later passes and other renderers' cameras to the per-vertex path.
            bool instanceState = ImpostorWorldRenderer.SupportsInstanceState;
            if (instanceState)
            {
                renderer.EnqueuePass(_instanceStatePass);
            }

            bool mayPrime = MayPrime(renderer, renderingData.cameraData);
            bool offscreen = UsesOffscreenShading(renderingData.cameraData);
            ImpostorWorldRenderer.SetOffscreenShading(offscreen);
            bool ownDepth = UsesOwnedDepth(renderingData.cameraData);
            if (!offscreen && !ownDepth && !mayPrime)
            {
                ImpostorWorldRenderer.SetPrimedStencilBit(0);
                if (instanceState)
                {
                    renderer.EnqueuePass(_resetPass);
                }

                return;
            }

            if (!_composite && (offscreen || ownDepth))
            {
                _composite = CoreUtils.CreateEngineMaterial(_compositeShader);
            }

            int stencilBit = 1 << Mathf.Clamp(PrimedStencilBit, 0, 3);
            _handoffPass.Setup(ownDepth, mayPrime, offscreen, stencilBit, FarThinningDistance, FarThinningHeightScale);
            renderer.EnqueuePass(_handoffPass);
            if (ownDepth)
            {
                // The shade's owner test reads a 2x2 texel footprint, which covers a buffer pixel down to half resolution.
                _depthPass.Setup(_handoffPass, _composite, DepthBands, OcclusionCulling ? _occlusionShader : null,
                    VisibilityKeys && offscreen && RenderScale >= MINIMUM_VISIBILITY_SCALE);
                renderer.EnqueuePass(_depthPass);
            }

            if (offscreen)
            {
                WarnIfAfterAmbientOcclusion();
                _offscreenPass.Setup(_handoffPass, RenderScale, Sharpness, (int)BufferMsaa, _composite, stencilBit);
                renderer.EnqueuePass(_offscreenPass);
                _silhouettePass.Setup(_composite);
                renderer.EnqueuePass(_silhouettePass);
            }

            renderer.EnqueuePass(_resetPass);
        }

        /// <summary>
        /// After Opaque ambient occlusion darkens the camera color at the same event the offscreen buffer is composited,
        /// and URP orders passes of one event by feature order. Composited after it, impostors miss the occlusion that
        /// their crossfading mesh LODs and native impostors receive, so trees brighten as they finish crossfading.
        /// </summary>
        private void WarnIfAfterAmbientOcclusion()
        {
            if (_featureOrderChecked || GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline)
            {
                return;
            }

            _featureOrderChecked = true;
            foreach (ScriptableRendererData data in pipeline.rendererDataList)
            {
                int own = data ? data.rendererFeatures.IndexOf(this) : -1;
                int ambientOcclusion = own > 0
                    ? data.rendererFeatures.FindIndex(feature => feature is ScreenSpaceAmbientOcclusion { isActive: true })
                    : -1;
                if (ambientOcclusion >= 0 && ambientOcclusion < own)
                {
                    Debug.LogWarning($"Impostors: move \"{name}\" above \"{data.rendererFeatures[ambientOcclusion].name}\" "
                        + $"in \"{data.name}\". With After Opaque ambient occlusion and Render Scale below 1, impostors "
                        + "composited after it are not occluded and brighten when trees finish crossfading.", data);
                }
            }
        }

        private void ApplyGlobalSettings()
        {
            ImpostorWorldRenderer.StripProxies = StripProxies;
            ImpostorWorldRenderer.HullDetail = HullDetail;
            ImpostorWorldRenderer.ReducedHullScreenHeight = ReducedHullBelow;
            ImpostorWorldRenderer.QuadScreenHeight = QuadBelow;
            ImpostorSpatialCell.TileSize = Mathf.Max(ImpostorSpatialCell.MINIMUM_TILE_SIZE, SpatialCellSize);
        }

        /// <summary>Applies the settings of the active pipeline's first active Impostors Renderer Feature, if any.</summary>
        internal static void ApplyActivePipelineSettings()
        {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline)
            {
                return;
            }

            foreach (ScriptableRendererData data in pipeline.rendererDataList)
            {
                if (!data)
                {
                    continue;
                }

                foreach (ScriptableRendererFeature feature in data.rendererFeatures)
                {
                    if (feature is ImpostorsRendererFeature { isActive: true } impostors)
                    {
                        impostors.ApplyGlobalSettings();
                        return;
                    }
                }
            }
        }

        /// <summary>Returns the shadow distance of the camera now being culled, or the pipeline's when it is unknown.</summary>
        internal static float ShadowCullingDistance(Vector3 origin)
        {
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            if (_cullingCamera && _cullingPipeline == pipeline && _cullingOrigin == origin)
            {
                return Mathf.Max(0, _cullingDistance);
            }

            // Also bound casting when this renderer has no package feature. The feature
            // supplies URP's exact per-camera limit, including the far clip and overrides.
            return pipeline is UniversalRenderPipelineAsset urp ? Mathf.Max(0, urp.shadowDistance) : float.PositiveInfinity;
        }

        protected override void Dispose(bool disposing)
        {
            ImpostorWorldRenderer.SetOffscreenShading(false);
            ImpostorWorldRenderer.SetPrimedStencilBit(0);
            ImpostorWorldRenderer.SetUrpPrepassDraws(true);
            PrepassOwners.Clear();
            ImpostorWorldRenderer.ReleaseInstanceState();
            CoreUtils.Destroy(_composite);
        }

        // URP applies Rendering Debugger overrides (overdraw, material and lighting views) only in its own passes,
        // so impostors must stay in the native path while one is active. Scene View draw modes work the same way.
        private static bool IsDebugViewActive(Camera camera)
        {
#if UNITY_ENABLE_CHECKS || UNITY_EDITOR
            if (UniversalRenderPipelineDebugDisplaySettings.Instance.AreAnySettingsActive)
            {
                return true;
            }
#endif
#if UNITY_EDITOR
            if (camera.cameraType != CameraType.SceneView)
            {
                return false;
            }

            foreach (UnityEditor.SceneView view in UnityEditor.SceneView.sceneViews)
            {
                if (view.camera == camera)
                {
                    return view.cameraMode.drawMode != UnityEditor.DrawCameraMode.Textured;
                }
            }
#endif
            return false;
        }

        private bool UsesOwnedDepth(in CameraData cameraData)
        {
            CameraType type = cameraData.cameraType;
            return OccludedDepthRejection && _compositeShader && type is CameraType.Game or CameraType.SceneView
                && !IsDebugViewActive(cameraData.camera);
        }

        private bool UsesOffscreenShading(in CameraData cameraData)
        {
            CameraType type = cameraData.cameraType;
            return RenderScale < NATIVE_SCALE && _compositeShader && type is CameraType.Game or CameraType.SceneView
                && !IsDebugViewActive(cameraData.camera);
        }
    }
}
