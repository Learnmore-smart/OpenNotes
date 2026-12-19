using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Caelum.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Caelum.Pages
{
    /// <summary>
    /// WinUI port of the WPF <c>Pages/HomePage.DragDropHelper.cs</c>. The WPF
    /// helper inspected <c>IDataObject</c> synchronously; WinUI exposes the
    /// payload as a <see cref="DataPackageView"/> whose storage items can only
    /// be enumerated asynchronously, so the surface splits in two:
    ///
    /// <list type="bullet">
    /// <item>Synchronous <c>Contains</c> probes for DragOver highlight
    /// decisions (<see cref="HasLibraryTilePaths"/>,
    /// <see cref="HasStorageItems"/>).</item>
    /// <item>Async payload readers used from Drop handlers and
    /// DragOver deferrals (<see cref="GetLibraryTilePathsAsync"/>,
    /// <see cref="GetDroppedImportablePathsAsync"/>).</item>
    /// </list>
    ///
    /// The in-app library-tile payload travels as a newline-joined string
    /// under the same custom format names as WPF —
    /// <c>Caelum.LibraryTilePath[s]</c> — set on the drag
    /// <see cref="DataPackage"/> in <c>FileTile_DragStarting</c>.
    /// </summary>
    internal static class HomePageDragDropHelper
    {
        internal const string LibraryTilePathDataFormat = "Caelum.LibraryTilePath";
        internal const string LibraryTilePathsDataFormat = "Caelum.LibraryTilePaths";

        /// <summary>Joins tile paths for <c>DataPackage.SetData</c>.</summary>
        internal static string PackLibraryTilePaths(IEnumerable<string> paths)
        {
            return string.Join("\n", NormalizePaths(paths));
        }

        internal static bool HasLibraryTilePaths(DataPackageView data)
        {
            return data != null &&
                   (data.Contains(LibraryTilePathsDataFormat) || data.Contains(LibraryTilePathDataFormat));
        }

        internal static bool HasStorageItems(DataPackageView data)
        {
            return data != null && data.Contains(StandardDataFormats.StorageItems);
        }

        internal static async Task<string[]> GetLibraryTilePathsAsync(DataPackageView data)
        {
            if (data == null)
                return Array.Empty<string>();

            try
            {
                if (data.Contains(LibraryTilePathsDataFormat) &&
                    await data.GetDataAsync(LibraryTilePathsDataFormat) is string packed)
                {
                    return NormalizePaths(packed.Split('\n'));
                }

                if (data.Contains(LibraryTilePathDataFormat) &&
                    await data.GetDataAsync(LibraryTilePathDataFormat) is string single)
                {
                    return NormalizePaths(new[] { single });
                }
            }
            catch
            {
                // Malformed custom payload — treat as "not a library drag".
            }

            return Array.Empty<string>();
        }

        internal static async Task<string[]> GetDroppedImportablePathsAsync(DataPackageView data)
        {
            var payload = await GetDroppedImportablePayloadAsync(data);
            return payload.ImportablePaths;
        }

        /// <summary>
        /// Full dropped-storage-payload read: the importable file paths plus
        /// how many payload items can never import (non-importable file types
        /// AND non-file items such as folders — neither can ever surface in
        /// the library). Drop handlers need the skipped count to tell a mixed
        /// drop (some files import, some don't) apart from a clean one: the
        /// positive Copy affordance DragOver is forced to show must not let
        /// unsupported files vanish silently behind a success toast.
        /// </summary>
        internal static async Task<(string[] ImportablePaths, int UnsupportedItemCount)> GetDroppedImportablePayloadAsync(DataPackageView data)
        {
            if (!HasStorageItems(data))
                return (Array.Empty<string>(), 0);

            try
            {
                var items = await data.GetStorageItemsAsync();
                if (items == null || items.Count == 0)
                    return (Array.Empty<string>(), 0);

                var importable = new List<string>();
                var unsupported = 0;
                foreach (var item in items)
                {
                    if (item is StorageFile file && WordDocumentImport.IsImportablePath(file.Path))
                        importable.Add(file.Path);
                    else
                        unsupported++;
                }

                return (NormalizePaths(importable), unsupported);
            }
            catch
            {
                return (Array.Empty<string>(), 0);
            }
        }

        /// <summary>
        /// DragOver-safe approximation of the WPF
        /// <c>HasSupportedFolderDropPayload</c>: storage items cannot be
        /// enumerated synchronously, so this accepts any file drop and the
        /// Drop handler filters by <see cref="WordDocumentImport.IsImportablePath"/>.
        /// </summary>
        internal static bool HasSupportedFolderDropPayload(DataPackageView data)
        {
            return HasLibraryTilePaths(data) || HasStorageItems(data);
        }

        /// <summary>
        /// Best-effort canonical form for membership comparisons. Payload
        /// paths pass through here inside <c>NormalizePaths</c>; the stored
        /// library-member paths are canonicalized with the same helper at
        /// compare time in the drop handlers, so both sides of a membership
        /// probe always compare the same form. Without it a same-file path
        /// spelled differently (relative, embedded <c>..</c>, redundant
        /// separators, trailing slash) misses the membership set and falls
        /// into <c>MoveToFolder</c> — which re-stamps LastOpenedUtc for a
        /// no-op "move" or fabricates an entry for an unknown path.
        ///
        /// <see cref="Path.GetFullPath"/> matches the canonicalization
        /// <c>RecentFilesService</c> already applies when it stores entries.
        /// It is purely lexical: symlink/junction reparse points and 8.3
        /// short names are NOT resolved, because .NET exposes no managed
        /// canonicalization beyond the lexical level — true identity needs
        /// device/volume semantics (GetFinalPathNameByHandle + volume
        /// serial comparison), which is documented as out of scope for
        /// this guard. Spellings that are not legal paths (wildcards,
        /// device syntax, overlong) fall back to their trimmed selves —
        /// they still dedupe and compare consistently, just without
        /// canonicalization.
        /// </summary>
        internal static string CanonicalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;

            var trimmed = path.Trim();
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed;
            }
        }

        private static string[] NormalizePaths(IEnumerable<string> paths)
        {
            return (paths ?? Array.Empty<string>())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(CanonicalizePath)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }
}
