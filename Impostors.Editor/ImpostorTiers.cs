using System;
using System.Collections.Generic;
using System.Linq;
using Impostors.Data;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Impostors.Editor
{
    /// <summary>
    /// Keeps a definition's impostor tiers (<see cref="ImpostorTier"/>) in line with its Impostor component: the tier
    /// transitions, the strip rows baked for them and the Medium and Low tier materials. Tier materials are Material
    /// Variants of the impostor material that only override the tier, so every setting of the impostor material carries
    /// over and its tier keyword compiles out the work the tier never does. Builds keep a shader variant only when a
    /// built material uses it, which is why the tiers are saved materials rather than runtime copies.
    /// </summary>
    public static class ImpostorTiers
    {
        private const string MENU = "Tools/Impostors/Update Impostor Tiers";
        private static readonly string[] Suffixes = { "", " Medium", " Low" };

        /// <summary>Whether the definition's strips, transitions or tier materials no longer match the component.</summary>
        public static bool NeedsUpdate(Impostor impostor)
        {
            ImpostorDefinition definition = impostor ? impostor.Definition : null;
            if (!definition || !definition.HasBakedCapture)
            {
                return false;
            }

            return definition.TierScreenHeights != Heights(impostor) || !definition.HasStrips
                || !HasMaterials(definition);
        }

        /// <summary>The component's transitions, Low never above Medium.</summary>
        public static Vector2 Heights(Impostor impostor)
        {
            float medium = Mathf.Clamp01(impostor.MediumScreenHeight);
            return new Vector2(medium, Mathf.Clamp(impostor.LowScreenHeight, 0, medium));
        }

        /// <summary>
        /// Copies the component's transitions into its definition, rebakes the strip rows for them when they changed or are
        /// outdated (a compute pass, no capture), and creates or refreshes the tier materials.
        /// </summary>
        public static void Apply(Impostor impostor)
        {
            ImpostorDefinition definition = impostor ? impostor.Definition : null;
            if (!definition || !definition.HasBakedCapture)
            {
                return;
            }

            Vector2 heights = Heights(impostor);
            if (definition.TierScreenHeights != heights || !definition.HasStrips)
            {
                definition.TierScreenHeights = heights;
                EditorUtility.SetDirty(definition);
                ImpostorStripBaker.Bake(definition);
            }

            EnsureMaterials(definition);
            AssetDatabase.SaveAssetIfDirty(definition);
            ImpostorWorldRenderer.RefreshPrototypes(definition, definition);
        }

        public static bool HasMaterials(ImpostorDefinition definition)
        {
            return IsTierMaterial(definition, definition.MediumMaterial, ImpostorTier.Medium)
                && IsTierMaterial(definition, definition.LowMaterial, ImpostorTier.Low);
        }

        /// <summary>Creates missing tier materials inside the definition's asset and syncs their keywords.</summary>
        public static void EnsureMaterials(ImpostorDefinition definition)
        {
            if (!definition || !definition.Material || !EditorUtility.IsPersistent(definition))
            {
                return;
            }

            definition.MediumMaterial = Ensure(definition, definition.MediumMaterial, ImpostorTier.Medium);
            definition.LowMaterial = Ensure(definition, definition.LowMaterial, ImpostorTier.Low);
            EditorUtility.SetDirty(definition);
        }

        /// <summary>
        /// Refreshes the tier materials of the definition whose impostor material is <paramref name="material"/>. A
        /// variant's keywords stop following its parent once it sets its own, so they are copied after every change.
        /// </summary>
        public static void SyncFrom(Material material)
        {
            if (!material || !EditorUtility.IsPersistent(material))
            {
                return;
            }

            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(material)))
            {
                if (asset is ImpostorDefinition definition && definition.Material == material)
                {
                    Sync(definition, definition.MediumMaterial, ImpostorTier.Medium);
                    Sync(definition, definition.LowMaterial, ImpostorTier.Low);
                }
            }
        }

        /// <summary>Updates the tiers of every baked impostor prefab in the project. Strip rebakes need a GPU.</summary>
        [MenuItem(MENU)]
        public static void UpdateAll()
        {
            int updated = 0;
            foreach (Impostor impostor in AllImpostors())
            {
                if (!NeedsUpdate(impostor))
                {
                    continue;
                }

                try
                {
                    Apply(impostor);
                    updated++;
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception, impostor);
                }
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"Impostor tiers: updated {updated} prefab(s).");
        }

        /// <summary>The Impostor component of every prefab that holds an impostor definition.</summary>
        public static IEnumerable<Impostor> AllImpostors()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(ImpostorDefinition)))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var root = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
                Impostor impostor = root ? root.GetComponent<Impostor>() : null;
                if (impostor && impostor.Definition)
                {
                    yield return impostor;
                }
            }
        }

        private static Material Ensure(ImpostorDefinition definition, Material current, ImpostorTier tier)
        {
            Material material = current;
            if (!IsTierMaterial(definition, material, tier))
            {
                // A rebake replaces the impostor material and clears the fields; reuse a tier material it left behind.
                string name = definition.Material.name + Suffixes[(int)tier];
                material = AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(definition)).OfType<Material>()
                    .FirstOrDefault(candidate => candidate != definition.Material && candidate.name == name);
                if (!material)
                {
                    material = new Material(definition.Material) { name = name };
                    AssetDatabase.AddObjectToAsset(material, definition);
                }
            }

            Sync(definition, material, tier);
            return material;
        }

        private static void Sync(ImpostorDefinition definition, Material material, ImpostorTier tier)
        {
            if (!material || !definition.Material)
            {
                return;
            }

            if (material.parent != definition.Material)
            {
                material.parent = definition.Material;
            }

            if (material.shader != definition.Material.shader)
            {
                material.shader = definition.Material.shader;
            }

            material.name = definition.Material.name + Suffixes[(int)tier];
            material.enableInstancing = true;
            material.SetFloat(ImpostorShaderProperties.Tier, (float)tier);
            material.shaderKeywords = definition.Material.shaderKeywords;
            ImpostorMaterialControls.ApplyKeywords(material);
            EditorUtility.SetDirty(material);
        }

        private static bool IsTierMaterial(ImpostorDefinition definition, Material material, ImpostorTier tier)
        {
            return material && definition.Material && material.parent == definition.Material
                && AssetDatabase.GetAssetPath(material) == AssetDatabase.GetAssetPath(definition)
                && ImpostorMaterialControls.TierOf(material) == tier;
        }

        /// <summary>
        /// Counts the vertices of mesh LOD parts baked before parts stored them. Players can't read the index data of
        /// meshes without Read/Write, so the profiler counters need the count from the Editor.
        /// </summary>
        public static void CountPartVertices(ImpostorDefinition definition)
        {
            ImpostorMeshLod[] levels = definition.LodData?.MeshLevels;
            if (levels == null)
            {
                return;
            }

            bool changed = false;
            foreach (ImpostorMeshLod level in levels)
            {
                for (int i = 0; i < (level.Parts?.Length ?? 0); i++)
                {
                    ImpostorLodPart part = level.Parts[i];
                    if (part.VertexCount > 0 || !part.Mesh)
                    {
                        continue;
                    }

                    part.VertexCount = (int)ImpostorMeshCounts.Vertices(part.Mesh, part.SubmeshIndex);
                    level.Parts[i] = part;
                    changed = true;
                }
            }

            if (changed)
            {
                EditorUtility.SetDirty(definition);
            }
        }

        /// <summary>
        /// Builds keep only the shader variants their materials use, so every impostor needs its tier materials, with
        /// keywords that match its impostor material. Strip rows need a GPU to rebake and are only reported here.
        /// </summary>
        private sealed class BuildCheck : IPreprocessBuildWithReport
        {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report)
            {
                foreach (Impostor impostor in AllImpostors())
                {
                    ImpostorDefinition definition = impostor.Definition;
                    if (!definition.HasBakedCapture)
                    {
                        continue;
                    }

                    EnsureMaterials(definition);
                    CountPartVertices(definition);
                    AssetDatabase.SaveAssetIfDirty(definition);
                    if (definition.TierScreenHeights != Heights(impostor) || !definition.HasStrips)
                    {
                        Debug.LogWarning($"{impostor.name}: impostor tiers are outdated and it will not render. Run {MENU}.",
                            impostor);
                    }
                }
            }
        }
    }
}
