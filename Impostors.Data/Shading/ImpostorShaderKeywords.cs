namespace Impostors.Data
{
    public static class ImpostorShaderKeywords
    {
        public const string SELF_SHADOW_VOLUME = "_IMPOSTOR_SELF_SHADOW_VOLUME";

        /// <summary>Medium tier: blended views without parallax (<see cref="ImpostorTier"/>).</summary>
        public const string TIER_MEDIUM = "_IMPOSTOR_TIER_MEDIUM";

        /// <summary>Low tier: one view on a quad, the lean shader (<see cref="ImpostorTier"/>).</summary>
        public const string TIER_LOW = "_IMPOSTOR_TIER_LOW";
        public const string MATERIAL_ADJUSTMENTS = "_IMPOSTOR_MATERIAL_ADJUSTMENTS";
        public const string COLOR_ADJUSTMENTS = "_IMPOSTOR_COLOR_ADJUSTMENTS";
        public const string REFLECTANCE_ADJUSTMENTS = "_IMPOSTOR_REFLECTANCE_ADJUSTMENTS";
        public const string SUBSURFACE = "_IMPOSTOR_SUBSURFACE";

        /// <summary>Global, set by the renderer feature while the camera sees no additional lights.</summary>
        public const string NO_ADDITIONAL_LIGHTS = "_IMPOSTOR_NO_ADDITIONAL_LIGHTS";

        /// <summary>Set when Receive Shadows is off: forward shading compiles without main-light and additional-light shadow reads.</summary>
        public const string RECEIVE_SHADOWS_OFF = "_IMPOSTOR_RECEIVE_SHADOWS_OFF";

        /// <summary>Enabled by the renderer feature while its depth pass tests and writes the software depth image.</summary>
        public const string DEPTH_IMAGE = "_IMPOSTOR_DEPTH_IMAGE";

        /// <summary>
        /// Enabled by the renderer feature from its depth pass, which then writes the owner of every pixel, through URP's
        /// opaque pass, whose primed impostors skip the pixels other trees own before reconstructing them.
        /// </summary>
        public const string OWNER_ID = "_IMPOSTOR_OWNER_ID";

        public const string SPECULAR_HIGHLIGHTS_OFF = "_SPECULARHIGHLIGHTS_OFF";
        public const string ENVIRONMENT_REFLECTIONS_OFF = "_ENVIRONMENTREFLECTIONS_OFF";
        public const string CAPTURE_ENABLED = "_ImpostorCaptureEnabled";
        public const string DOTS_INSTANCING = "DOTS_INSTANCING_ON";
        public const string LOD_CROSSFADE = "LOD_FADE_CROSSFADE";
    }
}
