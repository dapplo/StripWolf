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
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Helping;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using StripWolf.Core.TextRecognition;
using StripWolf.Helpers;

namespace StripWolf.Core.ViewModels;

/// <summary>A folder of the server and where it is on this computer</summary>
public sealed partial class ServerHelperFolder(string? library, string server, string? local) : ObservableObject
{
    public string Label { get; } = library ?? server;
    public string Server { get; } = server;
    public string? Library { get; } = library;

    [ObservableProperty]
    private string _local = local ?? "";

    /// <summary>Why the folder can't be used, null when it can</summary>
    [ObservableProperty]
    private string? _problem;
}

/// <summary>One of the searches running side by side</summary>
public sealed record ServerHelperSearch(string Step, string? File);

/// <summary>A speed as the settings show it</summary>
public sealed record ServerHelperSpeed(string Value, string Label);

/// <summary>The part "Help a server" of the settings: pairing, folders, speed, and what the helper does at this moment</summary>
public sealed partial class ServerHelperViewModel : ViewModelBase
{
    private readonly ServerHelperService _helper;
    private readonly SettingsService _settings;
    private readonly TextRecognitionService _recognition;
    private readonly TimeProvider _clock;

    /// <summary>The step the folders were asked for, null when the server did not answer</summary>
    private HelperSetupStep? _foldersFor;
    private long _foldersAsked;
    private bool _refreshing;

    public ServerHelperViewModel(ServerHelperService helper, SettingsService settings, TextRecognitionService recognition, TimeProvider clock)
    {
        _helper = helper;
        _settings = settings;
        _recognition = recognition;
        _clock = clock;
    }

    private static Loc Text => Loc.Instance;

    /// <summary>The server is asked for its folders again after it did not answer</summary>
    private static readonly TimeSpan AskFoldersAgain = TimeSpan.FromSeconds(30);

    // Pairing

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    private string _address = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    private string _code = "";

    /// <summary>Also read imprint pages; the text recognition is downloaded for it</summary>
    [ObservableProperty]
    private bool _readText = true;

    public bool CanReadText => _recognition.IsSupported;

    public string ReadTextHint => Format(Text.HelpServerReadTextHint, Math.Round(_recognition.InstalledSize / 1_000_000.0));

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand), nameof(PauseOrResumeCommand), nameof(SaveFoldersCommand), nameof(LeaveCommand))]
    private bool _isBusy;

    // State

    /// <summary>No server yet</summary>
    [ObservableProperty]
    private bool _isUnpaired = true;

    /// <summary>The folders are known, so it helps (or is paused)</summary>
    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string? _heading;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private string? _phase;

    /// <summary>What to do about the phase, such as which program to update</summary>
    [ObservableProperty]
    private string? _phaseHint;

    [ObservableProperty]
    private string? _done;

    [ObservableProperty]
    private string? _pace;

    [ObservableProperty]
    private string? _source;

    [ObservableProperty]
    private string? _pauseLabel;

    [ObservableProperty]
    private string? _textStatus;

    [ObservableProperty]
    private IReadOnlyList<string> _left = [];

    [ObservableProperty]
    private IReadOnlyList<ServerHelperSearch> _searches = [];

    [ObservableProperty]
    private IReadOnlyList<string> _last = [];

    /// <summary>The MB read in each of the last minutes, the oldest first</summary>
    [ObservableProperty]
    private IReadOnlyList<double> _minutes = [];

    [ObservableProperty]
    private IReadOnlyList<ServerHelperSpeed> _speeds = [];

    [ObservableProperty]
    private ServerHelperSpeed? _selectedSpeed;

    [ObservableProperty]
    private bool _overInternet;

    // Folders

    public ObservableCollection<ServerHelperFolder> Folders { get; } = [];

    [ObservableProperty]
    private string? _foldersMessage;

    [ObservableProperty]
    private bool _isLeaving;

    /// <summary>The view is shown; it calls <see cref="Refresh"/> as long as it is</summary>
    public void Show()
    {
        if (Address.Length == 0)
        {
            Address = _helper.State.Server
                ?? _settings.LoadSettings().Servers.FirstOrDefault(server => server.Type == ServerType.StripWolf)?.BaseUrl ?? "";
        }
        IsLeaving = false;
        Refresh();
    }

    /// <summary>Takes over what the helper does now</summary>
    public void Refresh()
    {
        var state = _helper.State;
        _refreshing = true;
        try
        {
            IsUnpaired = state.Step == HelperSetupStep.Pair;
            IsRunning = state.Step == HelperSetupStep.Run;
            Heading = IsUnpaired ? null : Format(Text.HelpServerOf, Host(state.Server));
            Problem = ProblemText(state.Problem);
            Phase = state.Paused ? Text.HelpServerPhasePaused : PhaseText(state.Phase);
            PhaseHint = state.Phase switch
            {
                HelperPhase.OtherVersion => Format(state.Fit == HelperFit.ServerOlder ? Text.HelpServerUpdateServer : Text.HelpServerUpdateApp, state.ServerVersion?.Split('+')[0] ?? "?"),
                HelperPhase.ServerPaused => Text.HelpServerPausedThereHint,
                HelperPhase.NotAllowedHere => Text.HelpServerAwayHint,
                _ => null
            };
            PauseLabel = state.Paused ? Text.HelpServerResume : Text.HelpServerPause;
            var progress = state.Progress;
            Done = Format(Text.HelpServerDone, progress.Books, progress.Codes);
            Pace = state.BytesPerSecond is { } rate
                ? Format(Text.HelpServerPace, state.BooksPerMinute ?? 0, rate / 1_000_000, (state.ReadingShare ?? 0) * 100)
                : null;
            Source = progress.Reading.Bytes == 0 ? null
                : progress.Reading.FromServer == 0 ? Text.HelpServerFromFolders
                : Format(Text.HelpServerThroughServer, progress.Reading.FromServer / 1_000_000.0, progress.Reading.Bytes / 1_000_000.0);
            TextStatus = _helper.ReadsText ? TextRecognitionText() : null;
            if (state.Now.Waiting is { } waiting)
            {
                var open = waiting.Where(library => library.Barcodes + library.Texts > 0).Select(library => Format(Text.HelpServerLeftIn, library.Name, library.Barcodes + library.Texts)).ToList();
                Left = Same(Left, open.Count == 0 ? [Text.HelpServerNothingLeft] : open);
            }
            else
            {
                Left = Same(Left, []);
            }
            Searches = Same(Searches, [.. state.Now.Searches.Select(search => search is null
                ? new ServerHelperSearch(Text.HelpServerStepFree, null)
                : new ServerHelperSearch(search.Step switch
                {
                    HelperStep.Barcode => Text.HelpServerStepBarcode,
                    HelperStep.Text => Text.HelpServerStepText,
                    _ => Text.HelpServerStepReading
                }, search.File))]);
            Last = Same(Last, [.. progress.Last.Select(book => $"{book.File}: {book.Code ?? Text.HelpServerNoCode}")]);
            Minutes = Same(Minutes, [.. state.Minutes.Select(minute => minute.Bytes / 1_000_000.0)]);
            RefreshSpeeds(state.Speed);
            OverInternet = _helper.HelpsOverInternet;
            OnPropertyChanged(nameof(ReadTextHint));
        }
        finally
        {
            _refreshing = false;
        }
        if (_foldersFor != state.Step && (_foldersFor is not null || _foldersAsked == 0 || state.Step == HelperSetupStep.Pair || _clock.GetElapsedTime(_foldersAsked) >= AskFoldersAgain))
        {
            _foldersFor = state.Step;
            _foldersAsked = _clock.GetTimestamp();
            Folders.Clear();
            FoldersMessage = null;
            if (state.Step != HelperSetupStep.Pair)
            {
                _ = LoadFoldersAsync();
            }
        }
    }

    private void RefreshSpeeds(string speed)
    {
        ServerHelperSpeed[] speeds = [new(SearchSpeeds.Quiet, Text.HelpServerSpeedQuiet), new(SearchSpeeds.Balanced, Text.HelpServerSpeedBalanced), new(SearchSpeeds.Fast, Text.HelpServerSpeedFast)];
        Speeds = Same(Speeds, speeds);
        if (SelectedSpeed?.Value != speed || !Speeds.Contains(SelectedSpeed))
        {
            SelectedSpeed = Speeds.First(known => known.Value == speed);
        }
    }

    /// <summary>The list as it is when nothing changed, so the view does not build it anew every second</summary>
    private static IReadOnlyList<T> Same<T>(IReadOnlyList<T> known, IReadOnlyList<T> now) => known.SequenceEqual(now) ? known : now;

    partial void OnSelectedSpeedChanged(ServerHelperSpeed? value)
    {
        if (!_refreshing && value is not null)
        {
            _ = RunAsync(() => _helper.SetSpeedAsync(value.Value));
        }
    }

    partial void OnOverInternetChanged(bool value)
    {
        if (!_refreshing)
        {
            _ = RunAsync(() => _helper.SetHelpsOverInternetAsync(value));
        }
    }

    [RelayCommand(CanExecute = nameof(CanPair))]
    private Task PairAsync() => RunAsync(async () =>
    {
        await _helper.PairAsync(Address, Code, ReadText && CanReadText);
        if (_helper.State.Step != HelperSetupStep.Pair)
        {
            // good for one computer only
            Code = "";
        }
    });

    private bool CanPair() => !IsBusy && !string.IsNullOrWhiteSpace(Address) && !string.IsNullOrWhiteSpace(Code);

    private bool IsIdle() => !IsBusy;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task PauseOrResumeAsync() => RunAsync(() => _helper.State.Paused ? _helper.ResumeAsync() : _helper.PauseAsync());

    [RelayCommand]
    private void AskLeave() => IsLeaving = true;

    [RelayCommand]
    private void CancelLeave() => IsLeaving = false;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task LeaveAsync()
    {
        IsLeaving = false;
        return RunAsync(() => _helper.LeaveAsync());
    }

    private async Task LoadFoldersAsync()
    {
        try
        {
            Show(await _helper.FoldersAsync());
            if (Folders.Count == 0)
            {
                // asked again in a while: an administrator may switch the search on
                _foldersFor = null;
                FoldersMessage = Text.HelpServerNoFolders;
            }
        }
        catch (Exception ex) when (ex is HelperServerException or InvalidOperationException)
        {
            // asked again in a while
            _foldersFor = null;
            FoldersMessage = Text.HelpServerProblemUnreachable;
        }
    }

    private void Show(IEnumerable<HelperPlace> places)
    {
        Folders.Clear();
        foreach (var place in places)
        {
            Folders.Add(new ServerHelperFolder(place.Library, place.Server, place.Local) 
            {
                Problem = place.IsOther ? Text.HelpServerFolderOther : place is { Found: false, Local.Length: > 0 } ? Text.HelpServerFolderMissing : null
            });
        }
    }

    [RelayCommand]
    private async Task BrowseAsync(ServerHelperFolder folder)
    {
        if (App.TopLevel?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = folder.Label, AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            folder.Local = path;
            folder.Problem = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task SaveFoldersAsync() => RunAsync(async () =>
    {
        if (Folders.Count == 0)
        {
            // the server did not tell its folders yet
            return;
        }
        var places = await _helper.SetFoldersAsync([.. Folders.Select(folder => new HelperPlace(folder.Library, folder.Server, folder.Local, true))]);
        var missing = places.Any(place => place is { Found: false, Local.Length: > 0 });
        // the step may have changed: these are its folders
        _foldersFor = _helper.State.Step;
        Show(places);
        FoldersMessage = missing ? Text.HelpServerFoldersMissing : Text.HelpServerFoldersSaved;
    });

    private async Task RunAsync(Func<Task> change)
    {
        IsBusy = true;
        try
        {
            await change();
        }
        catch (HelperServerException)
        {
            FoldersMessage = Text.HelpServerProblemUnreachable;
        }
        catch (InvalidOperationException ex)
        {
            // removed by the server in this moment: the state says so
            Logger.Info($"Server helper: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Error("The settings of the server helper can't be saved", ex);
            FoldersMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    private string? TextRecognitionText() => _recognition.State switch
    {
        TextRecognitionState.Downloading => Format(Text.TextRecognitionDownloading, (int)(_recognition.Progress * 100)),
        TextRecognitionState.DownloadFailed => Text.TextRecognitionDownloadFailed,
        TextRecognitionState.DoesNotRun => Format(OperatingSystem.IsWindows() ? Text.TextRecognitionDoesNotRunWindows : Text.TextRecognitionDoesNotRun, _recognition.Problem ?? ""),
        _ => null
    };

    private static string? PhaseText(HelperPhase? phase) => phase switch
    {
        null => null,
        HelperPhase.Working => Text.HelpServerPhaseWorking,
        HelperPhase.Waiting => Text.HelpServerPhaseWaiting,
        HelperPhase.ServerPaused => Text.HelpServerPhaseServerPaused,
        HelperPhase.Unreachable => Text.HelpServerPhaseUnreachable,
        HelperPhase.OtherVersion => Text.HelpServerPhaseOtherVersion,
        HelperPhase.NotAllowedHere => Text.HelpServerPhaseAway,
        _ => Text.HelpServerPhaseConnecting
    };

    private static string? ProblemText(HelperProblem? problem) => problem switch
    {
        null => null,
        HelperProblem.Address => Text.HelpServerProblemAddress,
        HelperProblem.Code => Text.HelpServerProblemCode,
        HelperProblem.TooOld => Text.HelpServerProblemTooOld,
        HelperProblem.Removed => Text.HelpServerProblemRemoved,
        _ => Text.HelpServerProblemUnreachable
    };

    private static string Host(string? server) => Uri.TryCreate(server, UriKind.Absolute, out var address) ? address.Host : server ?? "";

    private static string Format(string text, params object[] values) => string.Format(CultureInfo.CurrentCulture, text, values);
}
