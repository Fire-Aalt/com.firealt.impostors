using Unity.Entities;

namespace Impostors
{
    /// <summary>
    /// Starts each renderer's upload frame once per frame, before rendering: chunks committed
    /// <see cref="UploadChunkPool.NumFramesInFlight"/> + 1 frames ago are recovered and this frame's chunks are locked,
    /// as Entities Graphics locks its upload buffers in its system update. Culling passes only take locked chunks.
    /// </summary>
    [UpdateInGroup(typeof(PresentationSystemGroup), OrderLast = true)]
    [WorldSystemFilter(WorldSystemFilterFlags.Default | WorldSystemFilterFlags.Editor)]
    public partial class ImpostorUploadFrameSystem : SystemBase
    {
        protected override void OnUpdate() => ImpostorWorldRenderer.BeginUploadFrame(World);
    }
}
