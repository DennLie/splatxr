using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

[assembly: InternalsVisibleTo("SplatXRToolkit.Editor")]

namespace SplatXR
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct QuestLodCell
    {
        public readonly int Start, Count, ProxyStart;

        public QuestLodCell(int start, int count, int proxyStart)
        {
            Start = start;
            Count = count;
            ProxyStart = proxyStart;
        }

        public int Size(int level) => ((Count - 1) >> (2 * level)) + 1;
        public int Offset(int level)
        {
            if (level == 0) return Start;
            int offset = ProxyStart;
            if (level > 1) offset += Size(1);
            if (level > 2) offset += Size(2);
            return offset;
        }
    }

    internal sealed class QuestLodTree
    {
        public readonly int[] OriginalIds;
        public readonly QuestLodCell[] Cells;
        // Builder output is typed. At runtime borrow the asset's serialized bytes
        // during upload instead of allocating a second copy of all proxy records.
        private readonly QuestSplatData[] built;
        private readonly byte[] serialized;
        public ReadOnlySpan<QuestSplatData> Proxies => built != null
            ? built.AsSpan() : MemoryMarshal.Cast<byte, QuestSplatData>(serialized.AsSpan());

        public QuestLodTree(int[] originalIds, QuestLodCell[] cells, QuestSplatData[] proxies)
        {
            OriginalIds = originalIds;
            Cells = cells;
            built = proxies;
        }

        internal QuestLodTree(int[] originalIds, QuestLodCell[] cells, byte[] proxies)
        {
            OriginalIds = originalIds;
            Cells = cells;
            serialized = proxies;
        }

        public bool IsValid(int originalCount)
        {
            if (originalCount <= 0 || OriginalIds.Length != originalCount) return false;
            int offset = 0, proxy = 0;
            foreach (var cell in Cells)
            {
                if (cell.Start != offset || cell.ProxyStart != proxy ||
                    cell.Count <= 0 || cell.Count > originalCount - offset) return false;
                offset += cell.Count;
                proxy += cell.Size(1) + cell.Size(2) + cell.Size(3);
            }
            if (offset != originalCount || proxy != Proxies.Length) return false;
            var seen = new bool[originalCount];
            foreach (int id in OriginalIds)
            {
                if ((uint)id >= originalCount || seen[id]) return false;
                seen[id] = true;
            }
            return true;
        }
    }

    // Store the permutation and proxy levels only. Keep the splat asset as the source of
    // full detail and the fallback. Binary storage avoids millions of YAML fields.
    [PreferBinarySerialization]
    public sealed class QuestLodAsset : ScriptableObject
    {
        private const int CurrentVersion = 1;
        [SerializeField, HideInInspector] private int version;
        [SerializeField, HideInInspector] private Hash128 sourceHash;
        [SerializeField, HideInInspector] private int[] ids;
        [SerializeField, HideInInspector] private byte[] cells;
        [SerializeField, HideInInspector] private byte[] proxies;

        internal void Initialize(TextAsset source, QuestLodTree tree)
        {
            if (!tree.IsValid(tree.OriginalIds.Length))
                throw new ArgumentException("The generated Quest LoD hierarchy is inconsistent.", nameof(tree));
            version = CurrentVersion;
            sourceHash = Hash128.Compute(source.GetData<byte>());
            ids = tree.OriginalIds;
            cells = MemoryMarshal.AsBytes(tree.Cells.AsSpan()).ToArray();
            proxies = MemoryMarshal.AsBytes(tree.Proxies).ToArray();
        }

        internal QuestLodTree Read(TextAsset source, int count)
        {
            if (source == null || version != CurrentVersion || cells == null || proxies == null ||
                ids == null || ids.Length != count || cells.Length % 12 != 0 || proxies.Length % 64 != 0 ||
                Hash128.Compute(source.GetData<byte>()) != sourceHash)
                return null;

            var tree = new QuestLodTree(ids,
                MemoryMarshal.Cast<byte, QuestLodCell>(cells.AsSpan()).ToArray(), proxies);
            return tree.IsValid(count) ? tree : null;
        }
    }
}
