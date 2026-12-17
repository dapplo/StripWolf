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

namespace StripWolf.Core.Services;

/// <summary>
/// Media types of comic files, for the share sheet and the "Save a copy" picker
/// </summary>
public static class ComicMediaTypes
{
    /// <summary>
    /// The media type of a comic file, by its format and else by its extension
    /// </summary>
    public static string For(ComicFormat format, string? filePath = null)
    {
        var byFormat = format switch
        {
            ComicFormat.Cbz => "application/vnd.comicbook+zip",
            ComicFormat.Cbr => "application/vnd.comicbook-rar",
            ComicFormat.Cb7 => "application/x-cb7",
            ComicFormat.Cbt => "application/x-cbt",
            ComicFormat.Pdf => "application/pdf",
            ComicFormat.Epub => "application/epub+zip",
            _ => null
        };
        if (byFormat is not null)
        {
            return byFormat;
        }

        return Path.GetExtension(filePath ?? string.Empty).ToLowerInvariant() switch
        {
            ".cbz" => "application/vnd.comicbook+zip",
            ".cbr" => "application/vnd.comicbook-rar",
            ".cb7" => "application/x-cb7",
            ".cbt" => "application/x-cbt",
            ".pdf" => "application/pdf",
            ".epub" => "application/epub+zip",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };
    }
}
