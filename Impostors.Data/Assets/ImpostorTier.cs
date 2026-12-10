namespace Impostors.Data
{
    /// <summary>
    /// Impostor detail tiers, chosen per instance like LOD levels by the transitions on the Impostor component. Each tier
    /// draws its own strip level with its own material: the impostor material with the tier's keyword, which compiles out
    /// the work the tier never does, so the GPU also allocates fewer registers for it.
    /// </summary>
    public enum ImpostorTier
    {
        /// <summary>Up to eight strip rows, three blended views with parallax.</summary>
        High = 0,

        /// <summary>Up to four strip rows, blended views without parallax, focusing towards one view as it shrinks.</summary>
        Medium = 1,

        /// <summary>A quad and the heaviest view only.</summary>
        Low = 2,
    }
}
