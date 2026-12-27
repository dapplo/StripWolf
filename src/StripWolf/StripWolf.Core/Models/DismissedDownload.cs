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
/// A book of a server the user doesn't want on the device: its download was cancelled, or the comic was deleted unread. The
/// automatic download of the next books (<see cref="Services.NextBooksService"/>) leaves it out until the user downloads it again.
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields)]
public class DismissedDownload
{
    /// <summary>
    /// Server and book in one (sqlite-net has no composite keys), two servers can use the same book id
    /// </summary>
    [PrimaryKey]
    public string Key { get; set; } = string.Empty;

    [Indexed]
    public int ServerId { get; set; }

    public string BookId { get; set; } = string.Empty;

    public static string GetKey(int serverId, string bookId) => $"{serverId}:{bookId}";
}
