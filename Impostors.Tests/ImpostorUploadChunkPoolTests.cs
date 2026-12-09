using System.Collections.Generic;
using NUnit.Framework;

namespace Impostors.Tests
{
    /// <summary>The upload chunk lifetime that keeps LockBufferForWrite from waiting on unfinished frames.</summary>
    public sealed unsafe class ImpostorUploadChunkPoolTests
    {
        private const int ChunkBytes = 4096;

        [Test]
        public void CommittedChunksReturnOnlyAfterTheFramesInFlight()
        {
            using var pool = new UploadChunkPool(ChunkBytes, nameof(ImpostorUploadChunkPoolTests));
            pool.BeginFrame();
            int id = pool.Take(out _);
            pool.Commit(id);

            int framesInFlight = UploadChunkPool.NumFramesInFlight;
            for (int frame = 0; frame < framesInFlight; frame++)
            {
                pool.BeginFrame();
                Assert.That(pool.InFlightCount, Is.EqualTo(1), $"Recovered after {frame + 1} frames.");
            }

            pool.BeginFrame();
            Assert.That(pool.InFlightCount, Is.Zero);
        }

        [Test]
        public void ChunksAreLockedAtTheFrameStartAndTakenWithoutAllocating()
        {
            using var pool = new UploadChunkPool(ChunkBytes, nameof(ImpostorUploadChunkPoolTests));
            pool.BeginFrame();
            for (int i = 0; i < 3; i++)
            {
                pool.Commit(pool.Take(out _));
            }

            pool.BeginFrame();
            int buffers = pool.BufferCount;
            Assert.That(pool.MappedCount, Is.EqualTo(4), "A frame locks the recent peak plus one.");
            for (int i = 0; i < 3; i++)
            {
                pool.Commit(pool.Take(out _));
            }

            Assert.That(pool.BufferCount, Is.EqualTo(buffers));
        }

        [Test]
        public void ReturnedChunksServeLaterUploadsOfTheSameFrame()
        {
            using var pool = new UploadChunkPool(ChunkBytes, nameof(ImpostorUploadChunkPoolTests));
            pool.BeginFrame();
            int first = pool.Take(out byte* data);
            pool.Return(first);
            int second = pool.Take(out byte* again);

            Assert.That(second, Is.EqualTo(first));
            Assert.That((long)again, Is.EqualTo((long)data));
            Assert.That(pool.BufferCount, Is.EqualTo(1));
        }

        [Test]
        public void WithoutFramesEveryUploadGetsANewChunk()
        {
            using var pool = new UploadChunkPool(ChunkBytes, nameof(ImpostorUploadChunkPoolTests));
            var ids = new HashSet<int>();
            for (int i = 0; i < 5; i++)
            {
                int id = pool.Take(out _);
                pool.Commit(id);
                Assert.That(ids.Add(id), Is.True, "A committed chunk was taken again without a new frame.");
            }
        }

        [Test]
        public void ManyPassesPerFrameKeepThePoolBounded()
        {
            const int Passes = 32;
            using var pool = new UploadChunkPool(ChunkBytes, nameof(ImpostorUploadChunkPoolTests));
            for (int frame = 0; frame < 100; frame++)
            {
                pool.BeginFrame();
                for (int pass = 0; pass < Passes; pass++)
                {
                    pool.Commit(pool.Take(out _));
                }
            }

            int bound = Passes * (UploadChunkPool.NumFramesInFlight + 2) + Passes + 1;
            Assert.That(pool.BufferCount, Is.LessThanOrEqualTo(bound));
        }

        [Test]
        public void AnIdlePoolUnlocksAndTrimsItsChunks()
        {
            using var pool = new UploadChunkPool(ChunkBytes, nameof(ImpostorUploadChunkPoolTests));
            pool.BeginFrame();
            pool.Commit(pool.Take(out _));
            for (int frame = 0; frame < 16; frame++)
            {
                pool.BeginFrame();
            }

            Assert.That(pool.MappedCount, Is.Zero);
            Assert.That(pool.BufferCount, Is.Zero);
        }
    }
}
