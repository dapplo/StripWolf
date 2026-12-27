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
using CommunityToolkit.Mvvm.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using StripWolf.Core.Resources;

namespace StripWolf.Core.Models;

/// <summary>
/// Represents a comic book in the local library
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields)]
public partial class Comic : ObservableObject
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    /// <summary>
    /// The book's id on the server this comic was downloaded from (Komga or StripWolf Server)
    /// </summary>
    [ObservableProperty]
    [property: Indexed]
    private string? _remoteBookId;

    /// <summary>
    /// The server's hash of the book file when it was downloaded (empty when the server has none)
    /// </summary>
    [ObservableProperty]
    [property: Indexed]
    private string? _remoteFileHash;

    /// <summary>
    /// The id of the book's series on the server it was downloaded from
    /// </summary>
    [ObservableProperty]
    [property: Indexed]
    private string? _remoteSeriesId;

    /// <summary>
    /// The id of the server (in the settings) this comic was downloaded from
    /// </summary>
    [ObservableProperty]
    [property: Indexed]
    private int? _serverId;

    /// <summary>
    /// The size of the book file on the server when it was downloaded (the server's sizeBytes, the local file can be
    /// converted). With <see cref="RemoteFileLastModified"/> it detects a replaced file when the server has no file hash.
    /// </summary>
    [ObservableProperty]
    private long? _remoteFileSize;

    /// <summary>
    /// The modification time of the book file on the server when it was downloaded (the server's fileLastModified, UTC).
    /// Not the book's lastModified, that also changes with metadata edits.
    /// </summary>
    [ObservableProperty]
    private DateTime? _remoteFileLastModified;

    /// <summary>
    /// The pages (0-based indexes, comma separated) that a StripWolf Server marks with <c>skip</c>: repeated pages such as a
    /// scanner's credit page, which the server's admin chose to leave out. Empty when the server marks none, null when it was
    /// never asked (Komga, a server without the feature, or a page count that doesn't match the local file). See
    /// <see cref="ServerSkippedPageList"/>.
    /// </summary>
    [ObservableProperty]
    private string? _serverSkippedPages;

    /// <summary>
    /// The user's bookmarks of this book were read from the StripWolf Server once, from then on its change log tells what changed
    /// </summary>
    public bool ServerBookmarksLoaded { get; set; }

    /// <summary>
    /// The book file on the server was replaced after the download, the local copy is outdated
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdateFromServer))]
    private bool _remoteFileReplaced;

    /// <summary>
    /// Title of the comic
    /// </summary>
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>
    /// Series name
    /// </summary>
    [ObservableProperty]
    private string? _seriesName;

    /// <summary>
    /// Issue number in the series
    /// </summary>
    [ObservableProperty]
    private float? _number;

    /// <summary>
    /// Summary or description of the comic
    /// </summary>
    [ObservableProperty]
    private string? _summary;

    /// <summary>
    /// Publisher name
    /// </summary>
    [ObservableProperty]
    private string? _publisher;

    /// <summary>
    /// Authors (comma-separated)
    /// </summary>
    [ObservableProperty]
    private string? _authors;

    /// <summary>
    /// Release date
    /// </summary>
    [ObservableProperty]
    private DateTime? _releaseDate;

    /// <summary>
    /// File path on the device
    /// </summary>
    [ObservableProperty]
    [property: Indexed]
    [NotifyPropertyChangedFor(nameof(IsPendingEpubConversion))]
    [NotifyPropertyChangedFor(nameof(LibraryPageStatusDisplay))]
    private string _filePath = string.Empty;

    /// <summary>
    /// The user's own file when <see cref="FilePath"/> is a converted copy of it (PDF, EPUB, solid CBR/CB7), null otherwise.
    /// Opening that file again finds this comic instead of converting and adding it once more.
    /// </summary>
    public string? SourcePath { get; set; }

    /// <summary>
    /// Total number of pages in the comic
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingProgress))]
    [NotifyPropertyChangedFor(nameof(HasReadingProgress))]
    [NotifyPropertyChangedFor(nameof(ReadingProgressDisplay))]
    [NotifyPropertyChangedFor(nameof(LibraryPageStatusDisplay))]
    private int _pageCount;

    /// <summary>
    /// File size in bytes
    /// </summary>
    [ObservableProperty]
    private long _fileSize;

    /// <summary>
    /// Cover image path (cached locally)
    /// </summary>
    [ObservableProperty]
    private string? _coverPath;

    /// <summary>
    /// When the comic was added to the library
    /// </summary>
    [ObservableProperty]
    private DateTime _addedDate = DateTime.UtcNow;

    /// <summary>
    /// Last time this comic was opened
    /// </summary>
    [ObservableProperty]
    private DateTime? _lastReadDate;

    /// <summary>
    /// Last time the reading progress was modified locally
    /// </summary>
    [ObservableProperty]
    private DateTime? _readProgressLastModified;

    /// <summary>
    /// The result of the last read progress synchronization with the server
    /// </summary>
    [ObservableProperty]
    private RemoteSyncState _syncState;

    /// <summary>
    /// Current page the user is on (0-indexed)
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingProgress))]
    [NotifyPropertyChangedFor(nameof(HasReadingProgress))]
    [NotifyPropertyChangedFor(nameof(ReadingProgressDisplay))]
    private int _currentPage;

    /// <summary>
    /// Whether the comic has been read completely
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReadingProgress))]
    [NotifyPropertyChangedFor(nameof(ReadingProgressDisplay))]
    private bool _isCompleted;

    /// <summary>
    /// Whether the comic is marked as a favorite
    /// </summary>
    [ObservableProperty]
    private bool _isFavorite;

    /// <summary>
    /// Whether the reader already suggested normal reading because guided reading doesn't recognise the panels of this
    /// comic well, the suggestion is shown only once per comic
    /// </summary>
    [ObservableProperty]
    private bool _guidedReadingHintAnswered;

    /// <summary>
    /// Reading progress as a value between 0 and 1
    /// </summary>
    [SQLite.Ignore]
    public double ReadingProgress => PageCount > 0 ? (double)CurrentPage / PageCount : 0;

    /// <summary>
    /// A server takes the last page of the file as read to the end, so it isn't told about it when this comic is only at that page because
    /// reading starts there (the cover is at the end of the file)
    /// </summary>
    [SQLite.Ignore]
    public bool CanSendReadingProgress => IsCompleted || CurrentPage < PageCount - 1;

    [SQLite.Ignore]
    public bool HasReadingProgress => !IsCompleted && CurrentPage > 0 && PageCount > 0;

    [SQLite.Ignore]
    public string ReadingProgressDisplay => IsConverting
        ? Loc.Instance.Converting
        : IsPendingEpubConversion
            ? Loc.Instance.NotConvertedYet
            : HasReadingProgress
                ? string.Format(Loc.Instance.PagesDisplay, Math.Min(CurrentPage + 1, PageCount), PageCount)
                : string.Format(Loc.Instance.TotalPagesDisplay, PageCount);

    /// <summary>
    /// Format of the comic file (CBZ, CBR)
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPendingEpubConversion))]
    [NotifyPropertyChangedFor(nameof(CanConvertNow))]
    [NotifyPropertyChangedFor(nameof(LibraryPageStatusDisplay))]
    private ComicFormat _format;

    /// <summary>
    /// Source of the comic (local, or downloaded from a server)
    /// </summary>
    [ObservableProperty]
    private ComicSource _source;

    /// <summary>
    /// Whether the comic is currently being deleted (in undo state)
    /// </summary>
    [property: SQLite.Ignore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpen))]
    private bool _isDeleting;

    /// <summary>
    /// Seconds remaining for undoing deletion
    /// </summary>
    [property: SQLite.Ignore]
    [ObservableProperty]
    private int _deletionSecondsRemaining;

    [property: SQLite.Ignore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpen))]
    [NotifyPropertyChangedFor(nameof(CanConvertNow))]
    [NotifyPropertyChangedFor(nameof(IsPendingEpubConversion))]
    [NotifyPropertyChangedFor(nameof(ReadingProgressDisplay))]
    [NotifyPropertyChangedFor(nameof(LibraryPageStatusDisplay))]
    private bool _isConverting;

    [SQLite.Ignore]
    public bool IsPendingEpubConversion =>
        !IsConverting &&
        Format == ComicFormat.Epub &&
        Path.GetExtension(FilePath).Equals(".epub", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The new version of the book is being downloaded from the server
    /// </summary>
    [property: SQLite.Ignore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpen))]
    [NotifyPropertyChangedFor(nameof(CanUpdateFromServer))]
    private bool _isUpdatingFromServer;

    [SQLite.Ignore]
    public bool CanOpen => !IsDeleting && !IsConverting && !IsUpdatingFromServer;

    /// <summary>
    /// The file was replaced on the server and the new version can be downloaded
    /// </summary>
    [SQLite.Ignore]
    public bool CanUpdateFromServer => RemoteFileReplaced && !IsUpdatingFromServer && !IsDeleting && !IsConverting;

    [SQLite.Ignore]
    public bool CanConvertNow => IsPendingEpubConversion && !IsConverting;

    [SQLite.Ignore]
    public string LibraryPageStatusDisplay => IsPendingEpubConversion
        ? Loc.Instance.NotConvertedYet
        : IsConverting
            ? Loc.Instance.Converting
            : string.Format(Loc.Instance.TotalPagesDisplay, PageCount);

    [SQLite.Ignore]
    public string FileSizeDisplay
    {
        get
        {
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            var unit = FileSize <= 0 ? 0 : Math.Min((int)Math.Log(FileSize, 1024), units.Length - 1);
            return $"{FileSize / Math.Pow(1024, unit):0.##} {units[unit]}";
        }
    }

    [SQLite.Ignore]
    public string FormatDisplay => Format.ToString().ToUpperInvariant();

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ReadingProgressDisplay));
        OnPropertyChanged(nameof(LibraryPageStatusDisplay));
        OnPropertyChanged(nameof(FormatDisplay));
    }
}

