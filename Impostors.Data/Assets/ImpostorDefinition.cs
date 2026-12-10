using UnityEngine;

namespace Impostors.Data
{
    public sealed class ImpostorDefinition : ScriptableObject
    {
        // 4: the baked volume is stored as slabs (Bounds, DiagonalMin, DiagonalMax) instead of a 14-DOP mesh.
        public const int VERSION = 4;

        public int BakeVersion = VERSION;
        public int Frames = 12;
        public int Resolution = 512;
        public int Border = 8;
        public string ContentHash;
        public Vector3 Center;
        public float Radius;
        /// <summary>Axis slabs of the baked volume: the box that strip cards and the bounding quad are placed on.</summary>
        public Bounds Bounds;

        /// <summary>
        /// Diagonal slabs of the baked volume, along the axes of ImpostorProxy.Diagonals. With <see cref="Bounds"/> they
        /// form the 14-DOP that the strip bake clips view rays to.
        /// </summary>
        public Vector4 DiagonalMin;
        public Vector4 DiagonalMax;

        public Vector2 CrownHeights;
        public Texture2DArray BaseColor;
        public Texture2DArray Surface;
        public Texture2DArray Depth;
        public Texture2DArray Reflectance;
        public Texture2DArray MaterialData;
        public Texture2DArray Emission;
        public Texture2D FrameRectangles;
        public Texture3D SelfShadowVolume;
        public ImpostorSelfShadowLayout SelfShadowLayout;
        public string SelfShadowSourceHash;
        public int DepthFilterVersion;

        /// <summary>Strip proxy rows per blend triangle (<see cref="ImpostorStripLayout"/>). Hull proxies are drawn without.</summary>
        public Texture2D StripRows;
        public int StripVersion;
        public string StripSourceHash;

        /// <summary>Camera strip levels the bake filled, one bit per entry of <see cref="ImpostorStripLayout.ROWS"/>.</summary>
        public int StripLevels;

        /// <summary>Rows of each camera strip level's mesh, chosen by the bake for the fewest expected lanes.</summary>
        public Vector3Int StripRowCounts;

        /// <summary>Lowest screen height each camera strip level was baked for.</summary>
        public Vector4 StripScreenHeights;

        /// <summary>
        /// Screen heights where the Medium and Low tiers start (<see cref="ImpostorTier"/>), copied from the Impostor
        /// component. Each camera strip level is one tier, baked for that tier's screen sizes.
        /// </summary>
        public Vector2 TierScreenHeights = new(Impostor.DEFAULT_MEDIUM_SCREEN_HEIGHT, Impostor.DEFAULT_LOW_SCREEN_HEIGHT);

        /// <summary>
        /// The Medium and Low tier materials: variants of <see cref="Material"/> that only select their tier. Created by the
        /// editor, so that builds keep the tiers' shader variants.
        /// </summary>
        public Material MediumMaterial;
        public Material LowMaterial;

        /// <summary>The material a tier draws with; the impostor material itself for High or a missing tier material.</summary>
        public Material TierMaterial(ImpostorTier tier)
        {
            Material material = tier switch
            {
                ImpostorTier.Medium => MediumMaterial,
                ImpostorTier.Low => LowMaterial,
                _ => null,
            };
            return material ? material : Material;
        }

        [SerializeReference]
        public ImpostorLodData LodData;

#if UNITY_EDITOR
        [SerializeReference]
        public ImpostorBakeData BakeData;

        [Tooltip("Original authoring prefab. Its LODGroup supplies the mesh levels, screen-height thresholds and fade widths.")]
        public GameObject SourcePrefab;
#endif

        public Material Material;

        [Range(0, 1)]
        public float Cutoff = .5f;

        [Tooltip("Game cameras leave out instances between these distances in meters: each instance disappears at its own "
            + "stable random distance in the range, so the share kept falls from all at the minimum to Far Thinning "
            + "Remaining at the maximum. Saves the cost of far trees hidden in a dense canopy. Thinned trees pop without "
            + "a fade; shadows keep every tree. A maximum of 0 turns it off. Needs Far Thinning on the Impostors renderer "
            + "feature.")]
        public Vector2 FarThinningDistances;

        [Tooltip("Share of instances kept at and beyond the far thinning maximum distance. At 0 every instance is gone past "
            + "the maximum, and culling drops whole chunks there without drawing them.")]
        [Range(0, 1)]
        public float FarThinningRemaining;

        /// <summary>Whether <see cref="FarThinningDistances"/> thins this prototype at all.</summary>
        public bool HasFarThinning => FarThinningDistances.y > 0;

        public bool HasValidSelfShadowVolume => SelfShadowVolume && SelfShadowSourceHash == ContentHash
            && SelfShadowLayout.IsValid(SelfShadowVolume, Frames);

        public bool HasStrips => StripRows && StripVersion == ImpostorStripLayout.VERSION && StripSourceHash == ContentHash
            && StripRows.width == ImpostorStripLayout.TEXELS && StripRows.height == ImpostorStripLayout.Triangles(Frames) * 2;

        /// <summary>A complete bake: every captured asset and its strip proxy rows. Invalid definitions never render.</summary>
        public bool IsValid => HasBakedCapture && HasStrips;

        /// <summary>Every captured asset of a current bake, before strip rows are baked from them.</summary>
        public bool HasBakedCapture => BakeVersion == VERSION && Bounds.size.sqrMagnitude > 0 && Material && BaseColor && Surface && HasReflectance && Depth
            && Radius > 0;

        // Reflectance may be a material constant, and adjustment data is optional.
        private bool HasReflectance => Reflectance || HasUniformReflectance;

        private bool HasUniformReflectance => Material.HasFloat(ImpostorShaderProperties.HasUniformReflectance)
            && Material.GetFloat(ImpostorShaderProperties.HasUniformReflectance) > .5f;
    }
}
