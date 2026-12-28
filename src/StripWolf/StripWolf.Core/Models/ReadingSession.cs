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
using SQLite;

namespace StripWolf.Core.Models;

/// <summary>
/// One time a comic was read on this device. It keeps what the history shows, so it outlives the comic: many are removed once they are read.
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields)]
public class ReadingSession
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public int ComicId { get; set; }

    /// <summary>
    /// The server and book the comic came from, null for a comic without a server
    /// </summary>
    public int? ServerId { get; set; }

    /// <inheritdoc cref="ServerId"/>
    public string? BookId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? SeriesName { get; set; }

    public long StartedUtcTicks { get; set; }

    [Indexed]
    public long EndedUtcTicks { get; set; }

    /// <summary>
    /// 1-based, as shown
    /// </summary>
    public int FromPage { get; set; }

    /// <inheritdoc cref="FromPage"/>
    public int ToPage { get; set; }

    public bool Completed { get; set; }
}
