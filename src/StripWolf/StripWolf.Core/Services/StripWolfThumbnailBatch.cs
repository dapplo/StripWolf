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

using System.Buffers.Binary;
using System.Text;

namespace StripWolf.Core.Services;

/// <summary>
/// The status of one cover in the answer of <c>POST api/stripwolf/v1/thumbnails</c>
/// </summary>
public enum ThumbnailBatchStatus : byte
{
    /// <summary>The image bytes follow</summary>
    Ok = 0,

    /// <summary>The ETag sent with the request is still the current cover</summary>
    Unchanged = 1,

    /// <summary>Unknown, not visible to the caller, or no cover yet</summary>
    Missing = 2
}

/// <summary>
/// One record of the thumbnail batch answer
/// </summary>
public sealed record ThumbnailBatchRecord(ThumbnailBatchStatus Status, string Kind, string Id, string? ETag, string? MediaType, byte[]? Bytes);

/// <summary>
/// Reads the binary answer of <c>POST api/stripwolf/v1/thumbnails</c> (<c>application/vnd.stripwolf.thumbnails</c>, StripWolf
/// Server docs/stripwolf-api.md "POST thumbnails"): the magic <c>SWT1</c>, then one record per request item in request order:
/// <c>status(u8) kind id etag mediaType</c> (each <c>u8 n</c> + n ASCII bytes), <c>length(u32 big-endian)</c>, the image bytes.
/// </summary>
public static class StripWolfThumbnailBatch
{
    public const string MediaType = "application/vnd.stripwolf.thumbnails";

    private static ReadOnlySpan<byte> Magic => "SWT1"u8;

    /// <summary>
    /// A single cover larger than this is refused: the server's own limit for uploaded posters is 5 MiB, a server sending more
    /// is broken (or hostile) and must not make the app allocate it.
    /// </summary>
    internal const int MaxImageBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Reads the records of an answer. A stream that ends early (the connection broke) gives the records read until then:
    /// the caller asks for the missing ones again.
    /// </summary>
    /// <param name="stream">The response body</param>
    /// <param name="expectedCount">The number of items sent: no more records are read than that</param>
    /// <exception cref="InvalidDataException">Not the expected format (wrong magic, unknown status, a cover too large)</exception>
    public static async Task<List<ThumbnailBatchRecord>> ReadAsync(Stream stream, int expectedCount, CancellationToken cancellationToken = default)
    {
        var records = new List<ThumbnailBatchRecord>(expectedCount);
        var magic = new byte[Magic.Length];
        if (!await TryReadExactlyAsync(stream, magic, cancellationToken))
        {
            return records;
        }

        if (!Magic.SequenceEqual(magic))
        {
            throw new InvalidDataException("Not a StripWolf thumbnail batch (wrong magic)");
        }

        var header = new byte[1];
        var lengthBytes = new byte[4];
        var stringBuffer = new byte[byte.MaxValue];
        while (records.Count < expectedCount)
        {
            if (!await TryReadExactlyAsync(stream, header, cancellationToken))
            {
                break;
            }

            var status = header[0];
            if (status > (byte)ThumbnailBatchStatus.Missing)
            {
                throw new InvalidDataException($"Unknown thumbnail batch status {status}");
            }

            var kind = await ReadStringAsync(stream, header, stringBuffer, cancellationToken);
            var id = kind is null ? null : await ReadStringAsync(stream, header, stringBuffer, cancellationToken);
            var eTag = id is null ? null : await ReadStringAsync(stream, header, stringBuffer, cancellationToken);
            var mediaType = eTag is null ? null : await ReadStringAsync(stream, header, stringBuffer, cancellationToken);
            if (mediaType is null || !await TryReadExactlyAsync(stream, lengthBytes, cancellationToken))
            {
                break;
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
            if (length > MaxImageBytes)
            {
                throw new InvalidDataException($"Thumbnail of {length} bytes in a batch is too large");
            }

            byte[]? bytes = null;
            if (length > 0)
            {
                bytes = new byte[length];
                if (!await TryReadExactlyAsync(stream, bytes, cancellationToken))
                {
                    break;
                }
            }

            records.Add(new ThumbnailBatchRecord((ThumbnailBatchStatus)status, kind!, id!,
                eTag!.Length == 0 ? null : eTag, mediaType.Length == 0 ? null : mediaType, bytes));
        }

        return records;
    }

    /// <returns>The string, null when the stream ended</returns>
    private static async Task<string?> ReadStringAsync(Stream stream, byte[] lengthBuffer, byte[] buffer, CancellationToken cancellationToken)
    {
        if (!await TryReadExactlyAsync(stream, lengthBuffer, cancellationToken))
        {
            return null;
        }

        var memory = buffer.AsMemory(0, lengthBuffer[0]);
        if (!await TryReadExactlyAsync(stream, memory, cancellationToken))
        {
            return null;
        }

        return Encoding.ASCII.GetString(memory.Span);
    }

    /// <returns>False when the stream ended before the buffer was filled</returns>
    private static async Task<bool> TryReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.Length == 0)
        {
            return true;
        }

        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return read == buffer.Length;
    }
}
