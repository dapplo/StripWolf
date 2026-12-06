// StripWolf - an open source comic book reader
// Copyright (C) 2026 Dapplo - Robin Krom
//
// For more information see: https://github.com/dapplo/StripWolf
// The StripWolf project is hosted on GitHub https://github.com/dapplo/StripWolf
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace StripWolf.Core.Editing;

/// <summary>
/// Where a comic that is edited came from on Komga, so it can be saved back into the same library and folder
/// </summary>
/// <param name="ServerId">The StripWolf id of the Komga server</param>
/// <param name="LibraryId">The Komga library</param>
/// <param name="RelativeFolder">The folder of the book relative to the library root (forward slashes), empty for the root</param>
public sealed record EditorKomgaContext(int ServerId, string LibraryId, string RelativeFolder)
{
    /// <summary>
    /// The folder of a book relative to its library: the book url and library root are paths on the Komga server
    /// </summary>
    public static string RelativeFolderOf(string bookUrl, string libraryRoot)
    {
        static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
        var url = Normalize(bookUrl);
        var root = Normalize(libraryRoot);
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            url = Normalize(Uri.UnescapeDataString(new Uri(bookUrl).AbsolutePath));
        }

        if (root.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            root = Normalize(Uri.UnescapeDataString(new Uri(libraryRoot).AbsolutePath));
        }

        var folder = url.Contains('/') ? url[..url.LastIndexOf('/')] : string.Empty;
        if (root.Length > 0 && (folder.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                                folder.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase)))
        {
            return folder[root.Length..].Trim('/');
        }

        return string.Empty;
    }
}
