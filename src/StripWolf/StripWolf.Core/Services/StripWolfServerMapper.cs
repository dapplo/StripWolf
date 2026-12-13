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

using System.Globalization;
using StripWolf.Core.Models.Komga;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Core.Services;

/// <summary>
/// The StripWolf Server adapter: maps the server's own types (from Dapplo.StripWolf.Server.Contracts) into the app's models of a
/// server book, series and read progress. The Komga path reads Komga's JSON straight into those models and never comes here.
/// </summary>
internal static class StripWolfServerMapper
{
    public static KomgaBook ToBook(BookDto book) => new()
    {
        Id = book.Id,
        SeriesId = book.SeriesId,
        SeriesTitle = book.SeriesTitle,
        LibraryId = book.LibraryId,
        Name = book.Name,
        Url = book.Url,
        Number = book.Number,
        Created = book.Created,
        LastModified = book.LastModified,
        FileLastModified = book.FileLastModified,
        SizeBytes = book.SizeBytes,
        Size = book.Size,
        Media = book.Media is { } media
            ? new KomgaMedia
            {
                Status = media.Status,
                MediaType = media.MediaType,
                PagesCount = media.PagesCount,
                Comment = media.Comment,
                EpubDivinaCompatible = media.EpubDivinaCompatible
            }
            : null,
        Metadata = book.Metadata is { } metadata ? ToBookMetadata(metadata) : null,
        ReadProgress = ToReadProgress(book.ReadProgress),
        Deleted = book.Deleted,
        FileHash = book.FileHash,
        Oneshot = book.Oneshot,
        ThumbnailId = book.ThumbnailId
    };

    public static KomgaSeries ToSeries(SeriesDto series) => new()
    {
        Id = series.Id,
        LibraryId = series.LibraryId,
        Name = series.Name,
        Url = series.Url,
        Created = series.Created,
        LastModified = series.LastModified,
        FileLastModified = series.FileLastModified,
        BooksCount = series.BooksCount,
        BooksReadCount = series.BooksReadCount,
        BooksUnreadCount = series.BooksUnreadCount,
        BooksInProgressCount = series.BooksInProgressCount,
        Metadata = series.Metadata is { } metadata ? ToSeriesMetadata(metadata) : null,
        Deleted = series.Deleted,
        Oneshot = series.Oneshot,
        ThumbnailId = series.ThumbnailId
    };

    public static KomgaReadProgress? ToReadProgress(ReadProgressDto? progress) => progress is null
        ? null
        : new KomgaReadProgress
        {
            Page = progress.Page,
            Completed = progress.Completed,
            ReadDate = progress.ReadDate == default ? null : progress.ReadDate,
            Created = progress.Created,
            LastModified = progress.LastModified,
            DeviceId = progress.DeviceId,
            DeviceName = progress.DeviceName
        };

    private static KomgaBookMetadata ToBookMetadata(BookMetadataDto metadata) => new()
    {
        Title = metadata.Title,
        TitleLock = metadata.TitleLock,
        Summary = metadata.Summary,
        SummaryLock = metadata.SummaryLock,
        Number = metadata.Number,
        NumberLock = metadata.NumberLock,
        NumberSort = metadata.NumberSort,
        NumberSortLock = metadata.NumberSortLock,
        ReleaseDate = metadata.ReleaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ReleaseDateLock = metadata.ReleaseDateLock,
        Authors = (metadata.Authors ?? []).Select(author => new KomgaAuthor { Name = author.Name, Role = author.Role }).ToList(),
        AuthorsLock = metadata.AuthorsLock,
        Tags = [.. metadata.Tags ?? []],
        TagsLock = metadata.TagsLock,
        Isbn = metadata.Isbn,
        IsbnLock = metadata.IsbnLock,
        Links = (metadata.Links ?? []).Select(link => new KomgaWebLink { Label = link.Label, Url = link.Url }).ToList(),
        LinksLock = metadata.LinksLock,
        Created = metadata.Created,
        LastModified = metadata.LastModified
    };

    private static KomgaSeriesMetadata ToSeriesMetadata(SeriesMetadataDto metadata) => new()
    {
        Status = metadata.Status,
        StatusLock = metadata.StatusLock,
        Title = metadata.Title,
        TitleLock = metadata.TitleLock,
        TitleSort = metadata.TitleSort,
        TitleSortLock = metadata.TitleSortLock,
        Summary = metadata.Summary,
        SummaryLock = metadata.SummaryLock,
        ReadingDirection = string.IsNullOrEmpty(metadata.ReadingDirection) ? null : metadata.ReadingDirection,
        ReadingDirectionLock = metadata.ReadingDirectionLock,
        Publisher = metadata.Publisher,
        PublisherLock = metadata.PublisherLock,
        AgeRating = metadata.AgeRating,
        AgeRatingLock = metadata.AgeRatingLock,
        Language = metadata.Language,
        LanguageLock = metadata.LanguageLock,
        Genres = [.. metadata.Genres ?? []],
        GenresLock = metadata.GenresLock,
        Tags = [.. metadata.Tags ?? []],
        TagsLock = metadata.TagsLock,
        TotalBookCount = metadata.TotalBookCount,
        TotalBookCountLock = metadata.TotalBookCountLock,
        SharingLabels = [.. metadata.SharingLabels ?? []],
        SharingLabelsLock = metadata.SharingLabelsLock,
        Links = (metadata.Links ?? []).Select(link => new KomgaWebLink { Label = link.Label, Url = link.Url }).ToList(),
        LinksLock = metadata.LinksLock,
        AlternateTitles = (metadata.AlternateTitles ?? [])
            .Select(alternateTitle => new KomgaAlternateTitle { Label = alternateTitle.Label, Title = alternateTitle.Title })
            .ToList(),
        AlternateTitlesLock = metadata.AlternateTitlesLock,
        Created = metadata.Created,
        LastModified = metadata.LastModified
    };
}
