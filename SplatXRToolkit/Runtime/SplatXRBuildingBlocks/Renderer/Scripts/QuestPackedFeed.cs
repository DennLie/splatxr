using System;
using System.Threading;

namespace SplatXR
{
    // One decoder, one main-thread consumer. No graphics handles cross the thread
    // boundary. A published slot stays read-only until SetData has returned.
    internal sealed class QuestPackedFeed
    {
        internal const int Block = 16384;
        private readonly QuestPackedSplatData[][] slots;
        private int published, consumed;
        internal int Total { get; private set; }

        internal QuestPackedFeed(int blocks = 8)
        {
            if (blocks < 1 || blocks > 8 || (blocks & (blocks - 1)) != 0)
                throw new ArgumentOutOfRangeException(nameof(blocks));
            slots = new QuestPackedSplatData[blocks][];
        }

        internal void Start(int total)
        {
            if (total <= 0 || total > QuestScenePackage.MaxRecords || Total != 0)
                throw new InvalidOperationException("Invalid or repeated packed transfer.");
            Total = total;
            for (int i = 0; i < slots.Length && i * Block < total; ++i)
                slots[i] = new QuestPackedSplatData[Math.Min(total - i * Block, Block)];
        }

        // Only the producer waits. Cancellation also works after the library
        // has been disabled permanently and the main thread never polls again.
        internal QuestPackedSplatData[] Rent(CancellationToken token)
        {
            lock (slots)
            {
                while (published - consumed == slots.Length)
                {
                    token.ThrowIfCancellationRequested();
                    Monitor.Wait(slots, 20);
                }
                token.ThrowIfCancellationRequested();
                if (published * Block >= Total) throw new InvalidOperationException("Transfer already complete.");
                return slots[published & (slots.Length - 1)];
            }
        }

        internal void Publish()
        {
            lock (slots)
            {
                if (published * Block >= Total || published - consumed == slots.Length)
                    throw new InvalidOperationException("Unexpected packed block.");
                ++published;
            }
        }

        internal bool TryGet(out QuestPackedSplatData[] records, out int offset, out int count)
        {
            lock (slots)
            {
                if (consumed == published)
                {
                    records = null;
                    offset = count = 0;
                    return false;
                }
                records = slots[consumed & (slots.Length - 1)];
                offset = consumed * Block;
                count = Math.Min(Block, Total - offset);
                return true;
            }
        }

        internal void Release()
        {
            lock (slots)
            {
                if (consumed == published) throw new InvalidOperationException("No packed block to release.");
                ++consumed;
                Monitor.Pulse(slots);
            }
        }
    }
}
