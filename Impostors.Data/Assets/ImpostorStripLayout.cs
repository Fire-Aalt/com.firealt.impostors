namespace Impostors.Data
{
    /// <remarks>
    /// Strip proxies: a camera-facing card cut into rows that follow the outline the impostor can draw from the current
    /// blend triangle of the view grid. <see cref="ImpostorDefinition.StripRows"/> holds one texel per row: left and right
    /// edge, bottom and top, in units of the capture radius around the capture center, on the FrameBasis axes of the view
    /// direction. A row whose left edge lies right of its right edge is empty. Each texture row is one blend triangle,
    /// indexed (cell y * (frames - 1) + cell x) * 2 + upper; a second block of the same size follows for views from below
    /// the horizon, which select the grid's boundary triangles.
    ///
    /// Camera levels have up to 8, 4 and 1 rows; the bake picks each level's row count per definition
    /// (<see cref="ImpostorDefinition.StripRowCounts"/>), and the level's mesh has exactly that many; each is baked for the screen sizes and camera distances it is drawn at.
    /// Shadow casters read the 4 and 1 row shadow sets, baked for parallel rays at any shadow map resolution.
    ///
    /// Camera levels enclose everything passes on MSAA targets can draw, which keep sharpened coverage down to half way
    /// from the cutoff to 0 (ImpostorSharpenCoverage); every camera pass reads them, since rows baked at the cutoff left
    /// see-through gaps in the alpha-to-mask depth pass. Shadow sets are baked at the cutoff, which single-sample shadow
    /// maps clip at.
    /// </remarks>
    public static class ImpostorStripLayout
    {
        public const int VERSION = 5;
        public const int CAMERA_LEVELS = 3;
        public const int TEXELS = 18;
        public const int SHADOW_FOUR = 13;
        public const int SHADOW_ONE = 17;

        /// <summary>Strip proxy vertices carry this object-space z plus their row texel, and their corner in x and y.</summary>
        public const float MARKER = 131072;

        /// <summary>Shadow row texel plus one, times this, is added to the marker; 0 drops the row from shadow casters.</summary>
        public const int SHADOW_STRIDE = 64;

        /// <summary>Most rows each camera level can have; its texels in a texture row.</summary>
        public static readonly int[] ROWS = { 8, 4, 1 };
        public static readonly int[] OFFSETS = { 0, 8, 12 };

        /// <summary>
        /// Lowest screen height each camera level is drawn at, as a share of the screen. Each row added costs the 2x2 quads
        /// along its edges again, so the best row count grows with the square root of the projected size: with the pines'
        /// rows, one row launches the fewest pixel-shader lanes up to about 12 pixels of capture diameter, four rows up to
        /// about 48 and eight above (Documentation/ImpostorsHistory/StripProxyResearch.md). At 720p to 1440p these heights
        /// land close to those sizes. Eight rows are the most any impostor draws, however near.
        /// </summary>
        public static readonly float[] SCREEN_HEIGHTS = { .05f, .012f, 0 };

        public static int Triangles(int frames) => (frames - 1) * (frames - 1) * 2;
    }
}
