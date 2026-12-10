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
        private const string INSTANCE_STATE_KEYWORD = "_IMPOSTOR_INSTANCE_STATE";
        private static GlobalKeyword _instanceStateKeyword;
        private static bool _instanceStateKeywordCreated;

        private static GlobalKeyword InstanceStateKeyword
        {
            get
            {
                if (!_instanceStateKeywordCreated)
                {
                    _instanceStateKeyword = GlobalKeyword.Create(INSTANCE_STATE_KEYWORD);
                    _instanceStateKeywordCreated = true;
                }

                return _instanceStateKeyword;
            }
        }

        /// <summary>
        /// Writes the view state of every impostor this camera and its main light draw, before the shadow caster, and
        /// switches the impostor passes to read it. The scene depth reset pass switches them back after the opaque pass.
        /// </summary>
        [NoAutoStaticsCleanup]
        private sealed class InstanceStatePass : ScriptableRenderPass
        {
            private const string PASS_NAME = "Impostors Instance State";

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var camera = frameData.Get<UniversalCameraData>();
                var lights = frameData.Get<UniversalLightData>();
                Camera unityCamera = camera.camera;
                var view = new InstanceStateView
                {
                    CameraPosition = camera.worldSpaceCameraPos,
                    Orthographic = unityCamera.orthographic,
                    CameraBack = -unityCamera.transform.forward,
                    // Matches the forward passes' detail, which use the native height even when shading at a smaller scale.
                    ProjectionScale = Mathf.Abs(camera.GetProjectionMatrix()[1, 1]) * camera.cameraTargetDescriptor.height,
                    // The factor culling selects impostor tiers with, so the Medium tier's detail meets its transitions.
                    LodScale = ImpostorLodSelection.CameraFactor(unityCamera.orthographic, unityCamera.orthographicSize,
                        unityCamera.fieldOfView, QualitySettings.lodBias),
                };

                if (lights.mainLightIndex >= 0)
                {
                    VisibleLight main = lights.visibleLights[lights.mainLightIndex];
                    if (main.lightType == LightType.Directional)
                    {
                        view.HasMainLight = true;
                        view.MainLightDirection = -(Vector3)main.localToWorldMatrix.GetColumn(2);
                    }
                }

                using IUnsafeRenderGraphBuilder builder = graph.AddUnsafePass(PASS_NAME, out PassData data);
                data.View = view;
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                {
                    CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    bool written = ImpostorWorldRenderer.DispatchInstanceState(cmd, pass.View);
                    cmd.SetKeyword(InstanceStateKeyword, written);
                });
            }

            private sealed class PassData
            {
                public InstanceStateView View;
            }
        }

        /// <summary>Returns the camera passes to the per-vertex path.</summary>
        private static void DisableInstanceState(CommandBuffer cmd) => cmd.SetKeyword(InstanceStateKeyword, false);
    }
}
