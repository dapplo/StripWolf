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
