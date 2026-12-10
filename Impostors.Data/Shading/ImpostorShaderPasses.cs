namespace Impostors.Data
{
    public static class ImpostorShaderPasses
    {
        public const string DEBUG_CAPTURE = "DebugCapture";
        public const string FORWARD_LIT = "ForwardLit";
        public const string FORWARD_LIGHT_MODE = "UniversalForwardOnly";
        public const string OFFSCREEN_LIGHT_MODE = "ImpostorForwardOffscreen";

        /// <summary>
        /// Forward shading drawn by the renderer feature while owner IDs are active, instead of URP's opaque pass.
        /// </summary>
        public const string OWNED_FORWARD_LIGHT_MODE = "ImpostorForwardOwned";
        public const string PREPASS_DEPTH_LIGHT_MODE = "ImpostorDepthOnly";
        public const string PREPASS_DEPTH_NORMALS_LIGHT_MODE = "ImpostorDepthNormals";

        /// <summary>URP's own depth prepasses. Impostors leave them while the renderer feature draws their depth itself.</summary>
        public const string URP_DEPTH_ONLY_LIGHT_MODE = "DepthOnly";

        public const string URP_DEPTH_NORMALS_LIGHT_MODE = "DepthNormalsOnly";
    }
}
