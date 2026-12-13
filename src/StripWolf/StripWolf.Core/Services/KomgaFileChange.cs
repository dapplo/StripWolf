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

using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;

namespace StripWolf.Core.Services;

/// <summary>
/// Detects that the file of a downloaded Komga book was replaced on the server.
/// Komga's fileHash is used when both sides have one (Komga computes it in the background, it can be empty for a while),
/// otherwise the file's sizeBytes and fileLastModified as they were at download time.
/// The book's lastModified is not used: it also changes with metadata edits and re-sorting.
/// </summary>
public static class KomgaFileChange
{
    /// <summary>
    /// Komga's fileLastModified as UTC, null when it is missing
    /// </summary>
    public static DateTime? NormalizeFileLastModified(DateTime value)
    {
        if (value == default)
        {
            return null;
        }

        return value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    /// <summary>
    /// Whether the file on the server differs from the downloaded one
    /// </summary>
    /// <returns>true: replaced, false: the same file, null: can't tell (nothing to compare with)</returns>
    public static bool? IsReplaced(Comic comic, KomgaBook book)
    {
        if (!string.IsNullOrEmpty(comic.RemoteFileHash) && !string.IsNullOrEmpty(book.FileHash))
        {
            return !string.Equals(comic.RemoteFileHash, book.FileHash, StringComparison.OrdinalIgnoreCase);
        }

        if (comic.RemoteFileSize is > 0 && comic.RemoteFileLastModified is { } downloadedLastModified &&
            book.SizeBytes > 0 && NormalizeFileLastModified(book.FileLastModified) is { } currentLastModified)
        {
            // sqlite-net reads DateTime back as Unspecified, it was stored as UTC
            var downloadedUtc = DateTime.SpecifyKind(downloadedLastModified, DateTimeKind.Utc);
            return book.SizeBytes != comic.RemoteFileSize.Value ||
                   Math.Abs((currentLastModified - downloadedUtc).TotalSeconds) >= 1;
        }

        return null;
    }

    /// <summary>
    /// Fills in what is missing to detect a later replacement (comics downloaded before this was stored, a hash Komga
    /// computed after the download), and follows a touched file time when the hash says the file is the same.
    /// Only for a file which is not replaced.
    /// </summary>
    /// <returns>true when something changed</returns>
    public static bool UpdateKnownState(Comic comic, KomgaBook book, bool? replaced)
    {
        if (replaced == true)
        {
            return false;
        }

        var changed = false;
        if (string.IsNullOrEmpty(comic.RemoteFileHash) && !string.IsNullOrEmpty(book.FileHash))
        {
            comic.RemoteFileHash = book.FileHash;
            changed = true;
        }

        var currentLastModified = NormalizeFileLastModified(book.FileLastModified);
        var hasFileState = comic.RemoteFileSize is > 0 && comic.RemoteFileLastModified is not null;
        // replaced == false: the same file (by hash or size and time), the stored size and time can follow the server
        if (book.SizeBytes > 0 && currentLastModified is not null && (!hasFileState || replaced == false) &&
            (comic.RemoteFileSize != book.SizeBytes || comic.RemoteFileLastModified is not { } stored ||
             DateTime.SpecifyKind(stored, DateTimeKind.Utc) != currentLastModified))
        {
            comic.RemoteFileSize = book.SizeBytes;
            comic.RemoteFileLastModified = currentLastModified;
            changed = true;
        }

        return changed;
    }
}
