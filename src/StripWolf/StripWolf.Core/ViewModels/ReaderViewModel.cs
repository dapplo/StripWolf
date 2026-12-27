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
using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Threading;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Reading;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using NormalizedRect = StripWolf.Core.Editing.NormalizedRect;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// View model for the comic reader page
/// </summary>
public partial class ReaderViewModel : ViewModelBase
{
    private readonly LibraryService _libraryService;
    private readonly ComicReaderService _comicReaderService;
    private readonly KomgaSyncService _komgaSyncService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly PanelDetectionService _panelDetectionService;
    private readonly ComicPanelDataService _comicPanelDataService;
    private readonly PanelFixService _panelFixService;
    private readonly SettingsService _settingsService;
    private readonly EpubShadowConversionService _epubShadowConversionService;
    private readonly DispatcherTimer _periodicSyncTimer;

    /// <summary>
    /// Sends the page to Komga once the reader stopped turning pages for <see cref="IdlePushDelay"/>, so another
    /// device sees where the reader is without waiting for the periodic sync or the reader to close
    /// </summary>
    private readonly DispatcherTimer _idlePushTimer;
    internal static readonly TimeSpan IdlePushDelay = TimeSpan.FromSeconds(30);
    private string? _readerFilePath;
    private CancellationTokenSource? _saveProgressCts;

    [ObservableProperty]
    private int _comicId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdvanceOrShowEndChoices))]
    [NotifyPropertyChangedFor(nameof(CanViewSeriesOnKomgaOption))]
    [NotifyPropertyChangedFor(nameof(HasPreviousPage))]
    [NotifyPropertyChangedFor(nameof(HasNextPage))]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    [NotifyPropertyChangedFor(nameof(IsFirstPage))]
    [NotifyPropertyChangedFor(nameof(IsLastPage))]
    [NotifyPropertyChangedFor(nameof(MaxSliderValue))]
    [NotifyPropertyChangedFor(nameof(HasKomgaSeriesLink))]
    [NotifyPropertyChangedFor(nameof(IsFavorite))]
    [NotifyPropertyChangedFor(nameof(KomgaSyncStatus))]
    [NotifyPropertyChangedFor(nameof(KomgaSyncPromptMessage))]
    private Comic? _comic;

    public string? KomgaSyncStatus => Comic is null
        ? null
        : Comic.RemoteFileReplaced
            ? Resources.Loc.Instance.KomgaFileReplaced
            : Resources.Loc.Instance.GetKomgaSyncStateText(Comic.SyncState);

    private int _currentPage;

    public int CurrentPage
    {
        get => _currentPage;
        set
        {
            if (_isInitializingComic && value != _currentPage)
            {
                return;
            }
            if (SetProperty(ref _currentPage, value))
            {
                NotifyPagePosition();
                OnCurrentPageChanged(value);
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextPage))]
    [NotifyPropertyChangedFor(nameof(IsLastPage))]
    [NotifyPropertyChangedFor(nameof(CanAdvanceOrShowEndChoices))]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    private bool _hasPendingEpubConversion;

    [ObservableProperty]
    private string? _readerStatusMessage;

    [ObservableProperty]
    private Bitmap? _currentPageImage;

    [ObservableProperty]
    private Bitmap? _leftPageImage;

    [ObservableProperty]
    private Bitmap? _rightPageImage;

    [ObservableProperty]
    private bool _isControlsVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomDisplay))]
    private double _zoomLevel = 1.0;

    [ObservableProperty]
    private bool _isFullScreen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StretchModeIconKey))]
    private StretchMode _stretchMode = StretchMode.FitPage;

    partial void OnStretchModeChanged(StretchMode value)
    {
        // Reset manual zoom when switching fit modes
        ZoomLevel = 1.0;
        OnDecodeRequirementsChanged();
    }

    partial void OnZoomLevelChanged(double value)
    {
        if (value > 1.01)
        {
            // Zooming in on a page which was decoded at screen resolution: load the full resolution version
            _ = ReloadCurrentPageAtFullResolutionAsync();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    [NotifyPropertyChangedFor(nameof(MaxSliderValue))]
    private bool _isTwoPageMode;

    private bool _isLoadingPage;
    private bool _isInitializingComic;
    private int _lastLoadedPageIndex = -1;
    private bool _shouldSelectLastPanel;
    private long _epubConversionUpdateVersion;
    private CancellationTokenSource? _pageLoadingCts;

    // Static semaphore to limit concurrent bitmap decodes globally in the reader
    // This prevents memory spikes during rapid page flipping
    private static readonly SemaphoreSlim GlobalDecodeSemaphore = new(2, 2);

    // Separate (single) slot for background prefetching, so prefetches of the previous/next page can never
    // block the decode of the page the user actually navigated to.
    private static readonly SemaphoreSlim PrefetchDecodeSemaphore = new(1, 1);
    private CancellationTokenSource? _prefetchCts;

    // How the page bitmaps were made: a page can be decoded smaller than its native resolution, and without its white border
    private readonly ConditionalWeakTable<Bitmap, PageBitmapInfo> _pageBitmapInfos = new();

    /// <param name="Size">The size of what is shown at the native resolution of the file</param>
    /// <param name="IsDownscaled">Decoded at screen resolution, smaller than the file</param>
    /// <param name="IsCropped">Shown without the white border</param>
    private sealed record PageBitmapInfo(Avalonia.Size Size, bool IsDownscaled, bool IsCropped);
    private bool _isUpgradingResolution;

    /// <summary>
    /// True while the current page bitmap is swapped for the same page at a higher resolution,
    /// views should keep their scroll position.
    /// </summary>
    public bool IsReplacingPageResolution { get; private set; }

    // Pre-decoded bitmap cache for instant page display without loading bar.
    // Each entry remembers how it was decoded, so a page prepared for single-page mode is never
    // shown in two-page mode (or after a zoom/stretch change) at the wrong resolution.
    private readonly Dictionary<int, PrefetchedBitmap> _bitmapPrefetchCache = new();
    private readonly object _bitmapPrefetchLock = new();
    private int _prefetchAnchorPage;

    private readonly record struct PrefetchedBitmap(Bitmap Bitmap, PageDecode Decode);

    // Image quality setting, read when a comic is opened
    private ReaderImageQuality _imageQuality = ReaderImageQuality.High;

    // The page types (by page index) and the pages page turning skips, set when a comic is opened. _pageTypes are the types in
    // ComicInfo.xml with those the user set in the app over them; _skippedPages joins the pages their type hides and the pages a
    // StripWolf Server marks to skip.
    private Dictionary<int, ComicPageType> _comicInfoPageTypes = [];
    private Dictionary<int, ComicPageType> _pageTypes = [];
    private bool _skipAdvertisementPages;
    private HashSet<int> _serverSkippedPages = [];
    private HashSet<int> _skippedPages = [];

    public bool HasPreviousPage => FindNeighbourPage(-1) >= 0;
    public bool HasNextPage =>
        FindNeighbourPage(1) >= 0 ||
        (!StartsAtBack() && Comic is not null && HasPendingEpubConversion && CurrentPage >= Comic.PageCount - 1);
    public bool IsFirstPage => Comic is null || Comic.PageCount <= 0 || GetCurrentSpread().Contains(GetReadingStartPageIndex());
    public bool IsLastPage => Comic is not null && Comic.PageCount > 0 && !HasPendingEpubConversion && GetCurrentSpread().Contains(GetReadingEndPageIndex());

    [ObservableProperty]
    private ComicInfo? _comicInfo;

    [ObservableProperty]
    private bool _isInfoPanelVisible;

    /// <summary>The comic information, the same as in the library</summary>
    public ComicDetailsViewModel Details { get; }

    // the details and the 3D book are read while the comic information shows, and let go when it closes
    partial void OnIsInfoPanelVisibleChanged(bool value) => _ = Details.PrepareAsync(value ? Comic : null);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextSeriesComic))]
    [NotifyPropertyChangedFor(nameof(NextSeriesComicTitle))]
    private Comic? _nextSeriesComic;

    [ObservableProperty]
    private bool _isEndOfComicOptionsVisible;

    [ObservableProperty]
    private bool _showKomgaSyncLocationPrompt;

    /// <summary>
    /// Suggests normal reading, guided reading doesn't recognise the panels of this comic well
    /// </summary>
    [ObservableProperty]
    private bool _showGuidedReadingHint;

    // The stability checks of the first pages read in guided mode, see CheckGuidedReadingReliabilityAsync
    private const int GuidedReliabilityMinPages = 10;
    private const int GuidedReliabilityMaxPages = 20;
    private const double GuidedReliabilityMinStableShare = 0.8;
    private readonly HashSet<int> _guidedReliabilityPages = [];
    private int _guidedReliabilityStablePages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KomgaSyncPromptMessage))]
    private int _pendingKomgaSyncPage = -1;

    [ObservableProperty]
    private bool _pendingKomgaSyncCompleted;

    [ObservableProperty]
    private DateTime? _pendingKomgaSyncLastModified;

    public string SourceDisplayName => Comic?.Source.ToString() ?? "Unknown";
    public bool IsFromKomga => Comic?.Source == ComicSource.Server;
    public string Location => Comic?.FilePath ?? "";
    public bool CanAdvanceOrShowEndChoices => Comic is not null && (Comic.PageCount > 0 || HasPendingEpubConversion);
    public bool CanViewSeriesOnKomgaOption => !string.IsNullOrEmpty(Comic?.RemoteSeriesId);
    public bool HasKomgaSeriesLink => !string.IsNullOrEmpty(Comic?.RemoteSeriesId);
    public bool IsFavorite => Comic?.IsFavorite ?? false;
    public bool HasNextSeriesComic => NextSeriesComic is not null;
    public string NextSeriesComicTitle => NextSeriesComic?.Title ?? string.Empty;
    public string KomgaSyncPromptMessage => Comic is null || PendingKomgaSyncPage < 0
        ? string.Empty
        : string.Format(
            Loc.Instance.KomgaSyncPromptMessage,
            Comic.PageCount <= 0
                ? PendingKomgaSyncPage + 1
                : ToDisplayPageNumber(Math.Min(PendingKomgaSyncPage, Comic.PageCount - 1)),
            Comic.PageCount);



    // Reading mode properties
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingModeIcon))]
    [NotifyPropertyChangedFor(nameof(IsZoomedMode))]
    [NotifyPropertyChangedFor(nameof(IsGuidedMode))]
    [NotifyPropertyChangedFor(nameof(IsNormalMode))]
    [NotifyPropertyChangedFor(nameof(IsContinuousMode))]
    [NotifyPropertyChangedFor(nameof(UsesHandedness))]
    [NotifyPropertyChangedFor(nameof(CanUseTwoPageMode))]
    [NotifyPropertyChangedFor(nameof(NextReadingModeIcon))]
    private ReadingMode _readingMode = ReadingMode.Normal;

    partial void OnReadingModeChanged(ReadingMode oldValue, ReadingMode newValue)
    {
        // Reset zoom and stretch when switching modes
        ZoomLevel = 1.0;
        if (newValue == ReadingMode.Normal)
        {
            StretchMode = StretchMode.FitPage;
        }
        else
        {
            // Two pages side by side are for the normal mode only
            IsTwoPageMode = false;
        }

        // Clear panel info when leaving guided mode
        if (newValue != ReadingMode.Guided)
        {
            PanelFix = null;
            ShowGuidedReadingHint = false;
            CurrentPagePanels = null;
            CurrentPanel = null;
            CurrentPanelIndex = 0;
        }

        OnDecodeRequirementsChanged();

        // The column has its own page bitmaps, and the other modes show the whole page
        if (IsCroppingBorders || oldValue == ReadingMode.Continuous || newValue == ReadingMode.Continuous)
        {
            ContinuousLayoutChanged?.Invoke(this, EventArgs.Empty);
            ReloadPages();
        }
    }

    partial void OnSelectedReadingDirectionModeOptionChanged(ReadingDirectionModeOption? value)
    {
        OnReadingDirectionChanged();
        if (value?.Value == ReadingDirectionMode.Automatic && Comic is not null)
        {
            _ = ResolveAutomaticReadingDirectionAsync();
        }
        if (ReadingMode == ReadingMode.Guided && Comic is not null)
        {
            _ = RefreshCurrentPagePanelsAsync();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewOnLeft))]
    private Handedness _handedness = Handedness.RightHanded;

    [ObservableProperty]
    private bool _dimOutsidePanel = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviousPage))]
    [NotifyPropertyChangedFor(nameof(HasNextPage))]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    [NotifyPropertyChangedFor(nameof(IsFirstPage))]
    [NotifyPropertyChangedFor(nameof(IsLastPage))]
    [NotifyPropertyChangedFor(nameof(EffectiveReadingDirectionMode))]
    [NotifyPropertyChangedFor(nameof(IsRightToLeftNavigation))]
    [NotifyPropertyChangedFor(nameof(PreviousPageButtonIconKey))]
    [NotifyPropertyChangedFor(nameof(NextPageButtonIconKey))]
    private ReadingDirectionModeOption? _selectedReadingDirectionModeOption;

    private ReadingDirectionMode? _detectedReadingDirectionMode;

    [ObservableProperty]
    private ZoomRegion _zoomRegion = new();

    [ObservableProperty]
    private PagePanelInfo? _currentPagePanels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviousPanel))]
    [NotifyPropertyChangedFor(nameof(HasNextPanel))]
    [NotifyPropertyChangedFor(nameof(CurrentPanelDisplay))]
    private int _currentPanelIndex;

    [ObservableProperty]
    private ComicPanel? _currentPanel;

    partial void OnCurrentPanelChanged(ComicPanel? value)
    {
        _screenAwake.OnReadingActivity();
        if (value != null && ReadingMode == ReadingMode.Guided)
        {
            SetZoomRegionToPanel(value);
        }
    }

    [ObservableProperty]
    private bool _isDetectingPanels;

    [ObservableProperty]
    private int _decodeWidth;

    [ObservableProperty]
    private int _decodeHeight;

    partial void OnDecodeWidthChanged(int value) => OnViewportSizeChanged();
    partial void OnDecodeHeightChanged(int value) => OnViewportSizeChanged();

    private CancellationTokenSource? _viewportChangedCts;

    /// <summary>
    /// The error shown because a page failed to load, it is cleared when a page loads again
    /// </summary>
    private string? _pageLoadError;

    /// <summary>
    /// True from the moment a comic passed the checks in LoadComicAsync until the reader is left
    /// (Comic keeps the last comic after that). Only an open comic has progress to save.
    /// </summary>
    private bool _isComicOpen;

    /// <summary>
    /// The comic is loaded up to its first page, <see cref="CurrentPage"/> is a page of it (while it is loading, it is not)
    /// </summary>
    public bool IsComicShown { get; private set; }

    /// <summary>
    /// True from opening the first comic until the reader is left, also while the next comic is being loaded. What is
    /// chosen for this visit to the reader, such as full screen, stays from comic to comic.
    /// </summary>
    private bool _isInReader;

    private void OnViewportSizeChanged()
    {
        ClearBitmapPrefetchCache();
        if (!IsDownscaled(CurrentPageImage))
        {
            return;
        }

        // E.g. a rotation from portrait to landscape in fit-width mode: the page decoded for the old size can be
        // too small now. Debounced, a window resize changes the size many times.
        _viewportChangedCts?.Cancel();
        _viewportChangedCts = new CancellationTokenSource();
        _ = ReloadCurrentPageForViewportAsync(_viewportChangedCts.Token);
    }

    private async Task ReloadCurrentPageForViewportAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(300, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var current = CurrentPageImage;
        if (current is null || !IsDownscaled(current))
        {
            return;
        }

        var originalSize = GetDisplayPageSize(current);
        var target = GetDecodeTarget(CurrentPage);
        if (target is { } decodeTarget)
        {
            var neededWidth = originalSize.Width * Math.Min(1, decodeTarget.GetScale(originalSize.Width, originalSize.Height));
            if (neededWidth <= current.PixelSize.Width * 1.05)
            {
                // The current bitmap is still good enough for the new size
                return;
            }
        }

        await ReloadCurrentPageAsync(target);
    }

    public bool IsNormalMode => ReadingMode == ReadingMode.Normal;
    public bool IsZoomedMode => ReadingMode == ReadingMode.Zoomed;
    public bool IsGuidedMode => ReadingMode == ReadingMode.Guided;

    /// <summary>The overview and the zoomed area can change sides</summary>
    public bool UsesHandedness => ReadingMode is ReadingMode.Zoomed or ReadingMode.Guided;

    public bool CanUseTwoPageMode => ReadingMode == ReadingMode.Normal;
    public bool IsOverviewOnLeft => Handedness == Handedness.RightHanded;

    public bool HasPreviousPanel => CurrentPanelIndex > 0 || HasPreviousPage;
    public bool HasNextPanel =>
        (CurrentPagePanels is not null && CurrentPanelIndex < CurrentPagePanels.Panels.Count - 1) ||
        HasNextPage;

    public string CurrentPanelDisplay =>
        CurrentPagePanels is not null && CurrentPagePanels.Panels.Count > 0
            ? $"Panel {CurrentPanelIndex + 1}/{CurrentPagePanels.Panels.Count}"
            : "";

    public string ReadingModeIcon => ReadingMode switch
    {
        ReadingMode.Normal => "◫",
        ReadingMode.Zoomed => "⌕",
        ReadingMode.Guided => "▦",
        ReadingMode.Continuous => "↕",
        _ => "◫"
    };

    public string NextReadingModeIcon => ReadingMode switch
    {
        ReadingMode.Normal => "↕",
        ReadingMode.Continuous => "⌕",
        ReadingMode.Zoomed => "▦",
        ReadingMode.Guided => "◫",
        _ => "⌕"
    };

    public string PageDisplay
    {
        get
        {
            if (Comic is null) return "";
            if (Comic.PageCount <= 0) return HasPendingEpubConversion ? "Preparing..." : "0 / 0";
            var spread = GetCurrentSpread();
            var firstPage = spread.FirstRead(IsRightToLeftNavigation);
            var currentDisplayPage = ToDisplayPageNumber(firstPage);
            if (spread.Right is { } right)
            {
                var secondDisplayPage = ToDisplayPageNumber(firstPage == right ? spread.Left : right);
                return HasPendingEpubConversion
                    ? $"{currentDisplayPage}-{secondDisplayPage} / {Comic.PageCount}+"
                    : $"{currentDisplayPage}-{secondDisplayPage} / {Comic.PageCount}";
            }

            return HasPendingEpubConversion
                ? $"{currentDisplayPage} / {Comic.PageCount}+"
                : $"{currentDisplayPage} / {Comic.PageCount}";
        }
    }

    public string ZoomDisplay => $"{ZoomLevel:P0}";

    /// <summary>
    /// Resource key of the icon (see Resources/Icons.axaml) that shows the current fit mode.
    /// </summary>
    public string StretchModeIconKey => StretchMode switch
    {
        StretchMode.FitPage => "Icon.FitPage",
        StretchMode.FitWidth => "Icon.FitWidth",
        StretchMode.FitHeight => "Icon.FitHeight",
        _ => "Icon.FitOriginal"
    };

    public int MaxSliderValue => Math.Max(0, Comic?.PageCount - 1 ?? 0);

    /// <summary>
    /// Guided reading needs the panel detection (OpenCV), or a comic which brings its own panels (ACBF frames)
    /// </summary>
    public bool IsGuidedReadingAvailable => _panelDetectionService.IsAvailable || _comicHasPanelData || _comicHasPanelFixes;

    /// <summary>
    /// The open comic has its own panel data (ACBF frames) for at least one page
    /// </summary>
    private bool _comicHasPanelData;

    // Cached: this used to create a new list (and new options) on every access. The display names are localized,
    // so the list is rebuilt when the language changes (see OnLocalizationChanged).
    private IReadOnlyList<ReadingDirectionModeOption> _availableReadingDirectionModes = CreateReadingDirectionModes();

    public IReadOnlyList<ReadingDirectionModeOption> AvailableReadingDirectionModes => _availableReadingDirectionModes;

    private static IReadOnlyList<ReadingDirectionModeOption> CreateReadingDirectionModes() =>
    [
        new(ReadingDirectionMode.Automatic, Loc.Instance.ReadingDirectionAutomatic),
        new(ReadingDirectionMode.LeftToRight, Loc.Instance.ReadingDirectionLeftToRight),
        new(ReadingDirectionMode.RightToLeft, Loc.Instance.ReadingDirectionRightToLeft),
        new(ReadingDirectionMode.LeftToRightReversedPages, Loc.Instance.ReadingDirectionLeftToRightReversedPages),
        new(ReadingDirectionMode.RightToLeftReversedPages, Loc.Instance.ReadingDirectionRightToLeftReversedPages)
    ];

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Loc.RefreshLocalization (language change) raises PropertyChanged for all properties (null name)
        if (!string.IsNullOrEmpty(e.PropertyName))
        {
            return;
        }

        Dispatcher.UIThread.Post(RefreshReadingDirectionModes);
    }

    private void RefreshReadingDirectionModes()
    {
        // The options are records which include the display name, so re-select the current option by its Value
        var selectedValue = SelectedReadingDirectionModeOption?.Value;
        _availableReadingDirectionModes = CreateReadingDirectionModes();
        OnPropertyChanged(nameof(AvailableReadingDirectionModes));
        if (selectedValue is { } value)
        {
            SelectedReadingDirectionModeOption = _availableReadingDirectionModes.FirstOrDefault(o => o.Value == value);
        }
    }

    public ReadingDirectionMode EffectiveReadingDirectionMode => SelectedReadingDirectionModeOption?.Value switch
    {
        null => _detectedReadingDirectionMode ?? ReadingDirectionMode.LeftToRight,
        ReadingDirectionMode.Automatic => _detectedReadingDirectionMode ?? ReadingDirectionMode.LeftToRight,
        var mode => mode ?? ReadingDirectionMode.LeftToRight
    };

    /// <summary>The next page is on the left. Which page of the file that is depends on <see cref="StartsAtBack"/> only.</summary>
    public bool IsRightToLeftNavigation => EffectiveReadingDirectionMode is ReadingDirectionMode.RightToLeft or ReadingDirectionMode.RightToLeftReversedPages;

    /// <summary>The slider starts where reading starts: on the right when the next page is on the left</summary>
    public bool IsPageSliderReversed => IsRightToLeftNavigation != StartsAtBack();

    public string PreviousPageButtonIconKey => IsRightToLeftNavigation ? "Icon.Next" : "Icon.Prev";
    public string NextPageButtonIconKey => IsRightToLeftNavigation ? "Icon.Prev" : "Icon.Next";
    public int ReadingStartPageIndex => GetReadingStartPageIndex();
    public int ReadingEndPageIndex => GetReadingEndPageIndex();

    public bool IsDebug =>
#if DEBUG
        true;
#else
        false;
#endif

    private ReadingMode NormalizeReadingMode(ReadingMode mode)
    {
        if (!IsGuidedReadingAvailable && mode == ReadingMode.Guided)
        {
            return ReadingMode.Zoomed;
        }

        return mode;
    }

    /// <summary>The cover is the last page of the file, reading goes from there to the first one</summary>
    private bool StartsAtBack() => EffectiveReadingDirectionMode is ReadingDirectionMode.LeftToRightReversedPages or ReadingDirectionMode.RightToLeftReversedPages;

    /// <summary>The step from a page to the one read after it, in the order of the file</summary>
    private int NextPageStep => StartsAtBack() ? -1 : 1;

    private int GetReadingStartPageIndex()
    {
        if (Comic is null || Comic.PageCount <= 0)
        {
            return 0;
        }

        var start = StartsAtBack() ? Comic.PageCount - 1 : 0;
        var visible = SkipHiddenPages(start, NextPageStep);
        return visible >= 0 ? visible : start;
    }

    private int GetReadingEndPageIndex()
    {
        if (Comic is null || Comic.PageCount <= 0)
        {
            return 0;
        }

        var end = StartsAtBack() ? 0 : Comic.PageCount - 1;
        var visible = SkipHiddenPages(end, -NextPageStep);
        return visible >= 0 ? visible : end;
    }

    /// <summary>
    /// The first page from pageIndex on (in the direction of step) that page turning doesn't skip, -1 when there is none
    /// </summary>
    private int SkipHiddenPages(int pageIndex, int step)
    {
        if (Comic is null)
        {
            return -1;
        }

        while (pageIndex >= 0 && pageIndex < Comic.PageCount && _skippedPages.Contains(pageIndex))
        {
            pageIndex += step;
        }

        return pageIndex >= 0 && pageIndex < Comic.PageCount ? pageIndex : -1;
    }

    /// <summary>
    /// Reads the page types of ComicInfo.xml and those the user set in the app: deleted pages (and ads/previews when the setting says so) are skipped
    /// by page turning, covers and other pages outside the story are one panel in guided mode
    /// </summary>
    private async Task LoadPageTypesAsync(bool skipAdvertisements, bool skipServerMarkedPages)
    {
        _comicInfoPageTypes = [];
        ResetPageLayout();
        _skipAdvertisementPages = skipAdvertisements;
        _serverSkippedPages = skipServerMarkedPages && Comic is { Source: ComicSource.Server }
            ? ServerSkippedPageList.Parse(Comic.ServerSkippedPages)
            : [];
        if (Comic is not { } comic)
        {
            _pageTypes = [];
            UpdateSkippedPages();
            return;
        }

        if (comic.Format is not (ComicFormat.Pdf or ComicFormat.Epub))
        {
            try
            {
                ComicInfo ??= await _libraryService.GetComicInfoAsync(comic);
                SetPageHints(ComicInfo?.Pages ?? [], comic.PageCount);
                foreach (var page in ComicInfo?.Pages ?? [])
                {
                    if (page.Type is { } type && page.Image >= 0 && page.Image < comic.PageCount)
                    {
                        _comicInfoPageTypes[page.Image] = type;
                    }
                }
            }
            catch
            {
                // Metadata is optional
            }
        }

        await ReloadPageTypeFixesAsync(comic);
    }

    /// <summary>
    /// Puts the page types the user set in the app over those of ComicInfo.xml and skips pages by the result. The page shown now stays,
    /// also when it is skipped from now on.
    /// </summary>
    private async Task ReloadPageTypeFixesAsync(Comic comic)
    {
        var fixes = await _panelFixService.GetPageTypesAsync(comic.Id);
        if (!ReferenceEquals(Comic, comic))
        {
            return;
        }

        var types = new Dictionary<int, ComicPageType>(_comicInfoPageTypes);
        foreach (var (page, fixedType) in fixes)
        {
            if (fixedType is { } type)
            {
                types[page] = type;
            }
            else
            {
                types.Remove(page);
            }
        }

        _pageTypes = types;
        UpdateSkippedPages();
    }

    /// <summary>
    /// Page turning skips deleted pages, and advertisements and previews when the setting says so
    /// </summary>
    private bool IsSkippedType(ComicPageType type) => type == ComicPageType.Deleted
        || (_skipAdvertisementPages && type is ComicPageType.Advertisement or ComicPageType.Preview);

    /// <summary>
    /// Joins the pages their type hides and the pages the server marks into the pages page turning skips
    /// </summary>
    private void UpdateSkippedPages()
    {
        var pageCount = Comic?.PageCount ?? 0;
        var skipped = _pageTypes.Where(page => page.Key < pageCount && IsSkippedType(page.Value)).Select(page => page.Key).ToHashSet();
        skipped.UnionWith(_serverSkippedPages.Where(index => index < pageCount));
        // Never skip everything
        _skippedPages = skipped.Count < pageCount ? skipped : [];
        OnPropertyChanged(nameof(CanAdvanceOrShowEndChoices));
        OnPageLayoutChanged();
    }

    /// <summary>
    /// Asks the StripWolf Server again which pages of the open book it marks to skip: an admin can mark pages after the
    /// download. A change is stored for the next time (also offline) and applied at once; the page shown now stays.
    /// </summary>
    private async Task RefreshServerSkippedPagesAsync(Comic comic)
    {
        var settings = _settingsService.LoadSettings();
        if (!settings.SkipServerMarkedPages || comic.Source != ComicSource.Server || string.IsNullOrEmpty(comic.RemoteBookId)
            || comic.ServerId is not { } serverId || comic.Format is ComicFormat.Pdf or ComicFormat.Epub
            || settings.Servers.FirstOrDefault(s => s.Id == serverId) is not { Type: ServerType.StripWolf } server)
        {
            return;
        }

        var skipped = await _komgaApiServiceFactory.GetForServer(server).GetStripWolfSkippedPagesAsync(comic.RemoteBookId, comic.PageCount);
        if (skipped is null)
        {
            return;
        }

        var value = ServerSkippedPageList.Format(skipped);
        if (string.Equals(value, comic.ServerSkippedPages, StringComparison.Ordinal))
        {
            return;
        }

        comic.ServerSkippedPages = value;
        await _libraryService.SaveServerSkippedPagesAsync(comic);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isComicOpen || !ReferenceEquals(Comic, comic))
            {
                return;
            }

            _serverSkippedPages = ServerSkippedPageList.Parse(value);
            UpdateSkippedPages();
        });
    }

    /// <summary>
    /// Pages outside the story are shown whole in guided mode instead of detecting panels on them
    /// </summary>
    private static bool IsWholePageType(ComicPageType type) => type is ComicPageType.FrontCover or ComicPageType.InnerCover or
        ComicPageType.BackCover or ComicPageType.Advertisement or ComicPageType.Preview or ComicPageType.Roundup or ComicPageType.Deleted;

    private int ToDisplayPageNumber(int pageIndex)
    {
        if (Comic is null || Comic.PageCount <= 0)
        {
            return 0;
        }

        return StartsAtBack() ? Comic.PageCount - pageIndex : pageIndex + 1;
    }

    private static ReadingDirectionMode? ParseDirectionValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Replace("_", "", StringComparison.OrdinalIgnoreCase)
            .Replace("-", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" ", "", StringComparison.OrdinalIgnoreCase)
            .Trim()
            .ToLowerInvariant();

        return normalized switch
        {
            "righttoleft" or "rtl" => ReadingDirectionMode.RightToLeft,
            "lefttoright" or "ltr" => ReadingDirectionMode.LeftToRight,
            _ => null
        };
    }

    private async Task RefreshCurrentPagePanelsAsync()
    {
        if (Comic is null)
        {
            return;
        }

        try
        {
            var pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), CurrentPage);
            await DetectPanelsForCurrentPageAsync(pageData, CurrentPage);
        }
        catch
        {
            // Best-effort refresh when direction changes
        }
    }

    private async Task ResolveAutomaticReadingDirectionAsync()
    {
        _detectedReadingDirectionMode = null;
        _isWebtoonSeries = false;
        var comic = Comic;
        if (comic is null || SelectedReadingDirectionModeOption?.Value != ReadingDirectionMode.Automatic)
        {
            return;
        }

        if (comic.Source == ComicSource.Server && !string.IsNullOrEmpty(comic.RemoteSeriesId) && comic.ServerId.HasValue)
        {
            try
            {
                var settings = _settingsService.LoadSettings();
                var server = settings.Servers.FirstOrDefault(s => s.Id == comic.ServerId.Value);
                if (server is not null)
                {
                    var komgaApiService = _komgaApiServiceFactory.GetForServer(server);
                    // This runs before the first page is shown, an unreachable server must not keep the reader
                    // blank until the HTTP timeout, so give up after a few seconds and fall back to ComicInfo.
                    var seriesTask = komgaApiService.GetSeriesAsync(comic.RemoteSeriesId);
                    if (await Task.WhenAny(seriesTask, Task.Delay(TimeSpan.FromSeconds(3))) == seriesTask)
                    {
                        var series = await seriesTask;
                        _detectedReadingDirectionMode = ParseDirectionValue(series?.Metadata?.ReadingDirection);
                        _isWebtoonSeries = string.Equals(series?.Metadata?.ReadingDirection, "WEBTOON", StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        // Observe a later failure so it doesn't surface as an unobserved task exception
                        _ = seriesTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    }
                }
            }
            catch
            {
                // Ignore Komga direction detection errors
            }
        }

        if (_detectedReadingDirectionMode is null)
        {
            if (ComicInfo is null)
            {
                try
                {
                    ComicInfo = await _libraryService.GetComicInfoAsync(comic);
                }
                catch
                {
                    // Metadata is optional
                }
            }

            _detectedReadingDirectionMode = ParseDirectionValue(ComicInfo?.PageProgressionDirection);
            if (_detectedReadingDirectionMode is null)
            {
                _detectedReadingDirectionMode = ComicInfo?.Manga switch
                {
                    Manga.Yes or Manga.YesAndRightToLeft => ReadingDirectionMode.RightToLeft,
                    Manga.No => ReadingDirectionMode.LeftToRight,
                    _ => null
                };
            }
        }

        OnReadingDirectionChanged();
    }

    /// <summary>The direction was chosen or found: the pages, the buttons and the slider follow it</summary>
    private void OnReadingDirectionChanged()
    {
        OnPropertyChanged(nameof(EffectiveReadingDirectionMode));
        OnPropertyChanged(nameof(IsRightToLeftNavigation));
        OnPropertyChanged(nameof(IsPageSliderReversed));
        OnPropertyChanged(nameof(PreviousPageButtonIconKey));
        OnPropertyChanged(nameof(NextPageButtonIconKey));
        OnPageLayoutChanged();
    }

    /// <summary>
    /// Event raised when the reader should be closed
    /// </summary>
    public event EventHandler? CloseRequested;

    private readonly TrialService _trialService;
    private readonly IAppEventsService _appEventsService;
    private readonly ReaderScreenAwake _screenAwake;

    public ReaderViewModel(
        LibraryService libraryService,
        ComicReaderService comicReaderService,
        KomgaSyncService komgaSyncService,
        KomgaApiServiceFactory komgaApiServiceFactory,
        PanelDetectionService panelDetectionService,
        ComicPanelDataService comicPanelDataService,
        PanelFixService panelFixService,
        PageBookmarkService pageBookmarkService,
        SettingsService settingsService,
        EpubShadowConversionService epubShadowConversionService,
        TrialService trialService,
        IAppEventsService appEventsService,
        ReaderScreenAwake screenAwake,
        ComicDetailsViewModel details)
    {
        Details = details;
        _libraryService = libraryService;
        _comicReaderService = comicReaderService;
        _komgaSyncService = komgaSyncService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _panelDetectionService = panelDetectionService;
        _comicPanelDataService = comicPanelDataService;
        _panelFixService = panelFixService;
        _pageBookmarkService = pageBookmarkService;
        _settingsService = settingsService;
        _epubShadowConversionService = epubShadowConversionService;
        _trialService = trialService;
        _appEventsService = appEventsService;
        _screenAwake = screenAwake;
        _epubShadowConversionService.ConversionStateChanged += OnEpubConversionStateChanged;
        _libraryService.ComicFileReplaced += OnComicFileReplaced;
        _pageBookmarkService.BookmarksChanged += OnBookmarksChanged;
        // ReaderViewModel is a singleton, so subscribing to the static Loc instance doesn't leak
        Loc.Instance.PropertyChanged += OnLocalizationChanged;

        _periodicSyncTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(5)
        };
        _periodicSyncTimer.Tick += async (_, _) =>
        {
            // async void event handler: an exception here would otherwise crash the application
            try
            {
                await SyncProgressWithKomgaAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Periodic Komga sync failed: {ex.Message}");
            }
        };

        _idlePushTimer = new DispatcherTimer
        {
            Interval = IdlePushDelay
        };
        _idlePushTimer.Tick += async (_, _) =>
        {
            _idlePushTimer.Stop();
            if (!_isComicOpen)
            {
                return;
            }

            // async void event handler: an exception here would otherwise crash the application
            try
            {
                await SyncProgressWithKomgaAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Komga push after reading stopped failed: {ex.Message}");
            }
        };

        Title = "Reader";
    }

    /// <summary>
    /// A page turn was saved: (re)start the wait before the page is sent to Komga
    /// </summary>
    private void RestartIdlePushTimer(Comic comic)
    {
        if (comic.Source != ComicSource.Server || string.IsNullOrEmpty(comic.RemoteBookId))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isComicOpen || !ReferenceEquals(Comic, comic))
            {
                return;
            }

            _idlePushTimer.Stop();
            _idlePushTimer.Start();
        });
    }

    private void ReleaseReaderResources()
    {
        _isComicOpen = false;
        IsComicShown = false;
        _komgaSyncService.ReaderComicId = null;
        _screenAwake.StopReading();
        _periodicSyncTimer.Stop();
        _idlePushTimer.Stop();
        ClearKomgaSyncPrompt();
        if (Comic is not null && HasPendingEpubConversion)
        {
            _ = _epubShadowConversionService.StopReadingSessionAsync(Comic.Id);
        }

        _isLoadingPage = false;
        _isInitializingComic = false;

        // Stop page loads and prefetches which are still running for the comic we are leaving,
        // otherwise they can store bitmaps into the (just cleared) cache or set CurrentPageImage after closing.
        _pageLoadingCts?.Cancel();
        CancelPrefetch();

        var cts = Interlocked.Exchange(ref _saveProgressCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
            cts.Dispose();
        }

        ClearAllCaches();
        _lastLoadedPageIndex = -1;
        _readerFilePath = null;
        HasPendingEpubConversion = false;
        ReaderStatusMessage = null;

        ReplacePageImages(null, null, null);
        ResetPageLayout();
        // The column is empty without a comic: its page bitmaps go
        ContinuousLayoutChanged?.Invoke(this, EventArgs.Empty);

        CurrentPagePanels = null;
        CurrentPanel = null;
        CurrentPanelIndex = 0;
        IsDetectingPanels = false;
        _detectedReadingDirectionMode = null;
    }

    private void ClearAllCaches()
    {
        _panelDetectionService.ClearAllCache();
        _comicReaderService.ClearCache();
        ClearBitmapPrefetchCache();

        // Force ImageSharp to release its internal memory pools
        SixLabors.ImageSharp.Configuration.Default.MemoryAllocator.ReleaseRetainedResources();

        // Note: the forced, blocking, compacting GC.Collect which was here ran on the UI thread every time a comic
        // was opened or closed and caused visible pauses. Page bitmaps are now disposed deterministically
        // (see ReplacePageImages), so the native memory is released without it.
    }

    private string GetActiveReadPath()
    {
        return _readerFilePath ?? Comic?.FilePath ?? string.Empty;
    }

    /// <summary>
    /// The comic was opened before its conversion, which is done now
    /// </summary>
    private async void OnComicFileReplaced(object? sender, int comicId)
    {
        try
        {
            await SwitchToConvertedFileAsync(comicId);
        }
        catch (Exception ex)
        {
            // async void: never let an exception escape, it would crash the application
            Logger.Warning($"Reader: could not switch to the converted comic {comicId}: {ex.Message}");
        }
    }

    /// <summary>
    /// Reads the converted file from here on, if there is one. Its pages are the same, what is shown and prefetched stays.
    /// </summary>
    private async Task SwitchToConvertedFileAsync(int comicId)
    {
        var converted = await _libraryService.GetComicAsync(comicId);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // While the comic is still loading nothing may change under it, LoadComicAsync comes back here afterwards
            if (converted is null || !IsComicShown || Comic is not { } comic || comic.Id != comicId || comic.FilePath == converted.FilePath)
            {
                return;
            }

            comic.FilePath = converted.FilePath;
            comic.SourcePath = converted.SourcePath;
            comic.Format = converted.Format;
            comic.FileSize = converted.FileSize;
            comic.CoverPath = converted.CoverPath;
            comic.Title = converted.Title;
            Title = converted.Title;
            _readerFilePath = converted.FilePath;
            // Closes the session of a PDF
            _comicReaderService.ClearCache();
            if (_pageLoadError is not null)
            {
                ReloadPages();
            }
        });
    }

    private async void OnEpubConversionStateChanged(object? sender, int comicId)
    {
        if (Comic?.Id != comicId)
        {
            return;
        }

        var updateVersion = Interlocked.Increment(ref _epubConversionUpdateVersion);
        Comic? refreshedComic;
        EpubConversionState? state;
        try
        {
            refreshedComic = await _libraryService.GetComicAsync(comicId);
            state = await _libraryService.GetEpubConversionStateAsync(comicId);
        }
        catch (Exception ex)
        {
            // async void: never let an exception escape, it would crash the application
            System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Failed to refresh EPUB conversion state: {ex.Message}");
            return;
        }

        if (updateVersion != Interlocked.Read(ref _epubConversionUpdateVersion))
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Comic?.Id != comicId || updateVersion != Interlocked.Read(ref _epubConversionUpdateVersion))
            {
                return;
            }

            var previousReadPath = GetActiveReadPath();
            if (refreshedComic is not null)
            {
                Comic.FilePath = refreshedComic.FilePath;
                Comic.Format = refreshedComic.Format;
                Comic.PageCount = refreshedComic.PageCount;
                Comic.FileSize = refreshedComic.FileSize;
                Title = refreshedComic.Title;
            }

            ApplyEpubConversionState(state);
            InvalidateReaderSourceIfChanged(previousReadPath);
        });
    }

    private void ApplyEpubConversionState(EpubConversionState? state)
    {
        HasPendingEpubConversion = state is not null;
        _readerFilePath = state?.ShadowPath ?? Comic?.FilePath;
        if (Comic is not null && state is not null)
        {
            Comic.PageCount = state.ProducedPageCount;
            ReaderStatusMessage = state.Status switch
            {
                EpubConversionStatus.Failed => state.LastError,
                _ => null
            };
        }
        else
        {
            ReaderStatusMessage = null;
        }

        OnPropertyChanged(nameof(MaxSliderValue));
        OnPropertyChanged(nameof(PageDisplay));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(IsFirstPage));
        OnPropertyChanged(nameof(IsLastPage));
        OnPropertyChanged(nameof(CanAdvanceOrShowEndChoices));
        // More pages: the last one can have a neighbour now
        OnPageLayoutChanged();
    }

    private void InvalidateReaderSourceIfChanged(string previousReadPath)
    {
        var currentReadPath = GetActiveReadPath();
        if (string.Equals(previousReadPath, currentReadPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _comicReaderService.ClearCache();
        ClearBitmapPrefetchCache();
        _lastLoadedPageIndex = -1;
        _shownSpread = null;
        _ = LoadPageAsync();
    }

    [RelayCommand]
    private async Task SaveCurrentPageAsync()
    {
        if (Comic is null) return;

        try
        {
            var imagesDir = GetSavedPagesDirectory();
            Directory.CreateDirectory(imagesDir);

            var readPath = GetActiveReadPath();
            var pageData = await _comicReaderService.GetPageAsync(readPath, CurrentPage);
            var pageNames = await _comicReaderService.GetPageNamesAsync(readPath);
            var extension = ".jpg"; // Default
            if (pageNames.Count > CurrentPage)
            {
                extension = Path.GetExtension(pageNames[CurrentPage]);
            }

            var fileName = $"{Path.GetFileNameWithoutExtension(readPath)}_p{CurrentPage}{extension}";
            var filePath = Path.Combine(imagesDir, fileName);

            await File.WriteAllBytesAsync(filePath, pageData);

            // Optional: Provide some feedback, though not strictly requested
            System.Diagnostics.Debug.WriteLine($"Saved page to: {filePath}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save page: {ex.Message}");
        }
    }

    /// <summary>
    /// Where SaveCurrentPage (debug) writes to. This used to be AppDomain.CurrentDomain.BaseDirectory/images,
    /// which is read-only in macOS app bundles, Program Files, on Android and iOS.
    /// On desktop the user's Pictures folder is used when it exists, otherwise the app data directory.
    /// </summary>
    private static string GetSavedPagesDirectory()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var picturesDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (!string.IsNullOrEmpty(picturesDirectory) && Directory.Exists(picturesDirectory))
            {
                return Path.Combine(picturesDirectory, "StripWolf");
            }
        }

        return Path.Combine(AppPaths.DefaultAppDataDirectory, "SavedPages");
    }

    /// <summary>
    /// Shows that a comic is being opened, before it is known to the library (a file from outside is imported first)
    /// </summary>
    public void ShowOpening(string title)
    {
        ErrorMessage = null;
        Title = title;
        IsBusy = true;
    }

    /// <summary>
    /// The comic announced with <see cref="ShowOpening"/> could not be opened
    /// </summary>
    public void CancelOpening()
    {
        _isInReader = false;
        IsFullScreen = false;
        ReleaseReaderResources();
        IsBusy = false;
    }

    /// <summary>
    /// Opens a comic
    /// </summary>
    /// <param name="comicId">The comic in the library</param>
    /// <param name="cancellationToken">Cancelled when another comic is opened, or the reader is left, before this one is
    /// shown. From then on the state of the reader belongs to that one, nothing may be changed here anymore.</param>
    public async Task LoadComicAsync(int comicId, CancellationToken cancellationToken = default)
    {
        // Another comic is opened while reading (next in series, a file opened from outside): finish the one we are
        // leaving like GoBackAsync does. ReleaseReaderResources below cancels the pending (debounced) save, the last
        // page turn was lost, and the progress was never pushed to Komga.
        // Only while a comic is open: after GoBackAsync, Comic still holds the closed comic and saving it again would
        // move its "last read" date.
        if (IsComicShown && Comic is not null && Comic.Id != comicId)
        {
            await SaveProgressAsync(forceImmediate: true);
            _ = SyncProgressWithKomgaAsync();
            if (cancellationToken.IsCancellationRequested) return;
        }

        ComicId = comicId;
        try
        {
            IsBusy = true;
            _isInitializingComic = true;
            ErrorMessage = null;
            IsInfoPanelVisible = false;
            ResetBookmarks();
            IsEndOfComicOptionsVisible = false;
            NextSeriesComic = null;
            ComicInfo = null;
            _comicInfoPageTypes = [];
            _pageTypes = [];
            _serverSkippedPages = [];
            _skippedPages = [];
            Title = "Reader";
            ReaderStatusMessage = null;
            ClearKomgaSyncPrompt();
            ResetGuidedReadingReliability();

            // Clear previous comic data
            ReleaseReaderResources();
            Comic = null;
            CurrentPage = 0;

            // Load reading mode preferences
            var settings = _settingsService.LoadSettings();
            _comicHasPanelData = false;
            _comicHasPanelFixes = false;
            PanelFix = null;
            PageEditNotice = null;
            ResetPanelInfo();
            OnPropertyChanged(nameof(IsGuidedReadingAvailable));
            ReadingMode = NormalizeReadingMode(settings.PreferredReadingMode);
            Handedness = settings.Handedness;
            DimOutsidePanel = settings.DimOutsidePanel;
            _imageQuality = settings.ReaderImageQuality;
            IsCoverAlone = settings.ShowCoverAlone;
            IsCroppingBorders = settings.CropWhiteBorders;
            SelectedReadingDirectionModeOption = AvailableReadingDirectionModes.FirstOrDefault(o => o.Value == settings.PreferredReadingDirectionMode) ?? AvailableReadingDirectionModes[0];
            ZoomRegion = new ZoomRegion { Size = settings.DefaultZoomRegionSize };
            if (!_isInReader)
            {
                // Only when the reader is entered: with the next comic it stays as the reader has it now
                _isInReader = true;
                IsFullScreen = settings.UseFullScreenWhenReading;
            }

            var comic = await _libraryService.GetComicAsync(comicId);
            if (cancellationToken.IsCancellationRequested) return;
            Comic = comic;
            if (Comic is not null)
            {
                // Enforce permanent view limits in trial
                bool allowed = true;
                string? komgaViewKey = null;
                if (Comic.Source == ComicSource.Server && !string.IsNullOrEmpty(Comic.RemoteBookId))
                {
                    // Komga ids are alphanumeric, the former int.TryParse made this check never run
                    komgaViewKey = TrialService.GetKomgaViewKey(Comic.ServerId, Comic.RemoteBookId);
                    allowed = await _trialService.CanOpenKomgaAsync(komgaViewKey);
                }
                else
                {
                    allowed = await _trialService.CanOpenLocalAsync(Comic.FilePath);
                }
                if (cancellationToken.IsCancellationRequested) return;

                if (!allowed)
                {
                    IsBusy = false;
                    ErrorMessage = Resources.Loc.Instance.TrialLimitReachedError;
                    _trialService.RequestPremiumUnlock();
                    // Navigate back or close the reader since opening is blocked
                    Dispatcher.UIThread.Post(() => _ = GoBackAsync());
                    return;
                }

                _isComicOpen = true;
                _komgaSyncService.ReaderComicId = Comic.Id;
                _screenAwake.StartReading(settings.KeepScreenOnMinutes);

                // Save last opened comic info in settings, only these fields: the settings snapshot loaded above
                // is stale by now and saving it as a whole would overwrite concurrent changes
                var openedComicId = Comic.Id;
                var openedComicPath = Comic.FilePath;
                _ = _settingsService.UpdateSettingsAsync(s =>
                {
                    s.LastOpenedComicId = openedComicId;
                    s.LastOpenedComicPath = openedComicPath;
                    s.WasInReader = true;
                });
                // For Komga the identifier is the server qualified key, which the TrialService stores
                _appEventsService.RaiseComicOpened(
                    Comic.Id, 
                    Comic.Source, 
                    Comic.Source == ComicSource.Server ? (komgaViewKey ?? string.Empty) : Comic.FilePath);

                Title = Comic.Title;
                OnPropertyChanged(nameof(MaxSliderValue));
                OnPropertyChanged(nameof(PageDisplay));
                OnPropertyChanged(nameof(HasPreviousPage));
                OnPropertyChanged(nameof(HasNextPage));
                OnPropertyChanged(nameof(IsFirstPage));
                OnPropertyChanged(nameof(IsLastPage));
                OnPropertyChanged(nameof(CanAdvanceOrShowEndChoices));

                if (Comic.Format == ComicFormat.Epub)
                {
                    _epubShadowConversionService.StartReadingSession(Comic.Id);
                    var (readPath, state) = await _epubShadowConversionService.EnsurePagesAvailableAsync(Comic, Math.Max(0, Comic.CurrentPage));
                    if (cancellationToken.IsCancellationRequested)
                    {
                        _ = _epubShadowConversionService.StopReadingSessionAsync(comicId);
                        return;
                    }
                    _readerFilePath = readPath;
                    ApplyEpubConversionState(state);
                }

                if (Comic.Format == ComicFormat.Pdf)
                {
                    var (pageCount, fileSize) = await _comicReaderService.GetComicInfoAsync(Comic.FilePath);
                    if (cancellationToken.IsCancellationRequested) return;
                    Comic.PageCount = pageCount;
                    Comic.FileSize = fileSize;
                }
                else if (!HasPendingEpubConversion)
                {
                    _readerFilePath = Comic.FilePath;
                }

                Title = Comic.Title;
                await ApplyComicPanelDataAsync(settings);
                if (cancellationToken.IsCancellationRequested) return;
                await ResolveAutomaticReadingDirectionAsync();
                if (cancellationToken.IsCancellationRequested) return;
                await LoadPageTypesAsync(settings.SkipAdvertisementPages, settings.SkipServerMarkedPages);
                await LoadBookmarksAsync();
                if (cancellationToken.IsCancellationRequested) return;
                await ApplyWebtoonAsync();
                if (cancellationToken.IsCancellationRequested) return;

                if (Comic.PageCount <= 0)
                {
                    ErrorMessage = HasPendingEpubConversion
                        ? Resources.Loc.Instance.ReaderPreparingFirstPage
                        : Resources.Loc.Instance.ReaderErrorNotReadable;
                    return;
                }

                _isLoadingPage = true;
                // Ensure CurrentPage is within valid range (0 to PageCount-1)
                var validPage = Math.Max(0, Math.Min(Comic.CurrentPage, Comic.PageCount - 1));
                if (Comic.PageCount > 0 && validPage == 0 && !Comic.IsCompleted && StartsAtBack())
                {
                    _currentPage = Comic.PageCount - 1;
                }
                else
                {
                    _currentPage = Comic.PageCount > 0 ? validPage : 0;
                }

                if (_skippedPages.Contains(_currentPage))
                {
                    var visible = SkipHiddenPages(_currentPage, NextPageStep);
                    _currentPage = visible >= 0 ? visible : GetReadingEndPageIndex();
                }
                _scrolledToPage = -1;
                OnPropertyChanged(nameof(CurrentPage));
                NotifyPagePosition();
                IsComicShown = true;
                await LoadPageAsync(debounce: false);
                if (cancellationToken.IsCancellationRequested) return;

                // The first page is visible: from here on navigation must work. Before, _isInitializingComic stayed
                // true until the progress was saved (which also refreshed the library), and every page change in that
                // window was silently ignored by the CurrentPage setter.
                _isInitializingComic = false;
                IsBusy = false;

                // Load the first page before syncing with Komga so server issues never block opening the reader.
                if (Comic.Source == ComicSource.Server && !string.IsNullOrEmpty(Comic.RemoteBookId) && Comic.ServerId.HasValue)
                {
                    _ = RunInitialKomgaSyncAsync();
                }

                // Converted while it was loading
                await SwitchToConvertedFileAsync(comicId);
                if (cancellationToken.IsCancellationRequested) return;

                // Not needed for the first page (it reads the whole series)
                await RefreshSeriesNavigationTargetsAsync();
                if (cancellationToken.IsCancellationRequested) return;

                // Mark as started reading
                await SaveProgressAsync(forceImmediate: true);
                if (cancellationToken.IsCancellationRequested) return;

                _periodicSyncTimer.Start();
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                ErrorMessage = string.Format(Resources.Loc.Instance.ReaderErrorLoadComic, ex.Message);
            }
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _isInitializingComic = false;
                IsBusy = false;
            }
        }
    }

    public async Task SyncAndRefreshProgressAsync()
    {
        var comic = Comic;
        if (comic is null || comic.Source != ComicSource.Server || string.IsNullOrEmpty(comic.RemoteBookId))
        {
            return;
        }

        var oldPage = CurrentPage;
        var oldCompleted = comic.IsCompleted;

        await _komgaSyncService.SyncComicReadProgressAsync(comic);
        if (!ReferenceEquals(Comic, comic))
        {
            return;
        }

        OnPropertyChanged(nameof(KomgaSyncStatus));

        // If the sync updated the comic's current page to something newer, jump to it
        if (comic.CurrentPage != oldPage || comic.IsCompleted != oldCompleted)
        {
            var syncedPage = Math.Max(0, Math.Min(comic.CurrentPage, comic.PageCount - 1));
            if (CurrentPage != oldPage)
            {
                PendingKomgaSyncPage = syncedPage;
                PendingKomgaSyncCompleted = comic.IsCompleted;
                PendingKomgaSyncLastModified = comic.ReadProgressLastModified;
                ShowKomgaSyncLocationPrompt = syncedPage != CurrentPage || comic.IsCompleted != oldCompleted;
                return;
            }

            await ApplyKomgaSyncedLocationAsync(syncedPage, comic.IsCompleted, comic.ReadProgressLastModified);
        }
    }

    private async Task RunInitialKomgaSyncAsync()
    {
        var comic = Comic;
        try
        {
            await SyncAndRefreshProgressAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Initial Komga sync failed: {ex.Message}");
        }

        if (comic is null)
        {
            return;
        }

        try
        {
            await RefreshServerSkippedPagesAsync(comic);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Reading the server's skipped pages failed: {ex.Message}");
        }

        await _pageBookmarkService.SyncComicAsync(comic);
    }

    private async Task SyncProgressWithKomgaAsync()
    {
        if (Comic is null || Comic.Source != ComicSource.Server || string.IsNullOrEmpty(Comic.RemoteBookId) || !Comic.ServerId.HasValue)
        {
            return;
        }

        await _komgaSyncService.PushProgressToKomgaAsync(Comic);
        OnPropertyChanged(nameof(KomgaSyncStatus));
    }

    /// <param name="debounce">False for the first page of a comic, there is nothing to skip</param>
    private async Task LoadPageAsync(bool debounce = true)
    {
        if (Comic is null)
        {
            return;
        }

        // Cancel any existing load
        _pageLoadingCts?.Cancel();
        _pageLoadingCts = new CancellationTokenSource();
        var ct = _pageLoadingCts.Token;

        // Small debounce to skip intermediate pages during very rapid scrolling (e.g. scroll wheel)
        // This prevents the semaphore from being flooded with requests that will be immediately cancelled
        if (debounce)
        {
            try { await Task.Delay(50, ct); } catch (OperationCanceledException) { return; }
        }

        _isLoadingPage = true;
        try
        {
            await EnsurePageSizesAsync();
            while (_lastLoadedPageIndex != CurrentPage || (IsTwoPageMode && _shownSpread != GetCurrentSpread()))
            {
                if (ct.IsCancellationRequested) return;

                // Capture current index
                int pageIndex = CurrentPage;

                if (HasPendingEpubConversion)
                {
                    await EnsureEpubPagesAvailableAsync(pageIndex);
                    if (ct.IsCancellationRequested) return;
                }

                // Validate page index is within range
                if (Comic.PageCount == 0)
                {
                    ErrorMessage = HasPendingEpubConversion ? Resources.Loc.Instance.ReaderPreparingPages : Resources.Loc.Instance.ReaderNoPages;
                    return;
                }

                if (IsContinuousMode && PanelFix is null)
                {
                    // The pages are in the column of the view, it only has to go there when it didn't scroll there itself
                    ReplacePageImages(null, null, null);
                    if (_scrolledToPage != pageIndex)
                    {
                        ContinuousPageRequested?.Invoke(this, pageIndex);
                    }

                    _lastLoadedPageIndex = pageIndex;
                    _appEventsService.RaisePageRead();
                    continue;
                }

                var spread = GetCurrentSpread();
                if (_shownSpread == spread && CurrentPageImage is not null)
                {
                    // The other page of the two on the screen
                    _lastLoadedPageIndex = pageIndex;
                    continue;
                }

                // Only show the loading indicator when the bitmap(s) are not already pre-decoded
                bool hasPrefetchedBitmap = spread.Pages.All(HasPrefetchedBitmap);

                if (!hasPrefetchedBitmap)
                {
                    IsBusy = true;
                }

                try
                {
                    // Store page data for panel detection in guided mode
                    byte[]? pageData = null;

                    if (IsTwoPageMode)
                    {
                        // Load two pages for two-page mode
                        var readPath = GetActiveReadPath();

                        // Load in parallel but with cancellation support
                        // Pages of a prefetched spread are used as they are
                        var leftTask = TakePrefetchedBitmap(spread.Left) is { } prefetchedLeft
                            ? Task.FromResult<Bitmap?>(prefetchedLeft)
                            : LoadBitmapAsync(readPath, spread.Left, ct, GetPageDecode(spread.Left));
                        var rightTask = spread.Right is { } right
                            ? TakePrefetchedBitmap(right) is { } prefetchedRight
                                ? Task.FromResult<Bitmap?>(prefetchedRight)
                                : LoadBitmapAsync(readPath, right, ct, GetPageDecode(right))
                            : Task.FromResult<Bitmap?>(null);

                        Bitmap? newLeftBitmap = null;
                        Bitmap? newRightBitmap = null;
                        try
                        {
                            // Await both, so the right page is never leaked when the left one fails or is cancelled
                            await Task.WhenAll(leftTask, rightTask);
                        }
                        catch
                        {
                            if (leftTask.IsCompletedSuccessfully) leftTask.Result?.Dispose();
                            if (rightTask.IsCompletedSuccessfully) rightTask.Result?.Dispose();
                            throw;
                        }
                        newLeftBitmap = leftTask.Result;
                        newRightBitmap = rightTask.Result;

                        if (ct.IsCancellationRequested)
                        {
                            newLeftBitmap?.Dispose();
                            newRightBitmap?.Dispose();
                            return;
                        }

                        if (pageIndex == CurrentPage && spread != GetCurrentSpread())
                        {
                            // Decoding showed that one of them is a double page in one image (a PDF tells no sizes before)
                            newLeftBitmap?.Dispose();
                            newRightBitmap?.Dispose();
                            continue;
                        }

                        // CurrentPageImage is the left page as well, used by the size calculations of the views
                        ReplacePageImages(newLeftBitmap, newLeftBitmap, newRightBitmap);
                    }
                    else
                    {
                        // Single page mode - use pre-decoded bitmap from prefetch cache if available
                        var newBitmap = TakePrefetchedBitmap(pageIndex);
                        if (newBitmap is null)
                        {
                            if (ReadingMode == ReadingMode.Guided)
                            {
                                pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), pageIndex);
                                if (ct.IsCancellationRequested) return;
                                newBitmap = await CreateBitmapFromPageDataAsync(pageData, ct);
                            }
                            else
                            {
                                newBitmap = await LoadBitmapAsync(GetActiveReadPath(), pageIndex, ct, GetPageDecode(pageIndex));
                            }
                        }
                        else if (ReadingMode == ReadingMode.Guided)
                        {
                            // Need raw data for panel detection even though bitmap was prefetched
                            pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), pageIndex);
                        }

                        if (ct.IsCancellationRequested)
                        {
                            newBitmap?.Dispose();
                            return;
                        }

                        // Also drops (and disposes) left/right images left over from two-page mode
                        ReplacePageImages(newBitmap, null, null);
                    }

                    // If in guided mode, detect panels
                    if (ReadingMode == ReadingMode.Guided && pageData is not null)
                    {
                        await DetectPanelsForCurrentPageAsync(pageData, pageIndex);
                        if (ct.IsCancellationRequested) return;
                    }

                    // Pre-detect panels for next page in background if in guided mode
                    if (ReadingMode == ReadingMode.Guided && pageIndex + 1 < Comic.PageCount)
                    {
                        _ = PreDetectNextPagePanelsAsync(pageIndex + 1);
                    }

                    _lastLoadedPageIndex = pageIndex;
                    _shownSpread = spread;
                    _appEventsService.RaisePageRead();

                    // A page which failed before must not leave its error on the pages which load fine
                    if (_pageLoadError is not null)
                    {
                        if (ErrorMessage == _pageLoadError)
                        {
                            ErrorMessage = null;
                        }
                        _pageLoadError = null;
                    }

                    // Reset zoom when changing pages
                    ZoomLevel = 1.0;
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        // A newer load took over, it must not find this page marked as loaded
                        return;
                    }

                    ErrorMessage = _pageLoadError = string.Format(Resources.Loc.Instance.ReaderErrorLoadPage, ex.Message);
                    _lastLoadedPageIndex = pageIndex; // Prevent infinite loop on error
                    _shownSpread = spread;
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }
        finally
        {
            // Only clear the loading flag if this is still the active load operation
            if (!ct.IsCancellationRequested)
            {
                _isLoadingPage = false;
            }
        }

        // Prefetch adjacent pages in the background so the next navigation is instant
        if (!IsContinuousMode)
        {
            PrefetchAdjacentPages(CurrentPage);
        }
    }

    private async Task EnsureEpubPagesAvailableAsync(int requestedPageIndex)
    {
        if (Comic is null || Comic.Format != ComicFormat.Epub)
        {
            return;
        }

        var (readPath, state) = await _epubShadowConversionService.EnsurePagesAvailableAsync(
            Comic,
            requestedPageIndex,
            IsTwoPageMode ? 1 : 0);

        _readerFilePath = readPath;
        ApplyEpubConversionState(state);
        ErrorMessage = state?.Status == EpubConversionStatus.Failed ? state.LastError : null;
    }

    private void OnCurrentPageChanged(int value)
    {
        _screenAwake.OnReadingActivity();
        // The page editor belongs to the page that was shown
        PanelFix = null;
        _scrolledToPage = _isPageFromScrolling ? value : -1;
        RefreshBookmarkState();

        if (ReadingMode == ReadingMode.Guided && CurrentPagePanels is not null && CurrentPagePanels.PageIndex != value)
        {
            // The panels belong to the previous page, don't navigate/draw them on the new page
            CurrentPagePanels = null;
            CurrentPanel = null;
            CurrentPanelIndex = 0;
        }

        if (Comic is not null && !_isLoadingPage)
        {
            _ = LoadAndSaveProgressAsync();
        }
    }

    private async Task LoadAndSaveProgressAsync()
    {
        await LoadPageAsync();
        await SaveProgressAsync();
    }

    partial void OnIsTwoPageModeChanged(bool value)
    {
        // Force a reload of the current page when switching modes to avoid black screen.
        // Also when a load is in progress: LoadPageAsync cancels it and starts over, previously the switch was
        // ignored in that case and the view kept showing the wrong layout.
        NotifyPagePosition();
        ReloadPages();
    }

    /// <summary>
    /// Event raised when a request is made to view a specific Komga series
    /// </summary>
    public event EventHandler<KomgaSeriesNavigationRequest>? ViewSeriesRequested;

    /// <summary>
    /// Event raised when another comic should be opened in the reader.
    /// </summary>
    public event EventHandler<int>? ComicOpenRequested;

    [RelayCommand]
    private async Task ToggleFavoriteAsync()
    {
        if (Comic is null) return;
        await _libraryService.ToggleFavoriteAsync(Comic.Id);
        // Refresh local comic object
        var updated = await _libraryService.GetComicAsync(Comic.Id);
        if (updated != null)
        {
            Comic = updated;
            await RefreshSeriesNavigationTargetsAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleReadStatusAsync()
    {
        if (Comic is null) return;
        await _libraryService.ToggleReadStatusAsync(Comic.Id);
        // Close reader and go back as requested by user
        await GoBackAsync();
    }

    [RelayCommand]
    private async Task DeleteComicAsync()
    {
        if (Comic is null) return;
        // Close reader first to release file locks
        var comicToDelete = Comic;
        await GoBackAsync();
        await _libraryService.DeleteComicAsync(comicToDelete);
    }

    [RelayCommand]
    private async Task ViewSeriesOnKomga()
    {
        if (Comic is not null && !string.IsNullOrEmpty(Comic.RemoteSeriesId))
        {
            IsEndOfComicOptionsVisible = false;
            IsInfoPanelVisible = false;
            var request = new KomgaSeriesNavigationRequest
            {
                SeriesId = Comic.RemoteSeriesId,
                ServerId = Comic.ServerId
            };
            // This leaves the reader: before, it only saved (debounced) and switched tabs, so full screen stayed on,
            // the periodic Komga sync kept running and the page bitmaps and PDF/EPUB session stayed in memory.
            await LeaveReaderAsync();
            ViewSeriesRequested?.Invoke(this, request);
        }
    }

    [RelayCommand]
    private Task GoToPreviousPageAsync()
    {
        if (!HasPreviousPage)
        {
            return Task.CompletedTask;
        }

        CurrentPage = FindNeighbourPage(-1);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task GoToNextPageAsync()
    {
        if (Comic is null)
        {
            return;
        }

        var spread = GetCurrentSpread();
        if (!StartsAtBack() && HasPendingEpubConversion && spread.Contains(Comic.PageCount - 1))
        {
            ReaderStatusMessage = Resources.Loc.Instance.ReaderPreparingNextPage;
            await EnsureEpubPagesAvailableAsync(Comic.PageCount);
            // In two-page mode the next page can also have taken the empty place beside the last one
            if (GetCurrentSpread() != spread || spread.Contains(Comic.PageCount - 1))
            {
                return;
            }
        }

        if (!HasNextPage)
        {
            if (IsLastPage)
            {
                await ShowEndOfComicOptionsAsync();
            }

            return;
        }

        if (FindNeighbourPage(1) is >= 0 and var targetPage)
        {
            CurrentPage = targetPage;
        }
    }

    [RelayCommand]
    private async Task GoToPageAsync(int page)
    {
        if (Comic is null || page < 0)
        {
            return;
        }

        if (HasPendingEpubConversion && page >= Comic.PageCount)
        {
            ReaderStatusMessage = Resources.Loc.Instance.ReaderPreparingRequestedPage;
            await EnsureEpubPagesAvailableAsync(page);
        }

        if (page >= Comic.PageCount)
        {
            return;
        }

        CurrentPage = page;
    }

    [RelayCommand]
    private void ToggleControls()
    {
        IsControlsVisible = !IsControlsVisible;
    }

    [RelayCommand]
    private void ToggleTwoPageMode()
    {
        // Two-page mode is not available in zoomed or guided modes
        if (!IsNormalMode)
        {
            return;
        }
        IsTwoPageMode = !IsTwoPageMode;
    }

    [RelayCommand]
    private void ZoomIn()
    {
        if (ZoomLevel < 5.0)
        {
            ZoomLevel = Math.Min(5.0, ZoomLevel + 0.25);
        }
    }

    [RelayCommand]
    private void ZoomOut()
    {
        if (ZoomLevel > 0.25)
        {
            ZoomLevel = Math.Max(0.25, ZoomLevel - 0.25);
        }
    }

    [RelayCommand]
    private void ResetZoom()
    {
        ZoomLevel = 1.0;
    }

    /// <summary>
    /// Adjusts zoom level based on scroll delta (for mouse wheel)
    /// </summary>
    public void AdjustZoom(double delta)
    {
        if (delta > 0)
        {
            ZoomIn();
        }
        else if (delta < 0)
        {
            ZoomOut();
        }
    }

    /// <summary>
    /// Reading activity the view sees (tap, click, key, wheel) without a page or panel change, e.g. zooming or
    /// showing the controls: the screen stays on for the full time again
    /// </summary>
    public void OnReadingActivity() => _screenAwake.OnReadingActivity();

    [RelayCommand]
    private void ToggleFullScreen()
    {
        IsFullScreen = !IsFullScreen;
    }

    [RelayCommand]
    private void CycleStretchMode()
    {
        StretchMode = StretchMode switch
        {
            StretchMode.FitPage => StretchMode.FitWidth,
            StretchMode.FitWidth => StretchMode.FitHeight,
            StretchMode.FitHeight => StretchMode.Original,
            StretchMode.Original => StretchMode.FitPage,
            _ => StretchMode.FitPage
        };
    }

    [RelayCommand]
    private async Task ToggleInfoPanelAsync()
    {
        if (IsInfoPanelVisible)
        {
            IsInfoPanelVisible = false;
            return;
        }

        // Load ComicInfo if not already loaded
        if (ComicInfo is null && Comic is not null)
        {
            try
            {
                ComicInfo = await _libraryService.GetComicInfoAsync(Comic);
                if (SelectedReadingDirectionModeOption?.Value == ReadingDirectionMode.Automatic)
                {
                    await ResolveAutomaticReadingDirectionAsync();
                }
            }
            catch
            {
                // ComicInfo not available
            }
        }

        IsInfoPanelVisible = true;
        await RefreshPanelInfoAsync();
    }

    [RelayCommand]
    private void DismissEndOfComicOptions()
    {
        IsEndOfComicOptionsVisible = false;
    }

    [RelayCommand]
    private async Task AcceptKomgaSyncLocationAsync()
    {
        if (Comic is null || PendingKomgaSyncPage < 0)
        {
            ClearKomgaSyncPrompt();
            return;
        }

        var syncedPage = PendingKomgaSyncPage;
        var syncedCompleted = PendingKomgaSyncCompleted;
        var syncedLastModified = PendingKomgaSyncLastModified;
        ClearKomgaSyncPrompt();

        await ApplyKomgaSyncedLocationAsync(syncedPage, syncedCompleted, syncedLastModified);
    }

    [RelayCommand]
    private async Task DismissKomgaSyncLocationPromptAsync()
    {
        ClearKomgaSyncPrompt();
        await SaveProgressAsync(forceImmediate: true);
    }

    [RelayCommand]
    private async Task OpenNextSeriesComicAsync()
    {
        if (NextSeriesComic is null)
        {
            return;
        }

        var nextComicId = NextSeriesComic.Id;
        IsEndOfComicOptionsVisible = false;
        IsInfoPanelVisible = false;
        // LoadComicAsync saves (and pushes) the progress of this comic before it opens the next one
        ComicOpenRequested?.Invoke(this, nextComicId);
    }

    [RelayCommand]
    private async Task ReturnToLibraryAsync()
    {
        IsEndOfComicOptionsVisible = false;
        IsInfoPanelVisible = false;
        await GoBackAsync();
    }

    private async Task SaveProgressAsync(bool forceImmediate = false)
    {
        var comic = Comic;
        if (comic is null)
        {
            return;
        }
        // The comic is read when the page that is read last was shown, which isn't always the last one of the file. Of two pages side by side
        // that one counts.
        var isCompleted = IsLastPage;
        var currentPage = IsTwoPageMode && isCompleted ? GetReadingEndPageIndex() : CurrentPage;

        var oldCts = Interlocked.Exchange(ref _saveProgressCts, forceImmediate ? null : new CancellationTokenSource());
        if (oldCts is not null)
        {
            try
            {
                oldCts.Cancel();
            }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
            oldCts.Dispose();
        }

        try
        {
            if (!forceImmediate)
            {
                var cts = _saveProgressCts;
                if (cts is null) return;

                await Task.Delay(500, cts.Token);
            }

            await _libraryService.UpdateReadingProgressAsync(comic, currentPage, isCompletedOverride: isCompleted, notifyLibraryChanged: false);
            OnPropertyChanged(nameof(KomgaSyncStatus));
            if (!forceImmediate)
            {
                RestartIdlePushTimer(comic);
            }
        }
        catch (OperationCanceledException)
        {
            // Gracefully ignore cancellation
        }
        catch (Exception ex)
        {
            // Silently fail - don't interrupt reading but log to debug
            System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Failed to save progress: {ex.Message}");
        }
    }

    private async Task ApplyKomgaSyncedLocationAsync(int syncedPage, bool syncedCompleted, DateTime? syncedLastModified)
    {
        if (Comic is null)
        {
            return;
        }

        try
        {
            await _libraryService.UpdateReadingProgressAsync(Comic, syncedPage, syncedLastModified, syncedCompleted);

            _isLoadingPage = true;
            _currentPage = Math.Max(0, Math.Min(syncedPage, Comic.PageCount - 1));
            _scrolledToPage = -1;
            OnPropertyChanged(nameof(CurrentPage));
            NotifyPagePosition();
            await LoadPageAsync();
        }
        finally
        {
            _isLoadingPage = false;
            OnPropertyChanged(nameof(KomgaSyncStatus));
        }
    }

    private void ClearKomgaSyncPrompt()
    {
        ShowKomgaSyncLocationPrompt = false;
        PendingKomgaSyncPage = -1;
        PendingKomgaSyncCompleted = false;
        PendingKomgaSyncLastModified = null;
    }

    #region Reading Mode Methods

    /// <summary>
    /// Cycle through reading modes (Normal -> Continuous -> Zoomed -> Guided -> Normal)
    /// </summary>
    [RelayCommand]
    private async Task CycleReadingModeAsync()
    {
        ReadingMode = NormalizeReadingMode(ReadingMode switch
        {
            ReadingMode.Normal => ReadingMode.Continuous,
            ReadingMode.Continuous => ReadingMode.Zoomed,
            ReadingMode.Zoomed when IsGuidedReadingAvailable => ReadingMode.Guided,
            ReadingMode.Zoomed => ReadingMode.Normal,
            ReadingMode.Guided => ReadingMode.Normal,
            _ => ReadingMode.Normal
        });

        // If switching to guided mode, detect panels
        if (ReadingMode == ReadingMode.Guided && Comic is not null)
        {
            var pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), CurrentPage);
            await DetectPanelsForCurrentPageAsync(pageData, CurrentPage);
        }

        // Notify properties that depend on reading mode
        OnPropertyChanged(nameof(HasPreviousPanel));
        OnPropertyChanged(nameof(HasNextPanel));
        OnPropertyChanged(nameof(CurrentPanelDisplay));
    }

    /// <summary>
    /// Set reading mode to Normal
    /// </summary>
    [RelayCommand]
    private void SetNormalMode()
    {
        ReadingMode = ReadingMode.Normal;

        // Notify properties that depend on reading mode
        OnPropertyChanged(nameof(HasPreviousPanel));
        OnPropertyChanged(nameof(HasNextPanel));
        OnPropertyChanged(nameof(CurrentPanelDisplay));
    }

    /// <summary>
    /// Set reading mode to continuous scrolling
    /// </summary>
    [RelayCommand]
    private void SetContinuousMode() => ReadingMode = ReadingMode.Continuous;

    /// <summary>
    /// Set reading mode to Zoomed
    /// </summary>
    [RelayCommand]
    private void SetZoomedMode()
    {
        ReadingMode = ReadingMode.Zoomed;

        // Notify properties that depend on reading mode
        OnPropertyChanged(nameof(HasPreviousPanel));
        OnPropertyChanged(nameof(HasNextPanel));
        OnPropertyChanged(nameof(CurrentPanelDisplay));
    }

    /// <summary>
    /// Set reading mode to Guided
    /// </summary>
    [RelayCommand]
    private async Task SetGuidedModeAsync()
    {
        if (!IsGuidedReadingAvailable)
        {
            return;
        }

        ReadingMode = ReadingMode.Guided;

        // If switching to guided mode, detect panels
        if (Comic is not null)
        {
            var pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), CurrentPage);
            await DetectPanelsForCurrentPageAsync(pageData, CurrentPage);
        }

        // Notify properties that depend on reading mode
        OnPropertyChanged(nameof(HasPreviousPanel));
        OnPropertyChanged(nameof(HasNextPanel));
        OnPropertyChanged(nameof(CurrentPanelDisplay));
    }

    /// <summary>
    /// Set reading mode directly
    /// </summary>
    [RelayCommand]
    private async Task SetReadingModeAsync(ReadingMode mode)
    {
        mode = NormalizeReadingMode(mode);

        if (ReadingMode == mode)
        {
            return;
        }

        ReadingMode = mode;

        // If switching to guided mode, detect panels
        if (mode == ReadingMode.Guided && Comic is not null)
        {
            var pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), CurrentPage);
            await DetectPanelsForCurrentPageAsync(pageData, CurrentPage);
        }
    }

    /// <summary>
    /// Toggle handedness (swap overview and zoom areas)
    /// </summary>
    [RelayCommand]
    private void ToggleHandedness()
    {
        Handedness = Handedness == Handedness.RightHanded
            ? Handedness.LeftHanded
            : Handedness.RightHanded;
    }

    #endregion

    #region Panel Detection Methods

    /// <summary>
    /// Detect panels for the current page
    /// </summary>
    private async Task DetectPanelsForCurrentPageAsync(byte[] pageData, int pageIndex)
    {
        if (Comic is null)
        {
            return;
        }

        IsDetectingPanels = true;
        try
        {
            var result = await GetPagePanelsAsync(GetActiveReadPath(), pageIndex, pageData);

            // Only apply if the page hasn't changed since we started detection
            if (pageIndex == CurrentPage)
            {
                CurrentPagePanels = result;

                // Reset to correct panel
                if (_shouldSelectLastPanel && CurrentPagePanels.Panels.Count > 0)
                {
                    CurrentPanelIndex = CurrentPagePanels.Panels.Count - 1;
                }
                else
                {
                    CurrentPanelIndex = 0;
                }
                _shouldSelectLastPanel = false;

                if (CurrentPagePanels.Panels.Count > 0)
                {
                    CurrentPanel = CurrentPagePanels.Panels[CurrentPanelIndex];
                }
                else
                {
                    CurrentPanel = null;
                }

                OnPropertyChanged(nameof(HasPreviousPanel));
                OnPropertyChanged(nameof(HasNextPanel));
                OnPropertyChanged(nameof(CurrentPanelDisplay));
            }

            // Panels from the comic's own panel data (ACBF) aren't guessed, only detected panels are checked
            if (!result.IsFromComicPanelData)
            {
                _ = CheckGuidedReadingReliabilityAsync(result, pageData, IsRightToLeftNavigation);
            }
        }
        finally
        {
            // Only reset IsDetectingPanels if we are still on that page
            if (pageIndex == CurrentPage)
            {
                IsDetectingPanels = false;
            }
        }
    }

    /// <summary>
    /// A comic with its own panels (ACBF frames, e.g. saved by the comic editor) opens in guided reading, unless that
    /// is switched off in the settings. The reading mode can still be changed while reading.
    /// </summary>
    private async Task ApplyComicPanelDataAsync(AppSettings settings)
    {
        var comic = Comic;
        var hasPanelData = false;
        var hasPanelFixes = false;
        try
        {
            hasPanelData = !HasPendingEpubConversion && await _comicPanelDataService.HasPanelDataAsync(GetActiveReadPath());
            hasPanelFixes = comic is not null && await _panelFixService.HasFixesAsync(comic.Id);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Reader: could not check the panel data of the comic: {ex.Message}");
            hasPanelData = false;
        }

        if (!ReferenceEquals(Comic, comic))
        {
            // Another comic was opened meanwhile
            return;
        }
        _comicHasPanelData = hasPanelData;
        _comicHasPanelFixes = hasPanelFixes;

        OnPropertyChanged(nameof(IsGuidedReadingAvailable));
        if ((_comicHasPanelData || _comicHasPanelFixes) && settings.GuidedReadingForPanelData && ReadingMode != ReadingMode.Guided)
        {
            Logger.Info("Reader: the comic has its own panel data, opening it in guided reading");
            ReadingMode = ReadingMode.Guided;
        }
    }

    /// <summary>
    /// The panels of a page: from the panel data that comes with the comic (ACBF frames) when it has them for this
    /// page, otherwise detected (without the detection, the whole page is the panel).
    /// </summary>
    private async Task<PagePanelInfo> GetPagePanelsAsync(string readPath, int pageIndex, byte[] pageData)
    {
        // A fix the reader made in the app comes first
        if (Comic is { } comic && await _panelFixService.GetPanelsAsync(comic.Id, pageIndex) is { } fixedPanels)
        {
            return fixedPanels;
        }

        var fromComic = await _comicPanelDataService.GetPanelsAsync(readPath, pageIndex, pageData);
        if (fromComic is not null)
        {
            return fromComic;
        }

        if (_pageTypes.TryGetValue(pageIndex, out var pageType) && IsWholePageType(pageType))
        {
            // A cover, ad, preview etc.: one panel, the whole page (counts as panel data, so no reliability check)
            return new PagePanelInfo
            {
                PageIndex = pageIndex,
                Panels = [new ComicPanel { PageIndex = pageIndex, PanelIndex = 0, X = 0, Y = 0, Width = 1, Height = 1, Confidence = 1.0 }],
                DetectionSuccessful = true,
                IsSplashPage = true,
                IsFromComicPanelData = true
            };
        }

        if (!_panelDetectionService.IsAvailable)
        {
            // Guided reading of a comic with panel data on a platform without the detection (iOS): the pages without
            // frames are shown whole
            return new PagePanelInfo
            {
                PageIndex = pageIndex,
                Panels = [new ComicPanel { PageIndex = pageIndex, PanelIndex = 0, X = 0, Y = 0, Width = 1, Height = 1, Confidence = 1.0 }],
                DetectionSuccessful = true,
                IsSplashPage = true,
                IsFromComicPanelData = true
            };
        }

        return await _panelDetectionService.DetectPanelsAsync(readPath, pageIndex, pageData, IsRightToLeftNavigation);
    }

    /// <summary>
    /// The first pages read in guided mode are also detected at 75% and 50% of their size. When the panels change on too
    /// many of them, the detection is guessing (e.g. panels without visible frames): suggest normal reading, once per
    /// comic. Simulated on the test albums from 4 start points: the album with mostly hidden frames (57% stable) gets
    /// the hint after 10-11 pages from every start, the others (93-100% stable) never.
    /// </summary>
    private async Task CheckGuidedReadingReliabilityAsync(PagePanelInfo detected, byte[] pageData, bool isManga)
    {
        var comic = Comic;
        if (comic is null || comic.GuidedReadingHintAnswered || ShowGuidedReadingHint ||
            _guidedReliabilityPages.Count >= GuidedReliabilityMaxPages || !_guidedReliabilityPages.Add(detected.PageIndex))
        {
            return;
        }

        try
        {
            bool stable = await _panelDetectionService.IsDetectionStableAsync(detected, pageData, isManga);
            // The comic may have been closed or changed meanwhile
            if (!ReferenceEquals(comic, Comic) || ReadingMode != ReadingMode.Guided)
            {
                return;
            }

            if (stable)
            {
                _guidedReliabilityStablePages++;
            }

            int checkedPages = _guidedReliabilityPages.Count;
            if (checkedPages >= GuidedReliabilityMinPages &&
                _guidedReliabilityStablePages < GuidedReliabilityMinStableShare * checkedPages &&
                !comic.GuidedReadingHintAnswered)
            {
                Logger.Info($"Guided reading: {_guidedReliabilityStablePages} of {checkedPages} pages stable, suggesting normal reading");
                ShowGuidedReadingHint = true;
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Guided reading: the reliability check failed: {ex.Message}");
        }
    }

    private void ResetGuidedReadingReliability()
    {
        ShowGuidedReadingHint = false;
        _guidedReliabilityPages.Clear();
        _guidedReliabilityStablePages = 0;
    }

    [RelayCommand]
    private async Task AcceptGuidedReadingHintAsync()
    {
        await AnswerGuidedReadingHintAsync();
        SetNormalMode();
    }

    [RelayCommand]
    private Task DismissGuidedReadingHintAsync() => AnswerGuidedReadingHintAsync();

    private async Task AnswerGuidedReadingHintAsync()
    {
        ShowGuidedReadingHint = false;
        if (Comic is { } comic)
        {
            comic.GuidedReadingHintAnswered = true;
            await _libraryService.SetGuidedReadingHintAnsweredAsync(comic.Id);
        }
    }

    /// <summary>
    /// Pre-detect panels for the next page in background
    /// </summary>
    private async Task PreDetectNextPagePanelsAsync(int nextPageIndex)
    {
        if (Comic is null || nextPageIndex >= Comic.PageCount)
        {
            return;
        }

        // Check if already cached
        var readPath = GetActiveReadPath();
        if (_panelDetectionService.IsCached(readPath, nextPageIndex))
        {
            return;
        }

        try
        {
            var nextPageData = await _comicReaderService.GetPageAsync(readPath, nextPageIndex);
            await GetPagePanelsAsync(readPath, nextPageIndex, nextPageData);
        }
        catch
        {
            // Silently fail - this is just pre-caching
        }
    }

    /// <summary>
    /// Describes the size a page will be displayed at, used to decode large pages at screen resolution.
    /// </summary>
    private readonly record struct DecodeTarget(int ViewportWidth, int ViewportHeight, StretchMode StretchMode, BitmapInterpolationMode Interpolation)
    {
        /// <summary>
        /// Scale factor (&lt;= 1 means the page is shown smaller than its native resolution)
        /// </summary>
        public double GetScale(double pageWidth, double pageHeight)
        {
            if (pageWidth <= 0 || pageHeight <= 0) return 1;
            double scaleX = ViewportWidth / pageWidth;
            double scaleY = ViewportHeight / pageHeight;
            return StretchMode switch
            {
                StretchMode.FitWidth => scaleX,
                StretchMode.FitHeight => scaleY,
                StretchMode.FitPage => Math.Min(scaleX, scaleY),
                _ => 1
            };
        }
    }

    /// <summary>
    /// How a page is decoded: the size it is shown at (null: full resolution), and whether its white border is cut off
    /// </summary>
    private readonly record struct PageDecode(DecodeTarget? Target, bool Crop);

    private PageDecode GetPageDecode(int pageIndex) => new(GetDecodeTarget(pageIndex), ShowsCroppedPages);

    /// <summary>
    /// Returns the decode target of a page for the current state, or null when the page must be decoded at full resolution
    /// (zoomed/guided modes magnify parts of the page, "original" shows it 1:1, and manual zoom needs the detail).
    /// </summary>
    private DecodeTarget? GetDecodeTarget(int pageIndex)
    {
        if (_imageQuality == ReaderImageQuality.Original)
        {
            return null;
        }

        if (ReadingMode != ReadingMode.Normal || StretchMode == StretchMode.Original || ZoomLevel > 1.01)
        {
            return null;
        }

        // DecodeWidth/DecodeHeight are the physical pixel size of the reader including a 20% buffer
        if (DecodeWidth <= 0 || DecodeHeight <= 0)
        {
            return null;
        }

        int width = DecodeWidth;
        int height = DecodeHeight;
        var interpolation = BitmapInterpolationMode.HighQuality;
        if (_imageQuality == ReaderImageQuality.SaveMemory)
        {
            // Drop the 20% margin the view adds and use the cheaper scaler
            width = Math.Max(1, (int)(width / 1.2));
            height = Math.Max(1, (int)(height / 1.2));
            interpolation = BitmapInterpolationMode.MediumQuality;
        }

        // Two pages side by side are each shown in half of the width, so each page is still decoded at (at least) the
        // resolution it has on screen. It used to always decode both pages at full resolution
        // (two ~96MB bitmaps for 4000x6000 scans), on tablets, the devices two-page mode is mostly used on.
        return new DecodeTarget(GetSpread(pageIndex).Right is not null ? Math.Max(1, width / 2) : width, height, StretchMode, interpolation);
    }

    /// <summary>
    /// Decode a page. When a decode target is given and the page is (a lot) larger than needed for the screen,
    /// it is decoded at screen resolution: a 4000x6000 scan otherwise takes ~96MB of native memory per bitmap,
    /// and the reader keeps the current page plus prefetched neighbours in memory.
    /// </summary>
    private (Bitmap Bitmap, PixelSize PageSize) DecodePage(Stream stream, int pageIndex, PageDecode decode)
    {
        // Only reads the header, no pixel data is decoded. Unknown formats (e.g. AVIF/JXL) or a broken header: normal decode
        var isSizeKnown = ImageSize.TryRead(stream, out int width, out int height);
        stream.Position = 0;
        var part = decode.Crop && isSizeKnown ? GetPageCrop(pageIndex, stream, width) : NormalizedRect.Full;
        double scale = isSizeKnown && decode.Target is { } target ? target.GetScale(width * part.Width, height * part.Height) : 1;
        var isDownscaled = scale < 0.9;
        var bitmap = isDownscaled
            ? Bitmap.DecodeToWidth(stream, Math.Max(1, (int)Math.Ceiling(width * scale)), decode.Target!.Value.Interpolation)
            : new Bitmap(stream);
        if (!isSizeKnown)
        {
            (width, height) = (bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        }

        var isCropped = part != NormalizedRect.Full;
        if (isCropped)
        {
            bitmap = PageCropper.Crop(bitmap, part);
        }

        if (isDownscaled || isCropped)
        {
            _pageBitmapInfos.AddOrUpdate(bitmap, new PageBitmapInfo(new Avalonia.Size(width * part.Width, height * part.Height), isDownscaled, isCropped));
        }

        return (bitmap, new PixelSize(width, height));
    }

    /// <summary>
    /// The size the page has at its native resolution (in DIPs, like <see cref="Bitmap.Size"/>),
    /// this can differ from the bitmap size when the page was decoded at screen resolution.
    /// </summary>
    public Avalonia.Size GetDisplayPageSize(Bitmap bitmap)
    {
        return _pageBitmapInfos.TryGetValue(bitmap, out var info) ? info.Size : bitmap.Size;
    }

    private bool IsDownscaled(Bitmap? bitmap) => bitmap is not null && _pageBitmapInfos.TryGetValue(bitmap, out var info) && info.IsDownscaled;

    private bool IsCropped(Bitmap? bitmap) => bitmap is not null && _pageBitmapInfos.TryGetValue(bitmap, out var info) && info.IsCropped;

    /// <summary>
    /// Reading mode, stretch mode or zoom changed: prefetched bitmaps might have the wrong resolution
    /// and the current page might need to be reloaded at full resolution.
    /// </summary>
    private void OnDecodeRequirementsChanged()
    {
        ClearBitmapPrefetchCache();
        if (GetDecodeTarget(CurrentPage) is null)
        {
            _ = ReloadCurrentPageAtFullResolutionAsync();
        }
    }

    private Task ReloadCurrentPageAtFullResolutionAsync() => ReloadCurrentPageAsync(null);

    /// <summary>
    /// Reload the page which is currently shown with a different decode target (null = full resolution),
    /// keeping the zoom and scroll position.
    /// </summary>
    private async Task ReloadCurrentPageAsync(DecodeTarget? decodeTarget)
    {
        if (IsTwoPageMode)
        {
            await ReloadCurrentSpreadAsync(decodeTarget);
            return;
        }

        var current = CurrentPageImage;
        if (_isUpgradingResolution || Comic is null || !IsDownscaled(current))
        {
            return;
        }

        _isUpgradingResolution = true;
        var pageIndex = _lastLoadedPageIndex;
        var ct = _pageLoadingCts?.Token ?? CancellationToken.None;
        try
        {
            var fullBitmap = await LoadBitmapAsync(GetActiveReadPath(), pageIndex, ct, new PageDecode(decodeTarget, ShowsCroppedPages));
            if (fullBitmap is null)
            {
                return;
            }

            // Only swap when we are still looking at the same page
            if (ct.IsCancellationRequested || _lastLoadedPageIndex != pageIndex || !ReferenceEquals(CurrentPageImage, current))
            {
                fullBitmap.Dispose();
                return;
            }

            IsReplacingPageResolution = true;
            try
            {
                ReplacePageImages(fullBitmap, null, null);
            }
            finally
            {
                IsReplacingPageResolution = false;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Failed to load page at full resolution: {ex.Message}");
        }
        finally
        {
            _isUpgradingResolution = false;
        }
    }

    /// <summary>
    /// <see cref="ReloadCurrentPageAsync"/> for the two pages of two-page mode
    /// </summary>
    private async Task ReloadCurrentSpreadAsync(DecodeTarget? decodeTarget)
    {
        var left = LeftPageImage;
        var right = RightPageImage;
        if (_isUpgradingResolution || Comic is null || left is null || _shownSpread is not { } spread || (!IsDownscaled(left) && !IsDownscaled(right)))
        {
            return;
        }

        _isUpgradingResolution = true;
        var pageIndex = _lastLoadedPageIndex;
        var ct = _pageLoadingCts?.Token ?? CancellationToken.None;
        Bitmap? newLeft = null;
        Bitmap? newRight = null;
        try
        {
            var readPath = GetActiveReadPath();
            var decode = new PageDecode(decodeTarget, ShowsCroppedPages);
            newLeft = await LoadBitmapAsync(readPath, spread.Left, ct, decode);
            if (right is not null && spread.Right is { } rightPage)
            {
                newRight = await LoadBitmapAsync(readPath, rightPage, ct, decode);
            }

            // Only swap when we are still looking at the same pages
            if (newLeft is null || (right is not null && newRight is null) || ct.IsCancellationRequested ||
                _lastLoadedPageIndex != pageIndex || !ReferenceEquals(LeftPageImage, left) || !ReferenceEquals(RightPageImage, right))
            {
                return;
            }

            IsReplacingPageResolution = true;
            try
            {
                ReplacePageImages(newLeft, newLeft, newRight);
                newLeft = null;
                newRight = null;
            }
            finally
            {
                IsReplacingPageResolution = false;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ReaderViewModel: Failed to reload the pages at another resolution: {ex.Message}");
        }
        finally
        {
            newLeft?.Dispose();
            newRight?.Dispose();
            _isUpgradingResolution = false;
        }
    }

    /// <summary>
    /// Replace the displayed page bitmaps and dispose the previous ones which are no longer used.
    /// In two-page mode CurrentPageImage and LeftPageImage are the same instance, which the old code
    /// disposed twice or leaked depending on the direction of the mode switch.
    /// </summary>
    private void ReplacePageImages(Bitmap? current, Bitmap? left, Bitmap? right)
    {
        var oldCurrent = CurrentPageImage;
        var oldLeft = LeftPageImage;
        var oldRight = RightPageImage;

        CurrentPageImage = current;
        LeftPageImage = left;
        RightPageImage = right;

        DisposeIfUnused(oldCurrent);
        if (!ReferenceEquals(oldLeft, oldCurrent))
        {
            DisposeIfUnused(oldLeft);
        }
        if (!ReferenceEquals(oldRight, oldCurrent) && !ReferenceEquals(oldRight, oldLeft))
        {
            DisposeIfUnused(oldRight);
        }

        void DisposeIfUnused(Bitmap? bitmap)
        {
            if (bitmap is null || ReferenceEquals(bitmap, current) || ReferenceEquals(bitmap, left) || ReferenceEquals(bitmap, right))
            {
                return;
            }
            bitmap.Dispose();
        }
    }

    private async Task<Bitmap?> LoadBitmapAsync(string filePath, int pageIndex, CancellationToken ct, PageDecode decode, SemaphoreSlim? decodeSemaphore = null)
    {
        decodeSemaphore ??= GlobalDecodeSemaphore;
        using var stream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ReaderViewModel));
        await _comicReaderService.CopyPageAsync(filePath, pageIndex, stream);

        if (ct.IsCancellationRequested) return null;
        stream.Position = 0;

        await decodeSemaphore.WaitAsync(ct);
        try
        {
            if (ct.IsCancellationRequested) return null;
            var (bitmap, pageSize) = await Task.Run(() => DecodePage(stream, pageIndex, decode), ct);
            LearnPageSize(filePath, pageIndex, pageSize);
            return bitmap;
        }
        finally
        {
            decodeSemaphore.Release();
        }
    }

    private async Task<Bitmap?> CreateBitmapFromPageDataAsync(byte[] pageData, CancellationToken ct)
    {
        await GlobalDecodeSemaphore.WaitAsync(ct);
        try
        {
            if (ct.IsCancellationRequested) return null;
            return await Task.Run(() =>
            {
                using var stream = new MemoryStream(pageData, writable: false);
                return new Bitmap(stream);
            }, ct);
        }
        finally
        {
            GlobalDecodeSemaphore.Release();
        }
    }

    #endregion

    #region Bitmap Prefetch Cache

    /// <summary>
    /// How many pages are kept prepared: the neighbouring page (or spread) on both sides,
    /// only the next one when saving memory.
    /// </summary>
    private int MaxPrefetchedBitmaps
    {
        get
        {
            int pagesPerStep = IsTwoPageMode ? 2 : 1;
            int neighbours = _imageQuality == ReaderImageQuality.SaveMemory ? 1 : 2;
            return pagesPerStep * neighbours;
        }
    }

    private bool HasPrefetchedBitmap(int pageIndex)
    {
        var decode = GetPageDecode(pageIndex);
        lock (_bitmapPrefetchLock)
        {
            return _bitmapPrefetchCache.TryGetValue(pageIndex, out var entry) && entry.Decode == decode;
        }
    }

    /// <summary>
    /// Take a prefetched page out of the cache, only when it was decoded as it is shown now
    /// </summary>
    private Bitmap? TakePrefetchedBitmap(int pageIndex)
    {
        var decode = GetPageDecode(pageIndex);
        lock (_bitmapPrefetchLock)
        {
            if (!_bitmapPrefetchCache.Remove(pageIndex, out var entry))
            {
                return null;
            }

            if (entry.Decode == decode)
            {
                return entry.Bitmap;
            }

            entry.Bitmap.Dispose();
            return null;
        }
    }

    private void StorePrefetchedBitmap(int pageIndex, Bitmap bitmap, PageDecode decode)
    {
        lock (_bitmapPrefetchLock)
        {
            // Dispose existing entry if present
            if (_bitmapPrefetchCache.TryGetValue(pageIndex, out var existing))
            {
                existing.Bitmap.Dispose();
            }
            _bitmapPrefetchCache[pageIndex] = new PrefetchedBitmap(bitmap, decode);

            // Evict the entries furthest from the page (or spread) the user is on when over the limit
            int anchor = _prefetchAnchorPage;
            int max = MaxPrefetchedBitmaps;
            while (_bitmapPrefetchCache.Count > max)
            {
                var toRemove = _bitmapPrefetchCache.Keys.MaxBy(k => Math.Abs(k - anchor))!;
                _bitmapPrefetchCache[toRemove].Bitmap.Dispose();
                _bitmapPrefetchCache.Remove(toRemove);
            }
        }
    }

    private void ClearBitmapPrefetchCache()
    {
        lock (_bitmapPrefetchLock)
        {
            foreach (var entry in _bitmapPrefetchCache.Values)
            {
                entry.Bitmap.Dispose();
            }
            _bitmapPrefetchCache.Clear();
        }
    }

    /// <summary>
    /// Drop prepared pages which are no longer next to the current page (or spread), or were decoded for
    /// another way to show them, so they don't take memory until they are evicted.
    /// </summary>
    private void TrimBitmapPrefetchCache(HashSet<int> pages)
    {
        lock (_bitmapPrefetchLock)
        {
            foreach (var key in _bitmapPrefetchCache.Keys.ToList())
            {
                var entry = _bitmapPrefetchCache[key];
                if (!pages.Contains(key) || entry.Decode != GetPageDecode(key))
                {
                    entry.Bitmap.Dispose();
                    _bitmapPrefetchCache.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// Pre-decode a page bitmap on a background thread so it is ready for instant display
    /// </summary>
    private async Task PrefetchPageBitmapAsync(int pageIndex)
    {
        if (Comic is null || pageIndex < 0 || pageIndex >= Comic.PageCount)
        {
            return;
        }

        // Skip if already prefetched as it is shown now
        var decode = GetPageDecode(pageIndex);
        lock (_bitmapPrefetchLock)
        {
            if (_bitmapPrefetchCache.TryGetValue(pageIndex, out var existing) && existing.Decode == decode)
            {
                return;
            }
        }

        var ct = _prefetchCts?.Token ?? CancellationToken.None;
        try
        {
            var filePath = GetActiveReadPath();
            var bitmap = await LoadBitmapAsync(filePath, pageIndex, ct, decode, PrefetchDecodeSemaphore);

            if (bitmap is null) return;

            // Only cache if still reading the same comic in the same way
            if (!ct.IsCancellationRequested && GetActiveReadPath() == filePath && GetPageDecode(pageIndex) == decode)
            {
                StorePrefetchedBitmap(pageIndex, bitmap, decode);
            }
            else
            {
                bitmap.Dispose();
            }
        }
        catch
        {
            // Silently fail - prefetching is best-effort
        }
    }

    private void CancelPrefetch()
    {
        var cts = Interlocked.Exchange(ref _prefetchCts, null);
        cts?.Cancel();
    }

    /// <summary>
    /// Kick off background prefetch tasks for the page (or spread) after the current one, and the one before it
    /// unless memory is being saved. The next one goes first, it is where the user most likely goes.
    /// </summary>
    private void PrefetchAdjacentPages(int currentPage)
    {
        if (Comic is null)
        {
            return;
        }

        _prefetchCts ??= new CancellationTokenSource();
        _prefetchAnchorPage = currentPage;

        // Of two pages only one is the neighbour turning goes to, the other one belongs to it
        IEnumerable<int> PagesBeside(int direction) =>
            FindNeighbourPage(direction) is >= 0 and var page ? GetSpread(page).Pages : [];

        var wanted = PagesBeside(1).ToList();
        if (_imageQuality != ReaderImageQuality.SaveMemory)
        {
            wanted.AddRange(PagesBeside(-1));
        }

        TrimBitmapPrefetchCache([.. wanted]);
        foreach (var page in wanted)
        {
            _ = PrefetchPageBitmapAsync(page);
        }
    }

    #endregion

    #region Panel Navigation Methods

    /// <summary>
    /// Navigate to the next panel (or next page if at last panel)
    /// </summary>
    [RelayCommand]
    private async Task GoToNextPanelAsync()
    {
        if (CurrentPagePanels is null || CurrentPagePanels.Panels.Count == 0)
        {
            // No panels, just go to next page
            await GoToNextPageAsync();
            return;
        }

        if (CurrentPanelIndex < CurrentPagePanels.Panels.Count - 1)
        {
            // Go to next panel on same page
            CurrentPanelIndex++;
            CurrentPanel = CurrentPagePanels.Panels[CurrentPanelIndex];
            OnPropertyChanged(nameof(HasPreviousPanel));
            OnPropertyChanged(nameof(HasNextPanel));
            OnPropertyChanged(nameof(CurrentPanelDisplay));
        }
        else if (HasNextPage)
        {
            // Go to first panel of next page. The panel is selected once the panels of the new page are detected,
            // CurrentPagePanels still describes the old page at this point (selecting from it jumped the view
            // to the first panel of the previous page).
            _shouldSelectLastPanel = false;
            await GoToNextPageAsync();
        }
        else if (IsLastPage)
        {
            await ShowEndOfComicOptionsAsync();
        }
    }

    /// <summary>
    /// Navigate to the previous panel (or previous page if at first panel)
    /// </summary>
    [RelayCommand]
    private async Task GoToPreviousPanelAsync()
    {
        if (CurrentPagePanels is null || CurrentPagePanels.Panels.Count == 0)
        {
            // No panels, just go to previous page
            _shouldSelectLastPanel = true;
            await GoToPreviousPageAsync();
            return;
        }

        if (CurrentPanelIndex > 0)
        {
            // Go to previous panel on same page
            CurrentPanelIndex--;
            CurrentPanel = CurrentPagePanels.Panels[CurrentPanelIndex];
            OnPropertyChanged(nameof(HasPreviousPanel));
            OnPropertyChanged(nameof(HasNextPanel));
            OnPropertyChanged(nameof(CurrentPanelDisplay));
        }
        else if (HasPreviousPage)
        {
            // Go to last panel of previous page
            _shouldSelectLastPanel = true;
            await GoToPreviousPageAsync();
        }
    }

    /// <summary>
    /// Select a specific panel by index
    /// </summary>
    [RelayCommand]
    private void SelectPanel(int panelIndex)
    {
        if (CurrentPagePanels is null || panelIndex < 0 || panelIndex >= CurrentPagePanels.Panels.Count)
        {
            return;
        }

        CurrentPanelIndex = panelIndex;
        CurrentPanel = CurrentPagePanels.Panels[panelIndex];
        OnPropertyChanged(nameof(HasPreviousPanel));
        OnPropertyChanged(nameof(HasNextPanel));
        OnPropertyChanged(nameof(CurrentPanelDisplay));
    }

    #endregion

    #region Zoom Region Methods

    /// <summary>
    /// Move the zoom region by delta amounts
    /// </summary>
    public void MoveZoomRegion(double deltaX, double deltaY)
    {
        ZoomRegion.Move(deltaX, deltaY);
        OnPropertyChanged(nameof(ZoomRegion));
    }

    /// <summary>
    /// Resize the zoom region
    /// </summary>
    [RelayCommand]
    private void ResizeZoomRegion(double sizeDelta)
    {
        ZoomRegion.Resize(sizeDelta);
        OnPropertyChanged(nameof(ZoomRegion));
    }

    /// <summary>
    /// Increase zoom region size
    /// </summary>
    [RelayCommand]
    private void IncreaseZoomRegionSize()
    {
        ZoomRegion.Resize(0.05);
        OnPropertyChanged(nameof(ZoomRegion));
    }

    /// <summary>
    /// Decrease zoom region size
    /// </summary>
    [RelayCommand]
    private void DecreaseZoomRegionSize()
    {
        ZoomRegion.Resize(-0.05);
        OnPropertyChanged(nameof(ZoomRegion));
    }

    /// <summary>
    /// Reset zoom region to center with default size
    /// </summary>
    [RelayCommand]
    private void ResetZoomRegion()
    {
        ZoomRegion = new ZoomRegion();
        OnPropertyChanged(nameof(ZoomRegion));
    }

    /// <summary>
    /// Set zoom region to match a panel's bounds
    /// </summary>
    public void SetZoomRegionToPanel(ComicPanel panel)
    {
        ZoomRegion = new ZoomRegion
        {
            CenterX = panel.X + panel.Width / 2,
            CenterY = panel.Y + panel.Height / 2,
            Width = panel.Width,
            Height = panel.Height
        };
        OnPropertyChanged(nameof(ZoomRegion));
    }

    #endregion

    [RelayCommand]
    private async Task GoBackAsync()
    {
        await LeaveReaderAsync();
        CloseRequested?.Invoke(this, EventArgs.Empty);
        // The forced GC.Collect/WaitForPendingFinalizers which was here is no longer needed,
        // page bitmaps are disposed deterministically in ReleaseReaderResources.
    }

    /// <summary>
    /// The system back gesture/button (Android) or the mouse back button: close an open panel, otherwise leave the reader
    /// </summary>
    public void HandleBack()
    {
        if (PanelFix is not null)
        {
            PanelFix = null;
            return;
        }

        if (IsBookmarksPanelVisible)
        {
            if (!CancelBookmarkNote())
            {
                IsBookmarksPanelVisible = false;
            }
            return;
        }

        if (IsInfoPanelVisible)
        {
            IsInfoPanelVisible = false;
            return;
        }

        if (IsEndOfComicOptionsVisible)
        {
            IsEndOfComicOptionsVisible = false;
            return;
        }

        GoBackCommand.Execute(null);
    }

    /// <summary>
    /// Everything which has to happen when the reader is left, whatever is shown next (library, Komga series)
    /// </summary>
    private async Task LeaveReaderAsync()
    {
        // Reset fullscreen before leaving the reader
        _isInReader = false;
        IsFullScreen = false;

        // A comic which was blocked (trial limit) or failed to load has no progress: saving it marked it as started
        if (IsComicShown)
        {
            // Await the (fast, local) progress save: the reader saves without raising LibraryChanged, the library
            // refresh that follows must see the final position. It also has to finish before the push to Komga,
            // which sends the page of the comic as saved: started first, it could send the page before the last one.
            await SaveProgressAsync(forceImmediate: true);

            // Fire and forget the Komga push in the background so it doesn't delay UI closing
            _ = SyncProgressWithKomgaAsync();
        }
        ReleaseReaderResources();
    }

    private async Task RefreshSeriesNavigationTargetsAsync()
    {
        var comic = Comic;
        var next = comic is null ? null : await _libraryService.GetNextComicInSeriesAsync(comic.Id);
        if (ReferenceEquals(Comic, comic))
        {
            NextSeriesComic = next;
        }
    }

    private async Task ShowEndOfComicOptionsAsync()
    {
        IsInfoPanelVisible = false;
        IsControlsVisible = true;
        await RefreshSeriesNavigationTargetsAsync();
        IsEndOfComicOptionsVisible = true;
    }
}
