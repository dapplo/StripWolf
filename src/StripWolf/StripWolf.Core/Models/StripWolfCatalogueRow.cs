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

using System.Diagnostics.CodeAnalysis;

namespace StripWolf.Core.Models;

/// <summary>
/// A row of the local catalogue as read back: the series or book as the server sent it (JSON)
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)]
public class StripWolfCatalogueRow
{
    public string Json { get; set; } = string.Empty;
}

/// <summary>
/// A series or book to store in the local catalogue: the JSON as the app reads it back, plus the columns it is looked up,
/// filtered and sorted by
/// </summary>
public sealed record StripWolfCatalogueItem(
    string Id,
    string ParentId,
    string LibraryId,
    string TitleFold,
    string SortKey,
    double NumberSort,
    string SearchText,
    bool Deleted,
    bool InProgress,
    long ReadTicks,
    long CreatedTicks,
    long ModifiedTicks,
    string Json);
