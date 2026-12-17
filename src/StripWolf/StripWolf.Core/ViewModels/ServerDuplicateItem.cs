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
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using StripWolf.Formats.Quality;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// One book the server has already, in the upload's duplicate list: what it is, how the comic on the device compares with it (a rough
/// check from page headers: resolution, pages, bytes per page) and, when the user may, "Replace on server".
/// </summary>
public sealed partial class ServerDuplicateItem : ObservableObject
{
    private readonly Func<ServerDuplicateItem, Task> _replace;

    public ServerDuplicateItem(UploadDuplicateDto duplicate, Func<ServerDuplicateItem, Task> replace)
    {
        Duplicate = duplicate;
        _replace = replace;
        Title = ServerUploadViewModel.Describe(duplicate);
        IsSameFile = duplicate.Reasons?.Contains(UploadDuplicateReasons.File) == true;
    }

    public UploadDuplicateDto Duplicate { get; }

    /// <summary>"Series – Title (same ISBN)"</summary>
    public string Title { get; }

    /// <summary>The server has this very file: nothing to compare or replace</summary>
    public bool IsSameFile { get; }

    /// <summary>The comparison, once it is done</summary>
    public ServerCopyCheck? Check { get; private set; }

    [ObservableProperty]
    private bool _isComparing;

    [ObservableProperty]
    private string? _thisCopy;

    [ObservableProperty]
    private string? _serverCopy;

    [ObservableProperty]
    private string? _verdict;

    /// <summary>Colour of <see cref="Verdict"/>: green when the device's copy looks better, orange when worse, grey otherwise</summary>
    [ObservableProperty]
    private IBrush _verdictColor = Neutral;

    private static readonly IBrush Neutral = new ImmutableSolidColorBrush(Colors.Gray);
    private static readonly IBrush Good = new ImmutableSolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
    private static readonly IBrush Warning = new ImmutableSolidColorBrush(Color.FromRgb(0xE6, 0x51, 0x00));

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReplaceCommand))]
    private bool _canReplace;

    public bool HasComparison => ThisCopy is not null || ServerCopy is not null;

    partial void OnThisCopyChanged(string? value) => OnPropertyChanged(nameof(HasComparison));

    partial void OnServerCopyChanged(string? value) => OnPropertyChanged(nameof(HasComparison));

    [RelayCommand(CanExecute = nameof(CanReplace))]
    private Task ReplaceAsync() => _replace(this);

    /// <summary>Shows the outcome of <see cref="ServerUploadService.CompareAsync(ServerUploadTarget, ServerUploadFile, UploadDuplicateDto, CancellationToken)"/></summary>
    public void Show(ServerCopyCheck check)
    {
        Check = check;
        IsComparing = false;
        ThisCopy = string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadThisCopy, DescribeQuality(check.Comparison.Candidate));
        ServerCopy = string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadServerCopy, DescribeQuality(check.Comparison.Existing));
        Verdict = DescribeVerdict(check.Comparison);
        VerdictColor = check.Comparison.Verdict switch
        {
            CopyQualityVerdicts.Better => Good,
            CopyQualityVerdicts.Worse => Warning,
            _ => Neutral,
        };
        CanReplace = check.CanReplace;
    }

    /// <summary>"1988 × 3056 px, 24 pages, 420 KB per page, JPEG, 10.1 MB"; "unknown" when the copy could not be measured</summary>
    internal static string DescribeQuality(BookQuality? quality)
    {
        if (quality is null)
        {
            return Loc.Instance.UploadQualityUnknown;
        }

        var parts = new List<string>();
        if (quality.Pixels > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, "{0} × {1} px", quality.Width, quality.Height));
        }
        parts.Add(string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadQualityPages, quality.Pages));
        if (quality.BytesPerPage > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadQualityPerPage, FormatBytes(quality.BytesPerPage)));
        }
        if (ImageType(quality.MediaType) is { } type)
        {
            parts.Add(type);
        }
        if (quality.FileSize > 0)
        {
            parts.Add(FormatBytes(quality.FileSize));
        }
        return string.Join(", ", parts);
    }

    internal static string DescribeVerdict(CopyComparison comparison)
    {
        var reason = comparison.Reason switch
        {
            CopyQualityReasons.HigherResolution => Loc.Instance.UploadQualityHigherResolution,
            CopyQualityReasons.LessCompressed => Loc.Instance.UploadQualityLessCompressed,
            CopyQualityReasons.LowerResolution => Loc.Instance.UploadQualityLowerResolution,
            CopyQualityReasons.MoreCompressed => Loc.Instance.UploadQualityMoreCompressed,
            CopyQualityReasons.FewerPages => Loc.Instance.UploadQualityFewerPages,
            CopyQualityReasons.Pdf => Loc.Instance.UploadQualityPdf,
            CopyQualityReasons.NoSizes => Loc.Instance.UploadQualityNoSizes,
            _ => null,
        };
        var verdict = comparison.Verdict switch
        {
            CopyQualityVerdicts.Better => Loc.Instance.UploadQualityBetter,
            CopyQualityVerdicts.Worse => Loc.Instance.UploadQualityWorse,
            CopyQualityVerdicts.Same => Loc.Instance.UploadQualitySame,
            _ => Loc.Instance.UploadQualityCannotCompare,
        };
        return reason is null ? verdict : $"{verdict} ({reason})";
    }

    private static string? ImageType(string? mediaType) => mediaType?.ToLowerInvariant() switch
    {
        null or "" => null,
        "image/jpeg" => "JPEG",
        "image/png" => "PNG",
        "image/webp" => "WebP",
        "image/gif" => "GIF",
        "image/avif" => "AVIF",
        "image/jxl" => "JPEG XL",
        "image/bmp" => "BMP",
        var other => other.StartsWith("image/", StringComparison.Ordinal) ? other["image/".Length..].ToUpperInvariant() : other,
    };

    private static string FormatBytes(long bytes)
    {
        string[] suffix = ["B", "KB", "MB", "GB", "TB"];
        if (bytes <= 0)
        {
            return "0 B";
        }
        var i = Math.Min((int)Math.Floor(Math.Log(bytes, 1024)), suffix.Length - 1);
        return string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", bytes / Math.Pow(1024, i), suffix[i]);
    }
}
