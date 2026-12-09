using System;
using System.Collections.Generic;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    /// <summary>
    /// Upload chunks shared by every <see cref="SparseUploader"/> of one renderer, with Entities Graphics' buffer
    /// lifetime: chunks are locked once per frame, in <see cref="BeginFrame"/>, and a committed chunk is locked again
    /// only after <see cref="NumFramesInFlight"/> + 1 further frames.
    /// </summary>
    /// <remarks>
    /// On Vulkan, <see cref="GraphicsBuffer.LockBufferForWrite{T}"/> waits until the frame that last used the buffer
    /// has retired, and a frame that the blocked main thread has not finished never retires. Locking during culling,
    /// many times per frame, with GPU fences or rendered-frame counts as the reuse test, hung the Editor when it lost
    /// and regained focus. <see cref="BeginFrame"/> runs from a presentation system once per frame, outside rendering,
    /// where Entities Graphics locks too, and frames are counted by its calls.
    ///
    /// Culling only learns its upload size during rendering, so <see cref="BeginFrame"/> locks as many chunks as recent
    /// frames committed. A pass that needs more creates a new buffer: one the GPU has never used cannot be waited on.
    /// </remarks>
    internal sealed unsafe class UploadChunkPool : IDisposable
    {
        private const int HISTORY_FRAMES = 8;

        private readonly int m_ChunkBytes;
        private readonly string m_Name;
        private readonly List<GraphicsBuffer> m_Buffers = new();
        private readonly List<IntPtr> m_Mappings = new();
        private readonly Stack<int> m_ReleasedIds = new();
        // Unlocked and no longer used by the GPU.
        private readonly Stack<int> m_Free = new();
        // Locked and not written yet.
        private readonly Stack<int> m_Mapped = new();
        // Committed, with the frame that committed them.
        private readonly Queue<(int Id, int Frame)> m_InFlight = new();
        private readonly int[] m_History = new int[HISTORY_FRAMES];
        private int m_Frame;
        private int m_Committed;

        public UploadChunkPool(int chunkBytes, string name)
        {
            if (chunkBytes <= 0 || chunkBytes % 4 != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(chunkBytes), chunkBytes, "Chunks hold whole 32-bit words.");
            }

            m_ChunkBytes = chunkBytes;
            m_Name = name;
        }

        public int ChunkBytes => m_ChunkBytes;

        /// <summary>Frames counted by <see cref="BeginFrame"/>.</summary>
        public int Frame => m_Frame;

        public int BufferCount => m_Buffers.Count - m_ReleasedIds.Count;

        public int MappedCount => m_Mapped.Count;

        public int FreeCount => m_Free.Count;

        public int InFlightCount => m_InFlight.Count;

        public long TotalBytes => (long)BufferCount * m_ChunkBytes;

        /// <summary>
        /// The number of frames the GPU can be behind the CPU, from Entities Graphics: 3, or 4 on Metal and Switch, and
        /// never fewer than <see cref="QualitySettings.maxQueuedFrames"/>.
        /// </summary>
        internal static int NumFramesInFlight
        {
            get
            {
                int frames = SystemInfo.graphicsDeviceType switch
                {
                    GraphicsDeviceType.Metal or GraphicsDeviceType.Switch => 4,
                    _ => 3,
                };
                return math.max(frames, QualitySettings.maxQueuedFrames);
            }
        }

        /// <summary>
        /// Starts a frame: unlocks chunks the last frame left unwritten, recovers chunks committed
        /// <see cref="NumFramesInFlight"/> + 1 frames ago, locks enough chunks for this frame and trims the rest.
        /// </summary>
        public void BeginFrame()
        {
            m_History[m_Frame % HISTORY_FRAMES] = m_Committed;
            m_Committed = 0;
            m_Frame++;

            int retired = m_Frame - (NumFramesInFlight + 1);
            while (m_InFlight.Count > 0 && m_InFlight.Peek().Frame <= retired)
            {
                m_Free.Push(m_InFlight.Dequeue().Id);
            }

            int peak = 0;
            foreach (int committed in m_History)
            {
                peak = math.max(peak, committed);
            }

            // An idle renderer keeps nothing locked.
            int wanted = peak > 0 ? peak + 1 : 0;
            while (m_Mapped.Count > wanted)
            {
                int id = m_Mapped.Pop();
                m_Buffers[id].UnlockBufferAfterWrite<byte>(0);
                m_Mappings[id] = IntPtr.Zero;
                m_Free.Push(id);
            }

            while (m_Mapped.Count < wanted)
            {
                m_Mapped.Push(Map(m_Free.Count > 0 ? m_Free.Pop() : Allocate()));
            }

            int retained = peak * (NumFramesInFlight + 2) + wanted;
            while (BufferCount > retained && m_Free.Count > 0)
            {
                Release(m_Free.Pop());
            }
        }

        /// <summary>Takes a locked chunk for writing.</summary>
        public int Take(out byte* data)
        {
            // A new buffer has no GPU use to wait for, so locking it here, during rendering, is safe.
            int id = m_Mapped.Count > 0 ? m_Mapped.Pop() : Map(Allocate());
            data = (byte*)m_Mappings[id];
            return id;
        }

        public GraphicsBuffer GetBuffer(int id)
        {
            return m_Buffers[id];
        }

        /// <summary>Unlocks a written chunk. The caller dispatches its copy next.</summary>
        public void Commit(int id)
        {
            m_Buffers[id].UnlockBufferAfterWrite<byte>(m_ChunkBytes);
            m_Mappings[id] = IntPtr.Zero;
            m_InFlight.Enqueue((id, m_Frame));
            m_Committed++;
        }

        /// <summary>Returns an unwritten chunk. It stays locked for later passes of the same frame.</summary>
        public void Return(int id)
        {
            m_Mapped.Push(id);
        }

        public void Dispose()
        {
            // Unlock every chunk still locked, written or not, before releasing it.
            for (int id = 0; id < m_Buffers.Count; id++)
            {
                if (m_Mappings[id] != IntPtr.Zero)
                {
                    m_Buffers[id].UnlockBufferAfterWrite<byte>(0);
                }
            }

            foreach (GraphicsBuffer buffer in m_Buffers)
            {
                buffer?.Dispose();
            }

            m_Buffers.Clear();
            m_Mappings.Clear();
            m_ReleasedIds.Clear();
            m_Free.Clear();
            m_Mapped.Clear();
            m_InFlight.Clear();
        }

        private int Allocate()
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Raw, GraphicsBuffer.UsageFlags.LockBufferForWrite,
                m_ChunkBytes / 4, 4) { name = m_Name };
            if (m_ReleasedIds.Count > 0)
            {
                int id = m_ReleasedIds.Pop();
                m_Buffers[id] = buffer;
                return id;
            }

            m_Buffers.Add(buffer);
            m_Mappings.Add(IntPtr.Zero);
            return m_Buffers.Count - 1;
        }

        private int Map(int id)
        {
            m_Mappings[id] = (IntPtr)m_Buffers[id].LockBufferForWrite<byte>(0, m_ChunkBytes).GetUnsafePtr();
            return id;
        }

        private void Release(int id)
        {
            m_Buffers[id].Dispose();
            m_Buffers[id] = null;
            m_ReleasedIds.Push(id);
        }
    }
}
