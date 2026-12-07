namespace Impostors.Data
{
    public static class ImpostorShaderKeywords
    {
        public const string SELF_SHADOW_VOLUME = "_IMPOSTOR_SELF_SHADOW_VOLUME";
        public const string MATERIAL_ADJUSTMENTS = "_IMPOSTOR_MATERIAL_ADJUSTMENTS";
        public const string COLOR_ADJUSTMENTS = "_IMPOSTOR_COLOR_ADJUSTMENTS";
        public const string REFLECTANCE_ADJUSTMENTS = "_IMPOSTOR_REFLECTANCE_ADJUSTMENTS";
        public const string SUBSURFACE = "_IMPOSTOR_SUBSURFACE";
        public const string NO_ADDITIONAL_LIGHTS = "_IMPOSTOR_NO_ADDITIONAL_LIGHTS";

        /// <summary>Enabled by the renderer feature while its depth pass also writes per-tree visibility keys.</summary>
        public const string VISIBILITY_KEY = "_IMPOSTOR_VISIBILITY_KEY";

        /// <summary>Set on full-hull materials: large impostors pass view state through vertex outputs.</summary>
        public const string VERTEX_VIEW = "_IMPOSTOR_VERTEX_VIEW";
        public const string SPECULAR_HIGHLIGHTS_OFF = "_SPECULARHIGHLIGHTS_OFF";
        public const string ENVIRONMENT_REFLECTIONS_OFF = "_ENVIRONMENTREFLECTIONS_OFF";
        public const string CAPTURE_ENABLED = "_ImpostorCaptureEnabled";
        public const string DOTS_INSTANCING = "DOTS_INSTANCING_ON";
        public const string LOD_CROSSFADE = "LOD_FADE_CROSSFADE";
    }
}
