using System.Collections.Generic;
using Impostors.Data;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    /// <remarks>
    /// Every impostor draws as baked strip proxies (<see cref="ImpostorStripLayout"/>): a camera-facing card cut into rows
    /// that follow the outline the impostor can draw from the current view, chosen per instance like a LOD by its height
    /// on screen. Strip rows are part of every impostor bake: a definition without them is invalid.
    /// </remarks>
    public sealed unsafe partial class ImpostorWorldRenderer
    {
        private static readonly int StripFallbackId = Shader.PropertyToID("_ImpostorStripFallback");
        private static readonly int LodBiasId = Shader.PropertyToID("_ImpostorLodBias");

        private static bool _urpPrepassDraws = true;
        // Set by the renderer feature for the camera about to cull; cleared when any camera begins rendering.
        private static bool _farThinning;
        private static bool _stripFallback;
        private static bool _pipelineHooksRegistered;

        // First LOD index of each registered impostor's proxy levels, and their count.
        private readonly List<int> _proxyLods = new();
        private readonly List<int> _proxyLevelCounts = new();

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

        /// <summary>Whether the next camera culling applies each prototype's far thinning distances.</summary>
        internal static void SetFarThinning(bool enabled) => _farThinning = enabled;

        /// <summary>
        /// Whether impostors draw in URP's own depth prepasses. The renderer feature turns them off for a camera whose
        /// impostor depth it draws itself: inside URP's prepass every impostor vertex was transformed only to be discarded.
        /// </summary>
        internal static void SetUrpPrepassDraws(bool enabled)
        {
            if (_urpPrepassDraws == enabled)
            {
                return;
            }

            _urpPrepassDraws = enabled;
            ApplyForwardPassStates();
        }

        private static void RegisterPipelineHooks()
        {
            if (_pipelineHooksRegistered)
            {
                return;
            }

            _pipelineHooksRegistered = true;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        // A camera whose renderer has no Impostors Renderer Feature must find impostors in URP's prepass again.
        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            SetUrpPrepassDraws(true);
            _farThinning = false;
            // The per-vertex path's Medium tier detail measures screen height like culling does (ImpostorDetail).
            Shader.SetGlobalFloat(LodBiasId, QualitySettings.lodBias);
        }

        /// <summary>
        /// Registers the baked strip levels, one per impostor tier (<see cref="ImpostorTier"/>), each drawn down to the
        /// screen height it was baked for with a mesh of the rows the bake chose for it and its tier's material. Tiers the
        /// impostor starts below are left out. Every level reads instance state, and the first one fades with the last
        /// mesh LOD.
        /// </summary>
        private void RegisterImpostorLevel(ImpostorDefinition definition, ImpostorLodData profile, int prototype,
            BatchID batch, List<RenderLod> lods)
        {
            bool impostorFades = profile is { MeshLevels: { Length: > 0 } } && profile.MeshLevels[^1].FadeWidth > 0;
            var materials = new List<Material>();
            int first = lods.Count;
            for (int level = 0; level < ImpostorStripLayout.CAMERA_LEVELS; level++)
            {
                if ((definition.StripLevels & (1 << level)) == 0)
                {
                    continue;
                }

                var tier = (ImpostorTier)level;
                Material material = CreateImpostorMaterial(definition, tier);
                Material fade = impostorFades && lods.Count == first ? CreateImpostorMaterial(definition, tier, true) : null;
                materials.Add(material);
                if (fade)
                {
                    materials.Add(fade);
                }

                AddLevel(ImpostorProxy.SharedStrips(level, definition.StripRowCounts[level]),
                    definition.StripScreenHeights[level], material, fade, tier);
            }

            TrackStateMaterials(prototype, materials.ToArray());
            _proxyLods.Add(first);
            _proxyLevelCounts.Add(lods.Count - first);
            _proxyPrototypes.Add(prototype);

            void AddLevel(Mesh mesh, float transition, Material material, Material fade, ImpostorTier tier)
            {
                int part = _registrations.Count;
                RegisterPart(mesh, material, 0, fade);
                lods.Add(new RenderLod
                {
                    Batch = batch,
                    FirstPart = part,
                    PartCount = 1,
                    TransitionScreenHeight = transition,
                    Representation = (RenderRepresentation)((int)RenderRepresentation.ImpostorHigh + (int)tier),
                }.WithGeometry(_registrations));
            }
        }
    }
}
