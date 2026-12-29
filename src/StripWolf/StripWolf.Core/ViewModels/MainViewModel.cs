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

using Avalonia;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using System;
using System.Diagnostics;
using System.IO;

namespace StripWolf.Core.ViewModels;

public record WelcomeThemeOption(AppThemePreference Value, string DisplayName);

/// <summary>
/// Main view model that handles navigation between pages
/// </summary>
public partial class MainViewModel : ViewModelBase
{
#if PLAY_STORE_BUILD
    private const int WelcomeExperienceStepCount = 6;
#else
    private const int WelcomeExperienceStepCount = 7;
#endif
    private readonly LibraryViewModel _libraryViewModel;
    private readonly KomgaViewModel _komgaViewModel;
    private readonly ActivityViewModel _activityViewModel;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly ReaderViewModel _readerViewModel;
    private readonly SettingsService _settingsService;
    private readonly LocalizationService _localizationService;
    private readonly IExternalLinkService _externalLinkService;
    private readonly KomgaSyncService _komgaSyncService;
    private readonly UpdateService _updateService;
    private readonly TrialService _trialService;
    private readonly LibraryService _libraryService;
    private readonly ICloudLibraryService _cloudLibraryService;
    private readonly INetworkConnectionService _networkConnectionService;

    /// <summary>
    /// The connection came back: wait until it settled (a flapping connection reports several changes in a row) before
    /// the queued reading progress is sent to Komga
    /// </summary>
    internal static readonly TimeSpan ReconnectSyncDelay = TimeSpan.FromSeconds(5);
    private readonly DispatcherTimer _reconnectSyncTimer;
    private bool _isInitializing = true;

    /// <summary>
    /// The comic which is being opened, or was opened last: opening another one (or closing the reader) cancels it, so
    /// the last request always wins, whatever is slower
    /// </summary>
    private CancellationTokenSource? _openRequest;

    /// <summary>
    /// The file <see cref="OpenFileAsync"/> is importing or loading at the moment
    /// </summary>
    private string? _openingFilePath;
    private bool _isApplyingWelcomePreferences;
    private bool _shouldStartWelcomeAfterInitialization;
    private bool _hasWelcomeStartState;
    private bool _isRestoringWelcomeState;
    private bool _welcomeStartedInReader;
    private int _welcomeStartTabIndex;
    private IReadOnlyList<WelcomeThemeOption>? _welcomeThemeOptions;

    [ObservableProperty]
    private ViewModelBase _currentView;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabBarVisible))]
    private bool _isInReader;

    /// <summary>
    /// The comic editor is shown in the main view (tablets; desktops use a window)
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabBarVisible))]
    private bool _isInEditor;

    public bool IsTabBarVisible => !IsInReader && !IsInEditor;

    private EditorViewModel? _editorViewModel;

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private bool _showUpdateNotification;

    [ObservableProperty]
    private string _updateNotificationMessage = string.Empty;

    /// <summary>
    /// The update service, the update popup shows its download progress
    /// </summary>
    public UpdateService UpdateService => _updateService;

    /// <summary>
    /// The label of the update popup's main button: install it ourselves, or go to the release page
    /// </summary>
    public string UpdateNotificationActionLabel => _updateService.CanInstallUpdate
        ? Resources.Loc.Instance.InstallUpdate
        : Resources.Loc.Instance.BringMeThere;

    [ObservableProperty]
    private bool _showWelcomeExperience;

    [ObservableProperty]
    private bool _showPremiumUnlockDialog;

    [ObservableProperty]
    private int _welcomeExperienceStep;

    [ObservableProperty]
    private bool _showWelcomeLicenseDialog;

    [ObservableProperty]
    private bool _hasAcceptedWelcomeLicense;

    [ObservableProperty]
    private LanguageOption _welcomeSelectedLanguage = LocalizationService.AvailableLanguages[0];

    [ObservableProperty]
    private WelcomeThemeOption? _welcomeSelectedThemeOption;

    public MainViewModel(
        LibraryViewModel libraryViewModel,
        KomgaViewModel komgaViewModel,
        ActivityViewModel activityViewModel,
        SettingsViewModel settingsViewModel,
        ReaderViewModel readerViewModel,
        SettingsService settingsService,
        LocalizationService localizationService,
        IExternalLinkService externalLinkService,
        KomgaSyncService komgaSyncService,
        UpdateService updateService,
        TrialService trialService,
        LibraryService libraryService,
        ICloudLibraryService cloudLibraryService,
        INetworkConnectionService networkConnectionService,
        NextBooksService nextBooksService)
    {
        _libraryViewModel = libraryViewModel;
        _komgaViewModel = komgaViewModel;
        _activityViewModel = activityViewModel;
        _settingsViewModel = settingsViewModel;
        _readerViewModel = readerViewModel;
        _settingsService = settingsService;
        _localizationService = localizationService;
        _externalLinkService = externalLinkService;
        _komgaSyncService = komgaSyncService;
        _updateService = updateService;
        _trialService = trialService;
        _libraryService = libraryService;
        _cloudLibraryService = cloudLibraryService;
        _networkConnectionService = networkConnectionService;

        _reconnectSyncTimer = new DispatcherTimer { Interval = ReconnectSyncDelay };
        _reconnectSyncTimer.Tick += OnReconnectSyncTimerTick;
        _networkConnectionService.NetworkRestored += OnNetworkRestored;
        
        nextBooksService.DownloadsWanted += (_, request) => Dispatcher.UIThread.Post(() => _komgaViewModel.QueueNextBooks(request));

        _trialService.PremiumUnlockRequested += (s, e) => ShowPremiumUnlockDialog = true;
        
        Title = "StripWolf";
        _currentView = _libraryViewModel;

        // Subscribe to events
        _libraryViewModel.ComicOpenRequested += OnComicOpenRequested;
        _libraryViewModel.ShowImportsRequested += (_, _) => ActivateTab(2);
        _libraryViewModel.ViewKomgaSeriesRequested += OnViewKomgaSeriesRequested;
        _komgaViewModel.ConfigureServerRequested += OnConfigureKomgaServerRequested;
        _komgaViewModel.OpenSettingsRequested += OnOpenKomgaSettingsRequested;
        _activityViewModel.History.ComicOpenRequested += OnComicOpenRequested;
        _activityViewModel.History.ViewSeriesRequested += OnViewKomgaSeriesRequested;
        _readerViewModel.CloseRequested += OnReaderCloseRequested;
        _readerViewModel.ComicOpenRequested += OnComicOpenRequested;
        _readerViewModel.ViewSeriesRequested += OnViewKomgaSeriesRequested;
        
        _updateService.NewVersionDetected += (sender, version) =>
        {
            var message = _updateService.CanInstallUpdate
                ? Resources.Loc.Instance.UpdatePopupMessageInstall
                : Resources.Loc.Instance.UpdatePopupMessage;
            UpdateNotificationMessage = string.Format(message, version);
            OnPropertyChanged(nameof(UpdateNotificationActionLabel));
            ShowUpdateNotification = true;
        };

        _activityViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ActivityViewModel.ActiveItemsCount))
            {
                OnPropertyChanged(nameof(ActivityItemsCount));
                OnPropertyChanged(nameof(HasActivityItems));
            }
        };
        _localizationService.LanguageChanged += OnLanguageChanged;

        if (_settingsService.LoadSettings().HasCompletedWelcomeExperience is not true)
        {
            StartWelcomeExperience();
        }
    }

    /// <summary>
    /// Called when the application is resumed/activated
    /// </summary>
    public async Task OnAppResumedAsync()
    {
        // Sync all comics in background
        _ = _komgaSyncService.SyncAllComicsAsync();

        // If a comic is currently being read, sync and refresh its state
        if (IsInReader)
        {
            await _readerViewModel.SyncAndRefreshProgressAsync();
        }
    }

    private void OnNetworkRestored(object? sender, EventArgs e)
    {
        // Raised on a system thread, possibly several times in a row: (re)start the delay on the UI thread
        Dispatcher.UIThread.Post(() =>
        {
            _reconnectSyncTimer.Stop();
            _reconnectSyncTimer.Start();
        });
    }

    private async void OnReconnectSyncTimerTick(object? sender, EventArgs e)
    {
        _reconnectSyncTimer.Stop();

        // async void event handler: an exception here would otherwise crash the application
        try
        {
            // The queued progress of the other comics first (it waited for the connection), then the library
            _ = _komgaSyncService.SyncAfterReconnectAsync();

            // The comic being read syncs itself, like on resume: its last page goes to Komga, or a newer page read on
            // another device is offered
            if (IsInReader)
            {
                await _readerViewModel.SyncAndRefreshProgressAsync();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Komga sync after the connection came back failed", ex);
        }
    }

    /// <summary>
    /// Shows what the app starts with: the file it was started with, or else the comic or tab of the last time
    /// </summary>
    /// <param name="filePath">The file the app was started with ("Open with")</param>
    public async Task InitializeAsync(string? filePath = null)
    {
        var settings = _settingsService.LoadSettings();

        try
        {
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                await OpenFileAsync(filePath);
            }
            else if (settings.StartupBehavior == StartupBehavior.ContinueWhereLeftOff)
            {
                if (settings.WasInReader && settings.LastOpenedComicId.HasValue)
                {
                    // Try to load the last opened comic, the reader itself syncs it with its server once it is shown
                    await OpenReaderAsync(settings.LastOpenedComicId.Value);
                }
                else
                {
                    SelectedTabIndex = settings.LastTabIndex;
                }
            }
        }
        catch
        {
            // If restoring the previous state fails, continue app startup on the library tab.
            IsInReader = false;
            SelectedTabIndex = 0;
            CurrentView = _libraryViewModel;
        }
        finally
        {
            _isInitializing = false;
        }

        if (settings.HasCompletedWelcomeExperience is not true)
        {
            StartWelcomeExperience();
        }
        else if (_shouldStartWelcomeAfterInitialization)
        {
            _shouldStartWelcomeAfterInitialization = false;
            StartWelcomeExperience();
        }

        // Run check for updates in background
        _ = Task.Run(() => _updateService.CheckForUpdatesIfNeededAsync());
    }

    partial void OnWelcomeExperienceStepChanged(int value)
    {
        RefreshWelcomeBindings();
    }

    partial void OnShowWelcomeExperienceChanged(bool value)
    {
        RefreshWelcomeBindings();
    }

    partial void OnHasAcceptedWelcomeLicenseChanged(bool value)
    {
        OnPropertyChanged(nameof(CanContinueWelcomeStep));
        OnPropertyChanged(nameof(CanSkipWelcome));
    }

    partial void OnWelcomeSelectedLanguageChanged(LanguageOption value)
    {
        if (_isApplyingWelcomePreferences)
        {
            return;
        }

        _ = ApplyWelcomeLanguageAsync(value);
    }

    partial void OnWelcomeSelectedThemeOptionChanged(WelcomeThemeOption? value)
    {
        if (_isApplyingWelcomePreferences || value is null)
        {
            return;
        }

        ApplyTheme(value.Value);
        _ = _settingsService.UpdateSettingsAsync(settings => settings.AppTheme = value.Value);
    }

    private void RefreshWelcomeBindings()
    {
        OnPropertyChanged(nameof(IsWelcomeFirstStep));
        OnPropertyChanged(nameof(IsWelcomeLastStep));
        OnPropertyChanged(nameof(CanContinueWelcomeStep));
        OnPropertyChanged(nameof(CanSkipWelcome));
        OnPropertyChanged(nameof(IsWelcomeLibraryStep));
        OnPropertyChanged(nameof(IsWelcomeLibraryImportStep));
        OnPropertyChanged(nameof(IsWelcomeKomgaStep));
        OnPropertyChanged(nameof(IsWelcomeActivityStep));
        OnPropertyChanged(nameof(IsWelcomeSettingsStep));
        OnPropertyChanged(nameof(IsWelcomeSupportStep));
        OnPropertyChanged(nameof(HasWelcomeExperienceTargetHint));
        OnPropertyChanged(nameof(WelcomeBackgroundContentOpacity));
        OnPropertyChanged(nameof(WelcomeExperienceProgress));
        OnPropertyChanged(nameof(WelcomeExperienceNextButtonLabel));
        OnPropertyChanged(nameof(WelcomeExperienceStepTitle));
        OnPropertyChanged(nameof(WelcomeExperienceStepDescription));
        OnPropertyChanged(nameof(WelcomeExperienceTargetHint));
    }

    partial void OnIsInReaderChanged(bool value)
    {
        if (_isInitializing) return;

        // Only update this field, saving a whole loaded snapshot could overwrite concurrent changes
        _ = _settingsService.UpdateSettingsAsync(s => s.WasInReader = value);
    }

    partial void OnCurrentViewChanged(ViewModelBase value)
    {
        if (value == _activityViewModel)
        {
            _ = _activityViewModel.History.ShowAsync();
        }
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (_isInitializing) return;

        // Only update this field, saving a whole loaded snapshot could overwrite concurrent changes
        _ = _settingsService.UpdateSettingsAsync(s => s.LastTabIndex = value);

        if (!IsInReader && !_isRestoringWelcomeState)
        {
            CurrentView = GetViewForTab(value);
        }
    }

    private async void OnViewKomgaSeriesRequested(object? sender, KomgaSeriesNavigationRequest request)
    {
        if (sender == _readerViewModel || IsInReader)
        {
            IsInReader = false;
            // Like CloseReader: the library shows the progress which was just saved
            _ = _libraryViewModel.RefreshCommand.ExecuteAsync(null);
        }

        ActivateTab(1);
        try
        {
            await _komgaViewModel.LoadSeriesByIdAsync(request.SeriesId, request.ServerId);
        }
        catch (Exception ex)
        {
            // async void event handler: an exception would end the process
            Debug.WriteLine($"MainViewModel: Failed to show the Komga series: {ex.Message}");
        }
    }

    private async void OnComicOpenRequested(object? sender, int comicId)
    {
        try
        {
            await OpenReaderAsync(comicId);
        }
        catch (Exception ex)
        {
            // async void event handler: an exception would end the process
            Debug.WriteLine($"MainViewModel: Failed to open comic {comicId}: {ex.Message}");
        }
    }

    private void OnConfigureKomgaServerRequested(object? sender, EventArgs e)
    {
        ActivateTab(3);
        _settingsViewModel.AddServerCommand.Execute(null);
    }

    private void OnOpenKomgaSettingsRequested(object? sender, EventArgs e)
    {
        // Request first: the settings view is created by ActivateTab and picks the request up when it is loaded
        _settingsViewModel.RequestKomgaSettings();
        ActivateTab(3);
    }

    private void OnReaderCloseRequested(object? sender, EventArgs e)
    {
        CloseReader();
    }

    public LibraryViewModel LibraryViewModel => _libraryViewModel;
    public KomgaViewModel KomgaViewModel => _komgaViewModel;
    public ActivityViewModel ActivityViewModel => _activityViewModel;
    public SettingsViewModel SettingsViewModel => _settingsViewModel;
    public ReaderViewModel ReaderViewModel => _readerViewModel;
    public int ActivityItemsCount => _activityViewModel.ActiveItemsCount;
    public bool HasActivityItems => ActivityItemsCount > 0;
    public bool IsWelcomeFirstStep => WelcomeExperienceStep == 0;
    public bool IsWelcomeLastStep => WelcomeExperienceStep >= WelcomeExperienceStepCount - 1;
    public bool CanContinueWelcomeStep => !IsWelcomeFirstStep || HasAcceptedWelcomeLicense;
    public bool CanSkipWelcome => !IsWelcomeFirstStep || HasAcceptedWelcomeLicense;
    public IReadOnlyList<LanguageOption> WelcomeAvailableLanguages => LocalizationService.AvailableLanguages;
    public IReadOnlyList<WelcomeThemeOption> WelcomeThemeOptions => _welcomeThemeOptions ??=
    [
        new WelcomeThemeOption(AppThemePreference.System, Resources.Loc.Instance.ThemeSystem),
        new WelcomeThemeOption(AppThemePreference.Light, Resources.Loc.Instance.ThemeLight),
        new WelcomeThemeOption(AppThemePreference.Dark, Resources.Loc.Instance.ThemeDark)
    ];
    public string WelcomeExperienceProgress => string.Format(Resources.Loc.Instance.WelcomeExperienceProgress, WelcomeExperienceStep + 1, WelcomeExperienceStepCount);
    public string WelcomeExperienceNextButtonLabel => IsWelcomeLastStep ? Resources.Loc.Instance.WelcomeExperienceFinish : Resources.Loc.Instance.WelcomeExperienceNext;
    public bool IsWelcomeLibraryStep => ShowWelcomeExperience && (WelcomeExperienceStep == 1 || WelcomeExperienceStep == 2);
    public bool IsWelcomeLibraryImportStep => ShowWelcomeExperience && WelcomeExperienceStep == 2;
    public bool IsWelcomeKomgaStep => ShowWelcomeExperience && WelcomeExperienceStep == 3;
    public bool IsWelcomeActivityStep => ShowWelcomeExperience && WelcomeExperienceStep == 4;
#if PLAY_STORE_BUILD
    public bool IsWelcomeSettingsStep => ShowWelcomeExperience && WelcomeExperienceStep == 5;
    public bool IsWelcomeSupportStep => false;
#else
    public bool IsWelcomeSettingsStep => ShowWelcomeExperience && (WelcomeExperienceStep == 5 || WelcomeExperienceStep == 6);
    public bool IsWelcomeSupportStep => ShowWelcomeExperience && WelcomeExperienceStep == 6;
#endif
    public bool HasWelcomeExperienceTargetHint => !string.IsNullOrWhiteSpace(WelcomeExperienceTargetHint);
    public double WelcomeBackgroundContentOpacity => ShowWelcomeExperience && WelcomeExperienceStep == 0 ? 0.08 : 1.0;
    public string WelcomeExperienceStepTitle => WelcomeExperienceStep switch
    {
        0 => Resources.Loc.Instance.WelcomeExperienceIntroTitle,
        1 => Resources.Loc.Instance.WelcomeExperienceLibraryTitle,
        2 => Resources.Loc.Instance.WelcomeExperienceImportTitle,
        3 => Resources.Loc.Instance.WelcomeExperienceKomgaTitle,
        4 => Resources.Loc.Instance.WelcomeExperienceActivityTitle,
        5 => Resources.Loc.Instance.WelcomeExperienceSettingsTitle,
#if !PLAY_STORE_BUILD
        6 => Resources.Loc.Instance.WelcomeExperienceSupportTitle,
#endif
        _ => Resources.Loc.Instance.WelcomeExperienceIntroTitle
    };
    public string WelcomeExperienceStepDescription => WelcomeExperienceStep switch
    {
        0 => Resources.Loc.Instance.WelcomeExperienceIntroDescription,
        1 => Resources.Loc.Instance.WelcomeExperienceLibraryDescription,
        2 => Resources.Loc.Instance.WelcomeExperienceImportDescription,
        3 => Resources.Loc.Instance.WelcomeExperienceKomgaDescription,
        4 => Resources.Loc.Instance.WelcomeExperienceActivityDescription,
        5 => Resources.Loc.Instance.WelcomeExperienceSettingsDescription,
#if !PLAY_STORE_BUILD
        6 => Resources.Loc.Instance.WelcomeExperienceSupportDescription,
#endif
        _ => Resources.Loc.Instance.WelcomeExperienceIntroDescription
    };
    public string WelcomeExperienceTargetHint => WelcomeExperienceStep switch
    {
        1 => Resources.Loc.Instance.WelcomeExperienceLibraryHint,
        2 => Resources.Loc.Instance.WelcomeExperienceImportHint,
        3 => Resources.Loc.Instance.WelcomeExperienceKomgaHint,
        4 => Resources.Loc.Instance.WelcomeExperienceActivityHint,
        5 => Resources.Loc.Instance.WelcomeExperienceSettingsHint,
#if !PLAY_STORE_BUILD
        6 => Resources.Loc.Instance.WelcomeExperienceSupportHint,
#endif
        _ => string.Empty
    };

    private ViewModelBase GetViewForTab(int tabIndex)
    {
        return tabIndex switch
        {
            0 => _libraryViewModel,
            1 => _komgaViewModel,
            2 => _activityViewModel,
            3 => _settingsViewModel,
            _ => _libraryViewModel
        };
    }

    private void ActivateTab(int tabIndex)
    {
        SelectedTabIndex = tabIndex;

        if (!IsInReader)
        {
            CurrentView = GetViewForTab(tabIndex);
        }
    }

    [RelayCommand]
    private void NavigateToLibrary()
    {
        ActivateTab(0);
    }

    [RelayCommand]
    private void NavigateToKomga()
    {
        ActivateTab(1);
    }

    [RelayCommand]
    private void NavigateToSettings()
    {
        ActivateTab(3);
    }

    [RelayCommand]
    private void NavigateToActivity()
    {
        ActivateTab(2);
    }

    [RelayCommand]
    private Task OpenReaderAsync(int comicId) => OpenReaderAsync(comicId, StartOpenRequest());

    private async Task OpenReaderAsync(int comicId, CancellationToken openRequest)
    {
        ShowReader();
        await _readerViewModel.LoadComicAsync(comicId, openRequest);
    }

    private void ShowReader()
    {
        IsInReader = true;
        CurrentView = _readerViewModel;
    }

    /// <summary>
    /// Starts opening a comic, whatever was still being opened stops
    /// </summary>
    private CancellationToken StartOpenRequest()
    {
        _openRequest?.Cancel();
        _openRequest = new CancellationTokenSource();
        return _openRequest.Token;
    }

    /// <summary>
    /// Shows the comic editor in the main view (tablets and phones), it replaces the tabs until it is closed
    /// </summary>
    public void OpenEditor(EditorViewModel editor)
    {
        CloseEditor();
        _editorViewModel = editor;
        editor.IsEmbedded = true;
        editor.CloseRequested += OnEditorCloseRequested;
        // The editor is opened from the library, it replaces whatever is shown
        IsInReader = false;
        IsInEditor = true;
        CurrentView = editor;
    }

    private void OnEditorCloseRequested(object? sender, EventArgs e) => CloseEditor();

    /// <summary>
    /// Leaves the editor: an unsaved editor session is kept to be resumed, a saved one is removed
    /// </summary>
    [RelayCommand]
    private void CloseEditor()
    {
        if (_editorViewModel is not { } editor)
        {
            return;
        }

        editor.CloseRequested -= OnEditorCloseRequested;
        _editorViewModel = null;
        try
        {
            editor.Close();
        }
        catch (Exception ex)
        {
            Logger.Warning($"MainViewModel: could not close the editor session: {ex.Message}");
        }

        IsInEditor = false;
        ActivateTab(0);
        editor.Dispose();
        _ = _libraryViewModel.RefreshCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void CloseReader()
    {
        // Left while a comic was still being opened: it must not come back
        _openRequest?.Cancel();
        IsInReader = false;
        ActivateTab(0);
        // Refresh the library to show updated progress
        _ = _libraryViewModel.RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// Performs cleanup operations when the application is shutting down.
    /// This includes permanently deleting any comics that are pending deletion.
    /// </summary>
    public async Task OnShutdownAsync()
    {
        await _libraryViewModel.DeleteAllPendingComicsAsync();
    }

    /// <summary>
    /// The system back gesture/button (Android) or the mouse back button. Before, nothing handled it, and on Android
    /// it closed the activity, also from the reader (without saving the progress like the reader's back button does).
    /// </summary>
    /// <returns>True when handled, false lets the platform do its default (on Android: leave the app)</returns>
    public bool TryHandleBack()
    {
        if (ShowWelcomeExperience)
        {
            return false;
        }

        if (ShowPremiumUnlockDialog)
        {
            ShowPremiumUnlockDialog = false;
            return true;
        }

        if (ShowUpdateNotification)
        {
            ShowUpdateNotification = false;
            return true;
        }

        if (IsInEditor)
        {
            CloseEditor();
            return true;
        }

        if (IsInReader)
        {
            _readerViewModel.HandleBack();
            return true;
        }

        if (SelectedTabIndex == 1 && _komgaViewModel.TryHandleBack())
        {
            return true;
        }

        if (SelectedTabIndex != 0)
        {
            ActivateTab(0);
            return true;
        }

        return false;
    }

    [RelayCommand]
    private void CloseUpdateNotification()
    {
        ShowUpdateNotification = false;
    }

    [RelayCommand]
    private async Task GoToUpdateAsync()
    {
        if (!_updateService.CanInstallUpdate)
        {
            ShowUpdateNotification = false;
            _updateService.GoToReleases();
            return;
        }

        // Keep the popup open while downloading, it shows the progress (and the error, if there is one)
        if (await _updateService.DownloadAndInstallUpdateAsync())
        {
            ShowUpdateNotification = false;
        }
    }

    [RelayCommand]
    private void StartWelcomeExperience()
    {
        if (ShowWelcomeExperience)
        {
            return;
        }

        if (_isInitializing)
        {
            _shouldStartWelcomeAfterInitialization = true;
            return;
        }
        _shouldStartWelcomeAfterInitialization = false;

        _welcomeStartedInReader = IsInReader;
        _welcomeStartTabIndex = SelectedTabIndex;
        _hasWelcomeStartState = true;

        var settings = _settingsService.LoadSettings();
        _isApplyingWelcomePreferences = true;
        WelcomeSelectedLanguage = settings.UseSystemLanguage
            ? LocalizationService.AvailableLanguages[0]
            : LocalizationService.AvailableLanguages.FirstOrDefault(language => language.CultureCode == settings.LanguageCode) ?? LocalizationService.AvailableLanguages[0];
        WelcomeSelectedThemeOption = WelcomeThemeOptions.FirstOrDefault(option => option.Value == settings.AppTheme) ?? WelcomeThemeOptions[0];
        _isApplyingWelcomePreferences = false;

        HasAcceptedWelcomeLicense = false;
        ShowWelcomeLicenseDialog = false;
        ShowWelcomeExperience = true;
        IsInReader = false;
        ActivateTab(_welcomeStartTabIndex);
        SetWelcomeExperienceStep(0);
    }

    [RelayCommand]
    private void PreviousWelcomeExperienceStep()
    {
        SetWelcomeExperienceStep(WelcomeExperienceStep - 1);
    }

    [RelayCommand]
    private async Task NextWelcomeExperienceStepAsync()
    {
        if (!CanContinueWelcomeStep)
        {
            return;
        }

        if (IsWelcomeLastStep)
        {
            await CompleteWelcomeExperienceAsync();
            return;
        }

        SetWelcomeExperienceStep(WelcomeExperienceStep + 1);
    }

    [RelayCommand]
    private async Task SkipWelcomeExperienceAsync()
    {
        if (!CanSkipWelcome)
        {
            return;
        }

        await CompleteWelcomeExperienceAsync();
    }

    private void SetWelcomeExperienceStep(int step)
    {
        WelcomeExperienceStep = Math.Clamp(step, 0, WelcomeExperienceStepCount - 1);
        var targetTab = WelcomeExperienceStep switch
        {
            1 => 0,
            2 => 0,
            3 => 1,
            4 => 2,
            5 => 3,
#if !PLAY_STORE_BUILD
            6 => 3,
#endif
            _ => (int?)null
        };

        if (targetTab.HasValue)
        {
            ActivateTab(targetTab.Value);
        }
    }

    private async Task CompleteWelcomeExperienceAsync()
    {
        ShowWelcomeExperience = false;
        await _settingsService.UpdateSettingsAsync(settings => settings.HasCompletedWelcomeExperience = true);
        RestoreStateAfterWelcomeExperience();
    }

    private void RestoreStateAfterWelcomeExperience()
    {
        if (!_hasWelcomeStartState)
        {
            return;
        }

        _isRestoringWelcomeState = true;
        try
        {
            _hasWelcomeStartState = false;
            var restoreTabIndex = _welcomeStartTabIndex;
            var restoreReader = _welcomeStartedInReader;

            IsInReader = restoreReader;
            SelectedTabIndex = restoreTabIndex;
            CurrentView = restoreReader ? _readerViewModel : GetViewForTab(restoreTabIndex);
        }
        finally
        {
            _isRestoringWelcomeState = false;
        }
    }

    [RelayCommand]
    private void OpenWelcomeLicenseDialog()
    {
        ShowWelcomeLicenseDialog = true;
    }

    [RelayCommand]
    private void CloseWelcomeLicenseDialog()
    {
        ShowWelcomeLicenseDialog = false;
    }

    [RelayCommand]
    private void AcceptWelcomeLicense()
    {
        HasAcceptedWelcomeLicense = true;
        ShowWelcomeLicenseDialog = false;
    }

    [RelayCommand]
    private void OpenGplLicense()
    {
        _externalLinkService.OpenUrl("https://www.gnu.org/licenses/gpl-3.0.html");
    }

    [RelayCommand]
    private void OpenWelcomePayPal()
    {
        _externalLinkService.OpenPayPal();
    }

    [RelayCommand]
    private void OpenWelcomeKoFi()
    {
        _externalLinkService.OpenKoFi();
    }

    private async Task ApplyWelcomeLanguageAsync(LanguageOption language)
    {
        try
        {
            _localizationService.SetLanguage(language.CultureCode);
            await _settingsService.UpdateSettingsAsync(settings =>
            {
                settings.UseSystemLanguage = language.CultureCode is null;
                settings.LanguageCode = language.CultureCode;
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to apply welcome language selection: {ex.Message}");
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var selectedThemeValue = WelcomeSelectedThemeOption?.Value ?? AppThemePreference.System;

            _isApplyingWelcomePreferences = true;
            _welcomeThemeOptions = null;
            OnPropertyChanged(nameof(WelcomeThemeOptions));
            WelcomeSelectedThemeOption = WelcomeThemeOptions.FirstOrDefault(option => option.Value == selectedThemeValue) ?? WelcomeThemeOptions[0];
            _isApplyingWelcomePreferences = false;

            RefreshWelcomeBindings();
        });
    }

    private static void ApplyTheme(AppThemePreference theme)
    {
        if (Application.Current is null)
        {
            return;
        }

        Application.Current.RequestedThemeVariant = theme switch
        {
            AppThemePreference.Light => ThemeVariant.Light,
            AppThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    [RelayCommand]
    private void ClosePremiumUnlockDialog()
    {
        ShowPremiumUnlockDialog = false;
    }

    [RelayCommand]
    private async Task PurchasePremiumUnlock()
    {
        await _trialService.UnlockPremiumAsync();
        ShowPremiumUnlockDialog = false;
    }

    /// <summary>
    /// Handles a <c>stripwolf:</c> link the app was opened with (a pairing link from a StripWolf Server QR code): shows the
    /// pairing confirmation in the settings. The link is untrusted, nothing is connected before the user confirms.
    /// </summary>
    public async Task OpenStripWolfLinkAsync(string uri)
    {
        if (IsInReader)
        {
            // Leave the reader like the back button does (saves the progress), the confirmation is in the settings
            await _readerViewModel.GoBackCommand.ExecuteAsync(null);
        }

        _settingsViewModel.RequestKomgaSettings();
        ActivateTab(3);
        _settingsViewModel.BeginPairingFromLink(uri);
    }

    /// <summary>
    /// Open a file path in the reader, importing it first if necessary.
    /// </summary>
    public async Task OpenFileAsync(string filePath)
    {
        CancellationToken openRequest = default;
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }
            if (!ComicConstants.IsSupportedComicFile(filePath))
            {
                // Opened by a double-click or "open with": say why nothing happens
                _libraryViewModel.ErrorMessage = string.Format(Resources.Loc.Instance.ImportFailed,
                    string.Format(Resources.Loc.Instance.NotAComicFile, Path.GetFileName(filePath)));
                return;
            }

            // The file is being opened already (an impatient second double-click), importing it twice would add it twice
            if (string.Equals(_openingFilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // If already open in the reader, do nothing (but another file which is still being opened)
            if (IsInReader && _readerViewModel.Comic is { } shownComic &&
                (string.Equals(shownComic.FilePath, filePath, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(shownComic.SourcePath, filePath, StringComparison.OrdinalIgnoreCase)))
            {
                if (_openingFilePath is not null)
                {
                    _openRequest?.Cancel();
                }
                return;
            }

            openRequest = StartOpenRequest();
            _openingFilePath = filePath;
            if (!_readerViewModel.IsComicShown)
            {
                // The reader at once, not the library first. A comic which is being read stays until the new one is ready.
                _readerViewModel.ShowOpening(Path.GetFileNameWithoutExtension(filePath));
                ShowReader();
            }

            var comic = await _libraryService.ImportLocalComicAsync(filePath, openFirst: true);
            if (openRequest.IsCancellationRequested)
            {
                return;
            }
            await OpenReaderAsync(comic.Id, openRequest);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open file: {ex.Message}");
            if (openRequest.IsCancellationRequested)
            {
                // Something else is shown by now
                return;
            }
            if (IsInReader && !_readerViewModel.IsComicShown)
            {
                _readerViewModel.CancelOpening();
                IsInReader = false;
                ActivateTab(0);
            }
            // Opened by a double-click or "open with": without a message nothing happened at all.
            // The trial limit already shows the premium dialog.
            if (ex.Message != "TRIAL_LIMIT_REACHED")
            {
                _libraryViewModel.ErrorMessage = string.Format(Resources.Loc.Instance.ImportFailed, ex.Message);
            }
        }
        finally
        {
            // Otherwise a newer request set it
            if (string.Equals(_openingFilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                _openingFilePath = null;
            }
        }
    }

    /// <summary>
    /// Open an IStorageFile, streaming/copying it locally first if needed.
    /// </summary>
    public async Task OpenStorageFileAsync(IStorageFile file)
    {
        try
        {
            if (file is null)
            {
                return;
            }

            var localPath = file.TryGetLocalPath();
            var copied = false;
            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
            {
                // Copy/stream to the local comics directory
                localPath = await _cloudLibraryService.CopyToLocalDirectoryAsync(file, _libraryService.ComicsDirectory);
                copied = true;
            }

            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
            {
                // E.g. the content URI couldn't be read: without a message nothing happened at all
                _libraryViewModel.ErrorMessage = string.Format(Resources.Loc.Instance.ImportFailed, file.Name);
                return;
            }

            if (copied && !ComicConstants.IsSupportedComicFile(localPath))
            {
                // Not a comic (not even by its content): don't leave the copy in the comics directory
                try
                {
                    File.Delete(localPath);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to delete '{localPath}': {ex.Message}");
                }
            }

            await OpenFileAsync(localPath);
        }
        catch (Exception ex)
        {
            // Console ends up in logcat on Android, Debug output doesn't in a release build
            Console.WriteLine($"Failed to open storage file: {ex}");
            _libraryViewModel.ErrorMessage = string.Format(Resources.Loc.Instance.ImportFailed, ex.Message);
        }
    }
}
