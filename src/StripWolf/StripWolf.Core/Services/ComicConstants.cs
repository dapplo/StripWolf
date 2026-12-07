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

namespace StripWolf.Core.Services;

/// <summary>
/// Constants for comic book file handling
/// </summary>
public static class ComicConstants
{
    private const string IgnoredImportDirectoryName = "__MACOSX";

    /// <summary>
    /// Supported image file extensions for comic pages
    /// </summary>
    public static readonly string[] ImageExtensions = 
    [
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tiff", ".tif", ".avif"
    ];

    /// <summary>
    /// Supported comic book file extensions
    /// </summary>
    public static readonly string[] ComicExtensions = 
    [
        ".cbz", ".cbr", ".cb7", ".cbt", ".pdf"
#if !DISABLE_EPUB_SUPPORT
        , ".epub"
#endif
    ];

    public static readonly string[] ComicFilePickerPatterns =
        ComicExtensions.Select(extension => $"*{extension}").ToArray();

    /// <summary>
    /// Checks if a filename is an image file
    /// </summary>
    public static bool IsImageFile(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return ImageExtensions.Contains(extension);
    }

    /// <summary>
    /// Checks if a filename is a supported comic file.
    /// </summary>
    public static bool IsSupportedComicFile(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return ComicExtensions.Contains(extension);
    }

    /// <summary>
    /// Checks if a filename is a ComicInfo.xml file
    /// </summary>
    public static bool IsComicInfoFile(string fileName)
    {
        return Path.GetFileName(fileName).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Recognizes a comic file by its first bytes, for files which arrive without a usable name:
    /// an Android content URI (e.g. from the Downloads app) can have a display name without extension.
    /// </summary>
    /// <returns>The comic extension (e.g. ".cbz"), or null when the content is not recognized</returns>
    public static string? DetectComicExtension(Stream stream)
    {
        var header = new byte[512];
        var length = 0;
        int read;
        while (length < header.Length && (read = stream.Read(header, length, header.Length - length)) > 0)
        {
            length += read;
        }
        var bytes = header.AsSpan(0, length);

        if (bytes.StartsWith("%PDF"u8))
        {
            return ".pdf";
        }
        if (bytes.StartsWith("Rar!\x1A\x07"u8))
        {
            return ".cbr";
        }
        if (bytes.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }))
        {
            return ".cb7";
        }
        if (bytes.StartsWith("PK\x03\x04"u8))
        {
            // An EPUB starts with an uncompressed "mimetype" entry: the name at offset 30, the content right after it
            if (bytes.Length >= 58 && bytes[30..38].SequenceEqual("mimetype"u8) && bytes[38..].StartsWith("application/epub+zip"u8))
            {
                return ComicExtensions.Contains(".epub") ? ".epub" : null;
            }
            return ".cbz";
        }
        if (bytes.Length >= 262 && bytes[257..262].SequenceEqual("ustar"u8))
        {
            return ".cbt";
        }
        return null;
    }

    /// <summary>
    /// Gives a file name the comic extension: a plain archive extension (.zip, .rar, .7z, .tar) is replaced,
    /// anything else (like the ".1" of "Comic-1.1") is kept and the extension appended.
    /// </summary>
    public static string WithComicExtension(string fileName, string comicExtension)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var baseName = extension is ".zip" or ".rar" or ".7z" or ".tar" ? Path.GetFileNameWithoutExtension(fileName) : fileName;
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "comic";
        }
        return baseName + comicExtension;
    }

    /// <summary>
    /// Checks if a filename is an ACBF (Advanced Comic Book Format) document, which can carry the panels (frames) of every page
    /// </summary>
    public static bool IsAcbfFile(string fileName)
    {
        return Path.GetExtension(fileName).Equals(".acbf", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks if a path points to content inside an ignored import directory.
    /// </summary>
    public static bool IsIgnoredImportPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return path
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.Equals(IgnoredImportDirectoryName, StringComparison.OrdinalIgnoreCase));
    }
}

