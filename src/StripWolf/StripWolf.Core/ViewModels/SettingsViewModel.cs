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

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using StripWolf.Core.TextRecognition;

namespace StripWolf.Core.ViewModels;

public record StartupBehaviorOption(StartupBehavior Value, string DisplayName);
public record ReadingModeOption(ReadingMode Value, string DisplayName);
public record ReadingDirectionModeOption(ReadingDirectionMode Value, string DisplayName);
public record HandednessOption(Handedness Value, string DisplayName);
public record KeepScreenOnOption(int Minutes, string DisplayName);

public record NextBooksOption(int Books, string DisplayName);
public record AppThemeOption(AppThemePreference Value, string DisplayName);
public record EpubConversionThemeOption(EpubConversionTheme Value, string DisplayName);
public record EpubOutputResolutionOption(EpubOutputResolution Value, string DisplayName);
public record PdfPageQualityOption(PdfPageQuality Value, string DisplayName);
public record ReaderImageQualityOption(ReaderImageQuality Value, string DisplayName);
public record UnsupportedFormatHandlingModeOption(UnsupportedFormatHandlingMode Value, string DisplayName);

/// <summary>
/// View model for settings page
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settingsService;
    private readonly LibraryService _libraryService;
    private readonly LocalizationService _localizationService;
    private readonly IExternalLinkService _externalLinkService;
    private readonly UpdateService _updateService;
    private readonly TrialService _trialService;
    private readonly DatabaseService _databaseService;
    private readonly StripWolfPairingService _pairingService;
    private readonly ComicBarcodeService _barcodeService;
    private readonly ComicLookupService _lookupService;
    private readonly ComicTextService _textService;
    private readonly TextRecognitionService _textRecognition;
    
    private AppSettings? _appSettings;
    private int _nextServerId = 1;
    private bool _suppressSectionLayoutPersistence;
    private CancellationTokenSource? _testConnectionCts;

    /// <summary>
    /// Raised when another screen asks to show the Komga settings, see <see cref="RequestKomgaSettings"/>
    /// </summary>
    public event EventHandler? KomgaSettingsRequested;

    /// <summary>
    /// True when the settings view should scroll to the Komga section the next time it is shown.
    /// The SettingsView is recreated on every visit, so a request made before the view exists is kept here.
    /// </summary>
    public bool IsKomgaSettingsRequested { get; private set; }

    /// <summary>
    /// Ask the settings view to scroll to the Komga section (e.g. from the settings button on the Komga tab)
    /// </summary>
    public void RequestKomgaSettings()
    {
        IsKomgaSettingsRequested = true;
        KomgaSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Returns true once for a pending <see cref="RequestKomgaSettings"/>, the view calls this when it scrolls
    /// </summary>
    public bool ConsumeKomgaSettingsRequest()
    {
        var requested = IsKomgaSettingsRequested;
        IsKomgaSettingsRequested = false;
        return requested;
    }

    [ObservableProperty]
    private ObservableCollection<KomgaServer> _servers = [];

    [ObservableProperty]
    private KomgaServer? _selectedServer;

    [ObservableProperty]
    private bool _showServerDeleteConfirmation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteServerMessage))]
    private int _linkedComicsCount;

    public string DeleteServerMessage => string.Format(Loc.Instance.ConfirmDeleteServerMessage, LinkedComicsCount);

    [ObservableProperty]
    private KomgaServer? _serverPendingDeletion;

    public int? ActiveServerId => _appSettings?.ActiveServerId;

    [ObservableProperty]
    private string _serverName = string.Empty;

    [ObservableProperty]
    private string _serverUrl = string.Empty;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private ObservableCollection<KomgaHeader> _customHeaders = [];

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private bool _isTestingConnection;

    [ObservableProperty]
    private string? _connectionStatus;

    [ObservableProperty]
    private bool _bypassSslValidation;

    /// <summary>
    /// The address of a StripWolf Server in the home network, as typed (see <see cref="HomeAddress"/>)
    /// </summary>
    [ObservableProperty]
    private string _homeUrl = string.Empty;

    /// <summary>
    /// The type chosen in the server form: Komga or StripWolf Server (<see cref="ServerType.Unknown"/> only while editing a
    /// server saved before the type was asked, until its type is found out or chosen)
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsKomgaServerType), nameof(IsStripWolfServerType))]
    private ServerType _editingServerType = ServerType.Komga;

    public bool IsKomgaServerType
    {
        get => EditingServerType == ServerType.Komga;
        set
        {
            if (value)
            {
                EditingServerType = ServerType.Komga;
            }
        }
    }

    public bool IsStripWolfServerType
    {
        get => EditingServerType == ServerType.StripWolf;
        set
        {
            if (value)
            {
                EditingServerType = ServerType.StripWolf;
            }
        }
    }

    partial void OnEditingServerTypeChanged(ServerType value)
    {
        // A test result was for the other type
        ConnectionStatus = null;
    }

    [ObservableProperty]
    private bool _isPasswordVisible;

    [ObservableProperty]
    private bool _isSupportMeVisible;

    public bool IsSupportMeAllowed =>
#if PLAY_STORE_BUILD
        false;
#else
        true;
#endif

    public string AppVersion
    {
        get
        {
            var assembly = typeof(SettingsViewModel).Assembly;
            var infoVersion = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute;
            
            var fullVersion = infoVersion?.InformationalVersion ?? assembly.GetName().Version?.ToString() ?? "1.0.0";
            
            string displayVersion;
            string? hash = null;

            if (fullVersion.Contains('+'))
            {
                var parts = fullVersion.Split('+');
                displayVersion = parts[0];
                var metadata = parts[1];
                
                // metadata could be just the hash, or Sha.hash, or other things
                if (metadata.StartsWith("Sha.", StringComparison.OrdinalIgnoreCase))
                {
                    hash = metadata[4..];
                }
                else
                {
                    hash = metadata;
                }
                
                if (hash.Length > 8) hash = hash[..8];
            }
            else
            {
                displayVersion = fullVersion;
            }

            return hash != null 
                ? $"Version {displayVersion} (g{hash})" 
                : $"Version {displayVersion}";
        }
    }

    public bool SupportsGuidedReading =>
#if DISABLE_GUIDED_READING
        false;
#else
        true;
#endif

    public bool SupportsEpubFeatures =>
#if DISABLE_EPUB_SUPPORT
        false;
#else
        true;
#endif

    [ObservableProperty]
    private LanguageOption _selectedLanguage = LocalizationService.AvailableLanguages[0];
    
    /// <summary>
    /// Available languages for selection
    /// </summary>
    public IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationService.AvailableLanguages;
    
    // Reading mode settings
    [ObservableProperty]
    private ReadingModeOption? _selectedReadingModeOption;

    [ObservableProperty]
    private ReadingDirectionModeOption? _selectedReadingDirectionModeOption;
    
    [ObservableProperty]
    private HandednessOption? _selectedHandednessOption;

    [ObservableProperty]
    private bool _useFullScreenWhenReading;

    [ObservableProperty]
    private KeepScreenOnOption? _selectedKeepScreenOnOption;

    [ObservableProperty]
    private bool _dimOutsidePanel;

    [ObservableProperty]
    private bool _guidedReadingForPanelData;

    [ObservableProperty]
    private bool _skipAdvertisementPages;

    [ObservableProperty]
    private bool _showCoverAlone = true;

    [ObservableProperty]
    private bool _cropWhiteBorders;

    [ObservableProperty]
    private bool _skipServerMarkedPages;

    [ObservableProperty]
    private bool _showCoversAs3DBooks;

    [ObservableProperty]
    private AppThemeOption? _selectedAppThemeOption;

    [ObservableProperty]
    private EpubConversionThemeOption? _selectedEpubConversionThemeOption;

    [ObservableProperty]
    private EpubOutputResolutionOption? _selectedEpubOutputResolutionOption;

    [ObservableProperty]
    private PdfPageQualityOption? _selectedPdfPageQualityOption;

    public IReadOnlyList<PdfPageQualityOption> AvailablePdfPageQualities =>
    [
        new(PdfPageQuality.Original, Loc.Instance.PdfPageQualityOriginal),
        new(PdfPageQuality.High, Loc.Instance.PdfPageQualityHigh),
        new(PdfPageQuality.Standard, Loc.Instance.PdfPageQualityStandard)
    ];

    [ObservableProperty]
    private ReaderImageQualityOption? _selectedReaderImageQualityOption;

    [ObservableProperty]
    private UnsupportedFormatHandlingModeOption? _selectedUnsupportedFormatHandlingModeOption;

    [ObservableProperty]
    private bool _skipExternalDeleteConfirmation;

    [ObservableProperty]
    private bool _syncReadProgress;

    [ObservableProperty]
    private bool _readBarcodes;

    [ObservableProperty]
    private bool _readImprintPages;

    /// <summary>"Help a server", null where the app does not offer it (phones and tablets)</summary>
    public ServerHelperViewModel? ServerHelper { get; }

    /// <summary>The text recognition is part of this build and there is a download for this system</summary>
    public bool SupportsTextRecognition => _textRecognition.IsSupported;

    public string ReadImprintPagesDescription =>
        string.Format(Resources.Loc.Instance.ReadImprintPagesDescription, Math.Round(_textRecognition.InstalledSize / 1_000_000.0));

    /// <summary>What the text recognition is doing: downloading, ready, or why it does not work</summary>
    public string? TextRecognitionStatus => _textRecognition.State switch
    {
        TextRecognitionState.Downloading => string.Format(Resources.Loc.Instance.TextRecognitionDownloading, (int)(_textRecognition.Progress * 100)),
        TextRecognitionState.Ready => Resources.Loc.Instance.TextRecognitionReady,
        TextRecognitionState.DownloadFailed => Resources.Loc.Instance.TextRecognitionDownloadFailed,
        TextRecognitionState.DoesNotRun => string.Format(OperatingSystem.IsWindows() ? Resources.Loc.Instance.TextRecognitionDoesNotRunWindows
            : Resources.Loc.Instance.TextRecognitionDoesNotRun, _textRecognition.Problem),
        _ => null
    };

    [ObservableProperty]
    private bool _lookUpComicDetails;

    /// <summary>The user's own Google Books API key, saved when the field loses the focus</summary>
    [ObservableProperty]
    private string? _googleBooksApiKey;

    /// <summary>The API token of the user's own Metron account, saved when the field loses the focus</summary>
    [ObservableProperty]
    private string? _metronApiToken;

    [ObservableProperty]
    private int _selectedKomgaParallelDownloads = 1;

    [ObservableProperty]
    private bool _allowMeteredKomgaDownloads;

    [ObservableProperty]
    private NextBooksOption? _selectedNextBooksOption;

    [ObservableProperty]
    private bool _removeReadDownloads;

    [ObservableProperty]
    private int _selectedKomgaSeriesPageSize = 20;

    [ObservableProperty]
    private int _selectedKomgaSearchLimit = 10;

    [ObservableProperty]
    private int _selectedKomgaSmartListSize = 10;

    [ObservableProperty]
    private ObservableCollection<SectionLayoutItemViewModel> _librarySections = [];

    [ObservableProperty]
    private ObservableCollection<SectionLayoutItemViewModel> _komgaSections = [];
    
    /// <summary>
    /// Available reading modes
    /// </summary>
    public IReadOnlyList<ReadingModeOption> AvailableReadingModes =>
        SupportsGuidedReading
            ? [
                new(ReadingMode.Normal, Loc.Instance.ReadingModeNormal),
                new(ReadingMode.Continuous, Loc.Instance.ReadingModeContinuous),
                new(ReadingMode.Zoomed, Loc.Instance.ReadingModeZoomed),
                new(ReadingMode.Guided, Loc.Instance.ReadingModeGuided)
              ]
            : [
                new(ReadingMode.Normal, Loc.Instance.ReadingModeNormal),
                new(ReadingMode.Continuous, Loc.Instance.ReadingModeContinuous),
                new(ReadingMode.Zoomed, Loc.Instance.ReadingModeZoomed)
              ];
    
    /// <summary>
    /// Available handedness options
    /// </summary>
    public IReadOnlyList<HandednessOption> AvailableHandednessOptions =>
    [
        new(Handedness.RightHanded, Loc.Instance.HandednessRight),
        new(Handedness.LeftHanded, Loc.Instance.HandednessLeft)
    ];

    /// <summary>
    /// How long the reader keeps the screen on after the last page turn or touch
    /// </summary>
    public IReadOnlyList<KeepScreenOnOption> AvailableKeepScreenOnOptions =>
    [
        new(ReaderScreenAwake.Off, Loc.Instance.KeepScreenOnOff),
        new(5, string.Format(Loc.Instance.KeepScreenOnMinutesOption, 5)),
        new(10, string.Format(Loc.Instance.KeepScreenOnMinutesOption, 10)),
        new(15, string.Format(Loc.Instance.KeepScreenOnMinutesOption, 15)),
        new(30, string.Format(Loc.Instance.KeepScreenOnMinutesOption, 30)),
        new(60, string.Format(Loc.Instance.KeepScreenOnMinutesOption, 60)),
        new(ReaderScreenAwake.Always, Loc.Instance.KeepScreenOnAlways)
    ];

    /// <summary>
    /// How many unread books after the one being read are kept downloaded
    /// </summary>
    public IReadOnlyList<NextBooksOption> AvailableNextBooksOptions =>
    [
        new(0, Loc.Instance.NextBooksOff),
        new(1, Loc.Instance.NextBooksOne),
        new(2, string.Format(Loc.Instance.NextBooksOption, 2)),
        new(3, string.Format(Loc.Instance.NextBooksOption, 3)),
        new(5, string.Format(Loc.Instance.NextBooksOption, 5)),
        new(10, string.Format(Loc.Instance.NextBooksOption, 10))
    ];

    private NextBooksOption FindNextBooksOption(int books) =>
        AvailableNextBooksOptions.LastOrDefault(o => o.Books <= books) ?? AvailableNextBooksOptions[0];

    /// <summary>
    /// The option for a stored number of minutes; a value from an edited settings file picks the next longer option
    /// </summary>
    private KeepScreenOnOption FindKeepScreenOnOption(int minutes)
    {
        var options = AvailableKeepScreenOnOptions;
        if (minutes <= ReaderScreenAwake.Always)
        {
            return options[^1];
        }
        return options.FirstOrDefault(o => o.Minutes >= minutes && o.Minutes != ReaderScreenAwake.Always) ?? options[^1];
    }

    /// <summary>
    /// Available reading direction options
    /// </summary>
    public IReadOnlyList<ReadingDirectionModeOption> AvailableReadingDirectionModes =>
    [
        new(ReadingDirectionMode.Automatic, Loc.Instance.ReadingDirectionAutomatic),
        new(ReadingDirectionMode.LeftToRight, Loc.Instance.ReadingDirectionLeftToRight),
        new(ReadingDirectionMode.RightToLeft, Loc.Instance.ReadingDirectionRightToLeft),
        new(ReadingDirectionMode.LeftToRightReversedPages, Loc.Instance.ReadingDirectionLeftToRightReversedPages),
        new(ReadingDirectionMode.RightToLeftReversedPages, Loc.Instance.ReadingDirectionRightToLeftReversedPages)
    ];

    public IReadOnlyList<StartupBehaviorOption> AvailableStartupBehaviors => 
    [
        new(StartupBehavior.ContinueWhereLeftOff, Loc.Instance.ContinueWhereLeftOff),
        new(StartupBehavior.Library, Loc.Instance.LibraryView)
    ];

    [ObservableProperty]
    private StartupBehaviorOption? _selectedStartupBehaviorOption;

    public IReadOnlyList<AppThemeOption> AvailableAppThemes =>
    [
        new(AppThemePreference.System, Loc.Instance.ThemeSystem),
        new(AppThemePreference.Light, Loc.Instance.ThemeLight),
        new(AppThemePreference.Dark, Loc.Instance.ThemeDark)
    ];

    public IReadOnlyList<EpubConversionThemeOption> AvailableEpubConversionThemes =>
    [
        new(EpubConversionTheme.System, Loc.Instance.ThemeSystem),
        new(EpubConversionTheme.Light, Loc.Instance.ThemeLight),
        new(EpubConversionTheme.Dark, Loc.Instance.ThemeDark)
    ];

    public IReadOnlyList<EpubOutputResolutionOption> AvailableEpubOutputResolutions =>
    [
        new(EpubOutputResolution.Low, Loc.Instance.ResolutionLow),
        new(EpubOutputResolution.Medium, Loc.Instance.ResolutionMedium),
        new(EpubOutputResolution.High, Loc.Instance.ResolutionHigh)
    ];

    public IReadOnlyList<ReaderImageQualityOption> AvailableReaderImageQualities =>
    [
        new(ReaderImageQuality.High, Loc.Instance.ReaderImageQualityHigh),
        new(ReaderImageQuality.Original, Loc.Instance.ReaderImageQualityOriginal),
        new(ReaderImageQuality.SaveMemory, Loc.Instance.ReaderImageQualitySaveMemory)
    ];

    public IReadOnlyList<UnsupportedFormatHandlingModeOption> AvailableUnsupportedFormatHandlingModes =>
    [
        new(UnsupportedFormatHandlingMode.ConvertOnImport, Loc.Instance.UnsupportedFormatHandlingConvertOnImport),
        new(UnsupportedFormatHandlingMode.ConvertWhileReading, Loc.Instance.UnsupportedFormatHandlingConvertWhileReading)
    ];

    public string UnsupportedFormatHandlingDescription => Loc.Instance.UnsupportedFormatHandlingDescription;

    public IReadOnlyList<int> AvailableKomgaParallelDownloadOptions { get; } = [1, 2, 3, 4];

    public IReadOnlyList<int> AvailableKomgaSeriesPageSizeOptions { get; } = [10, 20, 50, 100];

    public IReadOnlyList<int> AvailableKomgaSearchLimitOptions { get; } = [5, 10, 20, 50];

    public IReadOnlyList<int> AvailableKomgaSmartListSizeOptions { get; } = [5, 10, 20, 50];

    private KomgaServer? _editingServer;

    public UpdateService UpdateService => _updateService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlayStoreBuildAndUnlocked))]
    [NotifyPropertyChangedFor(nameof(IsPlayStoreBuildAndLocked))]
    private bool _isUnlimitedUnlocked;

    public bool IsPlayStoreBuildAndUnlocked => IsPlayStoreBuild && IsUnlimitedUnlocked;

    public bool IsPlayStoreBuildAndLocked => IsPlayStoreBuild && !IsUnlimitedUnlocked;

    public string LicenceSectionHeader => IsPlayStoreBuild ? Resources.Loc.Instance.TrialLicenceAndStats : Resources.Loc.Instance.TrialPersonalReadingStats;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KomgaDownloadsDisplay))]
    private int _komgaDownloadsUsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KomgaViewsDisplay))]
    private int _komgaViewsUsed;

    public string KomgaDownloadsDisplay => $"{KomgaDownloadsUsed}/{TrialService.MaxTrialLimit}";
    public string KomgaViewsDisplay => $"{KomgaViewsUsed}/{TrialService.MaxTrialLimit}";

    [ObservableProperty]
    private ObservableCollection<FormatTrialStatus> _localFormatStatuses = [];

    [ObservableProperty]
    private int _totalPagesRead;

    [ObservableProperty]
    private int _totalComicsOpened;

    [ObservableProperty]
    private int _totalLocalImports;

    [ObservableProperty]
    private int _totalKomgaDownloads;

    public bool IsPlayStoreBuild =>
#if PLAY_STORE_BUILD
        true;
#else
        false;
#endif

    public SettingsViewModel(
        SettingsService settingsService,
        LibraryService libraryService,
        LocalizationService localizationService,
        IExternalLinkService externalLinkService,
        UpdateService updateService,
        TrialService trialService,
        DatabaseService databaseService,
        StripWolfPairingService pairingService,
        ComicBarcodeService barcodeService,
        ComicLookupService lookupService,
        ComicTextService textService,
        TextRecognitionService textRecognition,
        ServerHelperViewModel? serverHelper = null)
    {
        ServerHelper = serverHelper;
        _lookupService = lookupService;
        _textService = textService;
        _textRecognition = textRecognition;
        _textRecognition.Changed += (_, _) => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(TextRecognitionStatus)));
        _barcodeService = barcodeService;
        _settingsService = settingsService;
        _libraryService = libraryService;
        _localizationService = localizationService;
        _externalLinkService = externalLinkService;
        _updateService = updateService;
        _trialService = trialService;
        _databaseService = databaseService;
        _pairingService = pairingService;
        Title = "Settings";
        string? appliedSectionsKey = null;
        string? appliedTrialKey = null;
        _settingsService.SettingsChanged += (_, settings) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _appSettings = settings.Clone();
                OnPropertyChanged(nameof(ActiveServerId));

                // The Komga tab saves the type it found out for a server that was added before the type was asked
                foreach (var server in Servers)
                {
                    if (server.Type == ServerType.Unknown && settings.Servers.FirstOrDefault(s => s.Id == server.Id) is { Type: not ServerType.Unknown } stored)
                    {
                        server.Type = stored.Type;
                    }
                }

                // Settings are saved for many unrelated reasons (switching tabs, opening a comic...): only rebuild the
                // section lists and reload the statistics (database) when something they show changed
                var sectionsKey = SectionLayoutSettings.GetLayoutKey(settings.LibrarySections) + "#" +
                                  SectionLayoutSettings.GetLayoutKey(settings.KomgaSections);
                if (sectionsKey != appliedSectionsKey)
                {
                    appliedSectionsKey = sectionsKey;
                    ReplaceSectionCollection(LibrarySections, settings.LibrarySections);
                    ReplaceSectionCollection(KomgaSections, settings.KomgaSections);
                }

                var trialKey = $"{settings.IsUnlimitedUnlocked}|{settings.PermanentViewedKomgaBooks.Count}|{settings.PermanentViewedLocalPaths.Count}|{settings.LastOpenedComicId}";
                if (trialKey != appliedTrialKey)
                {
                    appliedTrialKey = trialKey;
                    _ = LoadTrialStatusAndStatsAsync();
                }
            });
        };
    }

    private ReadingMode NormalizeReadingMode(ReadingMode value)
    {
        if (!SupportsGuidedReading && value == ReadingMode.Guided)
        {
            return ReadingMode.Zoomed;
        }

        return value;
    }

    private void ReplaceSectionCollection(
        ObservableCollection<SectionLayoutItemViewModel> target,
        IEnumerable<SectionLayoutSettings> source)
    {
        _suppressSectionLayoutPersistence = true;
        try
        {
            foreach (var item in target)
            {
                item.PropertyChanged -= OnSectionLayoutItemChanged;
            }

            target.Clear();
            foreach (var item in source.OrderBy(section => section.Order))
            {
                var sectionViewModel = new SectionLayoutItemViewModel();
                sectionViewModel.Apply(item);
                sectionViewModel.PropertyChanged += OnSectionLayoutItemChanged;
                target.Add(sectionViewModel);
            }
        }
        finally
        {
            _suppressSectionLayoutPersistence = false;
        }
    }

    private void OnSectionLayoutItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressSectionLayoutPersistence || sender is not SectionLayoutItemViewModel section)
        {
            return;
        }

        if (e.PropertyName == nameof(SectionLayoutItemViewModel.Label))
        {
            return;
        }

        section.RefreshLocalization();
        _ = PersistSectionLayoutAsync(section);
    }

    private Task PersistSectionLayoutAsync(SectionLayoutItemViewModel section)
    {
        var collection = GetSectionCollection(section);
        if (collection is null)
        {
            return Task.CompletedTask;
        }

        return _settingsService.UpdateSettingsAsync(settings =>
        {
            if (ReferenceEquals(collection, LibrarySections))
            {
                settings.LibrarySections = CreateSectionSnapshot(LibrarySections, SectionLayoutSettings.CreateDefaultLibrarySections());
            }
            else if (ReferenceEquals(collection, KomgaSections))
            {
                settings.KomgaSections = CreateSectionSnapshot(KomgaSections, SectionLayoutSettings.CreateDefaultKomgaSections());
            }
        });
    }

    private static List<SectionLayoutSettings> CreateSectionSnapshot(
        IEnumerable<SectionLayoutItemViewModel> sections,
        IReadOnlyList<SectionLayoutSettings> defaults)
    {
        return SectionLayoutSettings.MergeWithDefaults(
            sections.Select(section => section.ToSettings()),
            defaults);
    }

    private ObservableCollection<SectionLayoutItemViewModel>? GetSectionCollection(SectionLayoutItemViewModel? section)
    {
        if (section is null)
        {
            return null;
        }

        if (LibrarySections.Contains(section))
        {
            return LibrarySections;
        }

        if (KomgaSections.Contains(section))
        {
            return KomgaSections;
        }

        return null;
    }

    private static void SyncSectionOrder(IReadOnlyList<SectionLayoutItemViewModel> sections)
    {
        for (var index = 0; index < sections.Count; index++)
        {
            sections[index].Order = index;
        }
    }

    [RelayCommand]
    private void TogglePasswordVisibility()
    {
        IsPasswordVisible = !IsPasswordVisible;
    }

    [RelayCommand]
    private void ToggleSupportMe()
    {
        IsSupportMeVisible = !IsSupportMeVisible;
    }

    [RelayCommand]
    private void OpenGitHub()
    {
        _externalLinkService.OpenGitHub();
    }

    [RelayCommand]
    private void OpenPayPal()
    {
        _externalLinkService.OpenPayPal();
    }

    [RelayCommand]
    private void OpenKoFi()
    {
        _externalLinkService.OpenKoFi();
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        await _updateService.CheckForUpdatesManualAsync();
    }

    [RelayCommand]
    private void OpenGitHubReleases()
    {
        _updateService.GoToReleases();
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        await _updateService.DownloadAndInstallUpdateAsync();
    }

    [RelayCommand]
    private void LoadServers()
    {
        _appSettings = _settingsService.LoadSettings();
        Servers.Clear();
        foreach (var server in _appSettings.Servers)
        {
            Servers.Add(server);
        }
            
        // Track the next available ID (NextServerId: ids of deleted servers are never reused)
        if (_appSettings.Servers.Count > 0)
        {
            _nextServerId = _appSettings.Servers.Max(s => s.Id) + 1;
        }
        _nextServerId = Math.Max(_nextServerId, _appSettings.NextServerId);
            
        // Load language setting
        if (_appSettings.UseSystemLanguage)
        {
            SelectedLanguage = AvailableLanguages[0]; // System Default
        }
        else
        {
            SelectedLanguage = AvailableLanguages.FirstOrDefault(l => l.CultureCode == _appSettings.LanguageCode) 
                                ?? AvailableLanguages[0];
        }
            
        // Load reading mode settings
        SelectedAppThemeOption = AvailableAppThemes.FirstOrDefault(o => o.Value == _appSettings.AppTheme) ?? AvailableAppThemes[0];
        var readingMode = NormalizeReadingMode(_appSettings.PreferredReadingMode);
        SelectedReadingModeOption = AvailableReadingModes.FirstOrDefault(o => o.Value == readingMode) ?? AvailableReadingModes[0];
        SelectedReadingDirectionModeOption = AvailableReadingDirectionModes.FirstOrDefault(o => o.Value == _appSettings.PreferredReadingDirectionMode) ?? AvailableReadingDirectionModes[0];
        SelectedHandednessOption = AvailableHandednessOptions.FirstOrDefault(o => o.Value == _appSettings.Handedness) ?? AvailableHandednessOptions[0];
        SelectedStartupBehaviorOption = AvailableStartupBehaviors.FirstOrDefault(o => o.Value == _appSettings.StartupBehavior) ?? AvailableStartupBehaviors[0];
        UseFullScreenWhenReading = _appSettings.UseFullScreenWhenReading;
        SelectedKeepScreenOnOption = FindKeepScreenOnOption(_appSettings.KeepScreenOnMinutes);
        DimOutsidePanel = _appSettings.DimOutsidePanel;
        GuidedReadingForPanelData = _appSettings.GuidedReadingForPanelData;
        SkipAdvertisementPages = _appSettings.SkipAdvertisementPages;
        ShowCoverAlone = _appSettings.ShowCoverAlone;
        CropWhiteBorders = _appSettings.CropWhiteBorders;
        SkipServerMarkedPages = _appSettings.SkipServerMarkedPages;
        ShowCoversAs3DBooks = _appSettings.ShowCoversAs3DBooks;
        SelectedEpubConversionThemeOption = AvailableEpubConversionThemes.FirstOrDefault(o => o.Value == _appSettings.EpubConversionTheme) ?? AvailableEpubConversionThemes[0];
        SelectedEpubOutputResolutionOption = AvailableEpubOutputResolutions.FirstOrDefault(o => o.Value == _appSettings.EpubOutputResolution) ?? AvailableEpubOutputResolutions[0];
        SelectedPdfPageQualityOption = AvailablePdfPageQualities.FirstOrDefault(o => o.Value == _appSettings.PdfPageQuality) ?? AvailablePdfPageQualities[0];
        SelectedReaderImageQualityOption = AvailableReaderImageQualities.FirstOrDefault(o => o.Value == _appSettings.ReaderImageQuality) ?? AvailableReaderImageQualities[0];
        SelectedUnsupportedFormatHandlingModeOption = AvailableUnsupportedFormatHandlingModes.FirstOrDefault(o => o.Value == _appSettings.UnsupportedFormatHandlingMode) ?? AvailableUnsupportedFormatHandlingModes[0];
        SkipExternalDeleteConfirmation = _appSettings.SkipExternalDeleteConfirmation;
        SyncReadProgress = _appSettings.SyncReadProgress;
        ReadBarcodes = _appSettings.ReadBarcodes;
        ReadImprintPages = _appSettings.ReadImprintPages;
        LookUpComicDetails = _appSettings.LookUpComicDetails;
        GoogleBooksApiKey = _appSettings.CatalogueKeys.GoogleBooksApiKey;
        MetronApiToken = _appSettings.CatalogueKeys.MetronApiToken;
        SelectedKomgaParallelDownloads = Math.Max(1, _appSettings.KomgaParallelDownloads);
        AllowMeteredKomgaDownloads = _appSettings.AllowMeteredKomgaDownloads;
        SelectedNextBooksOption = FindNextBooksOption(_appSettings.NextBooksToDownload);
        RemoveReadDownloads = _appSettings.RemoveReadDownloadsSince is not null;
        SelectedKomgaSeriesPageSize = Math.Max(1, _appSettings.KomgaSeriesPageSize);
        SelectedKomgaSearchLimit = Math.Max(1, _appSettings.KomgaSearchLimit);
        SelectedKomgaSmartListSize = Math.Max(1, _appSettings.KomgaSmartListSize);

        if (_appSettings.PreferredReadingMode != readingMode)
        {
            UpdateSetting(s => s.PreferredReadingMode = readingMode);
        }

        ReplaceSectionCollection(LibrarySections, _appSettings.LibrarySections);
        ReplaceSectionCollection(KomgaSections, _appSettings.KomgaSections);
        _ = LoadTrialStatusAndStatsAsync();
    }

    /// <summary>
    /// Persist only the field(s) changed by the caller. The update is applied to the settings service's current
    /// settings instead of saving our whole (possibly stale) _appSettings copy, which used to overwrite changes made
    /// elsewhere in the meantime (trial unlock, viewed comics, folder bookmarks, section layout...).
    /// The same update is applied to _appSettings so this view model keeps reading consistent values.
    /// </summary>
    private void UpdateSetting(Action<AppSettings> update)
    {
        if (_appSettings is null)
        {
            return;
        }

        update(_appSettings);
        _ = _settingsService.UpdateSettingsAsync(update);
    }

    partial void OnReadBarcodesChanged(bool value)
    {
        if (_appSettings is not null && _appSettings.ReadBarcodes != value)
        {
            UpdateSetting(s => s.ReadBarcodes = value);
            if (value)
            {
                // the search reads the settings service, which UpdateSetting changed right away
                _barcodeService.StartBackgroundSearch();
            }
        }
    }

    partial void OnReadImprintPagesChanged(bool value)
    {
        if (_appSettings is not null && _appSettings.ReadImprintPages != value)
        {
            UpdateSetting(s => s.ReadImprintPages = value);
            // downloads the text recognition, or deletes it
            _ = _textService.ApplySettingAsync();
        }
    }

    partial void OnLookUpComicDetailsChanged(bool value)
    {
        if (_appSettings is not null && _appSettings.LookUpComicDetails != value)
        {
            UpdateSetting(s => s.LookUpComicDetails = value);
            _lookupService.StartBackgroundLookup();
        }
    }

    partial void OnGoogleBooksApiKeyChanged(string? value) => UpdateCatalogueKeys(keys => keys with { GoogleBooksApiKey = Entered(value) });

    partial void OnMetronApiTokenChanged(string? value) => UpdateCatalogueKeys(keys => keys with { MetronApiToken = Entered(value) });

    private static string? Entered(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();

    private void UpdateCatalogueKeys(Func<CatalogueKeys, CatalogueKeys> update)
    {
        if (_appSettings is not null && update(_appSettings.CatalogueKeys) != _appSettings.CatalogueKeys)
        {
            UpdateSetting(s => s.CatalogueKeys = update(s.CatalogueKeys));
            // comics with a UPC wait for the Metron token
            _lookupService.StartBackgroundLookup();
        }
    }

    [RelayCommand]
    private void OpenGoogleBooksKeyPage() => _externalLinkService.OpenUrl("https://console.cloud.google.com/apis/library/books.googleapis.com");

    [RelayCommand]
    private void OpenMetronTokenPage() => _externalLinkService.OpenUrl("https://metron.cloud/accounts/tokens/");

    partial void OnSyncReadProgressChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.SyncReadProgress = value);
        }
    }

    partial void OnSelectedAppThemeOptionChanged(AppThemeOption? value)
    {
        if (value is null) return;
        ApplyAppTheme(value.Value);

        if (_appSettings is not null)
        {
            UpdateSetting(s => s.AppTheme = value.Value);
        }
    }

    partial void OnUseFullScreenWhenReadingChanged(bool value)
    {
        // Save to settings
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.UseFullScreenWhenReading = value);
        }
    }

    partial void OnSelectedKeepScreenOnOptionChanged(KeepScreenOnOption? value)
    {
        if (value is null) return;
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.KeepScreenOnMinutes = value.Minutes);
        }
    }

    partial void OnSkipAdvertisementPagesChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.SkipAdvertisementPages = value);
        }
    }

    partial void OnShowCoverAloneChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.ShowCoverAlone = value);
        }
    }

    partial void OnCropWhiteBordersChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.CropWhiteBorders = value);
        }
    }

    partial void OnShowCoversAs3DBooksChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.ShowCoversAs3DBooks = value);
        }
    }

    partial void OnSkipServerMarkedPagesChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.SkipServerMarkedPages = value);
        }
    }

    partial void OnDimOutsidePanelChanged(bool value)
    {
        // Save to settings
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.DimOutsidePanel = value);
        }
    }

    partial void OnGuidedReadingForPanelDataChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.GuidedReadingForPanelData = value);
        }
    }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        // Apply language change
        _localizationService.SetLanguage(value.CultureCode);
        
        // Refresh all localized properties
        OnPropertyChanged(nameof(AvailableReadingModes));
        OnPropertyChanged(nameof(AvailableReadingDirectionModes));
        OnPropertyChanged(nameof(AvailableHandednessOptions));
        OnPropertyChanged(nameof(AvailableKeepScreenOnOptions));
        OnPropertyChanged(nameof(AvailableNextBooksOptions));
        OnPropertyChanged(nameof(AvailableStartupBehaviors));
        OnPropertyChanged(nameof(AvailableAppThemes));
        OnPropertyChanged(nameof(AvailableEpubConversionThemes));
        OnPropertyChanged(nameof(AvailableEpubOutputResolutions));
        OnPropertyChanged(nameof(AvailablePdfPageQualities));
        OnPropertyChanged(nameof(AvailableReaderImageQualities));
        OnPropertyChanged(nameof(AvailableUnsupportedFormatHandlingModes));
        OnPropertyChanged(nameof(UnsupportedFormatHandlingDescription));

        // Re-sync current selections to the new localized options
        if (_appSettings is not null)
        {
            SelectedReadingModeOption = AvailableReadingModes.FirstOrDefault(o => o.Value == _appSettings.PreferredReadingMode);
            SelectedReadingDirectionModeOption = AvailableReadingDirectionModes.FirstOrDefault(o => o.Value == _appSettings.PreferredReadingDirectionMode);
            SelectedHandednessOption = AvailableHandednessOptions.FirstOrDefault(o => o.Value == _appSettings.Handedness);
            SelectedKeepScreenOnOption = FindKeepScreenOnOption(_appSettings.KeepScreenOnMinutes);
            SelectedNextBooksOption = FindNextBooksOption(_appSettings.NextBooksToDownload);
            SelectedStartupBehaviorOption = AvailableStartupBehaviors.FirstOrDefault(o => o.Value == _appSettings.StartupBehavior);
            SelectedAppThemeOption = AvailableAppThemes.FirstOrDefault(o => o.Value == _appSettings.AppTheme);
            SelectedEpubConversionThemeOption = AvailableEpubConversionThemes.FirstOrDefault(o => o.Value == _appSettings.EpubConversionTheme);
            SelectedEpubOutputResolutionOption = AvailableEpubOutputResolutions.FirstOrDefault(o => o.Value == _appSettings.EpubOutputResolution);
            SelectedPdfPageQualityOption = AvailablePdfPageQualities.FirstOrDefault(o => o.Value == _appSettings.PdfPageQuality);
            SelectedReaderImageQualityOption = AvailableReaderImageQualities.FirstOrDefault(o => o.Value == _appSettings.ReaderImageQuality);
            SelectedUnsupportedFormatHandlingModeOption = AvailableUnsupportedFormatHandlingModes.FirstOrDefault(o => o.Value == _appSettings.UnsupportedFormatHandlingMode);
        }

        foreach (var section in LibrarySections) section.RefreshLocalization();
        foreach (var section in KomgaSections) section.RefreshLocalization();

        // Save to settings
        if (_appSettings is not null)
        {
            UpdateSetting(s =>
            {
                s.LanguageCode = value.CultureCode;
                s.UseSystemLanguage = value.CultureCode is null;
            });
        }
    }
    
    partial void OnSelectedReadingModeOptionChanged(ReadingModeOption? value)
    {
        if (value is null) return;
        var normalized = NormalizeReadingMode(value.Value);
        if (normalized != value.Value)
        {
            SelectedReadingModeOption = AvailableReadingModes.FirstOrDefault(o => o.Value == normalized);
            return;
        }

        // Save to settings
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.PreferredReadingMode = normalized);
        }
    }

    partial void OnSelectedReadingDirectionModeOptionChanged(ReadingDirectionModeOption? value)
    {
        if (value is null) return;
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.PreferredReadingDirectionMode = value.Value);
        }
    }
    
    partial void OnSelectedHandednessOptionChanged(HandednessOption? value)
    {
        if (value is null) return;
        // Save to settings
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.Handedness = value.Value);
        }
    }

    partial void OnSelectedStartupBehaviorOptionChanged(StartupBehaviorOption? value)
    {
        // Save to settings
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.StartupBehavior = value.Value);
        }
    }

    partial void OnSelectedEpubConversionThemeOptionChanged(EpubConversionThemeOption? value)
    {
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.EpubConversionTheme = value.Value);
        }
    }

    partial void OnSelectedReaderImageQualityOptionChanged(ReaderImageQualityOption? value)
    {
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.ReaderImageQuality = value.Value);
        }
    }

    partial void OnSelectedPdfPageQualityOptionChanged(PdfPageQualityOption? value)
    {
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.PdfPageQuality = value.Value);
        }
    }

    partial void OnSelectedEpubOutputResolutionOptionChanged(EpubOutputResolutionOption? value)
    {
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.EpubOutputResolution = value.Value);
        }
    }

    partial void OnSelectedKomgaParallelDownloadsChanged(int value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.KomgaParallelDownloads = Math.Max(1, value));
        }
    }

    partial void OnSelectedKomgaSeriesPageSizeChanged(int value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.KomgaSeriesPageSize = Math.Max(1, value));
        }
    }

    partial void OnSelectedKomgaSearchLimitChanged(int value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.KomgaSearchLimit = Math.Max(1, value));
        }
    }

    partial void OnSelectedKomgaSmartListSizeChanged(int value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.KomgaSmartListSize = Math.Max(1, value));
        }
    }

    partial void OnAllowMeteredKomgaDownloadsChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.AllowMeteredKomgaDownloads = value);
        }
    }

    partial void OnSelectedNextBooksOptionChanged(NextBooksOption? value)
    {
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.NextBooksToDownload = value.Books);
        }
    }

    partial void OnRemoveReadDownloadsChanged(bool value)
    {
        if (_appSettings is not null)
        {
            // Also called while the settings are loaded: the time it was switched on stays
            UpdateSetting(s => s.RemoveReadDownloadsSince = value ? s.RemoveReadDownloadsSince ?? DateTime.UtcNow : null);
        }
    }

    partial void OnSelectedUnsupportedFormatHandlingModeOptionChanged(UnsupportedFormatHandlingModeOption? value)
    {
        if (value is not null && _appSettings is not null)
        {
            UpdateSetting(s => s.UnsupportedFormatHandlingMode = value.Value);
        }
    }

    partial void OnSkipExternalDeleteConfirmationChanged(bool value)
    {
        if (_appSettings is not null)
        {
            UpdateSetting(s => s.SkipExternalDeleteConfirmation = value);
        }
    }

    private static KomgaServer CopyServer(KomgaServer server)
    {
        return new KomgaServer
        {
            Id = server.Id,
            Name = server.Name,
            BaseUrl = server.BaseUrl,
            HomeUrl = server.HomeUrl,
            HomeKeyHash = server.HomeKeyHash,
            Username = server.Username,
            Password = server.Password,
            ApiKey = server.ApiKey,
            CustomHeaders = server.CustomHeaders.Select(h => new KomgaHeader { Name = h.Name, Value = h.Value }).ToList(),
            LastConnected = server.LastConnected,
            BypassSslValidation = server.BypassSslValidation,
            Type = server.Type
        };
    }

    private static void ApplyAppTheme(AppThemePreference theme)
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
    private void AddHeader()
    {
        CustomHeaders.Add(new KomgaHeader());
    }

    [RelayCommand]
    private void RemoveHeader(KomgaHeader? header)
    {
        if (header is not null)
        {
            CustomHeaders.Remove(header);
        }
    }

    [RelayCommand]
    private void AddServer()
    {
        _editingServer = null;
        ServerName = string.Empty;
        ServerUrl = string.Empty;
        HomeUrl = string.Empty;
        Username = string.Empty;
        Password = string.Empty;
        ApiKey = string.Empty;
        BypassSslValidation = false;
        EditingServerType = ServerType.Komga;
        CustomHeaders.Clear();
        ConnectionStatus = null;
        IsPasswordVisible = false;
        IsEditing = true;
    }

    [RelayCommand]
    private void EditServer(KomgaServer? server)
    {
        if (server is null)
        {
            return;
        }

        _editingServer = server;
        ServerName = server.Name;
        ServerUrl = server.BaseUrl;
        HomeUrl = server.HomeUrl;
        Username = server.Username;
        Password = server.Password;
        ApiKey = server.ApiKey;
        BypassSslValidation = server.BypassSslValidation;
        EditingServerType = server.Type;
        CustomHeaders.Clear();
        foreach (var header in server.CustomHeaders)
        {
            CustomHeaders.Add(new KomgaHeader { Name = header.Name, Value = header.Value });
        }
        ConnectionStatus = null;
        IsPasswordVisible = false;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        CancelConnectionTest();
        IsEditing = false;
        IsPasswordVisible = false;
        _editingServer = null;
        BypassSslValidation = false;
        CustomHeaders.Clear();
    }

    private void CancelConnectionTest()
    {
        var testConnectionCts = _testConnectionCts;
        _testConnectionCts = null;
        if (testConnectionCts is null)
        {
            return;
        }

        testConnectionCts.Cancel();
        testConnectionCts.Dispose();
        IsTestingConnection = false;
    }

    [RelayCommand]
    private async Task SaveServerAsync()
    {
        if (string.IsNullOrWhiteSpace(ServerName) ||
            string.IsNullOrWhiteSpace(ServerUrl))
        {
            ErrorMessage = Loc.Instance.ServerNameAndUrlRequired;
            return;
        }

        bool hasAuth = !string.IsNullOrWhiteSpace(ApiKey) || 
                       (!string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password));

        if (!hasAuth)
        {
            ErrorMessage = Loc.Instance.ServerCredentialsRequired;
            return;
        }

        // Validate URL format
        if (!Uri.TryCreate(ServerUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            ErrorMessage = Loc.Instance.InvalidUrl;
            return;
        }

        if (!TryGetHomeUrl(out var homeUrl))
        {
            ErrorMessage = Loc.Instance.InvalidHomeAddress;
            return;
        }

        await ExecuteAsync(async () =>
        {
            KomgaServer server;
            if (_editingServer is not null)
            {
                server = _editingServer;
            }
            else
            {
                server = new KomgaServer
                {
                    Id = _nextServerId++
                };
            }
            
            server.Name = ServerName;
            server.BaseUrl = ServerUrl.TrimEnd('/');
            server.HomeUrl = homeUrl;
            server.Username = Username;
            server.Password = Password;
            server.ApiKey = ApiKey;
            server.BypassSslValidation = BypassSslValidation;
            server.Type = EditingServerType;
            server.CustomHeaders = CustomHeaders.Where(h => !string.IsNullOrWhiteSpace(h.Name)).ToList();

            await PersistServerAsync(server, _editingServer);

            IsEditing = false;
            _editingServer = null;
            CustomHeaders.Clear();
        }, Loc.Instance.SaveServerFailed);
    }

    /// <summary>
    /// The home address of the form; empty when none was typed, and for Komga, which has none
    /// </summary>
    /// <returns>false: what was typed is no address</returns>
    private bool TryGetHomeUrl(out string homeUrl)
    {
        homeUrl = string.Empty;
        return !IsStripWolfServerType || string.IsNullOrWhiteSpace(HomeUrl) || HomeAddress.TryNormalize(HomeUrl, out homeUrl);
    }

    /// <summary>
    /// Stores a new or changed server in the settings and the server list: the one way servers are saved, by the server
    /// form and by the pairing with a StripWolf Server.
    /// </summary>
    /// <param name="server">The server; for a new one the id is resolved here</param>
    /// <param name="existingInstance">The instance in <see cref="Servers"/> it replaces, null for a new server</param>
    private async Task PersistServerAsync(KomgaServer server, KomgaServer? existingInstance)
    {
        _appSettings ??= new AppSettings();

        var isNewServer = existingInstance is null;
        var isIdResolved = false;
        // Only the edited server (and, if needed, the active server id) is written, on top of the current settings.
        // The server (including Password/ApiKey) is stored in the settings cache, the service writes the secrets
        // to the encrypted credentials file and strips them from settings.json.
        var applyServer = (AppSettings settings) =>
        {
            if (isNewServer && !isIdResolved)
            {
                // Never reuse the id of a deleted server (NextServerId), and never collide with an id which was
                // added elsewhere in the meantime
                var minimumId = Math.Max(settings.NextServerId, settings.Servers.Count > 0 ? settings.Servers.Max(s => s.Id) + 1 : 1);
                if (server.Id < minimumId || settings.Servers.Any(s => s.Id == server.Id))
                {
                    server.Id = minimumId;
                }
                _nextServerId = Math.Max(_nextServerId, server.Id + 1);
            }
            isIdResolved = true;
            if (isNewServer)
            {
                settings.NextServerId = Math.Max(settings.NextServerId, server.Id + 1);
            }

            // Ensure we have a browsing server ID set if this is the only server
            if (settings.ActiveServerId == null || settings.Servers.Count == 0)
            {
                settings.ActiveServerId = server.Id;
            }

            var settingsIndex = settings.Servers.FindIndex(s => s.Id == server.Id);
            var serverCopy = CopyServer(server);
            // The key was maybe read after the form was opened, and it belongs to the server at that address
            serverCopy.HomeKeyHash = settingsIndex >= 0 && settings.Servers[settingsIndex].BaseUrl == server.BaseUrl
                ? settings.Servers[settingsIndex].HomeKeyHash
                : null;
            if (settingsIndex >= 0)
            {
                settings.Servers[settingsIndex] = serverCopy;
            }
            else
            {
                settings.Servers.Add(serverCopy);
            }
        };

        var saveTask = _settingsService.UpdateSettingsAsync(applyServer);
        // The update action ran synchronously above, so server.Id is final now
        applyServer(_appSettings);

        if (isNewServer)
        {
            Servers.Add(server);
        }
        else
        {
            var index = Servers.IndexOf(existingInstance!);
            if (index >= 0)
            {
                Servers[index] = server;
            }
        }

        // Persist settings with encrypted password
        await saveTask;
    }

    #region Pairing with a StripWolf Server

    // The code of a pairing link: a secret until it is redeemed, never shown
    private string? _pairingLinkCode;
    private CancellationTokenSource? _pairingCts;

    /// <summary>
    /// The pairing dialog is open
    /// </summary>
    [ObservableProperty]
    private bool _isPairing;

    /// <summary>
    /// The dialog shows a link (QR code): address and code came with it, only the device name can be changed
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPairing))]
    private bool _isPairingFromLink;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PairingHost), nameof(IsPairingPlainHttp), nameof(PairingExistingServerText), nameof(CanConfirmPairing))]
    private string _pairingServerUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPairing))]
    private string _pairingCode = string.Empty;

    [ObservableProperty]
    private string _pairingDeviceName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPairing))]
    private bool _isRedeemingPairing;

    /// <summary>
    /// Pairing finished (successfully): only "Close" is left
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPairing))]
    private bool _isPairingDone;

    /// <summary>
    /// The link could not be read: nothing to confirm
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPairing))]
    private bool _isPairingLinkInvalid;

    [ObservableProperty]
    private string? _pairingStatus;

    /// <summary>
    /// The host (and port) of the address to confirm, empty while the typed address is not valid
    /// </summary>
    public string PairingHost => PairingAddress.TryNormalize(PairingServerUrl, out var baseUrl, out _) ? PairingCodeRules.GetDisplayHost(baseUrl) : string.Empty;

    /// <summary>
    /// The address uses http: the code and the API key would travel unencrypted
    /// </summary>
    public bool IsPairingPlainHttp => PairingAddress.TryNormalize(PairingServerUrl, out var baseUrl, out _) && PairingCodeRules.IsPlainHttp(baseUrl);

    /// <summary>
    /// "This server is already configured, its API key will be replaced", empty for a new server
    /// </summary>
    public string PairingExistingServerText =>
        PairingAddress.TryNormalize(PairingServerUrl, out var baseUrl, out _) && StripWolfPairingService.FindServerWithBaseUrl(Servers, baseUrl) is { } existing
            ? string.Format(Loc.Instance.PairingExistingServer, existing.Name)
            : string.Empty;

    public bool CanConfirmPairing => !IsRedeemingPairing && !IsPairingDone && !IsPairingLinkInvalid
                                     && PairingAddress.TryNormalize(PairingServerUrl, out _, out _)
                                     && (IsPairingFromLink || PairingCodeRules.TryNormalizeCode(PairingCode, out _));

    /// <summary>
    /// "Pair with StripWolf Server" in the settings: enter the address and the short code shown next to the QR code
    /// </summary>
    [RelayCommand]
    private void StartPairing()
    {
        ResetPairing();
        IsPairingFromLink = false;
        IsPairing = true;
    }

    /// <summary>
    /// A <c>stripwolf://pair</c> link opened the app (QR code scanned with the camera app, or clicked on the desktop).
    /// Shows the confirmation; nothing is sent before the user confirms the address.
    /// </summary>
    public void BeginPairingFromLink(string uri)
    {
        ResetPairing();
        IsPairingFromLink = true;
        if (PairingLink.TryParse(uri, out var link))
        {
            PairingServerUrl = link.BaseUrl;
            _pairingLinkCode = link.Code;
        }
        else
        {
            IsPairingLinkInvalid = true;
            PairingStatus = "✗ " + Loc.Instance.PairingInvalidLink;
        }
        IsPairing = true;
    }

    [RelayCommand]
    private void CancelPairing()
    {
        _pairingCts?.Cancel();
        ResetPairing();
        IsPairing = false;
    }

    [RelayCommand]
    private async Task ConfirmPairingAsync()
    {
        if (!PairingAddress.TryNormalize(PairingServerUrl, out var baseUrl, out _))
        {
            PairingStatus = "✗ " + Loc.Instance.PairingInvalidAddress;
            return;
        }

        var code = IsPairingFromLink ? _pairingLinkCode : null;
        if (code is null && !PairingCodeRules.TryNormalizeCode(PairingCode, out code))
        {
            PairingStatus = "✗ " + Loc.Instance.PairingInvalidShortCode;
            return;
        }

        _pairingCts?.Cancel();
        var pairingCts = new CancellationTokenSource();
        _pairingCts = pairingCts;
        IsRedeemingPairing = true;
        PairingStatus = Loc.Instance.PairingConnecting;
        try
        {
            var deviceName = StripWolfPairingService.CleanDeviceName(PairingDeviceName) ?? StripWolfPairingService.GetDefaultDeviceName();
            var outcome = await Task.Run(() => _pairingService.RedeemAsync(baseUrl, code, deviceName, pairingCts.Token));
            if (!outcome.IsSuccess)
            {
                if (ReferenceEquals(_pairingCts, pairingCts))
                {
                    PairingStatus = "✗ " + GetPairingErrorMessage(outcome);
                }
                return;
            }

            // The server created the API key: it is saved even when the dialog was closed in the meantime

            // The code is used up now, it must not be sent again
            _pairingLinkCode = null;
            PairingCode = string.Empty;

            var existing = StripWolfPairingService.FindServerWithBaseUrl(Servers, baseUrl);
            var server = StripWolfPairingService.ApplyPairing(existing, baseUrl, outcome.Response!);
            if (existing is null)
            {
                server.Id = _nextServerId++;
            }
            await PersistServerAsync(server, existing);

            Logger.Info($"Paired with StripWolf Server at {PairingCodeRules.GetDisplayHost(baseUrl)} ({(existing is null ? "new server" : "API key of an existing server replaced")})");
            if (!ReferenceEquals(_pairingCts, pairingCts))
            {
                return;
            }
            IsPairingDone = true;
            PairingStatus = "✓ " + string.Format(Loc.Instance.PairingSucceeded, server.Name, outcome.Response!.User?.Email ?? string.Empty);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by closing the dialog
        }
        catch (Exception ex)
        {
            Logger.Error("Pairing with a StripWolf Server failed", ex);
            if (ReferenceEquals(_pairingCts, pairingCts))
            {
                PairingStatus = "✗ " + string.Format(Loc.Instance.ConnectionErrorWithReason, ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_pairingCts, pairingCts))
            {
                _pairingCts = null;
                IsRedeemingPairing = false;
            }
            pairingCts.Dispose();
        }
    }

    private static string GetPairingErrorMessage(PairingRedeemOutcome outcome)
    {
        return outcome.Status switch
        {
            PairingRedeemStatus.InvalidCode => Loc.Instance.PairingCodeInvalid,
            PairingRedeemStatus.RateLimited when outcome.RetryAfter is { } retryAfter =>
                string.Format(Loc.Instance.PairingRateLimitedMinutes, Math.Max(1, (int)Math.Ceiling(retryAfter.TotalMinutes))),
            PairingRedeemStatus.RateLimited => Loc.Instance.PairingRateLimited,
            PairingRedeemStatus.NotStripWolfServer => string.Format(Loc.Instance.PairingNotStripWolfServer, outcome.Detail),
            PairingRedeemStatus.Unreachable => string.Format(Loc.Instance.PairingUnreachable, outcome.Detail),
            PairingRedeemStatus.CertificateError => Loc.Instance.PairingCertificateError,
            PairingRedeemStatus.TimedOut => Loc.Instance.PairingTimedOut,
            _ => string.Format(Loc.Instance.PairingServerError, outcome.Detail)
        };
    }

    private void ResetPairing()
    {
        _pairingCts = null;
        _pairingLinkCode = null;
        IsRedeemingPairing = false;
        IsPairingDone = false;
        IsPairingLinkInvalid = false;
        PairingStatus = null;
        PairingServerUrl = string.Empty;
        PairingCode = string.Empty;
        PairingDeviceName = StripWolfPairingService.GetDefaultDeviceName();
    }

    #endregion

    [RelayCommand]
    private async Task DeleteServerAsync(KomgaServer? server)
    {
        if (server is null || _appSettings is null)
        {
            return;
        }

        // Check if comics are linked to this server
        var linkedComics = await _libraryService.GetComicsByServerIdAsync(server.Id);
        if (linkedComics.Count > 0)
        {
            // Show confirmation overlay
            ServerPendingDeletion = server;
            LinkedComicsCount = linkedComics.Count;
            ShowServerDeleteConfirmation = true;
            return;
        }

        // No linked comics, delete directly
        await PerformDeleteServerAsync(server);
    }

    [RelayCommand]
    private async Task ConfirmDeleteServerAsync()
    {
        if (ServerPendingDeletion != null)
        {
            await PerformDeleteServerAsync(ServerPendingDeletion);
            CancelDeleteServer();
        }
    }

    [RelayCommand]
    private void CancelDeleteServer()
    {
        ShowServerDeleteConfirmation = false;
        ServerPendingDeletion = null;
        LinkedComicsCount = 0;
    }

    private async Task PerformDeleteServerAsync(KomgaServer server)
    {
        await ExecuteAsync(async () =>
        {
            Servers.Remove(server);

            var removeServer = (AppSettings settings) =>
            {
                settings.Servers.RemoveAll(s => s.Id == server.Id);

                // If the deleted server was the browsing server, reset it
                if (settings.ActiveServerId == server.Id)
                {
                    settings.ActiveServerId = settings.Servers.FirstOrDefault()?.Id;
                }
            };

            if (_appSettings is not null)
            {
                removeServer(_appSettings);
            }

            await _settingsService.UpdateSettingsAsync(removeServer);

            // Before, everything which referenced the server stayed behind: the downloaded comics kept syncing against
            // whichever server got the id next, its queued progress/downloads were sent there, and its thumbnails stayed.
            await _databaseService.DetachServerAsync(server.Id);
            KomgaThumbnailCache.DeleteServer(server.Id);
        }, Loc.Instance.DeleteServerFailed);
    }

    [RelayCommand]
    private async Task SetBrowsingServerAsync(KomgaServer? server)
    {
        if (server is null || _appSettings is null)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            // Persist only the active server id
            await _settingsService.UpdateSettingsAsync(settings => settings.ActiveServerId = server.Id);

            // Refresh the list
            LoadServers();
        }, Loc.Instance.SetBrowsingServerFailed);
    }

    /// <summary>
    /// Tries the home address of the server in the form
    /// </summary>
    /// <param name="testServer">The server, which was reached at its public address</param>
    /// <param name="homeUrl">The home address</param>
    /// <param name="cancellationToken">Ends the test</param>
    private static async Task<string> TestHomeAddressAsync(KomgaServer testServer, string homeUrl, CancellationToken cancellationToken)
    {
        var homeServer = CopyServer(testServer);
        homeServer.HomeUrl = homeUrl;
        using var homeApiService = new KomgaApiService();
        homeApiService.Configure(homeServer);
        return await Task.Run(() => homeApiService.CheckHomeAddressAsync(cancellationToken)) switch
        {
            HomeAddressStatus.Reached => "✓ " + Loc.Instance.HomeAddressReached,
            HomeAddressStatus.OtherServer => "⚠ " + Loc.Instance.HomeAddressOtherServer,
            HomeAddressStatus.NotSupported => "⚠ " + Loc.Instance.HomeAddressNotSupported,
            _ => Loc.Instance.HomeAddressNotReached
        };
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
        {
            ConnectionStatus = Loc.Instance.ServerUrlRequired;
            return;
        }

        bool hasAuth = !string.IsNullOrWhiteSpace(ApiKey) || 
                       (!string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password));

        if (!hasAuth)
        {
            ConnectionStatus = Loc.Instance.ServerCredentialsRequired;
            return;
        }

        if (!TryGetHomeUrl(out var homeUrl))
        {
            ConnectionStatus = Loc.Instance.InvalidHomeAddress;
            return;
        }

        CancelConnectionTest();
        var testConnectionCts = new CancellationTokenSource();
        _testConnectionCts = testConnectionCts;
        IsTestingConnection = true;
        ConnectionStatus = Loc.Instance.TestingConnection;

        try
        {
            var testServer = new KomgaServer
            {
                BaseUrl = ServerUrl.TrimEnd('/'),
                Username = Username,
                Password = Password,
                ApiKey = ApiKey,
                BypassSslValidation = BypassSslValidation,
                Type = EditingServerType,
                CustomHeaders = CustomHeaders.Where(h => !string.IsNullOrWhiteSpace(h.Name)).ToList()
            };

            using var testKomgaApiService = new KomgaApiService();
            testKomgaApiService.Configure(testServer);
            var result = await Task.Run(() => testKomgaApiService.TestConnectionWithDetailsAsync(testConnectionCts.Token));

            if (!ReferenceEquals(_testConnectionCts, testConnectionCts))
            {
                return;
            }

            string? updateHint = null;
            string? serverKind = null;
            string? typeWarning = null;
            string? homeAddressResult = null;
            if (result.Success)
            {
                try
                {
                    var compatibility = await Task.Run(() => testKomgaApiService.CheckServerCompatibilityAsync(testConnectionCts.Token));
                    updateHint = compatibility?.GetUpdateHint();
                    if (testServer.Type == ServerType.StripWolf)
                    {
                        // Only checks the type the user chose, StripWolf never picks one by itself
                        var capabilities = await Task.Run(() => testKomgaApiService.GetStripWolfCapabilitiesAsync(testConnectionCts.Token));
                        if (capabilities is not null)
                        {
                            serverKind = string.Format(Loc.Instance.StripWolfServerDetected, capabilities.Version);
                            if (homeUrl.Length > 0)
                            {
                                homeAddressResult = await TestHomeAddressAsync(testServer, homeUrl, testConnectionCts.Token);
                            }
                        }
                        else
                        {
                            typeWarning = Loc.Instance.NotAStripWolfServer;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Cancelled or superseded by a newer test, the connection itself worked
                }
                if (!ReferenceEquals(_testConnectionCts, testConnectionCts))
                {
                    return;
                }
            }

            ConnectionStatus = result.Success
                ? "✓ " + Loc.Instance.ConnectionSuccessful
                  + (serverKind is null ? string.Empty : Environment.NewLine + serverKind)
                  + (homeAddressResult is null ? string.Empty : Environment.NewLine + homeAddressResult)
                  + (typeWarning is null ? string.Empty : Environment.NewLine + "⚠ " + typeWarning)
                  + (updateHint is null ? string.Empty : Environment.NewLine + "⚠ " + updateHint)
                : string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "✗ " + Loc.Instance.ConnectionFailed
                    : "✗ " + string.Format(Loc.Instance.ConnectionFailedWithReason, result.ErrorMessage);
        }
        catch (Exception ex)
        {
            Logger.Error("Komga connection test failed", ex);
            ConnectionStatus = "✗ " + string.Format(Loc.Instance.ConnectionErrorWithReason, ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_testConnectionCts, testConnectionCts))
            {
                _testConnectionCts = null;
                testConnectionCts.Dispose();
                IsTestingConnection = false;
            }
        }
    }

    [RelayCommand]
    private async Task MoveSectionUpAsync(SectionLayoutItemViewModel? section)
    {
        var collection = GetSectionCollection(section);
        if (section is null || collection is null)
        {
            return;
        }

        var index = collection.IndexOf(section);
        if (index <= 0)
        {
            return;
        }

        await MoveSectionAsync(section, collection[index - 1]);
    }

    [RelayCommand]
    private async Task MoveSectionDownAsync(SectionLayoutItemViewModel? section)
    {
        var collection = GetSectionCollection(section);
        if (section is null || collection is null)
        {
            return;
        }

        var index = collection.IndexOf(section);
        if (index < 0 || index >= collection.Count - 1)
        {
            return;
        }

        await MoveSectionAsync(section, collection[index + 1]);
    }

    public async Task MoveSectionAsync(SectionLayoutItemViewModel? section, SectionLayoutItemViewModel? targetSection)
    {
        var sourceCollection = GetSectionCollection(section);
        var targetCollection = GetSectionCollection(targetSection);
        if (section is null ||
            targetSection is null ||
            sourceCollection is null ||
            targetCollection is null ||
            !ReferenceEquals(sourceCollection, targetCollection) ||
            ReferenceEquals(section, targetSection))
        {
            return;
        }

        var sourceIndex = sourceCollection.IndexOf(section);
        var targetIndex = targetCollection.IndexOf(targetSection);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
        {
            return;
        }

        _suppressSectionLayoutPersistence = true;
        try
        {
            sourceCollection.Move(sourceIndex, targetIndex);
            SyncSectionOrder(sourceCollection);
        }
        finally
        {
            _suppressSectionLayoutPersistence = false;
        }

        await PersistSectionLayoutAsync(section);
    }

    [RelayCommand]
    private void RequestUnlock()
    {
        _trialService.RequestPremiumUnlock();
    }

    public async Task LoadTrialStatusAndStatsAsync()
    {
        IsUnlimitedUnlocked = _trialService.IsUnlimitedUnlocked;

        // Load stats from database
        TotalPagesRead = await _databaseService.GetUsageCountAsync("PagesRead");
        TotalComicsOpened = await _databaseService.GetUsageCountAsync("ComicOpen");
        TotalLocalImports = await _databaseService.GetUsageCountAsync("LocalImport");
        TotalKomgaDownloads = await _databaseService.GetUsageCountAsync("KomgaDownload");

        if (!IsUnlimitedUnlocked)
        {
            // Load trial limits
            var settings = _settingsService.LoadSettings();
            var comics = await _databaseService.GetComicsAsync();

            KomgaDownloadsUsed = comics.Count(c => c.Source == ComicSource.Server);
            KomgaViewsUsed = settings.PermanentViewedKomgaBooks.Count;

            var formats = TrialService.AllowedFormats;
            var formatList = new List<FormatTrialStatus>();

            foreach (var fmt in formats)
            {
                var imports = comics.Count(c => 
                {
                    if (c.Source == ComicSource.Server) return false;
                    var cExt = Path.GetExtension(c.FilePath)?.TrimStart('.')?.ToLowerInvariant();
                    return cExt == fmt;
                });

                var views = settings.PermanentViewedLocalPaths.Count(p => 
                {
                    var cExt = Path.GetExtension(p)?.TrimStart('.')?.ToLowerInvariant();
                    return cExt == fmt;
                });

                formatList.Add(new FormatTrialStatus(fmt.ToUpperInvariant(), imports, views));
            }

            Dispatcher.UIThread.Post(() =>
            {
                LocalFormatStatuses.Clear();
                foreach (var status in formatList)
                {
                    LocalFormatStatuses.Add(status);
                }
            });
        }
    }

    [RelayCommand]
    private void ReportIssue()
    {
        string platform = "Unknown";
        if (System.OperatingSystem.IsAndroid()) platform = "Android";
        else if (System.OperatingSystem.IsWindows()) platform = "Windows";
        else if (System.OperatingSystem.IsMacOS()) platform = "macOS";
        else if (System.OperatingSystem.IsLinux()) platform = "Linux";
        else if (System.OperatingSystem.IsIOS()) platform = "iOS";

        var osDesc = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
        var version = AppVersion;

        var body = $"""
**Describe the bug**
[A clear and concise description of what the bug is.]

**To Reproduce**
1. Go to '...'
2. Click on '...'
3. Scroll down to '...'
4. See error

**Environment Details:**
- App Version: {version}
- Platform: {platform}
- OS Description: {osDesc}
""";

        var url = $"https://github.com/dapplo/StripWolf/issues/new?body={System.Uri.EscapeDataString(body)}";
        _externalLinkService.OpenUrl(url);
    }
}

public record FormatTrialStatus(string Format, int ImportsUsed, int ViewsUsed)
{
    public int ImportsRemaining => Math.Max(0, TrialService.MaxTrialLimit - ImportsUsed);
    public int ViewsRemaining => Math.Max(0, TrialService.MaxTrialLimit - ViewsUsed);
    public string ImportsDisplay => $"{ImportsUsed}/{TrialService.MaxTrialLimit}";
    public string ViewsDisplay => $"{ViewsUsed}/{TrialService.MaxTrialLimit}";
}
