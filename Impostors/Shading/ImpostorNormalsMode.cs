namespace Impostors
{
    /// <summary>Whether impostors write the camera normals texture.</summary>
    public enum ImpostorNormalsMode
    {
        /// <summary>Impostors write depth only.</summary>
        Disabled,

        /// <summary>Impostors draw normals whenever URP's prepass writes them, for example for SSAO.</summary>
        Auto,
    }
}
