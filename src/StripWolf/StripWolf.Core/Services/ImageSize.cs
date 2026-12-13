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

using StripWolf.Formats.Images;

namespace StripWolf.Core.Services;

/// <summary>
/// The size of an image from its header: the dependency-free parser of the shared <c>Dapplo.StripWolf.Formats</c> package
/// (JPEG, PNG, GIF, WebP, BMP, QOI; no exceptions, no allocations), ImageSharp's <c>Identify</c> only for other formats or broken headers.
/// </summary>
internal static class ImageSize
{
    /// <summary>Reads the width, height and media type of a whole image; false when neither the header parser nor ImageSharp knows it</summary>
    public static bool TryRead(ReadOnlySpan<byte> image, out int width, out int height, out string? mediaType)
    {
        var header = ImageHeaders.Read(image);
        if (header.Status == ImageHeaderStatus.Found)
        {
            (width, height, mediaType) = (header.Width, header.Height, header.MediaType);
            return true;
        }

        try
        {
            var info = SixLabors.ImageSharp.Image.Identify(image);
            (width, height, mediaType) = (info.Width, info.Height, info.Metadata.DecodedImageFormat?.DefaultMimeType ?? header.MediaType);
            return true;
        }
        catch (Exception)
        {
            // Unknown to ImageSharp too (AVIF, JXL, ...) or a broken image
            (width, height, mediaType) = (0, 0, header.MediaType);
            return false;
        }
    }

    /// <summary>Reads the width and height of a whole image in a stream, then rewinds it; the stream must be seekable</summary>
    public static bool TryRead(Stream stream, out int width, out int height)
    {
        try
        {
            if (stream is MemoryStream memory && memory.TryGetBuffer(out var buffer))
            {
                return TryRead(buffer.AsSpan((int)memory.Position), out width, out height, out _);
            }

            // Enough for every header the parser reads, unless a JPEG carries a large EXIF/ICC segment first
            var prefix = new byte[64 * 1024];
            int read = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
            stream.Position -= read;
            var header = ImageHeaders.Read(prefix.AsSpan(0, read));
            if (header.Status == ImageHeaderStatus.Found)
            {
                (width, height) = (header.Width, header.Height);
                return true;
            }

            var start = stream.Position;
            try
            {
                var info = SixLabors.ImageSharp.Image.Identify(stream);
                (width, height) = (info.Width, info.Height);
                return true;
            }
            finally
            {
                stream.Position = start;
            }
        }
        catch (Exception)
        {
            (width, height) = (0, 0);
            return false;
        }
    }
}
