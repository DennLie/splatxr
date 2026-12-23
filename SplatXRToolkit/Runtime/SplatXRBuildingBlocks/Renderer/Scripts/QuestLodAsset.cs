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
        internal readonly float[] Detail;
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

        internal QuestLodTree(int[] originalIds, QuestLodCell[] cells, byte[] proxies, float[] detail = null)
        {
            OriginalIds = originalIds;
            Cells = cells;
            serialized = proxies;
            Detail = detail;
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

    // Keep originals in the splat source. Binary storage avoids millions of YAML fields.
    [PreferBinarySerialization]
    public sealed class QuestLodAsset : ScriptableObject
    {
        private const int CurrentVersion = 1;
        [SerializeField, HideInInspector] private int version;
        [SerializeField, HideInInspector] private Hash128 sourceHash;
        [SerializeField, HideInInspector] private int[] ids;
        [SerializeField, HideInInspector] private byte[] cells;
        [SerializeField, HideInInspector] private byte[] proxies;

        // Optional three floats per cell. Existing v1 assets keep their original layout.
        [SerializeField, HideInInspector] private float[] detailPriorities;

        // Cheap Inspector hint. Read validates the values before handing them to the worker.
        internal bool HasDetailPriorities => cells != null && detailPriorities != null &&
            detailPriorities.Length > 0 && detailPriorities.Length * 4L == cells.Length;

        internal void Initialize(TextAsset source, QuestLodTree tree, float[] detail = null)
        {
            if (!tree.IsValid(tree.OriginalIds.Length))
                throw new ArgumentException("The generated Quest LoD hierarchy is inconsistent.", nameof(tree));
            version = CurrentVersion;
            sourceHash = Hash128.Compute(source.GetData<byte>());
            ids = tree.OriginalIds;
            cells = MemoryMarshal.AsBytes(tree.Cells.AsSpan()).ToArray();
            proxies = MemoryMarshal.AsBytes(tree.Proxies).ToArray();
            detailPriorities = ValidDetail(tree.Cells, detail) ? detail : null;
        }

        internal static bool ValidDetail(QuestLodCell[] cells, float[] detail)
        {
            if (cells == null || detail == null || detail.Length != 3L * cells.Length) return false;
            for (int i = 0; i < cells.Length; ++i)
            {
                float a = detail[3 * i], b = detail[3 * i + 1], c = detail[3 * i + 2];
                // Nested groups can only increase variance. Positive comparisons
                // also reject NaN. A shortened cell is deliberately neutral.
                // The contrast boost is at most 5x, allowing for float rounding.
                if (!(a >= 0.5f && a <= b && b <= c && c <= 25f && c <= 5.000001f * a)) return false;
                if (cells[i].Count != 256 && (a != 1f || c != 1f)) return false;
            }
            return true;
        }

        internal QuestLodTree Read(TextAsset source, int count)
        {
            if (source == null || version != CurrentVersion || cells == null || proxies == null ||
                ids == null || ids.Length != count || cells.Length % 12 != 0 || proxies.Length % 64 != 0 ||
                Hash128.Compute(source.GetData<byte>()) != sourceHash)
                return null;

            var layout = MemoryMarshal.Cast<byte, QuestLodCell>(cells.AsSpan()).ToArray();
            float[] detail = ValidDetail(layout, detailPriorities) ? detailPriorities : null;
            var tree = new QuestLodTree(ids, layout, proxies, detail);
            return tree.IsValid(count) ? tree : null;
        }
    }
}
