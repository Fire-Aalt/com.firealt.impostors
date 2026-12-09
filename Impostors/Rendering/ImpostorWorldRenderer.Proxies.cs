using System;
using System.Collections.Generic;
using Impostors.Data;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    /// <remarks>
    /// Every impostor draws as one of three convex proxies, chosen per instance like a LOD by its height on screen:
    /// the configured hull, a hull one detail step lower, and a single camera-facing quad. All three enclose the captured
    /// surface and the shader clips every ray to the baked volume, so switching between them changes cost, not the image.
    /// Small impostors are bound by per-triangle work rather than shading: a 1-2 pixel tree drawn as an 84-triangle hull
    /// launches a pixel quad for nearly every triangle that touches a sample.
    /// </remarks>
    public sealed unsafe partial class ImpostorWorldRenderer
    {
        /// <summary>Screen height fraction below which impostors use the reduced hull. About 65 pixels at 1080p.</summary>
        public const float DEFAULT_REDUCED_HULL_SCREEN_HEIGHT = .06f;

        /// <summary>Screen height fraction below which impostors use the camera-facing quad. About 22 pixels at 1080p.</summary>
        public const float DEFAULT_QUAD_SCREEN_HEIGHT = .02f;

        /// <summary>Hull proxy levels registered per impostor: hull, reduced hull, quad.</summary>
        internal const int HULL_LEVEL_COUNT = 3;

        // A zero threshold disables its level. Any visible height divided by this is far above 1.
        private const float DISABLED_TRANSITION = 1e-9f;
        private const string REDUCED_PROXY_SUFFIX = RUNTIME_PROXY_SUFFIX + " reduced";
        private const string QUAD_PROXY_SUFFIX = RUNTIME_PROXY_SUFFIX + " quad";
        private static readonly int StripFallbackId = Shader.PropertyToID("_ImpostorStripFallback");

        private static ImpostorHullDetail _hullDetail = ImpostorHullDetail.Medium;
        private static float _reducedHullScreenHeight = DEFAULT_REDUCED_HULL_SCREEN_HEIGHT;
        private static float _quadScreenHeight = DEFAULT_QUAD_SCREEN_HEIGHT;
        private static bool _urpPrepassDraws = true;
        // Set by the renderer feature for the camera about to cull; cleared when any camera begins rendering.
        private static bool _farThinning;
        private static bool _stripProxies = true;
        private static bool _stripFallback;
        private static bool _proxiesDirty;
        private static bool _transitionsDirty;
        private static bool _pipelineHooksRegistered;

        // First LOD index of each registered impostor's proxy levels, their count, and whether they are hulls.
        private readonly List<int> _proxyLods = new();
        private readonly List<int> _proxyLevelCounts = new();
        private readonly List<bool> _proxyHulls = new();

        /// <summary>
        /// Whether definitions with baked strip rows draw strip proxies instead of hulls. Set by the Impostors Renderer
        /// Feature. A change rebuilds live renderers before the next frame renders.
        /// </summary>
        public static bool StripProxies
        {
            get => _stripProxies;
            set
            {
                if (_stripProxies == value)
                {
                    return;
                }

                _stripProxies = value;
                _proxiesDirty |= AnyRegisteredRenderer();
            }
        }

        /// <summary>
        /// For validation: strip proxies draw their bounding quad instead of their rows. The rows enclose everything the
        /// quad shows, so both must render the same image.
        /// </summary>
        public static bool StripFallback
        {
            get => _stripFallback;
            set
            {
                _stripFallback = value;
                Shader.SetGlobalFloat(StripFallbackId, value ? 1 : 0);
            }
        }

        /// <summary>
        /// Plane count of the full-detail hull. Set by the Impostors Renderer Feature, which every renderer also reads
        /// when it is created. A change rebuilds live renderers before the next frame renders.
        /// </summary>
        public static ImpostorHullDetail HullDetail
        {
            get => _hullDetail;
            set
            {
                if (_hullDetail == value)
                {
                    return;
                }

                _hullDetail = value;
                _proxiesDirty |= AnyRegisteredRenderer();
            }
        }

        /// <summary>Screen height fraction below which impostors draw with the reduced hull. 0 disables it.</summary>
        public static float ReducedHullScreenHeight
        {
            get => _reducedHullScreenHeight;
            set => SetTransition(ref _reducedHullScreenHeight, value);
        }

        /// <summary>Screen height fraction below which impostors draw as one camera-facing quad. 0 disables it.</summary>
        public static float QuadScreenHeight
        {
            get => _quadScreenHeight;
            set => SetTransition(ref _quadScreenHeight, value);
        }

        /// <summary>
        /// Whether impostors draw in URP's own depth prepasses. The renderer feature turns them off for a camera whose
        /// impostor depth it draws itself: inside URP's prepass every impostor vertex was transformed only to be discarded.
        /// </summary>
        /// <summary>Whether the next camera culling applies each prototype's far thinning distances.</summary>
        internal static void SetFarThinning(bool enabled) => _farThinning = enabled;

        internal static void SetUrpPrepassDraws(bool enabled)
        {
            if (_urpPrepassDraws == enabled)
            {
                return;
            }

            _urpPrepassDraws = enabled;
            ApplyForwardPassStates();
        }

        private static void SetTransition(ref float field, float value)
        {
            value = float.IsFinite(value) ? Mathf.Clamp01(value) : 0;
            if (field == value)
            {
                return;
            }

            field = value;
            _transitionsDirty |= AnyRegisteredRenderer();
        }

        private static bool AnyRegisteredRenderer()
        {
            foreach (ImpostorWorldRenderer renderer in LiveRenderers)
            {
                if (!renderer._disposed && renderer._proxyLods.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static float Transition(float screenHeight) => Mathf.Max(screenHeight, DISABLED_TRANSITION);

        private static void RegisterPipelineHooks()
        {
            if (_pipelineHooksRegistered)
            {
                return;
            }

            _pipelineHooksRegistered = true;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        /// <summary>Applies setting changes before any view of the frame is culled, so no pending draw reads a changed proxy.</summary>
        private static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (_proxiesDirty)
            {
                _proxiesDirty = false;
                _transitionsDirty = false;
                foreach (ImpostorWorldRenderer renderer in new List<ImpostorWorldRenderer>(LiveRenderers))
                {
                    if (renderer._disposed || renderer._proxyLods.Count == 0)
                    {
                        continue;
                    }

                    try
                    {
                        renderer.RefreshPrototypeBindings();
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                    }
                }
            }
            else if (_transitionsDirty)
            {
                _transitionsDirty = false;
                foreach (ImpostorWorldRenderer renderer in LiveRenderers)
                {
                    renderer.ApplyProxyTransitions();
                }
            }
        }

        // A camera whose renderer has no Impostors Renderer Feature must find impostors in URP's prepass again.
        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            SetUrpPrepassDraws(true);
            _farThinning = false;
        }

        private void ApplyProxyTransitions()
        {
            if (_disposed || !_lods.IsCreated || _proxyLods.Count == 0)
            {
                return;
            }

            CompleteOutstandingViews();
            for (int i = 0; i < _proxyLods.Count; i++)
            {
                if (!_proxyHulls[i])
                {
                    continue;
                }

                int first = _proxyLods[i];
                RenderLod hull = _lods[first];
                hull.TransitionScreenHeight = Transition(_reducedHullScreenHeight);
                _lods[first] = hull;
                RenderLod reduced = _lods[first + 1];
                reduced.TransitionScreenHeight = Transition(_quadScreenHeight);
                _lods[first + 1] = reduced;
            }
        }

        private void RegisterImpostorLevel(ImpostorDefinition definition, ImpostorLodData profile, int prototype,
            BatchID batch, List<RenderLod> lods)
        {
            if (_stripProxies && definition.HasStrips)
            {
                RegisterStripLevels(definition, profile, prototype, batch, lods);
                return;
            }

            // Full hulls cover many pixels each, where reading instance state per pixel costs more than the vertex outputs it
            // saves. Smaller proxies cover few pixels with many vertices each, and read it per pixel. Only full hulls fade.
            Material hullMaterial = CreateImpostorMaterial(definition, vertexView: true);
            Material smallMaterial = CreateImpostorMaterial(definition);
            bool impostorFades = profile is { MeshLevels: { Length: > 0 } } && profile.MeshLevels[^1].FadeWidth > 0;
            Material fadeMaterial = impostorFades ? CreateImpostorMaterial(definition, true, true) : null;
            TrackStateMaterials(prototype, hullMaterial, smallMaterial, fadeMaterial);

            Mesh hull = ImpostorProxy.BuildPrototypeHull(definition, _hullDetail);
            Mesh reduced = _hullDetail == ImpostorHullDetail.Low
                ? ImpostorProxy.BuildBox(hull)
                : ImpostorProxy.BuildPrototypeHull(definition, _hullDetail - 1);

            // A mesh LOD crossfades into the first level, so fading trees always meet the full hull.
            _proxyLods.Add(lods.Count);
            _proxyLevelCounts.Add(HULL_LEVEL_COUNT);
            _proxyHulls.Add(true);
            _proxyPrototypes.Add(prototype);
            AddProxyLevel(hull, definition.name + RUNTIME_PROXY_SUFFIX, Transition(_reducedHullScreenHeight), hullMaterial,
                fadeMaterial);
            AddProxyLevel(reduced, definition.name + REDUCED_PROXY_SUFFIX, Transition(_quadScreenHeight), smallMaterial, null);
            AddProxyLevel(ImpostorProxy.BuildQuad(), definition.name + QUAD_PROXY_SUFFIX, 0, smallMaterial, null);

            void AddProxyLevel(Mesh proxy, string proxyName, float transition, Material material, Material fade)
            {
                proxy.name = proxyName;
                proxy.hideFlags = HideFlags.HideAndDontSave;
                _meshes.Add(proxy);
                lods.Add(new RenderLod
                {
                    Batch = batch,
                    FirstPart = _registrations.Count,
                    PartCount = 1,
                    TransitionScreenHeight = transition,
                });
                RegisterPart(proxy, material, 0, fade);
            }
        }

        /// <summary>
        /// Registers the baked strip levels (<see cref="ImpostorStripLayout"/>): 16, 8, 4 and 1 rows, each drawn down to the
        /// screen height it was baked for. Every level reads instance state, and the first one fades with the last mesh LOD.
        /// </summary>
        private void RegisterStripLevels(ImpostorDefinition definition, ImpostorLodData profile, int prototype,
            BatchID batch, List<RenderLod> lods)
        {
            Material material = CreateImpostorMaterial(definition, stripProxy: true);
            bool impostorFades = profile is { MeshLevels: { Length: > 0 } } && profile.MeshLevels[^1].FadeWidth > 0;
            Material fadeMaterial = impostorFades ? CreateImpostorMaterial(definition, true, stripProxy: true) : null;

            TrackStateMaterials(prototype, material, material, fadeMaterial);

            int first = lods.Count;
            bool firstLevel = true;
            for (int level = 0; level < ImpostorStripLayout.CAMERA_LEVELS; level++)
            {
                if ((definition.StripLevels & (1 << level)) == 0)
                {
                    continue;
                }

                Mesh strips = ImpostorProxy.SharedStrips(level);
                lods.Add(new RenderLod
                {
                    Batch = batch,
                    FirstPart = _registrations.Count,
                    PartCount = 1,
                    TransitionScreenHeight = definition.StripScreenHeights[level],
                });
                RegisterPart(strips, material, 0, firstLevel ? fadeMaterial : null);
                firstLevel = false;
            }

            _proxyLods.Add(first);
            _proxyLevelCounts.Add(lods.Count - first);
            _proxyHulls.Add(false);
            _proxyPrototypes.Add(prototype);
        }
    }
}
