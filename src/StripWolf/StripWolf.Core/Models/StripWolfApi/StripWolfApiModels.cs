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

namespace StripWolf.Core.Models.StripWolfApi;

// The JSON of the StripWolf extension API (/api/stripwolf/v1/..., docs/stripwolf-api.md of StripWolf Server).
// Classes with settable properties (not records with constructors) like the Komga models: the source generated
// StripWolfJsonContext reads and writes them without reflection, and unknown properties of newer servers are ignored.

/// <summary>
/// <c>GET api/stripwolf/v1/capabilities</c>: tells a StripWolf Server apart from Komga, with its optional features and limits
/// </summary>
public sealed class StripWolfCapabilities
{
    /// <summary>
    /// The value of <see cref="Server"/> for StripWolf Server
    /// </summary>
    public const string ServerName = "StripWolf";

    /// <summary>
    /// Feature flag of <c>PUT api/stripwolf/v1/read-progress</c>
    /// </summary>
    public const string ReadProgressBatchFeature = "readProgressBatch";

    /// <summary>
    /// Feature flag of the pairing endpoints
    /// </summary>
    public const string PairingFeature = "pairing";

    /// <summary>
    /// Feature flag of <c>GET api/stripwolf/v1/sync</c> (incremental sync with a cursor)
    /// </summary>
    public const string SyncFeature = "sync";

    /// <summary>
    /// Feature flag of <c>POST api/stripwolf/v1/thumbnails</c> (several covers in one response)
    /// </summary>
    public const string ThumbnailBatchFeature = "thumbnailBatch";

    /// <summary>
    /// Covers per thumbnail batch when the server doesn't say (the documented limit)
    /// </summary>
    public const int DefaultThumbnailBatchMaxItems = 100;

    /// <summary>
    /// Items per read progress batch when the server doesn't say (the documented limit)
    /// </summary>
    public const int DefaultReadProgressBatchMaxItems = 1000;

    public string? Server { get; set; }

    public string? Version { get; set; }

    public int Api { get; set; }

    public List<string>? Features { get; set; }

    public StripWolfCapabilitiesLimits? Limits { get; set; }

    /// <summary>
    /// The server's public address, when it has one configured
    /// </summary>
    public string? PublicUrl { get; set; }

    public bool IsStripWolf => string.Equals(Server, ServerName, StringComparison.Ordinal);

    public bool HasFeature(string feature) => Features?.Contains(feature, StringComparer.Ordinal) == true;

    /// <summary>
    /// Items per read progress batch, within what the server allows
    /// </summary>
    public int ReadProgressBatchMaxItems => Limits?.ReadProgressBatchMaxItems is > 0 and var max
        ? Math.Min(max, DefaultReadProgressBatchMaxItems)
        : DefaultReadProgressBatchMaxItems;

    /// <summary>
    /// Covers per thumbnail batch, within what the server allows
    /// </summary>
    public int ThumbnailBatchMaxItems => Limits?.ThumbnailBatchMaxItems is > 0 and var max
        ? Math.Min(max, DefaultThumbnailBatchMaxItems)
        : DefaultThumbnailBatchMaxItems;
}

/// <summary>
/// The bounds of the StripWolf batch endpoints (only the ones StripWolf uses)
/// </summary>
public sealed class StripWolfCapabilitiesLimits
{
    public int ReadProgressBatchMaxItems { get; set; }

    public int ThumbnailBatchMaxItems { get; set; }

    public int SyncMaxLimit { get; set; }
}

/// <summary>
/// What StripWolf knows about the kind of a configured server
/// </summary>
public enum StripWolfServerKind
{
    /// <summary>
    /// Not asked yet, or the server could not be asked (offline, credentials refused)
    /// </summary>
    Unknown,

    /// <summary>
    /// Komga, or any other server without the StripWolf extension API
    /// </summary>
    Komga,

    /// <summary>
    /// StripWolf Server
    /// </summary>
    StripWolf
}

/// <summary>
/// Body of <c>PUT api/stripwolf/v1/read-progress</c>
/// </summary>
public sealed class ReadProgressBatchRequest
{
    public List<ReadProgressBatchItem> Items { get; set; } = [];
}

/// <summary>
/// One change: exactly one of <see cref="Page"/> (1-based), <see cref="Completed"/> true or <see cref="Deleted"/> true;
/// <see cref="Timestamp"/> is when it was made on this device (last writer wins on the server). Null values are not written.
/// </summary>
public sealed class ReadProgressBatchItem
{
    public string BookId { get; set; } = string.Empty;

    public int? Page { get; set; }

    public bool? Completed { get; set; }

    public bool? Deleted { get; set; }

    public DateTime Timestamp { get; set; }
}

/// <summary>
/// Answer of <c>PUT api/stripwolf/v1/read-progress</c>: one result per item, in request order
/// </summary>
public sealed class ReadProgressBatchResponse
{
    public List<ReadProgressBatchResult>? Results { get; set; }
}

/// <summary>
/// The outcome of one item, see <see cref="ReadProgressBatchStatus"/>. <see cref="Current"/> is the progress on the server
/// afterwards (null when unread).
/// </summary>
public sealed class ReadProgressBatchResult
{
    public string? BookId { get; set; }

    public string? Status { get; set; }

    public KomgaReadProgress? Current { get; set; }
}

/// <summary>
/// Values of <see cref="ReadProgressBatchResult.Status"/>
/// </summary>
public static class ReadProgressBatchStatus
{
    public const string Applied = "applied";
    public const string Stale = "stale";
    public const string NotFound = "notFound";
    public const string Invalid = "invalid";
}

/// <summary>
/// Body of <c>POST api/stripwolf/v1/pairing/redeem</c>
/// </summary>
public sealed class PairingRedeemRequest
{
    public string Code { get; set; } = string.Empty;

    public string? DeviceName { get; set; }
}

/// <summary>
/// Answer of a redeemed pairing. Holds the API key: never log or show it.
/// </summary>
public sealed class PairingRedeemResponse
{
    public string? BaseUrl { get; set; }

    public string? ApiKey { get; set; }

    public PairingRedeemUser? User { get; set; }

    public string? ServerName { get; set; }

    public string? ServerVersion { get; set; }
}

/// <summary>
/// The account a pairing connects to
/// </summary>
public sealed class PairingRedeemUser
{
    public string? Email { get; set; }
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

/// <summary>
/// Body of <c>POST api/stripwolf/v1/thumbnails</c>
/// </summary>
public sealed class ThumbnailBatchRequest
{
    public List<ThumbnailBatchRequestItem> Items { get; set; } = [];
}

/// <summary>
/// One cover: <see cref="Kind"/> is <c>series</c> or <c>book</c>, <see cref="Etag"/> the cover id the client already has
/// (the server then answers "unchanged" without the bytes). Null values are not written.
/// </summary>
public sealed class ThumbnailBatchRequestItem
{
    public const string SeriesKind = "series";
    public const string BookKind = "book";

    public string Kind { get; set; } = string.Empty;

    public string Id { get; set; } = string.Empty;

    public string? Etag { get; set; }
}
