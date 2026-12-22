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

/// <summary>What the online catalogues answered about a comic's code</summary>
public enum ComicLookupResult
{
    /// <summary>No catalogue knows the code</summary>
    Unknown = 0,

    /// <summary>The details are in <see cref="ComicLookup.Record"/></summary>
    Found = 1,

    /// <summary>Details were found, but a catalogue could not be asked: tried again later</summary>
    Partial = 2,

    /// <summary>Nothing was found and a catalogue could not be asked: tried again later</summary>
    Failed = 3
}

/// <summary>
/// The last catalogue lookup of a comic (<see cref="StripWolf.Core.Services.ComicLookupService"/>). A table of its own, like
/// <see cref="ComicBarcode"/>: the library saves whole Comic rows from objects loaded earlier.
/// </summary>
public class ComicLookup
{
    [PrimaryKey]
    public int ComicId { get; set; }

    /// <summary>The code asked about: ISBN-13 digits, or the UPC of a single issue ("0759606095582+00111")</summary>
    public string Code { get; set; } = string.Empty;

    public ComicLookupResult Result { get; set; }

    /// <summary>The merged details as JSON (<c>BookRecord</c>), null when nothing was found</summary>
    public string? Record { get; set; }

    /// <summary>The catalogues that knew the code, comma separated (<c>LookupSources</c>)</summary>
    public string? Sources { get; set; }

    /// <summary>The page of the comic in each of <see cref="Sources"/>, separated by spaces, "-" for a catalogue without one</summary>
    public string? Links { get; set; }

    /// <summary>How often the code was looked up without every catalogue answering</summary>
    public int Attempts { get; set; }

    public long LookedUpUtcTicks { get; set; }
}
