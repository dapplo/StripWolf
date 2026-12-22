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

using SQLite;

namespace StripWolf.Core.Models;

/// <summary>
/// The barcode search result of a local comic (<see cref="StripWolf.Core.Services.ComicBarcodeService"/>): one row per searched comic.
/// A table of its own, not columns of <see cref="Comic"/>: the library saves whole Comic rows from objects loaded earlier, which
/// would wipe a result found meanwhile.
/// </summary>
public class ComicBarcode
{
    [PrimaryKey]
    public int ComicId { get; set; }

    /// <summary>
    /// The barcode as StripWolf Server stores it (<see cref="StripWolf.Formats.Identifiers.BarcodeResult.Stored"/>): 13 digits, then a
    /// space and the 2- or 5-digit add-on when there is one; null when nothing was found
    /// </summary>
    public string? Code { get; set; }

    /// <summary>
    /// The ISBN-13 when the barcode is one
    /// </summary>
    public string? Isbn { get; set; }

    /// <summary>
    /// The page (1-based) the barcode was found on, 0 when nothing was found
    /// </summary>
    public int Page { get; set; }

    /// <summary>
    /// The reader version (<c>ComicBarcodes.Version</c>) of the search: a "nothing found" of an older reader is searched again
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// The comic's ComicInfo.xml has a GTIN already, so its pages were not searched
    /// </summary>
    public bool FromComicInfo { get; set; }

    /// <summary>
    /// <see cref="Code"/> was read as text on <see cref="Page"/> (<c>ComicTextService</c>: the imprint page, or the digits under a
    /// barcode), not from the bars
    /// </summary>
    public bool FromText { get; set; }

    /// <summary>
    /// The version (<c>ImprintPages.Version</c>) of the text search of a comic without a readable barcode, 0 when its text was not
    /// searched
    /// </summary>
    public int TextVersion { get; set; }

    public long SearchedUtcTicks { get; set; }
}
