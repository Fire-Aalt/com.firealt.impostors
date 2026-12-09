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
        }

        /// <summary>
        /// Registers the baked strip levels, each drawn down to the screen height it was baked for with a mesh of the rows the
        /// bake chose for it. Consecutive levels with the same row count share one level and mesh: the vertex shader picks
        /// the coarser level's rows by the drawn size. Every level reads instance state, and the first one fades with the
        /// last mesh LOD.
        /// </summary>
        private void RegisterImpostorLevel(ImpostorDefinition definition, ImpostorLodData profile, int prototype,
            BatchID batch, List<RenderLod> lods)
        {
            Material material = CreateImpostorMaterial(definition);
            bool impostorFades = profile is { MeshLevels: { Length: > 0 } } && profile.MeshLevels[^1].FadeWidth > 0;
            Material fadeMaterial = impostorFades ? CreateImpostorMaterial(definition, true) : null;
            TrackStateMaterials(prototype, material, fadeMaterial);

            int first = lods.Count;
            bool firstLevel = true;
            int level = 0;
            while (level < ImpostorStripLayout.CAMERA_LEVELS)
            {
                if ((definition.StripLevels & (1 << level)) == 0)
                {
                    level++;
                    continue;
                }

                int rows = definition.StripRowCounts[level];
                int last = level;
                while (last + 1 < ImpostorStripLayout.CAMERA_LEVELS && (definition.StripLevels & (1 << (last + 1))) != 0
                    && definition.StripRowCounts[last + 1] == rows)
                {
                    last++;
                }

                AddLevel(ImpostorProxy.SharedStrips(level, rows), definition.StripScreenHeights[last],
                    firstLevel ? fadeMaterial : null);
                firstLevel = false;
                level = last + 1;
            }

            _proxyLods.Add(first);
            _proxyLevelCounts.Add(lods.Count - first);
            _proxyPrototypes.Add(prototype);

            void AddLevel(Mesh mesh, float transition, Material fade)
            {
                lods.Add(new RenderLod
                {
                    Batch = batch,
                    FirstPart = _registrations.Count,
                    PartCount = 1,
                    TransitionScreenHeight = transition,
                });
                RegisterPart(mesh, material, 0, fade);
            }
        }
    }
}
