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
using System.Globalization;
using SQLite;

namespace StripWolf.Core.Models;

/// <summary>
/// What a reader can mark
/// </summary>
public enum ReadingMarkKind
{
    /// <summary>
    /// A book or a series the reader still wants to read
    /// </summary>
    WantToRead = 0,

    /// <summary>
    /// A series the reader doesn't go on with now: it stays out of "Continue reading" and "Up next" until they read in it again
    /// </summary>
    SetAside = 1
}

/// <summary>
/// The book or series a <see cref="ReadingMark"/> is for. Comics of a StripWolf Server go by the server's ids, so the library and the
/// server's catalogue show the same marks; all others by the comic, and by the name of their series.
/// </summary>
public sealed record ReadingTarget
{
    public int? ServerId { get; private init; }
    public string? BookId { get; private init; }
    public string? SeriesId { get; private init; }
    public int? ComicId { get; private init; }

    /// <summary>
    /// Unique among all targets
    /// </summary>
    public string Key { get; private init; } = string.Empty;

    public bool IsSeries { get; private init; }

    public static ReadingTarget ServerBook(int serverId, string bookId) =>
        new() { ServerId = serverId, BookId = bookId, Key = string.Create(CultureInfo.InvariantCulture, $"server:{serverId}:book:{bookId}") };

    public static ReadingTarget ServerSeries(int serverId, string seriesId) =>
        new() { ServerId = serverId, SeriesId = seriesId, IsSeries = true, Key = string.Create(CultureInfo.InvariantCulture, $"server:{serverId}:series:{seriesId}") };

    public static ReadingTarget LocalComic(int comicId) =>
        new() { ComicId = comicId, Key = string.Create(CultureInfo.InvariantCulture, $"comic:{comicId}") };

    /// <summary>
    /// A series on this device, by its name as the library groups it (case and repeated spaces make no difference)
    /// </summary>
    public static ReadingTarget LocalSeries(string name) =>
        new() { IsSeries = true, Key = "series:" + string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant() };
}

/// <summary>
/// A mark of the reader on a book or a series, kept on this device and synced with a StripWolf Server when it is for a book or series there
/// (<see cref="Services.ReadingMarkService"/>). That reading ended a mark is not stored, it is compared with the read dates.
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields)]
public class ReadingMark
{
    /// <summary>
    /// Kind and target, see <see cref="CreateKey"/>
    /// </summary>
    [PrimaryKey]
    public string Key { get; set; } = string.Empty;

    /// <inheritdoc cref="ReadingTarget.Key"/>
    public string TargetKey { get; set; } = string.Empty;

    public ReadingMarkKind Kind { get; set; }

    /// <summary>
    /// Only for a book or series of a StripWolf Server, with <see cref="BookId"/> or <see cref="SeriesId"/>
    /// </summary>
    [Indexed]
    public int? ServerId { get; set; }

    public string? BookId { get; set; }

    public string? SeriesId { get; set; }

    /// <summary>
    /// The last change: on a server the newest change of a mark wins
    /// </summary>
    public long ChangedUtcTicks { get; set; }

    /// <summary>
    /// Taken away, but the server doesn't know yet
    /// </summary>
    public bool Removed { get; set; }

    /// <summary>
    /// Changed here and not sent to its server
    /// </summary>
    public bool Pending { get; set; }

    public static string CreateKey(ReadingMarkKind kind, ReadingTarget target) => (kind == ReadingMarkKind.WantToRead ? "want:" : "aside:") + target.Key;
}
