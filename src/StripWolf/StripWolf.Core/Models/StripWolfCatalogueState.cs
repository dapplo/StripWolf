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
using System.Diagnostics.CodeAnalysis;

namespace StripWolf.Core.Models;

/// <summary>
/// The state of the local catalogue of a StripWolf Server (the copy of its series and books the app browses and searches
/// without asking the server): where the change log continues and how far a full pass got. Komga servers have no entry.
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields)]
public class StripWolfCatalogueState
{
    [PrimaryKey]
    public int ServerId { get; set; }

    /// <summary>
    /// Address and account the catalogue belongs to: after either changed it is dropped and filled again
    /// </summary>
    public string ServerKey { get; set; } = string.Empty;

    /// <summary>
    /// The change log position the catalogue is current with (valid once <see cref="IsComplete"/>)
    /// </summary>
    public long Cursor { get; set; }

    /// <summary>
    /// True once a full pass finished: only then the catalogue is used for browsing. A later full pass (after the server
    /// asked for a resync) keeps the old catalogue in use until it is done.
    /// </summary>
    public bool IsComplete { get; set; }

    /// <summary>
    /// The number of the current (or last) full pass: rows written by an older pass are removed when a pass finishes
    /// </summary>
    public int Generation { get; set; }

    /// <summary>
    /// The token of the next page of an unfinished full pass, so a lost connection continues where it stopped
    /// </summary>
    public string? Continuation { get; set; }

    /// <summary>
    /// The cursor of the unfinished full pass, taken over as <see cref="Cursor"/> when it finishes
    /// </summary>
    public long PassCursor { get; set; }

    /// <summary>
    /// The server's libraries (JSON of <c>List&lt;KomgaLibrary&gt;</c>), for browsing without a connection
    /// </summary>
    public string? LibrariesJson { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
