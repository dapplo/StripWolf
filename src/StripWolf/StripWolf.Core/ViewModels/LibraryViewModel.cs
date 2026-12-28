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
using System.Threading;
using Avalonia.Platform.Storage;
using StripWolf.Core.Data;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Helping;
using StripWolf.Core.Services;
using StripWolf.Core.Resources;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// View model for the library page
/// </summary>
public partial class LibraryViewModel : ViewModelBase
{
    private readonly LibraryService _libraryService;
    private readonly ComicReaderService _comicReaderService;
    private readonly ImportQueueService _importQueueService;
    private readonly LocalImportService _localImportService;
    private readonly SettingsService _settingsService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly KomgaSyncService _komgaSyncService;
    private readonly IExternalLinkService _externalLinkService;
    private readonly IFileShareService _fileShareService;
    private readonly DatabaseService _databaseService;
    private readonly ICloudLibraryService _cloudLibraryService;
    private readonly SemaphoreSlim _scanSemaphore = new(1, 1);
    private CancellationTokenSource? _deleteCountdownLoopCancellation;
    private Task? _deleteCountdownLoopTask;
    private bool _hasLoadedComics;
    private bool _isApplyingSectionLayout;

    [ObservableProperty]
    private ObservableCollection<Comic> _newComics = [];

    [ObservableProperty]
    private ObservableCollection<Comic> _inProgressComics = [];

    [ObservableProperty]
    private ObservableCollection<Comic> _completedComics = [];

    [ObservableProperty]
    private ObservableCollection<Comic> _favoriteComics = [];

    [ObservableProperty]
    private ObservableCollection<ComicSeriesGroup> _seriesGroups = [];

    [ObservableProperty]
    private Comic? _selectedComic;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ObservableCollection<Comic> _searchResults = [];

    [ObservableProperty]
    private bool _isSearching;

    public SectionLayoutItemViewModel ContinueReadingSection { get; } = new(LibrarySectionKeys.ContinueReading);
    public SectionLayoutItemViewModel WantToReadSection { get; } = new(LibrarySectionKeys.WantToRead);
    public SectionLayoutItemViewModel SetAsideSection { get; } = new(LibrarySectionKeys.SetAside);
    public SectionLayoutItemViewModel NewComicsSection { get; } = new(LibrarySectionKeys.NewComics);
    public SectionLayoutItemViewModel FavoritesSection { get; } = new(LibrarySectionKeys.Favorites);
    public SectionLayoutItemViewModel SeriesSection { get; } = new(LibrarySectionKeys.Series);
    public SectionLayoutItemViewModel ReadSection { get; } = new(LibrarySectionKeys.Read);

    private const int DeleteUndoTimeoutSeconds = 5;

    /// <summary>
    /// Whether the app is running on desktop (not mobile)
    /// </summary>
    public bool IsDesktop => !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    /// <summary>
    /// Event raised when a comic should be opened in the reader
    /// </summary>
    public event EventHandler<int>? ComicOpenRequested;

    /// <summary>
    /// The user wants to see the whole import list (in the Activity tab)
    /// </summary>
    public event EventHandler? ShowImportsRequested;

    /// <summary>
    /// Event raised when a request is made to view a specific Komga series
    /// </summary>
    public event EventHandler<KomgaSeriesNavigationRequest>? ViewKomgaSeriesRequested;

    [ObservableProperty]
    private Comic? _selectedInfoComic;

    /// <summary>"Upload to server" in the comic information (any comic on the device, when a StripWolf Server takes uploads)</summary>
    public ServerUploadViewModel Upload { get; }

    /// <summary>"Read barcode" in the metadata editor</summary>
    public ComicBarcodeViewModel Barcode { get; }

    /// <summary>"Look up details" in the metadata editor</summary>
    public ComicLookupViewModel Lookup { get; }

    /// <summary>The comic information</summary>
    public ComicDetailsViewModel Details { get; }

    /// <summary>"Want to read" and "Set aside" in the comic information</summary>
    public ReadingMarksViewModel Marks { get; }

    private readonly ReadingMarkService _readingMarkService;

    /// <summary>What the reader still wants to read: the marked comics, and the next one of each marked series</summary>
    [ObservableProperty]
    private ObservableCollection<Comic> _wantToReadComics = [];

    /// <summary>The comics in progress whose series was set aside: they are not in "Continue reading"</summary>
    [ObservableProperty]
    private ObservableCollection<Comic> _setAsideComics = [];

    /// <summary>After saving the details of a comic whose file cannot be changed: that they stay in the app, and what puts them in a file</summary>
    [ObservableProperty]
    private string? _saveHint;

    private readonly ComicDetailsService _detailsService;

    private readonly ComicBarcodeService _barcodeService;
    private readonly ComicLookupService _lookupService;
    private readonly ComicTextService _textService;
    private readonly ServerHelperService? _serverHelper;

    partial void OnSelectedInfoComicChanged(Comic? value)
    {
        IsShareOpen = false;
        ShareMessage = null;
        SaveHint = null;
        _ = Upload.PrepareAsync(value);
        _ = Barcode.PrepareAsync(value);
        Lookup.Prepare(value);
        _ = Details.PrepareAsync(value);
        _ = Marks.PrepareAsync(value);
    }

    /// <summary>"Read barcode" while the metadata is edited: the found code goes into the GTIN field</summary>
    private void OnBarcodeFound(object? sender, string code)
    {
        if (IsEditingMetadata && EditingComicInfo is { } info)
        {
            info.GTIN = code;
            RefreshEditor(info);
        }
    }

    /// <summary>ComicInfo has no change notification: setting the same object again refreshes the fields of the metadata editor</summary>
    private void RefreshEditor(ComicInfo info)
    {
        EditingComicInfo = null;
        EditingComicInfo = info;
    }

    /// <summary>"Look up details" while the metadata is edited: the online catalogues fill the empty fields by the ISBN or UPC</summary>
    [RelayCommand]
    private async Task LookUpDetailsAsync()
    {
        if (SelectedInfoComic is { } comic && EditingComicInfo is { } info && await Lookup.LookUpAsync(comic, info) && ReferenceEquals(EditingComicInfo, info))
        {
            RefreshEditor(info);
        }
    }

    /// <summary>
    /// The share dialog of the comic information: the ways to share, store or upload the comic, and its pages on a server
    /// </summary>
    [ObservableProperty]
    private bool _isShareOpen;

    /// <summary>
    /// What the last share action did (saved, failed), shown in the share dialog
    /// </summary>
    [ObservableProperty]
    private string? _shareMessage;

    /// <summary>
    /// The operating system has a share sheet (Android, iOS)
    /// </summary>
    public bool CanShareToApps => _fileShareService.IsSupported;

    /// <summary>
    /// The desktop has a file manager to show the comic file in
    /// </summary>
    public bool CanShowInFolder => FileLocation.IsSupported;

    [ObservableProperty]
    private bool _isEditingMetadata;

    [ObservableProperty]
    private ComicInfo? _editingComicInfo;

    [RelayCommand]
    private async Task EditMetadataAsync()
    {
        if (SelectedInfoComic is null) return;
        
        SaveHint = null;
        IsEditingMetadata = true;
        EditingComicInfo = await _detailsService.GetInfoAsync(SelectedInfoComic);
    }

    [RelayCommand]
    private void CancelMetadataEdit()
    {
        IsEditingMetadata = false;
        EditingComicInfo = null;
    }

    [RelayCommand]
    private async Task SaveMetadataAsync()
    {
        if (SelectedInfoComic is null || EditingComicInfo is null) return;

        await ExecuteAsync(async () =>
        {
            if (!await _detailsService.SaveAsync(SelectedInfoComic, EditingComicInfo))
            {
                SaveHint = string.Format(Resources.Loc.Instance.DetailsKeptInApp, SelectedInfoComic.FormatDisplay, Resources.Loc.Instance.EditorEditComic);
            }
            IsEditingMetadata = false;
            EditingComicInfo = null;
            
            // Refresh the UI to show updated values
            OnPropertyChanged(nameof(SelectedInfoComic));
        });
    }

    public bool ShowContinueReadingSection => ContinueReadingSection.IsVisible && InProgressComics.Count > 0;
    public bool ShowWantToReadSection => WantToReadSection.IsVisible && WantToReadComics.Count > 0;
    public bool ShowSetAsideSection => SetAsideSection.IsVisible && SetAsideComics.Count > 0;
    public bool ShowNewComicsSection => NewComicsSection.IsVisible;
    public bool ShowFavoritesSection => FavoritesSection.IsVisible && FavoriteComics.Count > 0;
    public bool ShowSeriesSection => SeriesSection.IsVisible && SeriesGroups.Count > 0;
    public bool ShowReadSection => ReadSection.IsVisible && CompletedComics.Count > 0;
    public ObservableCollection<PendingImport> PendingImports => _importQueueService.PendingImports;

    public LibraryViewModel(
        LibraryService libraryService, 
        ComicReaderService comicReaderService, 
        ImportQueueService importQueueService, 
        SettingsService settingsService,
        KomgaApiServiceFactory komgaApiServiceFactory,
        KomgaSyncService komgaSyncService,
        IExternalLinkService externalLinkService,
        DatabaseService databaseService,
        ICloudLibraryService cloudLibraryService,
        LocalImportService localImportService,
        ServerUploadViewModel upload,
        IFileShareService fileShareService,
        ComicBarcodeViewModel barcode,
        ComicBarcodeService barcodeService,
        ComicLookupViewModel lookup,
        ComicLookupService lookupService,
        ComicTextService textService,
        ComicDetailsViewModel details,
        ComicDetailsService detailsService,
        ReadingMarkService readingMarkService,
        ReadingMarksViewModel marks,
        ServerHelperService? serverHelper = null)
    {
        _serverHelper = serverHelper;
        Details = details;
        Marks = marks;
        _readingMarkService = readingMarkService;
        _detailsService = detailsService;
        _barcodeService = barcodeService;
        _lookupService = lookupService;
        _textService = textService;
        Lookup = lookup;
        Upload = upload;
        Barcode = barcode;
        Barcode.Found += OnBarcodeFound;
        _fileShareService = fileShareService;
        _libraryService = libraryService;
        _comicReaderService = comicReaderService;
        _importQueueService = importQueueService;
        _settingsService = settingsService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _komgaSyncService = komgaSyncService;
        _externalLinkService = externalLinkService;
        _databaseService = databaseService;
        _cloudLibraryService = cloudLibraryService;
        _localImportService = localImportService;
        Title = Loc.Instance.Library;

        _localImportService.ComicImported += OnComicImported;
        PendingImports.CollectionChanged += (_, e) =>
        {
            foreach (var item in e.NewItems?.OfType<PendingImport>() ?? [])
            {
                item.PropertyChanged += OnPendingImportPropertyChanged;
            }
            foreach (var item in e.OldItems?.OfType<PendingImport>() ?? [])
            {
                item.PropertyChanged -= OnPendingImportPropertyChanged;
            }
            OnImportQueueChanged();
        };

        RegisterSectionLayoutState(ContinueReadingSection);
        RegisterSectionLayoutState(WantToReadSection);
        RegisterSectionLayoutState(SetAsideSection);
        RegisterSectionLayoutState(NewComicsSection);
        RegisterSectionLayoutState(FavoritesSection);
        RegisterSectionLayoutState(SeriesSection);
        RegisterSectionLayoutState(ReadSection);

        var initialSettings = _settingsService.LoadSettings();
        ApplySectionLayout(initialSettings);
        var appliedLayoutKey = SectionLayoutSettings.GetLayoutKey(initialSettings.LibrarySections);
        var appliedLanguageKey = initialSettings.GetLanguageKey();
        _settingsService.SettingsChanged += (_, settings) =>
        {
            Dispatcher.UIThread.Post(() => 
            {
                // Settings are saved for many unrelated reasons (switching tabs, opening a comic...). RefreshLocalization
                // raises PropertyChanged for every comic in every section, only do that when the language changed.
                var layoutKey = SectionLayoutSettings.GetLayoutKey(settings.LibrarySections);
                if (layoutKey != appliedLayoutKey)
                {
                    appliedLayoutKey = layoutKey;
                    ApplySectionLayout(settings);
                }

                var languageKey = settings.GetLanguageKey();
                if (languageKey != appliedLanguageKey)
                {
                    appliedLanguageKey = languageKey;
                    RefreshLocalization();
                }
            });
        };
        
        // Refresh when library changes. LibraryChanged is also raised from background threads (EPUB conversion,
        // folder scans), the refresh touches observable collections and must run on the UI thread.
        // Not before the library was shown once: started with a comic ("Open with"), loading the whole library would
        // compete with its first page.
        _libraryService.LibraryChanged += RefreshWhenShown;
        _readingMarkService.MarksChanged += RefreshWhenShown;

        void RefreshWhenShown(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (_isLoadRequested)
            {
                _ = RefreshAsync();
            }
        });
    }

    private void RefreshLocalization()
    {
        Title = Loc.Instance.Library;
        OnPropertyChanged(nameof(Title));
        
        foreach (var comic in GetComicCollections().SelectMany(c => c))
        {
            comic.RefreshLocalization();
        }

        foreach (var group in SeriesGroups)
        {
            group.RefreshLocalization();
            foreach (var comic in group.Comics)
            {
                comic.RefreshLocalization();
            }
        }

        RefreshSectionVisibilityState();
        
        // Refresh properties bound to Loc.Instance
        OnPropertyChanged(nameof(Loc.Instance.Library));
        OnPropertyChanged(nameof(Loc.Instance.SearchPlaceholder));
        OnPropertyChanged(nameof(Loc.Instance.SectionContinueReading));
        OnPropertyChanged(nameof(Loc.Instance.SectionNewComics));
        OnPropertyChanged(nameof(Loc.Instance.SectionFavorites));
        OnPropertyChanged(nameof(Loc.Instance.SectionSeries));
        OnPropertyChanged(nameof(Loc.Instance.SectionRead));
    }

    public Task EnsureComicsLoadedAsync()
    {
        return _hasLoadedComics ? Task.CompletedTask : LoadComicsAsync();
    }

    [RelayCommand]
    private void ShowComicInfo(Comic comic)
    {
        SelectedInfoComic = comic;
    }

    [RelayCommand]
    private void CloseComicInfo()
    {
        SelectedInfoComic = null;
    }

    [RelayCommand]
    private void OpenShare()
    {
        ShareMessage = null;
        IsShareOpen = SelectedInfoComic is not null;
    }

    [RelayCommand]
    private void CloseShare()
    {
        IsShareOpen = false;
    }

    /// <summary>
    /// "Share…": the share sheet of Android or iOS
    /// </summary>
    [RelayCommand]
    private async Task ShareToAppsAsync()
    {
        if (SelectedInfoComic is not { } comic || !File.Exists(comic.FilePath))
        {
            ShareMessage = Loc.Instance.ShareFileMissing;
            return;
        }

        try
        {
            ShareMessage = null;
            await _fileShareService.ShareFileAsync(comic.FilePath, ComicMediaTypes.For(comic.Format, comic.FilePath), comic.Title);
        }
        catch (Exception ex)
        {
            Logger.Error($"LibraryViewModel: could not share {comic.FilePath}", ex);
            ShareMessage = Loc.Instance.ShareFailed;
        }
    }

    /// <summary>
    /// "Show in folder" on the desktops
    /// </summary>
    [RelayCommand]
    private async Task ShowInFolderAsync()
    {
        if (SelectedInfoComic is not { } comic)
        {
            return;
        }

        try
        {
            ShareMessage = await FileLocation.ShowInFolderAsync(comic.FilePath) ? null : Loc.Instance.ShareFileMissing;
        }
        catch (Exception ex)
        {
            Logger.Error($"LibraryViewModel: could not show {comic.FilePath} in its folder", ex);
            ShareMessage = Loc.Instance.EditorShowInFolderFailed;
        }
    }

    /// <summary>
    /// "Save a copy…": copies the comic file to the stream of the file the user picked
    /// </summary>
    public async Task SaveCopyAsync(Comic comic, Func<Task<Stream>> openTarget, string targetName)
    {
        try
        {
            await using (var source = File.OpenRead(comic.FilePath))
            await using (var target = await openTarget())
            {
                await source.CopyToAsync(target);
            }
            ShareMessage = string.Format(Loc.Instance.ShareSaved, targetName);
        }
        catch (Exception ex)
        {
            Logger.Error($"LibraryViewModel: could not save a copy of {comic.FilePath}", ex);
            ShareMessage = Loc.Instance.ShareSaveFailed;
        }
    }

    /// <summary>
    /// The page of the book in the server's browser UI, null when it didn't come from a server
    /// </summary>
    public string? GetBookUrl(Comic comic)
    {
        var baseUrl = GetServerBaseUrl(comic.ServerId);
        return string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(comic.RemoteBookId)
            ? null
            : $"{baseUrl.TrimEnd('/')}/book/{comic.RemoteBookId}";
    }

    [RelayCommand]
    private void ViewSeriesOnKomga(Comic comic)
    {
        if (!string.IsNullOrEmpty(comic.RemoteSeriesId))
        {
            ViewKomgaSeriesRequested?.Invoke(this, new KomgaSeriesNavigationRequest
            {
                SeriesId = comic.RemoteSeriesId,
                ServerId = comic.ServerId
            });
            SelectedInfoComic = null;
        }
    }

    [RelayCommand]
    private void OpenBookOnline(Comic comic)
    {
        if (GetBookUrl(comic) is { } url)
        {
            _externalLinkService.OpenUrl(url);
        }
    }

    [RelayCommand]
    private void OpenSeriesOnline(Comic comic)
    {
        var baseUrl = GetServerBaseUrl(comic.ServerId);
        if (!string.IsNullOrEmpty(baseUrl) && !string.IsNullOrEmpty(comic.RemoteSeriesId))
        {
            var url = $"{baseUrl.TrimEnd('/')}/series/{comic.RemoteSeriesId}";
            _externalLinkService.OpenUrl(url);
        }
    }

    private string? GetServerBaseUrl(int? serverId)
    {
        if (!serverId.HasValue) return null;
        var settings = _settingsService.LoadSettings();
        var server = settings.Servers.FirstOrDefault(s => s.Id == serverId.Value);
        return server?.BaseUrl;
    }

    partial void OnSearchTextChanged(string value)
    {
        // Trigger search when text changes
        _ = SearchAsync();
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            IsSearching = false;
            SearchResults = new ObservableCollection<Comic>();
            return;
        }

        IsSearching = true;
        try
        {
            var results = await _libraryService.SearchComicsAsync(SearchText);
            ApplyPendingDeletionState(results);
            SearchResults = new ObservableCollection<Comic>(results);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Search failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        IsSearching = false;
        SearchResults.Clear();
    }

    [ObservableProperty]
    private bool _showDeleteConfirmation;

    [ObservableProperty]
    private string _deleteConfirmationPath = string.Empty;

    [ObservableProperty]
    private Comic? _comicPendingDeletion;

    private static readonly TimeSpan BackgroundMaintenanceInterval = TimeSpan.FromMinutes(5);
    private DateTime _lastBackgroundMaintenance = DateTime.MinValue;

    /// <summary>
    /// The library is (or was) shown, from then on it follows the changes
    /// </summary>
    private bool _isLoadRequested;

    [RelayCommand]
    private async Task LoadComicsAsync()
    {
        _isLoadRequested = true;
        await ExecuteAsync(async () =>
        {
            // Ensure Komga API is configured if possible
            var settings = _settingsService.LoadSettings();
            var browsingServer = settings.Servers.FirstOrDefault(s => s.Id == settings.ActiveServerId);
            var browsingKomgaApiService = browsingServer is not null
                ? _komgaApiServiceFactory.GetForServer(browsingServer)
                : null;

            var favorites = await _libraryService.GetFavoriteComicsAsync();
            FavoriteComics = ApplyComics(FavoriteComics, favorites);
             
            var newComicsData = await _libraryService.GetNewComicsAsync();
            NewComics = ApplyComics(NewComics, newComicsData);

            var marks = await _readingMarkService.GetStateAsync();
            var inProgress = (await _libraryService.GetInProgressComicsAsync()).ToLookup(comic => marks.IsSetAside(marks.SeriesOf(comic)));
            InProgressComics = ApplyComics(InProgressComics, inProgress[false].ToList());
            SetAsideComics = ApplyComics(SetAsideComics, inProgress[true].ToList());
            WantToReadComics = ApplyComics(WantToReadComics, marks.WantToRead().ToList());

            var completed = await _libraryService.GetCompletedComicsAsync();
            CompletedComics = ApplyComics(CompletedComics, completed);

            RefreshSeriesGroups();
            RefreshSectionVisibilityState();

            _hasLoadedComics = true;

            // The maintenance below (missing file cleanup, a Komga request per Komga comic, scanning bookmarked
            // folders) used to run on *every* refresh. Refreshes are triggered by LibraryChanged, which is raised
            // by imports, the scan itself and Komga sync updates, so this caused a continuous stream of disk and
            // network work (and could feed itself). Now it runs at most once per interval.
            var now = DateTime.UtcNow;
            if (now - _lastBackgroundMaintenance < BackgroundMaintenanceInterval)
            {
                return;
            }
            _lastBackgroundMaintenance = now;

            // Defer cleanup to background after initial load is done
            _ = Task.Run(async () => 
            {
                try { await _libraryService.CleanupMissingFilesAsync(); } catch { }
            });

            // Trigger Komga sync in background
            if (browsingKomgaApiService is not null)
            {
                _ = _komgaSyncService.SyncAllComicsAsync();
            }

            // Continue an import which was interrupted (app closed or killed), then add the new files of the
            // bookmarked cloud folders to the import list
            _ = Task.Run(async () =>
            {
                // Files from the Android file picker are opened again with the storage provider of the TopLevel
                for (int i = 0; i < 50 && App.TopLevel is null; i++)
                {
                    await Task.Delay(100);
                }

                try
                {
                    await _localImportService.ResumeAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[LibraryViewModel] Failed to resume the imports: {ex.Message}");
                }

                try
                {
                    if (App.TopLevel?.StorageProvider is { } storageProvider)
                    {
                        await ScanBookmarkedFoldersAsync(storageProvider);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[LibraryViewModel] Failed to auto-scan bookmarked cloud folders: {ex.Message}");
                }

                // the barcodes of local comics not searched yet (imported before this version, or while the app was closed)
                _barcodeService.StartBackgroundSearch();
                _lookupService.StartBackgroundLookup();
                var textRecognition = _textService.ApplySettingAsync();
                _serverHelper?.Start(textRecognition);
                await textRecognition;
            });
        });
    }

    private ObservableCollection<Comic> ApplyComics(ObservableCollection<Comic> targetCollection, List<Comic> comics)
    {
        ApplyPendingDeletionState(comics);

        if (!_hasLoadedComics && _deleteCancellationTokens.Count == 0)
        {
            return new ObservableCollection<Comic>(comics);
        }

        MergeComics(targetCollection, comics);
        return targetCollection;
    }

    private void ApplyPendingDeletionState(IEnumerable<Comic> comics)
    {
        foreach (var comic in comics)
        {
            if (_deleteCancellationTokens.TryGetValue(comic.Id, out var entry))
            {
                comic.IsDeleting = true;
                comic.DeletionSecondsRemaining = entry.Comic.DeletionSecondsRemaining;
            }
        }
    }

    private void MergeComics(ObservableCollection<Comic> currentList, List<Comic> newList)
    {
        // This runs on the UI thread for every collection on every refresh: lookups by id go through a set/dictionary,
        // the former All/FirstOrDefault per item made it quadratic in the size of the library.
        var newIds = new HashSet<int>(newList.Count);
        foreach (var newItem in newList)
        {
            newIds.Add(newItem.Id);
        }

        // Remove items no longer in the list (unless they are being deleted)
        for (int index = currentList.Count - 1; index >= 0; index--)
        {
            var item = currentList[index];
            if (!item.IsDeleting && !newIds.Contains(item.Id))
            {
                currentList.RemoveAt(index);
            }
        }

        var currentById = new Dictionary<int, Comic>(currentList.Count);
        foreach (var item in currentList)
        {
            currentById.TryAdd(item.Id, item);
        }

        // Add or update items
        for (int i = 0; i < newList.Count; i++)
        {
            var newItem = newList[i];
            currentById.TryGetValue(newItem.Id, out var existing);

            if (existing == null)
            {
                // New item, check if it's already in the global deleting dictionary
                if (_deleteCancellationTokens.TryGetValue(newItem.Id, out var entry))
                {
                    newItem.IsDeleting = true;
                    newItem.DeletionSecondsRemaining = entry.Comic.DeletionSecondsRemaining;
                }
                currentList.Insert(i, newItem);
                currentById[newItem.Id] = newItem;
            }
            else
            {
                // Update properties of existing item but preserve deletion state
                if (!existing.IsDeleting)
                {
                    existing.Title = newItem.Title;
                    existing.SeriesName = newItem.SeriesName;
                    existing.Number = newItem.Number;
                    existing.Authors = newItem.Authors;
                    existing.Summary = newItem.Summary;
                    existing.Publisher = newItem.Publisher;
                    existing.ReleaseDate = newItem.ReleaseDate;
                    existing.CoverPath = newItem.CoverPath;
                    existing.FilePath = newItem.FilePath;
                    existing.Format = newItem.Format;
                    existing.FileSize = newItem.FileSize;
                    existing.PageCount = newItem.PageCount;
                    existing.CurrentPage = newItem.CurrentPage;
                    existing.IsCompleted = newItem.IsCompleted;
                    existing.IsFavorite = newItem.IsFavorite;
                    existing.LastReadDate = newItem.LastReadDate;
                    existing.ReadProgressLastModified = newItem.ReadProgressLastModified;
                    existing.SyncState = newItem.SyncState;
                    existing.AddedDate = newItem.AddedDate;
                    existing.Source = newItem.Source;
                    existing.RemoteBookId = newItem.RemoteBookId;
                    existing.RemoteSeriesId = newItem.RemoteSeriesId;
                    existing.ServerId = newItem.ServerId;
                    existing.RemoteFileHash = newItem.RemoteFileHash;
                    existing.RemoteFileReplaced = newItem.RemoteFileReplaced;
                }
                
                // Move to correct position if needed (usually it already is, then no IndexOf is needed)
                if (i >= currentList.Count || !ReferenceEquals(currentList[i], existing))
                {
                    int currentIndex = currentList.IndexOf(existing);
                    if (currentIndex != i)
                    {
                        currentList.Move(currentIndex, i);
                    }
                }
            }
        }
    }

    private void RefreshSeriesGroups()
    {
        var expansionStates = SeriesGroups.ToDictionary(
            group => NormalizeSeriesName(group.Name),
            group => group.IsExpanded,
            StringComparer.OrdinalIgnoreCase);

        var groups = NewComics
            .Concat(InProgressComics)
            .Concat(SetAsideComics)
            .Concat(CompletedComics)
            .GroupBy(comic => comic.Id)
            .Select(group => group.First())
            .Where(comic => !string.IsNullOrWhiteSpace(comic.SeriesName))
            .GroupBy(comic => NormalizeSeriesName(comic.SeriesName!), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var orderedComics = ComicSeriesOrder.Order(group).ToList();

                return new ComicSeriesGroup
                {
                    Name = orderedComics.First().SeriesName ?? group.Key,
                    Comics = new ObservableCollection<Comic>(orderedComics),
                    RepresentativeComic = orderedComics.First(),
                    IsExpanded = expansionStates.TryGetValue(group.Key, out var isExpanded) && isExpanded
                };
            })
            .Where(group => group.ComicCount > 1)
            .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // Merge series groups in-place to preserve their visual container state (prevent cover/expander twitching)
        var targetNames = new HashSet<string>(groups.Select(g => NormalizeSeriesName(g.Name)), StringComparer.OrdinalIgnoreCase);
        var toRemove = SeriesGroups.Where(existing => !targetNames.Contains(NormalizeSeriesName(existing.Name))).ToList();
        foreach (var group in toRemove)
        {
            SeriesGroups.Remove(group);
        }

        var existingByName = new Dictionary<string, ComicSeriesGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in SeriesGroups)
        {
            existingByName.TryAdd(NormalizeSeriesName(group.Name), group);
        }

        for (int i = 0; i < groups.Count; i++)
        {
            var targetGroup = groups[i];
            var targetNameNormalized = NormalizeSeriesName(targetGroup.Name);
            existingByName.TryGetValue(targetNameNormalized, out var existing);

            if (existing == null)
            {
                SeriesGroups.Insert(i, targetGroup);
            }
            else
            {
                // Update representative comic
                existing.RepresentativeComic = targetGroup.RepresentativeComic;

                // Merge the comics collection inside the group in-place to avoid recreating items
                MergeComics(existing.Comics, targetGroup.Comics.ToList());

                // Move existing group to its sorted position if necessary
                int currentIndex = SeriesGroups.IndexOf(existing);
                if (currentIndex != i)
                {
                    SeriesGroups.Move(currentIndex, i);
                }
            }
        }

        RefreshSectionVisibilityState();
    }

    private void RegisterSectionLayoutState(SectionLayoutItemViewModel section)
    {
        section.PropertyChanged += OnSectionLayoutChanged;
    }

    private void OnSectionLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SectionLayoutItemViewModel.Label))
        {
            return;
        }

        RefreshSectionVisibilityState();

        if (_isApplyingSectionLayout ||
            sender is not SectionLayoutItemViewModel ||
            e.PropertyName != nameof(SectionLayoutItemViewModel.IsExpanded))
        {
            return;
        }

        _ = PersistSectionLayoutAsync();
    }

    private Task PersistSectionLayoutAsync()
    {
        return _settingsService.UpdateSettingsAsync(settings =>
        {
            settings.LibrarySections = SectionLayoutSettings.MergeWithDefaults(
                GetSectionLayoutStates().Select(section => section.ToSettings()),
                SectionLayoutSettings.CreateDefaultLibrarySections());
        });
    }

    private void ApplySectionLayout(AppSettings settings)
    {
        _isApplyingSectionLayout = true;
        try
        {
            ApplyPreference(settings.LibrarySections, ContinueReadingSection);
            ApplyPreference(settings.LibrarySections, WantToReadSection);
            ApplyPreference(settings.LibrarySections, SetAsideSection);
            ApplyPreference(settings.LibrarySections, NewComicsSection);
            ApplyPreference(settings.LibrarySections, FavoritesSection);
            ApplyPreference(settings.LibrarySections, SeriesSection);
            ApplyPreference(settings.LibrarySections, ReadSection);
            RefreshSectionVisibilityState();
        }
        finally
        {
            _isApplyingSectionLayout = false;
        }
    }

    private IEnumerable<SectionLayoutItemViewModel> GetSectionLayoutStates()
    {
        yield return ContinueReadingSection;
        yield return WantToReadSection;
        yield return SetAsideSection;
        yield return NewComicsSection;
        yield return FavoritesSection;
        yield return SeriesSection;
        yield return ReadSection;
    }

    private static void ApplyPreference(
        IEnumerable<SectionLayoutSettings> preferences,
        SectionLayoutItemViewModel section)
    {
        var preference = preferences.FirstOrDefault(item => string.Equals(item.Key, section.Key, StringComparison.OrdinalIgnoreCase));
        if (preference is null)
        {
            return;
        }

        section.Apply(preference);
    }

    private void RefreshSectionVisibilityState()
    {
        OnPropertyChanged(nameof(ShowContinueReadingSection));
        OnPropertyChanged(nameof(ShowWantToReadSection));
        OnPropertyChanged(nameof(ShowSetAsideSection));
        OnPropertyChanged(nameof(ShowNewComicsSection));
        OnPropertyChanged(nameof(ShowFavoritesSection));
        OnPropertyChanged(nameof(ShowSeriesSection));
        OnPropertyChanged(nameof(ShowReadSection));
    }

    private static string NormalizeSeriesName(string seriesName)
    {
        return string.Join(' ', seriesName
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    private IEnumerable<ObservableCollection<Comic>> GetComicCollections()
    {
        yield return NewComics;
        yield return InProgressComics;
        yield return WantToReadComics;
        yield return SetAsideComics;
        yield return CompletedComics;
        yield return FavoriteComics;
        yield return SearchResults;
    }

    private void UpdateTrackedComics(int comicId, Action<Comic> update)
    {
        foreach (var comic in GetComicCollections().SelectMany(collection => collection.Where(item => item.Id == comicId)))
        {
            update(comic);
        }
    }

    private static bool ContainsComic(ObservableCollection<Comic> collection, int comicId)
    {
        return collection.Any(comic => comic.Id == comicId);
    }

    private static void RemoveComic(ObservableCollection<Comic> collection, int comicId)
    {
        var existing = collection.FirstOrDefault(comic => comic.Id == comicId);
        if (existing is not null)
        {
            collection.Remove(existing);
        }
    }

    private bool _refreshRequested;
    private bool _refreshRunning;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        // Coalesce refresh requests: when a refresh is already running, remember that another one is needed
        // instead of starting a parallel one (which ExecuteAsync silently dropped, leaving a stale list).
        _refreshRequested = true;
        if (_refreshRunning)
        {
            return;
        }

        _refreshRunning = true;
        IsRefreshing = true;
        try
        {
            while (_refreshRequested)
            {
                _refreshRequested = false;
                await LoadComicsAsync();
            }
        }
        finally
        {
            _refreshRunning = false;
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private void OpenComicsDirectory()
    {
        try
        {
            var path = _libraryService.ComicsDirectory;
            if (OperatingSystem.IsWindows())
            {
                Process.Start("explorer.exe", path);
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", path);
            }
            else if (OperatingSystem.IsLinux())
            {
                Process.Start("xdg-open", path);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"{Resources.Loc.Instance.FailedToOpenDirectory}: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportFileAsync(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return;
        }

        await ImportFilesCoreAsync([filePath], null);
    }

    [RelayCommand]
    private async Task ImportFilesAsync(IList<string>? filePaths)
    {
        if (filePaths is null || filePaths.Count == 0)
        {
            return;
        }

        await ImportFilesCoreAsync(filePaths, null);
    }

    [RelayCommand]
    private async Task ImportDirectoryAsync(string? directoryPath)
    {
        await ImportDirectoryWithOptionsAsync(directoryPath, null, suppressAutomaticDirectoryFallback: false);
    }

    public async Task ImportDirectoryWithOptionsAsync(
        string? directoryPath,
        string? seriesNameFallback,
        bool suppressAutomaticDirectoryFallback)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        var filePaths = _libraryService.GetSupportedComicFilesInDirectory(directoryPath);
        if (filePaths.Count == 0)
        {
            ErrorMessage = Resources.Loc.Instance.NoSupportedFilesFound;
            return;
        }

        await ImportFilesCoreAsync(filePaths, directoryPath, seriesNameFallback, suppressAutomaticDirectoryFallback);
    }

    public async Task ImportCloudFolderWithOptionsAsync(BookmarkedFolder folder, string? seriesNameFallback)
    {
        if (folder is null)
        {
            return;
        }

        ErrorMessage = null;

        var files = new List<ComicStorageFile>();
        try
        {
            await foreach (var file in _cloudLibraryService.EnumerateComicFilesWithRelativePathAsync(folder.Folder))
            {
                files.Add(file);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = string.Format(Resources.Loc.Instance.FailedToReadFolder, ex.Message);
            return;
        }

        if (files.Count == 0)
        {
            ErrorMessage = Resources.Loc.Instance.NoSupportedFilesFound;
            return;
        }

        var fallback = string.IsNullOrEmpty(seriesNameFallback)
            ? LibraryService.GetSuggestedSeriesNameFromDirectoryName(folder.Folder.Name)
            : seriesNameFallback;

        // Files which are in the import list already (e.g. the same folder imported twice) aren't added again
        var newFiles = new List<ComicStorageFile>();
        foreach (var file in files)
        {
            if (string.IsNullOrEmpty(folder.Bookmark) || !await _localImportService.ContainsFolderFileAsync(folder.Bookmark, file.RelativePath))
            {
                newFiles.Add(file);
            }
        }

        await _localImportService.EnqueueFolderFilesAsync(folder.Bookmark, newFiles, fallback);
    }

    /// <summary>
    /// Adds the new files of the bookmarked folders to the import list
    /// </summary>
    public async Task ScanBookmarkedFoldersAsync(IStorageProvider storageProvider)
    {
        if (!await _scanSemaphore.WaitAsync(0))
        {
            return;
        }

        try
        {
            var bookmarkedFolders = await _cloudLibraryService.GetBookmarkedFoldersAsync(storageProvider);
            foreach (var (bookmark, folder) in bookmarkedFolders)
            {
                try
                {
                    // Source files which were imported before are skipped, even if the comic is no longer in the
                    // library: previously a comic the user deleted was copied and imported again by the next scan.
                    // Like before, a changed source file (same path, other size/date) is not imported again.
                    var importedFiles = await _databaseService.GetImportedBookmarkedFilesAsync(CloudLibraryService.GetBookmarkKey(bookmark));

                    var newFiles = new List<ComicStorageFile>();
                    await foreach (var file in _cloudLibraryService.EnumerateComicFilesWithRelativePathAsync(folder))
                    {
                        // Files in the import list (waiting, or failed and waiting for a retry by the user) are not
                        // added a second time
                        if (!importedFiles.Contains(file.RelativePath) &&
                            !await _localImportService.ContainsFolderFileAsync(bookmark, file.RelativePath))
                        {
                            newFiles.Add(file);
                        }
                    }

                    await _localImportService.EnqueueFolderFilesAsync(bookmark, newFiles,
                        LibraryService.GetSuggestedSeriesNameFromDirectoryName(folder.Name));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[LibraryViewModel] Error scanning bookmarked folder '{folder.Name}': {ex.Message}");
                }
            }
        }
        finally
        {
            _scanSemaphore.Release();
        }
    }

    private async Task ImportFilesCoreAsync(
        IList<string> filePaths,
        string? importRootDirectory,
        string? seriesNameFallbackOverride = null,
        bool suppressAutomaticDirectoryFallback = false)
    {
        ErrorMessage = null;
        await _localImportService.EnqueueLocalFilesAsync(filePaths, importRootDirectory, seriesNameFallbackOverride, suppressAutomaticDirectoryFallback);
    }

    /// <summary>
    /// Files from the system file picker without a local path (Android): copied and imported by the import queue
    /// </summary>
    public async Task ImportStorageFilesAsync(IReadOnlyList<IStorageFile> files)
    {
        ErrorMessage = null;
        await _localImportService.EnqueueStorageFilesAsync(files);
    }

    private void OnComicImported(object? sender, Comic comic)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!NewComics.Any(c => c.Id == comic.Id))
            {
                NewComics.Insert(0, comic);
            }

            RefreshSeriesGroups();
        });
    }

    private void OnImportQueueChanged()
    {
        var (total, completed, failed) = _localImportService.GetCounts();
        ImportTotalCount = total;
        ImportCompletedCount = completed;
        ImportFailedCount = failed;
    }

    /// <summary>
    /// All files in the import list (waiting, imported and failed)
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportSummaryText), nameof(HasImports), nameof(ImportProgress), nameof(IsImportRunning), nameof(HasFinishedImports))]
    private int _importTotalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportSummaryText), nameof(ImportProgress), nameof(IsImportRunning), nameof(HasFinishedImports))]
    private int _importCompletedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportSummaryText), nameof(ImportProgress), nameof(IsImportRunning), nameof(HasFailedImports), nameof(HasFinishedImports))]
    private int _importFailedCount;

    public bool HasImports => ImportTotalCount > 0;
    public bool HasFailedImports => ImportFailedCount > 0;
    public bool HasFinishedImports => ImportCompletedCount + ImportFailedCount > 0;
    public bool IsImportRunning => ImportCompletedCount + ImportFailedCount < ImportTotalCount;
    public double ImportProgress => ImportTotalCount == 0 ? 0 : (double)(ImportCompletedCount + ImportFailedCount) / ImportTotalCount;

    /// <summary>
    /// "12 of 175 imported · 2 failed"
    /// </summary>
    public string ImportSummaryText
    {
        get
        {
            var text = string.Format(Resources.Loc.Instance.ImportSummary, ImportCompletedCount, ImportTotalCount);
            return ImportFailedCount > 0
                ? $"{text} · {string.Format(Resources.Loc.Instance.ImportSummaryFailed, ImportFailedCount)}"
                : text;
        }
    }

    [RelayCommand]
    private Task RetryFailedImportsAsync() => _localImportService.RetryFailedAsync();

    [RelayCommand]
    private Task RetryImportAsync(PendingImport? pending) => pending is null ? Task.CompletedTask : _localImportService.RetryAsync(pending);

    [RelayCommand]
    private Task ClearFinishedImportsAsync() => _localImportService.ClearFinishedAsync();

    [RelayCommand]
    private void ShowImports() => ShowImportsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenComic(Comic? comic)
    {
        if (comic is null || !comic.CanOpen)
        {
            return;
        }

        SelectedComic = comic;
        // Raise event to request opening the reader
        ComicOpenRequested?.Invoke(this, comic.Id);
    }

    [RelayCommand]
    private async Task ConvertComicNowAsync(Comic? comic)
    {
        if (comic is null || !comic.CanConvertNow)
        {
            return;
        }

        var pending = new PendingImport
        {
            FilePath = comic.FilePath,
            FileName = comic.Title,
            Status = Resources.Loc.Instance.WaitingToConvertEpub
        };

        try
        {
            comic.IsConverting = true;
            ErrorMessage = null;
            await _importQueueService.EnqueueAsync(pending);

            pending.IsProcessing = true;
            pending.Status = Resources.Loc.Instance.ConvertingEpub;
            var progress = UiProgressThrottle.Create(value =>
            {
                pending.Progress = value;
                pending.Status = string.Format(Resources.Loc.Instance.ConvertingEpubProgress, value);
            });

            await _libraryService.ConvertPendingEpubAsync(comic, progress);
            pending.IsProcessing = false;
            pending.IsCompleted = true;
            pending.Progress = 1.0;
            pending.Status = Resources.Loc.Instance.Completed;
            ScheduleCompletedImportRemoval(pending);
        }
        catch (Exception ex)
        {
            pending.IsProcessing = false;
            pending.IsFailed = true;
            pending.Status = Resources.Loc.Instance.Failed;
            pending.ErrorMessage = ex.Message;
            ErrorMessage = string.Format(Resources.Loc.Instance.ConvertFailedForComic, comic.Title, ex.Message);
        }
        finally
        {
            comic.IsConverting = false;
        }
    }

    /// <summary>
    /// Replaces the local copy of a comic whose file was replaced on the Komga server with the new version
    /// </summary>
    [RelayCommand]
    private async Task UpdateFromKomgaAsync(Comic? comic)
    {
        if (comic is null || !comic.CanUpdateFromServer)
        {
            return;
        }

        try
        {
            comic.IsUpdatingFromServer = true;
            ErrorMessage = null;
            await _libraryService.UpdateKomgaComicAsync(comic);
        }
        catch (Exception ex)
        {
            Logger.Error($"Updating '{comic.Title}' from Komga failed", ex);
            ErrorMessage = string.Format(Resources.Loc.Instance.UpdateFromKomgaFailed, comic.Title, ex.Message);
        }
        finally
        {
            comic.IsUpdatingFromServer = false;
        }
    }

    private readonly Dictionary<int, PendingComicDeletion> _deleteCancellationTokens = new();

    [RelayCommand]
    private async Task DeleteSeriesAsync(ComicSeriesGroup? seriesGroup)
    {
        if (seriesGroup is null)
        {
            return;
        }

        if (seriesGroup.HasDeletingComics)
        {
            foreach (var comic in seriesGroup.Comics.Where(static comic => comic.IsDeleting).ToList())
            {
                UndoComicDelete(comic);
            }

            return;
        }

        foreach (var comic in seriesGroup.Comics.Where(static comic => !comic.IsDeleting).ToList())
        {
            StartDeletionProcess(comic, ShouldDeleteComicFile(comic));
        }
    }

    [RelayCommand]
    private async Task DeleteComicAsync(Comic? comic)
    {
        if (comic is null || comic.IsDeleting)
        {
            return;
        }

        if (!ShouldDeleteComicFile(comic) && _settingsService.LoadSettings().SkipExternalDeleteConfirmation)
        {
            StartDeletionProcess(comic, false);
            return;
        }

        if (!ShouldDeleteComicFile(comic))
        {
            ComicPendingDeletion = comic;
            DeleteConfirmationPath = comic.FilePath;
            ShowDeleteConfirmation = true;
            return;
        }

        StartDeletionProcess(comic, true); // Internal files are always deleted physically
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (ComicPendingDeletion != null)
        {
            var comic = ComicPendingDeletion;
            ShowDeleteConfirmation = false;
            ComicPendingDeletion = null;
            StartDeletionProcess(comic, true); // Permanent delete
        }
    }

    [RelayCommand]
    private async Task RemoveFromLibraryAsync()
    {
        if (ComicPendingDeletion != null)
        {
            var comic = ComicPendingDeletion;
            ShowDeleteConfirmation = false;
            ComicPendingDeletion = null;
            StartDeletionProcess(comic, false); // Only remove from library
        }
    }

    [RelayCommand]
    private void CancelDelete()
    {
        ShowDeleteConfirmation = false;
        ComicPendingDeletion = null;
    }

    private void StartDeletionProcess(Comic comic, bool deleteFile)
    {
        // Mark as deleting in UI
        comic.IsDeleting = true;
        comic.DeletionSecondsRemaining = DeleteUndoTimeoutSeconds;

        _deleteCancellationTokens[comic.Id] = new PendingComicDeletion(comic, deleteFile, DateTime.UtcNow.AddSeconds(DeleteUndoTimeoutSeconds));
        EnsureDeleteCountdownTimer();
    }

    private void EnsureDeleteCountdownTimer()
    {
        if (_deleteCancellationTokens.Count > 0)
        {
            if (_deleteCountdownLoopTask is null || _deleteCountdownLoopTask.IsCompleted)
            {
                _deleteCountdownLoopCancellation?.Dispose();
                _deleteCountdownLoopCancellation = new CancellationTokenSource();
                _deleteCountdownLoopTask = RunDeleteCountdownLoopAsync(_deleteCountdownLoopCancellation.Token);
            }
        }
        else
        {
            _deleteCountdownLoopCancellation?.Cancel();
        }
    }

    private async Task RunDeleteCountdownLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await Dispatcher.UIThread.InvokeAsync(UpdateDeleteCountdowns);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void UpdateDeleteCountdowns()
    {
        if (_deleteCancellationTokens.Count == 0)
        {
            _deleteCountdownLoopCancellation?.Cancel();
            return;
        }

        var now = DateTime.UtcNow;
        var expiredDeletes = new List<PendingComicDeletion>();

        foreach (var entry in _deleteCancellationTokens.Values.ToList())
        {
            var secondsRemaining = Math.Max(0, (int)Math.Ceiling((entry.ExpiresAtUtc - now).TotalSeconds));
            UpdateTrackedComics(entry.Comic.Id, trackedComic =>
            {
                trackedComic.IsDeleting = true;
                trackedComic.DeletionSecondsRemaining = secondsRemaining;
            });

            entry.Comic.IsDeleting = true;
            entry.Comic.DeletionSecondsRemaining = secondsRemaining;

            if (secondsRemaining == 0)
            {
                expiredDeletes.Add(entry);
            }
        }

        foreach (var entry in expiredDeletes)
        {
            _deleteCancellationTokens.Remove(entry.Comic.Id);
            _ = PerformPermanentComicActionAsync(entry.Comic, entry.DeleteFile);
        }

        EnsureDeleteCountdownTimer();
    }

    private async Task PerformPermanentComicActionAsync(Comic comic, bool deleteFile)
    {
        try
        {
            if (deleteFile)
            {
                await _libraryService.DeleteComicAsync(comic);
            }
            else
            {
                // Just remove from database
                await _libraryService.RemoveComicFromLibraryAsync(comic);
            }
            
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                RemoveComic(NewComics, comic.Id);
                RemoveComic(InProgressComics, comic.Id);
                RemoveComic(CompletedComics, comic.Id);
                RemoveComic(FavoriteComics, comic.Id);
                RemoveComic(SearchResults, comic.Id);
                RefreshSeriesGroups();
            });
        }
        catch (Exception ex)
        {
            ErrorMessage = string.Format(Resources.Loc.Instance.ActionFailed, ex.Message);
            comic.IsDeleting = false;
        }
    }

    [RelayCommand]
    private void UndoComicDelete(Comic? comic)
    {
        if (comic is null || !comic.IsDeleting)
        {
            return;
        }

        if (_deleteCancellationTokens.Remove(comic.Id))
        {
            EnsureDeleteCountdownTimer();
        }

        comic.IsDeleting = false;
        comic.DeletionSecondsRemaining = 0;
        UpdateTrackedComics(comic.Id, trackedComic =>
        {
            trackedComic.IsDeleting = false;
            trackedComic.DeletionSecondsRemaining = 0;
        });
    }

    [RelayCommand]
    private async Task ToggleReadStatusAsync(Comic? comic)
    {
        if (comic is null)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            // Store old state for UI update
            var wasCompleted = comic.IsCompleted;
            var newIsCompleted = !wasCompleted;
             
            // Save to database first (this updates the comic state in the database)
            await _libraryService.ToggleReadStatusAsync(comic.Id);

            UpdateTrackedComics(comic.Id, trackedComic =>
            {
                trackedComic.IsCompleted = newIsCompleted;
                if (!newIsCompleted)
                {
                    trackedComic.CurrentPage = 0;
                    trackedComic.LastReadDate = null;
                }
            });
             
            // Move comic between collections for immediate UI feedback
            if (wasCompleted)
            {
                // Was completed, now unread -> move to New Comics
                RemoveComic(CompletedComics, comic.Id);
                if (!ContainsComic(NewComics, comic.Id))
                {
                    NewComics.Insert(0, comic);
                }
            }
            else
            {
                // Was not completed, now completed -> move to Read
                RemoveComic(NewComics, comic.Id);
                RemoveComic(InProgressComics, comic.Id);
                if (!ContainsComic(CompletedComics, comic.Id))
                {
                    CompletedComics.Insert(0, comic);
                }
            }

            RefreshSeriesGroups();
        }, Resources.Loc.Instance.UpdateReadStatusFailed);
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(Comic? comic)
    {
        if (comic is null)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            // Store old state for UI update
            var wasFavorite = comic.IsFavorite;
            var newIsFavorite = !wasFavorite;
             
            // Save to database first
            await _libraryService.ToggleFavoriteAsync(comic.Id);
             
            UpdateTrackedComics(comic.Id, trackedComic => trackedComic.IsFavorite = newIsFavorite);
             
            // Update the favorites collection
            if (newIsFavorite)
            {
                if (!ContainsComic(FavoriteComics, comic.Id))
                {
                    FavoriteComics.Insert(0, comic);
                }
            }
            else
            {
                RemoveComic(FavoriteComics, comic.Id);
            }
        }, Resources.Loc.Instance.UpdateFavoriteFailed);
    }

    [RelayCommand]
    private async Task RemovePendingImportAsync(PendingImport? pending)
    {
        if (pending is null)
        {
            return;
        }

        if (pending.JobId is not null || !pending.IsFinished)
        {
            // A local import: also removes the stored job (a waiting file can't be removed)
            await _localImportService.RemoveAsync(pending);
        }
        else
        {
            PendingImports.Remove(pending);
        }
    }

    private void OnPendingImportPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PendingImport.IsCompleted) or nameof(PendingImport.IsFailed))
        {
            OnImportQueueChanged();
        }
    }

    private void ScheduleCompletedImportRemoval(PendingImport pending)
    {
        _ = RemoveCompletedImportAfterDelayAsync(pending);
    }

    private async Task RemoveCompletedImportAfterDelayAsync(PendingImport pending)
    {
        await Task.Delay(500);
        await _importQueueService.RemoveAsync(pending);
    }

    /// <summary>
    /// Performs permanent deletion of all comics in the pending delete queue.
    /// Should be called when the application is closing.
    /// </summary>
    public async Task DeleteAllPendingComicsAsync()
    {
        _deleteCountdownLoopCancellation?.Cancel();

        var tokens = _deleteCancellationTokens.ToList();
        
        foreach (var entry in tokens)
        {
            try
            {
                if (entry.Value.DeleteFile)
                {
                    await _libraryService.DeleteComicAsync(entry.Value.Comic);
                }
                else
                {
                    await _libraryService.RemoveComicFromLibraryAsync(entry.Value.Comic);
                }
            }
            catch
            {
                // Ignore errors during app shutdown
            }
        }
        
        _deleteCancellationTokens.Clear();
    }

    private sealed class PendingComicDeletion(Comic comic, bool deleteFile, DateTime expiresAtUtc)
    {
        public Comic Comic { get; } = comic;
        public bool DeleteFile { get; } = deleteFile;
        public DateTime ExpiresAtUtc { get; } = expiresAtUtc;
    }

    private bool ShouldDeleteComicFile(Comic comic)
    {
        return comic.Source == ComicSource.Server || IsManagedComicFile(comic.FilePath);
    }

    private bool IsManagedComicFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var managedDirectory = EnsureTrailingDirectorySeparator(Path.GetFullPath(_libraryService.ComicsDirectory));
        var normalizedFilePath = Path.GetFullPath(filePath);
        return normalizedFilePath.StartsWith(managedDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingDirectorySeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }
}
