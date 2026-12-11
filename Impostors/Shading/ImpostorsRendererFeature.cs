using System.Collections.Generic;
using Impostors.Data;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;

namespace Impostors
{
    /// <summary>
    /// Draws impostors for Game and Scene View cameras: depth and the tree that owns each pixel after URP's prepass, then
    /// shading of only the pixels each tree owns.
    /// Impostors inside a LOD fade band stay in URP's opaque pass so their dither complements the mesh LOD's.
    /// </summary>
    [NoAutoStaticsCleanup]
    public sealed partial class ImpostorsRendererFeature : ScriptableRendererFeature
    {
        private const string DEPTH_SHADER_NAME = "Hidden/Impostors/Depth";
        private static readonly int ShadowStrength = Shader.PropertyToID("_ImpostorMainLightShadowStrength");

        private const int MAXIMUM_TRACKED_CAMERAS = 32;
        private static readonly Dictionary<Camera, bool> OwnedCameras = new();
        private static Camera _cullingCamera;
        private static RenderPipelineAsset _cullingPipeline;
        private static Vector3 _cullingOrigin;
        private static float _cullingDistance;

        [Tooltip("Disabled: impostors write depth only. None of the post-processing effects that need normals, such as "
            + "SSAO, are visible at the distances impostors are usually used at. Auto: impostors draw normals whenever "
            + "something requests them, such as SSAO.")]
        public ImpostorNormalsMode ImpostorNormalsMode = ImpostorNormalsMode.Disabled;

        [Tooltip("Edge length in meters of the square X/Z cells that group impostor instances into chunks. Chunks are "
            + "culled and depth sorted as a whole, so smaller cells cull and order more tightly at the cost of more chunks "
            + "and draw commands. Shared by every impostor renderer; changing it regroups all instances.")]
        [Min(ImpostorSpatialCell.MINIMUM_TILE_SIZE)]
        public float SpatialCellSize = ImpostorSpatialCell.DEFAULT_TILE_SIZE;

        [Tooltip("Lets Game cameras leave out far instances of the prototypes that set Far Thinning Distances on their "
            + "Impostor Definition. Off draws every instance.")]
        public bool FarThinning = true;

        [Tooltip("Experimental. Culls instances hidden behind the previous frames' depth of the Game camera. Saves every "
            + "camera pass for hidden trees, but a tree revealed by fast camera motion can appear one to three frames late.")]
        public bool OcclusionCulling;

        [SerializeField]
        [HideInInspector]
        [FormerlySerializedAs("_compositeShader")]
        private Shader _depthShader;

        private GlobalKeyword _noAdditionalLights;
        private Material _depthMaterial;
        private PrepassHandoffPass _handoffPass;
        private DepthPass _depthPass;
        private OwnedForwardPass _ownedForwardPass;
        private SceneDepthResetPass _resetPass;
        private ComputeShader _occlusionShader;
        private InstanceStatePass _instanceStatePass;
        private bool _featureOrderChecked;
        // Whether the camera now rendering culled its impostors for the owned passes instead of URP's.
        private bool _culledOwned;

        public override void Create()
        {
            ApplyGlobalSettings();
            _featureOrderChecked = false;
            _occlusionShader = Resources.Load<ComputeShader>("ImpostorOcclusion");
            RenderPipelineManager.beginCameraRendering -= ResetMaterialPasses;
            RenderPipelineManager.beginCameraRendering += ResetMaterialPasses;

            // Before the main light's shadow caster, which reads the light state.
            _instanceStatePass = new InstanceStatePass { renderPassEvent = RenderPassEvent.BeforeRenderingShadows };
            _noAdditionalLights = GlobalKeyword.Create(ImpostorShaderKeywords.NO_ADDITIONAL_LIGHTS);
            if (!_depthShader)
            {
                _depthShader = Shader.Find(DEPTH_SHADER_NAME);
            }

            _handoffPass = new PrepassHandoffPass { renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses };
            _depthPass = new DepthPass { renderPassEvent = RenderPassEvent.AfterRenderingPrePasses };
            // Enqueued before the reset pass, which ends the owner IDs' window at the same event.
            _ownedForwardPass = new OwnedForwardPass { renderPassEvent = RenderPassEvent.AfterRenderingOpaques };
            _resetPass = new SceneDepthResetPass { renderPassEvent = RenderPassEvent.AfterRenderingOpaques };
        }

        /// <summary>
        /// Starts every camera with impostors in URP's own passes. Cameras of renderers without this feature, or with it
        /// inactive, stay there instead of inheriting the passes of the camera rendered before them.
        /// </summary>
        private static void ResetMaterialPasses(ScriptableRenderContext context, Camera camera)
        {
            ImpostorWorldRenderer.SetOwnedForwardShading(false);
            ImpostorWorldRenderer.SetUrpPrepassDraws(true);
        }

        public override void OnCameraPreCull(ScriptableRenderer renderer, in CameraData cameraData)
        {
            _cullingCamera = cameraData.camera;
            _cullingPipeline = GraphicsSettings.currentRenderPipeline;
            _cullingOrigin = cameraData.worldSpaceCameraPos;
            _cullingDistance = cameraData.maxShadowDistance;
            // BRG draws are filtered by material pass when the camera culls, before its passes are added. Ownership is
            // only known once they are recorded, so this uses the camera's previous frame and stays in URP's own passes
            // until a frame proved the feature writes owner IDs for it.
            _culledOwned = UsesOwnerIds(cameraData) && OwnedCameras.TryGetValue(cameraData.camera, out bool previous) && previous;
            ImpostorWorldRenderer.SetUrpPrepassDraws(!_culledOwned);
            ImpostorWorldRenderer.SetOwnedForwardShading(_culledOwned);
            ImpostorWorldRenderer.SetFarThinning(FarThinning && cameraData.cameraType == CameraType.Game);
        }

        /// <summary>Records whether this feature wrote owner IDs for a camera, for the camera's next culling.</summary>
        private static void RecordOwner(Camera camera, bool owned)
        {
            if (!camera)
            {
                return;
            }

            if (OwnedCameras.Count > MAXIMUM_TRACKED_CAMERAS)
            {
                var destroyed = new List<Camera>();
                foreach (Camera key in OwnedCameras.Keys)
                {
                    if (!key)
                    {
                        destroyed.Add(key);
                    }
                }

                foreach (Camera key in destroyed)
                {
                    OwnedCameras.Remove(key);
                }
            }

            OwnedCameras[camera] = owned;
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
            bool ownerIds = UsesOwnerIds(renderingData.cameraData);
            if (!ownerIds && !mayPrime)
            {
                if (instanceState)
                {
                    renderer.EnqueuePass(_resetPass);
                }

                return;
            }

            _handoffPass.Setup(ownerIds, _culledOwned, FarThinning, ImpostorNormalsMode == ImpostorNormalsMode.Auto);
            renderer.EnqueuePass(_handoffPass);
            if (ownerIds)
            {
                WarnIfAfterAmbientOcclusion();
                if (!_depthMaterial)
                {
                    _depthMaterial = CoreUtils.CreateEngineMaterial(_depthShader);
                }

                _depthPass.Setup(_handoffPass, _depthMaterial, OcclusionCulling ? _occlusionShader : null);
                renderer.EnqueuePass(_depthPass);
                _ownedForwardPass.Setup(_handoffPass, _depthPass, _depthMaterial);
                renderer.EnqueuePass(_ownedForwardPass);
            }

            renderer.EnqueuePass(_resetPass);
        }

        /// <summary>
        /// After Opaque ambient occlusion darkens the camera color at the same event impostors are drawn,
        /// and URP orders passes of one event by feature order. Drawn after it, impostors miss the occlusion that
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
                        + $"in \"{data.name}\". With After Opaque ambient occlusion, impostors "
                        + "drawn after it are not occluded and brighten when trees finish crossfading.", data);
                }
            }
        }

        private void ApplyGlobalSettings()
        {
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
            ImpostorWorldRenderer.SetOwnedForwardShading(false);
            ImpostorWorldRenderer.SetUrpPrepassDraws(true);
            ImpostorWorldRenderer.SetFarThinning(false);
            OwnedCameras.Clear();
            ImpostorWorldRenderer.ReleaseInstanceState();
            CoreUtils.Destroy(_depthMaterial);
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

        private bool UsesOwnerIds(in CameraData cameraData)
        {
            CameraType type = cameraData.cameraType;
            return _depthShader && type is CameraType.Game or CameraType.SceneView
                && !IsDebugViewActive(cameraData.camera);
        }
    }
}
