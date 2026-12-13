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

using StripWolf.Core.Models.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Core.Models.StripWolfApi;

// The JSON of the StripWolf extension API (/api/stripwolf/v1/..., docs/stripwolf-api.md of StripWolf Server). The request and
// response types come from the NuGet package Dapplo.StripWolf.Server.Contracts, published by StripWolf Server, and are read and
// written with its source generated StripWolf.Server.Contracts.Json.StripWolfJsonContext. Only the sync answer stays here: it
// carries the series and books as the app's Komga models, which the local catalogue stores.

/// <summary>
/// Null-safe helpers for <see cref="CapabilitiesDto"/>: the package's records declare non-null lists, but an older or
/// broken server may leave them out, and JSON reading does not enforce that.
/// </summary>
public static class StripWolfCapabilities
{
    /// <summary>
    /// The value of <see cref="CapabilitiesDto.Server"/> for StripWolf Server
    /// </summary>
    public const string ServerName = "StripWolf";

    /// <summary>
    /// Items per <c>PUT read-progress</c> when the server names no limit; also the most the app sends at once
    /// </summary>
    public const int DefaultReadProgressBatchMaxItems = 1000;

    /// <summary>
    /// Covers per <c>POST thumbnails</c> when the server names no limit; also the most the app asks for at once
    /// </summary>
    public const int DefaultThumbnailBatchMaxItems = 100;

    /// <summary>
    /// True when the answer comes from a StripWolf Server
    /// </summary>
    public static bool IsStripWolf(this CapabilitiesDto capabilities) => string.Equals(capabilities.Server, ServerName, StringComparison.Ordinal);

    /// <summary>
    /// True when the server offers the feature, one of <see cref="StripWolfFeatures"/>
    /// </summary>
    public static bool HasFeature(this CapabilitiesDto capabilities, string feature) =>
        capabilities.Features?.Contains(feature, StringComparer.Ordinal) == true;

    /// <summary>
    /// Items per read progress batch: the server's limit, at most <see cref="DefaultReadProgressBatchMaxItems"/>
    /// </summary>
    public static int ReadProgressBatchMaxItems(this CapabilitiesDto capabilities) =>
        capabilities.Limits?.ReadProgressBatchMaxItems is > 0 and var max
            ? Math.Min(max, DefaultReadProgressBatchMaxItems)
            : DefaultReadProgressBatchMaxItems;

    /// <summary>
    /// Covers per thumbnail batch: the server's limit, at most <see cref="DefaultThumbnailBatchMaxItems"/>
    /// </summary>
    public static int ThumbnailBatchMaxItems(this CapabilitiesDto capabilities) =>
        capabilities.Limits?.ThumbnailBatchMaxItems is > 0 and var max
            ? Math.Min(max, DefaultThumbnailBatchMaxItems)
            : DefaultThumbnailBatchMaxItems;
}

/// <summary>
/// The kinds of <see cref="ThumbnailBatchItemDto.Kind"/>
/// </summary>
public static class ThumbnailBatchKind
{
    public const string Series = "series";
    public const string Book = "book";
}

/// <summary>
/// Answer of <c>GET api/stripwolf/v1/sync</c>: a page of a full pass (<see cref="Full"/>) or the changes since a cursor.
/// Read lists and collections are part of the answer too, StripWolf doesn't use them (unknown properties are ignored).
/// </summary>
public sealed class StripWolfSyncResponse
{
    /// <summary>
    /// The change log position to continue from with <c>since</c> (the same on every page of a full pass)
    /// </summary>
    public long Cursor { get; set; }

    public bool HasMore { get; set; }

    /// <summary>
    /// The server can't tell what changed since the cursor: drop what is known and start over
    /// </summary>
    public bool Resync { get; set; }

    public bool Full { get; set; }

    /// <summary>
    /// The opaque token of the next page of a full pass
    /// </summary>
    public string? Continuation { get; set; }

    public List<KomgaSeries>? Series { get; set; }

    /// <summary>
    /// Changed books with their current state, including the caller's read progress
    /// </summary>
    public List<KomgaBook>? Books { get; set; }

    /// <summary>
    /// The caller's changed read progress
    /// </summary>
    public List<StripWolfSyncReadProgress>? ReadProgress { get; set; }

    public StripWolfSyncDeleted? Deleted { get; set; }
}

/// <summary>
/// The caller's progress on one book
/// </summary>
public sealed class StripWolfSyncReadProgress
{
    public string BookId { get; set; } = string.Empty;

    public KomgaReadProgress? Progress { get; set; }
}

/// <summary>
/// Ids removed since the cursor; <see cref="ReadProgress"/> holds the ids of books whose progress was removed (marked unread)
/// </summary>
public sealed class StripWolfSyncDeleted
{
    public List<string>? Series { get; set; }

    public List<string>? Books { get; set; }

    public List<string>? ReadProgress { get; set; }
}
