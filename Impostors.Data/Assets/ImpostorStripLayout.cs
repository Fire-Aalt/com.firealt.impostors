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
    /// Camera levels have 16, 8, 4 and 1 rows; each is baked for the screen sizes and camera distances it is drawn at.
    /// Shadow casters read the 4 and 1 row shadow sets, baked for parallel rays at any shadow map resolution.
    ///
    /// The camera levels come twice. The first set encloses everything colour passes on MSAA targets can draw, which keep
    /// sharpened coverage down to half way from the cutoff to 0 (ImpostorSharpenCoverage). Passes that clip at the cutoff
    /// (depth, depth normals, single-sample colour) read the tighter set <see cref="CLIP_OFFSET"/> texels further right;
    /// shadow sets are baked at the cutoff too.
    /// </remarks>
    public static class ImpostorStripLayout
    {
        public const int VERSION = 2;
        public const int CAMERA_LEVELS = 4;
        public const int TEXELS = 63;
        public const int SHADOW_FOUR = 29;
        public const int SHADOW_ONE = 33;

        /// <summary>The camera levels baked at the cutoff start this many texels right of their sharpened set.</summary>
        public const int CLIP_OFFSET = 34;

        /// <summary>Strip proxy vertices carry this object-space z plus their row texel, and their corner in x and y.</summary>
        public const float MARKER = 131072;

        /// <summary>Shadow row texel plus one, times this, is added to the marker; 0 drops the row from shadow casters.</summary>
        public const int SHADOW_STRIDE = 64;

        public static readonly int[] ROWS = { 16, 8, 4, 1 };
        public static readonly int[] OFFSETS = { 0, 16, 24, 28 };

        /// <summary>
        /// Lowest screen height each camera level is drawn at, as a share of the screen. Each row added costs the 2x2 quads
        /// along its edges again, so the best row count grows with the square root of the projected size: with the pines'
        /// rows, one row launches the fewest pixel-shader lanes up to about 12 pixels of capture diameter, four rows up to
        /// about 48 and eight above (Documentation/ImpostorsHistory/StripProxyResearch.md). At 720p to 1440p these heights
        /// land close to those sizes.
        /// </summary>
        public static readonly float[] SCREEN_HEIGHTS = { .25f, .05f, .012f, 0 };

        public static int Triangles(int frames) => (frames - 1) * (frames - 1) * 2;
    }
}
