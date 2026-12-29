using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace SplatXR
{
    // One instance per worker request. Files are consumed one at a time
    // and only the three known base names are ever opened.
    internal sealed class QuestSceneFiles : IDisposable
    {
        private readonly string folder;
        private readonly ZipArchive archive;
        private readonly CancellationToken cancellation;

        internal QuestSceneFiles(string folder, string archivePath, CancellationToken cancellation)
        {
            this.cancellation = cancellation;
            cancellation.ThrowIfCancellationRequested();
            this.folder = folder;
            if (archivePath == null) QuestSceneLibrary.CheckFolder(folder);
            else
            {
                var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                try { archive = new ZipArchive(file, ZipArchiveMode.Read); }
                catch
                {
                    file.Dispose();
                    throw;
                }
            }
        }

        // Even the largest three-page SXRQ is below this bound. Each parser
        // also checks the exact length and its own record limit before loading.
        internal static long Limit(string name) =>
            name.EndsWith(".sxrv", StringComparison.OrdinalIgnoreCase) ? QuestDetailViews.MaxBytes :
            name.EndsWith(".sxrh", StringComparison.OrdinalIgnoreCase) ? 96L << 20 : 512L << 20;

        internal static Stream OpenFile(string path, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Expected a regular Quest data file.");
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try { return QuestSceneCompression.OpenRead(file, file.Length, Limit(path), cancellation: token); }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        internal Stream Open(string name, bool optional = false)
        {
            cancellation.ThrowIfCancellationRequested();
            if (archive == null)
            {
                string path = Path.Combine(folder, name);
                return optional && !File.Exists(path) ? null : OpenFile(path, cancellation);
            }

            // Do not collapse path components, pick the first duplicate or
            // substitute a same-named external file for a failed bundled load.
            string wanted = "assets/" + name;
            ZipArchiveEntry match = null;
            foreach (var entry in archive.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.FullName != wanted) continue;
                if (match != null) throw new InvalidDataException("Ambiguous Quest archive entry: " + name);
                match = entry;
            }
            if (match == null)
            {
                if (optional) return null;
                throw new FileNotFoundException("Missing Quest archive entry: " + name);
            }
            long limit = Limit(name);
            long length = match.Length;
            if (length <= 0 || length > limit + (1 << 20))
                throw new InvalidDataException("Invalid Quest archive entry length.");
            return QuestSceneCompression.OpenRead(match.Open(), length, limit, cancellation: cancellation);
        }

        public void Dispose() => archive?.Dispose();
    }
}
