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
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

public partial class ActivityViewModel : ViewModelBase
{
    private readonly LibraryViewModel _libraryViewModel;
    private readonly KomgaViewModel _komgaViewModel;
    private readonly EpubShadowConversionService _epubShadowConversionService;
    private bool _activityRefreshPending;

    [ObservableProperty]
    private int _activeItemsCount;

    [ObservableProperty]
    private double _overallProgress;

    [ObservableProperty]
    private ObservableCollection<EpubConversionState> _epubConversions = [];

    public ObservableCollection<PendingImport> PendingImports => _libraryViewModel.PendingImports;
    public ObservableCollection<KomgaDownloadQueueItem> DownloadQueueItems => _komgaViewModel.DownloadQueueItems;
    public LibraryViewModel Library => _libraryViewModel;
    public KomgaViewModel Komga => _komgaViewModel;

    /// <summary>What was read and when</summary>
    public ReadingHistoryViewModel History { get; }

    public bool HasActiveItems => ActiveItemsCount > 0;

    public ActivityViewModel(
        LibraryViewModel libraryViewModel,
        KomgaViewModel komgaViewModel,
        EpubShadowConversionService epubShadowConversionService,
        SettingsService settingsService,
        ReadingHistoryViewModel history)
    {
        History = history;
        _libraryViewModel = libraryViewModel;
        _komgaViewModel = komgaViewModel;
        _epubShadowConversionService = epubShadowConversionService;
        Title = Loc.Instance.Activity;

        PendingImports.CollectionChanged += OnPendingImportsChanged;
        DownloadQueueItems.CollectionChanged += OnDownloadQueueChanged;
        foreach (var pendingImport in PendingImports)
        {
            pendingImport.PropertyChanged += OnActivityItemPropertyChanged;
        }

        foreach (var queueItem in DownloadQueueItems)
        {
            queueItem.PropertyChanged += OnActivityItemPropertyChanged;
        }

        _epubShadowConversionService.ConversionStateChanged += OnEpubConversionStateChanged;
        _ = RefreshEpubConversionsAsync();
        RefreshActivityState();

        var appliedLanguageKey = settingsService.LoadSettings().GetLanguageKey();
        settingsService.SettingsChanged += (_, settings) =>
        {
            // Only the language matters here, settings are saved for many unrelated reasons
            var languageKey = settings.GetLanguageKey();
            if (languageKey == appliedLanguageKey)
            {
                return;
            }
            appliedLanguageKey = languageKey;
            Dispatcher.UIThread.Post(RefreshLocalization);
        };
    }

    private void RefreshLocalization()
    {
        Title = Loc.Instance.Activity;
        OnPropertyChanged(nameof(Title));
        
        // Ensure all UI elements bound to Loc.Instance update
        OnPropertyChanged(nameof(Loc.Instance.Downloads));
        OnPropertyChanged(nameof(Loc.Instance.Imports));
        OnPropertyChanged(nameof(Loc.Instance.EpubConversions));
    }

    partial void OnActiveItemsCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasActiveItems));
    }

    private void OnPendingImportsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (var pendingImport in e.NewItems.OfType<PendingImport>())
            {
                pendingImport.PropertyChanged += OnActivityItemPropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (var pendingImport in e.OldItems.OfType<PendingImport>())
            {
                pendingImport.PropertyChanged -= OnActivityItemPropertyChanged;
            }
        }

        ScheduleRefreshActivityState();
    }

    private void OnDownloadQueueChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (var queueItem in e.NewItems.OfType<KomgaDownloadQueueItem>())
            {
                queueItem.PropertyChanged += OnActivityItemPropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (var queueItem in e.OldItems.OfType<KomgaDownloadQueueItem>())
            {
                queueItem.PropertyChanged -= OnActivityItemPropertyChanged;
            }
        }

        ScheduleRefreshActivityState();
    }

    private void OnActivityItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PendingImport.Progress) or nameof(PendingImport.IsProcessing) or nameof(PendingImport.IsCompleted) or nameof(PendingImport.IsFailed)
            or nameof(KomgaDownloadQueueItem.Progress) or nameof(KomgaDownloadQueueItem.IsDownloading) or nameof(KomgaDownloadQueueItem.IsQueued) or nameof(KomgaDownloadQueueItem.IsFailed))
        {
            ScheduleRefreshActivityState();
        }
    }

    private void ScheduleRefreshActivityState()
    {
        if (_activityRefreshPending)
        {
            return;
        }

        _activityRefreshPending = true;
        void RefreshInternal()
        {
            _activityRefreshPending = false;
            RefreshActivityState();
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            RefreshInternal();
        }
        else
        {
            Dispatcher.UIThread.Post(RefreshInternal, DispatcherPriority.Background);
        }
    }

    private void RefreshActivityState()
    {
        // Imported and failed files stay in the import list to show the result, they aren't activity anymore
        ActiveItemsCount = PendingImports.Count(item => !item.IsFinished) + DownloadQueueItems.Count + EpubConversions.Count;

        var inFlightImports = PendingImports.Where(item => item.IsProcessing).Select(item => item.Progress);
        var inFlightDownloads = DownloadQueueItems.Where(item => item.IsDownloading).Select(item => item.Progress);
        var progressValues = inFlightImports.Concat(inFlightDownloads).ToList();
        OverallProgress = progressValues.Count == 0 ? 0 : progressValues.Average();
    }

    private void OnEpubConversionStateChanged(object? sender, int comicId)
    {
        _ = RefreshEpubConversionsAsync();
    }

    private async Task RefreshEpubConversionsAsync()
    {
        var states = await _epubShadowConversionService.GetActiveConversionsAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            EpubConversions = new ObservableCollection<EpubConversionState>(
                states.OrderBy(state => state.UpdatedAtUtc)
                    .ThenBy(state => state.ComicId));
            ScheduleRefreshActivityState();
        });
    }
}

