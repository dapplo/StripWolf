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

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// "Upload to server" in the comic information of any comic on the device (imported, or downloaded from a Komga or another
/// StripWolf Server): offered when a configured StripWolf Server lets the user
/// upload. Before sending anything it asks the server whether it has the comic already (the same file, ISBN or barcode number);
/// then it shows what it found, compares the comic with each book found (a rough quality check from page headers) and uploads
/// only after "Upload anyway", or "Replace on server" for one of them: a new book that hides the server's copy (deleting the new
/// book brings the old one back). One upload runs at a time; it goes on when the dialog is closed.
/// </summary>
public sealed partial class ServerUploadViewModel : ObservableObject
{
    private static readonly TimeSpan TargetsLifetime = TimeSpan.FromMinutes(5);

    private readonly ServerUploadService _uploadService;
    private IReadOnlyList<ServerUploadTarget>? _knownTargets;
    private DateTime _targetsRead;
    private Comic? _comic;
    private Comic? _uploadingComic;
    private ServerUploadFile? _checkedFile;
    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _compareCancellation;
    private int _prepareVersion;

    public ServerUploadViewModel(ServerUploadService uploadService)
    {
        _uploadService = uploadService;
    }

    /// <summary>The libraries the comic can be uploaded to</summary>
    public ObservableCollection<ServerUploadTarget> Targets { get; } = [];

    /// <summary>What the server already has, one entry per book with its quality comparison</summary>
    public ObservableCollection<ServerDuplicateItem> Duplicates { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private bool _isAvailable;

    [ObservableProperty]
    private bool _hasSeveralTargets;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(UploadAnywayCommand))]
    private ServerUploadTarget? _selectedTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanCancel))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(UploadAnywayCommand), nameof(CancelCommand))]
    private bool _isWorking;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string? _statusText;

    /// <summary>The upload waits for "Upload anyway": the server has the comic, or cannot tell</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanCancel))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(UploadAnywayCommand), nameof(CancelCommand))]
    private bool _isAskingToOverride;

    [ObservableProperty]
    private string? _overrideQuestion;

    /// <summary>The comic shown is another one than the one being uploaded</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isBusyWithOther;

    public bool CanStart => IsAvailable && SelectedTarget is not null && !IsWorking && !IsAskingToOverride && !IsBusyWithOther;

    public bool CanCancel => (IsWorking && !IsBusyWithOther) || IsAskingToOverride;

    /// <summary>Called when the comic information opens (or shows another comic); null when it closes</summary>
    public async Task PrepareAsync(Comic? comic)
    {
        var version = ++_prepareVersion;
        _comic = comic;
        if (IsWorking)
        {
            IsBusyWithOther = !ReferenceEquals(comic, _uploadingComic);
            return;
        }

        IsBusyWithOther = false;
        IsAskingToOverride = false;
        StopComparing();
        Duplicates.Clear();
        StatusText = null;
        ProgressPercent = 0;
        _checkedFile = null;
        // Any comic with its file on this device: imported here, or downloaded from a Komga or StripWolf Server
        if (comic is null || string.IsNullOrEmpty(comic.FilePath) || !File.Exists(comic.FilePath))
        {
            IsAvailable = false;
            return;
        }

        var targets = await GetTargetsAsync();
        if (version != _prepareVersion)
        {
            return;
        }

        var previous = SelectedTarget;
        Targets.Clear();
        // never back to the server it was downloaded from: it is there already
        foreach (var target in targets.Where(target => comic.Source != ComicSource.Server || comic.ServerId != target.Server.Id))
        {
            Targets.Add(target);
        }
        SelectedTarget = Targets.FirstOrDefault(target => target.Server.Id == previous?.Server.Id && target.LibraryId == previous.LibraryId)
                         ?? Targets.FirstOrDefault();
        HasSeveralTargets = Targets.Count > 1;
        IsAvailable = Targets.Count > 0;
    }

    private async Task<IReadOnlyList<ServerUploadTarget>> GetTargetsAsync()
    {
        if (_knownTargets is not null && DateTime.UtcNow - _targetsRead < TargetsLifetime)
        {
            return _knownTargets;
        }

        try
        {
            _knownTargets = await _uploadService.GetTargetsAsync();
            _targetsRead = DateTime.UtcNow;
            return _knownTargets;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Upload targets could not be read: {ex.Message}");
            return [];
        }
    }

    /// <summary>Checks the server for the comic, then uploads it when nothing was found</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (_comic is not { } comic || SelectedTarget is not { } target)
        {
            return;
        }

        await RunAsync(comic, target, async token =>
        {
            var file = await _uploadService.DescribeAsync(comic, Reporter(), token);
            if (target.MaxFileBytes > 0 && file.Size > target.MaxFileBytes)
            {
                Finish(Loc.Instance.UploadTooLarge);
                return;
            }

            ShowStage(new ServerUploadProgress(ServerUploadStage.Checking, 0));
            var duplicates = await _uploadService.CheckAsync(target, file, token);
            if (duplicates is { Count: 0 })
            {
                await UploadAsync(target, file, token);
                return;
            }

            // The server has the comic already, or could not tell: the user decides
            _checkedFile = file;
            StopComparing();
            Duplicates.Clear();
            foreach (var duplicate in duplicates ?? [])
            {
                Duplicates.Add(new ServerDuplicateItem(duplicate, ReplaceAsync) { IsComparing = true });
            }
            OverrideQuestion = duplicates is null ? Loc.Instance.UploadCannotCheck : Loc.Instance.UploadDuplicatesFound;
            StatusText = null;
            IsProgressIndeterminate = false;
            IsAskingToOverride = true;
        });

        if (IsAskingToOverride && _checkedFile is { } checkedFile && Duplicates.Count > 0)
        {
            // while the user reads the list: not part of the upload, so Cancel or a choice stops it
            StopComparing();
            _compareCancellation = new CancellationTokenSource();
            await CompareAsync(target, checkedFile, [.. Duplicates], _compareCancellation.Token);
        }
    }

    private void StopComparing()
    {
        _compareCancellation?.Cancel();
        _compareCancellation?.Dispose();
        _compareCancellation = null;
    }

    /// <summary>Compares the comic with each book found, one after the other; the same file needs no comparison</summary>
    private async Task CompareAsync(ServerUploadTarget target, ServerUploadFile file, IReadOnlyList<ServerDuplicateItem> items, CancellationToken token)
    {
        foreach (var item in items)
        {
            if (item.IsSameFile)
            {
                item.IsComparing = false;
                continue;
            }

            try
            {
                item.Show(await _uploadService.CompareAsync(target, file, item.Duplicate, token));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Logger.Warning($"Comparing {file.Path} with book {item.Duplicate.Book.Id} failed: {ex.Message}");
                item.IsComparing = false;
            }
        }
    }

    /// <summary>"Replace on server": uploads the comic as the replacement of that book</summary>
    private async Task ReplaceAsync(ServerDuplicateItem item)
    {
        if (_comic is not { } comic || SelectedTarget is not { } target || _checkedFile is not { } file || item.Check is not { CanReplace: true } check)
        {
            return;
        }

        IsAskingToOverride = false;
        StopComparing();
        Duplicates.Clear();
        await RunAsync(comic, target, async token =>
        {
            var result = await _uploadService.ReplaceAsync(target, file, check, Reporter(), token);
            Finish(result.Outcome switch
            {
                ServerUploadOutcome.Stored => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadReplaced, item.Title),
                ServerUploadOutcome.StillStoring => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadStillStoring, target.DisplayName),
                _ => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadFailed, result.Error),
            });
        });
    }

    [RelayCommand(CanExecute = nameof(IsAskingToOverride))]
    private async Task UploadAnywayAsync()
    {
        if (_comic is not { } comic || SelectedTarget is not { } target || _checkedFile is not { } file)
        {
            return;
        }

        IsAskingToOverride = false;
        StopComparing();
        Duplicates.Clear();
        await RunAsync(comic, target, token => UploadAsync(target, file, token));
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (IsAskingToOverride)
        {
            IsAskingToOverride = false;
            StopComparing();
            Duplicates.Clear();
            _checkedFile = null;
            return;
        }

        _cancellation?.Cancel();
    }

    private async Task RunAsync(Comic comic, ServerUploadTarget target, Func<CancellationToken, Task> work)
    {
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        _uploadingComic = comic;
        IsWorking = true;
        try
        {
            await work(_cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Finish(Loc.Instance.UploadCancelled);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Uploading {comic.FilePath} to {target.DisplayName} failed: {ex.Message}");
            Finish(string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadFailed, ex.Message));
        }
        finally
        {
            IsWorking = false;
            _uploadingComic = null;
            if (IsBusyWithOther)
            {
                // the dialog shows another comic now: offer the upload for that one
                await PrepareAsync(_comic);
            }
        }
    }

    private async Task UploadAsync(ServerUploadTarget target, ServerUploadFile file, CancellationToken token)
    {
        var result = await _uploadService.UploadAsync(target, file, Reporter(), token);
        Finish(result.Outcome switch
        {
            ServerUploadOutcome.Stored => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadDone, target.DisplayName),
            ServerUploadOutcome.StillStoring => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadStillStoring, target.DisplayName),
            _ => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadFailed, result.Error),
        });
    }

    private void Finish(string text)
    {
        IsProgressIndeterminate = false;
        ProgressPercent = 0;
        StatusText = text;
    }

    private Progress<ServerUploadProgress> Reporter() => new(ShowStage);

    private void ShowStage(ServerUploadProgress progress)
    {
        IsProgressIndeterminate = progress.Stage is ServerUploadStage.Checking or ServerUploadStage.Storing;
        ProgressPercent = Math.Clamp(progress.Fraction * 100, 0, 100);
        StatusText = progress.Stage switch
        {
            ServerUploadStage.Hashing => Loc.Instance.UploadHashing,
            ServerUploadStage.Checking => Loc.Instance.UploadChecking,
            ServerUploadStage.Uploading => string.Format(CultureInfo.CurrentCulture, Loc.Instance.UploadUploading, (int)ProgressPercent),
            _ => Loc.Instance.UploadStoring,
        };
    }

    /// <summary>"Series – Title (same file, same ISBN)"</summary>
    internal static string Describe(UploadDuplicateDto duplicate)
    {
        var book = duplicate.Book;
        var title = string.IsNullOrWhiteSpace(book.Metadata?.Title) ? book.Name : book.Metadata.Title;
        var name = string.IsNullOrWhiteSpace(book.SeriesTitle) || string.Equals(book.SeriesTitle, title, StringComparison.Ordinal)
            ? title
            : $"{book.SeriesTitle} – {title}";
        var reasons = string.Join(", ", (duplicate.Reasons ?? []).Select(reason => reason switch
        {
            UploadDuplicateReasons.File => Loc.Instance.UploadReasonFile,
            UploadDuplicateReasons.Isbn => Loc.Instance.UploadReasonIsbn,
            _ => Loc.Instance.UploadReasonGtin,
        }));
        return reasons.Length == 0 ? name : $"{name} ({reasons})";
    }
}
