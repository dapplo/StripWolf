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

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using StripWolf.Core.Models;

namespace StripWolf.Core.Views;

public partial class LibraryView : UserControl, INotifyPropertyChanged
{
    private LibraryViewModel? _subscribedViewModel;
    private event PropertyChangedEventHandler? ProxyPropertyChanged;

    public LibraryView()
    {
        InitializeComponent();
    }

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => ProxyPropertyChanged += value;
        remove => ProxyPropertyChanged -= value;
    }

    public ICommand? OpenComicCommand => (DataContext as LibraryViewModel)?.OpenComicCommand;

    public ICommand? ShowComicInfoCommand => (DataContext as LibraryViewModel)?.ShowComicInfoCommand;

    public ICommand? ToggleFavoriteCommand => (DataContext as LibraryViewModel)?.ToggleFavoriteCommand;

    public ICommand? ToggleReadStatusCommand => (DataContext as LibraryViewModel)?.ToggleReadStatusCommand;

    public ICommand? DeleteComicCommand => (DataContext as LibraryViewModel)?.DeleteComicCommand;

    public ICommand? UndoComicDeleteCommand => (DataContext as LibraryViewModel)?.UndoComicDeleteCommand;

    public ICommand? DeleteSeriesCommand => (DataContext as LibraryViewModel)?.DeleteSeriesCommand;

    public ICommand? RemovePendingImportCommand => (DataContext as LibraryViewModel)?.RemovePendingImportCommand;

    public ICommand? ConvertComicNowCommand => (DataContext as LibraryViewModel)?.ConvertComicNowCommand;

    public ICommand? UpdateFromKomgaCommand => (DataContext as LibraryViewModel)?.UpdateFromKomgaCommand;

    public ICommand? ViewSeriesOnKomgaCommand => (DataContext as LibraryViewModel)?.ViewSeriesOnKomgaCommand;

    public ICommand? EditMetadataCommand => (DataContext as LibraryViewModel)?.EditMetadataCommand;

    public ICommand? SaveMetadataCommand => (DataContext as LibraryViewModel)?.SaveMetadataCommand;

    public ICommand? CancelMetadataEditCommand => (DataContext as LibraryViewModel)?.CancelMetadataEditCommand;

    public ICommand? CloseComicInfoCommand => (DataContext as LibraryViewModel)?.CloseComicInfoCommand;

    /// <summary>
    /// "Edit comic" in the header: any comic file (e.g. a PDF bought somewhere) is opened in the editor without
    /// importing it first
    /// </summary>
    private async void OnEditComicFileClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            // Unfinished editor sessions are offered first, then a file can be chosen
            var editorService = App.Services?.GetService<StripWolf.Core.Editing.ComicEditorService>();
            var sessions = editorService is null
                ? []
                : await Task.Run(() => editorService.FindWorkspaces());
            if (sessions.Count > 0 && sender is Control anchor)
            {
                var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
                foreach (var session in sessions.Take(10))
                {
                    var sourcePath = session.Project.SourcePath;
                    var komga = session.Project.Komga;
                    var item = new MenuItem
                    {
                        Header = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorContinueSession,
                            Path.GetFileNameWithoutExtension(sourcePath), session.LastChanged.ToString("g", CultureInfo.CurrentCulture))
                    };
                    item.Click += async (_, _) =>
                    {
                        try
                        {
                            await EditorWindow.OpenFromAsync(this, sourcePath, komga);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("LibraryView: could not continue an editor session", ex);
                        }
                    };
                    flyout.Items.Add(item);
                }

                flyout.Items.Add(new Separator());
                var choose = new MenuItem { Header = Loc.Instance.EditorChooseComicItem };
                choose.Click += async (_, _) => await ChooseComicToEditAsync();
                flyout.Items.Add(choose);
                flyout.ShowAt(anchor);
                return;
            }

            await ChooseComicToEditAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("LibraryView: could not open a comic in the editor", ex);
        }
    }

    private async Task ChooseComicToEditAsync()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
            {
                return;
            }

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Instance.EditorChooseComic,
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Loc.Instance.ComicFilesFilter) { Patterns = ComicConstants.ComicFilePickerPatterns },
                    new FilePickerFileType(Loc.Instance.PdfFilesFilter) { Patterns = ["*.pdf"] },
                    new FilePickerFileType(Loc.Instance.AllFilesFilter) { Patterns = ["*.*"] }
                ]
            });
            if (files.Count == 0)
            {
                return;
            }

            // Android/iOS give no file path: the file is copied into the app first, it is removed with the editor session
            var path = files[0].TryGetLocalPath();
            if (path is null && App.Services?.GetService<StripWolf.Core.Editing.ComicEditorService>() is { } editorService)
            {
                path = Path.Combine(editorService.DownloadsDirectory, Guid.NewGuid().ToString("N"), LibraryService.SanitizeFileName(files[0].Name));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using (var source = await files[0].OpenReadAsync())
                await using (var target = File.Create(path))
                {
                    await source.CopyToAsync(target);
                }
            }

            if (!string.IsNullOrEmpty(path))
            {
                await EditorWindow.OpenFromAsync(this, path);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("LibraryView: could not open a comic in the editor", ex);
        }
    }

    /// <summary>
    /// The comic editor (edit as CBZ): in its own window on desktops, in the main view on tablets
    /// </summary>
    private async void OnEditComicClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not Comic comic || string.IsNullOrEmpty(comic.FilePath))
        {
            return;
        }

        try
        {
            await EditorWindow.OpenFromAsync(this, comic.FilePath);
        }
        catch (Exception ex)
        {
            Logger.Error($"LibraryView: could not open the editor for {comic.FilePath}", ex);
        }
    }

    public bool IsEditingMetadata => (DataContext as LibraryViewModel)?.IsEditingMetadata ?? false;

    public ComicInfo? EditingComicInfo => (DataContext as LibraryViewModel)?.EditingComicInfo;

    public Comic? SelectedInfoComic => (DataContext as LibraryViewModel)?.SelectedInfoComic;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && DataContext is LibraryViewModel vm)
        {
            if (vm.SelectedInfoComic != null)
            {
                vm.CloseComicInfoCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.ShowDeleteConfirmation)
            {
                vm.CancelDeleteCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    protected override async void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _subscribedViewModel = DataContext as LibraryViewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        RaiseProxyPropertyChanges();
        
        // Load comics when the view is displayed
        if (DataContext is LibraryViewModel viewModel)
        {
            try
            {
                await viewModel.EnsureComicsLoadedAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load comics: {ex.Message}");
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LibraryViewModel.SelectedInfoComic):
                OnPropertyChanged(nameof(SelectedInfoComic));
                break;
            case nameof(LibraryViewModel.IsEditingMetadata):
                OnPropertyChanged(nameof(IsEditingMetadata));
                break;
            case nameof(LibraryViewModel.EditingComicInfo):
                OnPropertyChanged(nameof(EditingComicInfo));
                break;
        }
    }

    private void RaiseProxyPropertyChanges()
    {
        OnPropertyChanged(nameof(OpenComicCommand));
        OnPropertyChanged(nameof(ShowComicInfoCommand));
        OnPropertyChanged(nameof(ToggleFavoriteCommand));
        OnPropertyChanged(nameof(ToggleReadStatusCommand));
        OnPropertyChanged(nameof(DeleteComicCommand));
        OnPropertyChanged(nameof(UndoComicDeleteCommand));
        OnPropertyChanged(nameof(DeleteSeriesCommand));
        OnPropertyChanged(nameof(RemovePendingImportCommand));
        OnPropertyChanged(nameof(ConvertComicNowCommand));
        OnPropertyChanged(nameof(UpdateFromKomgaCommand));
        OnPropertyChanged(nameof(ViewSeriesOnKomgaCommand));
        OnPropertyChanged(nameof(EditMetadataCommand));
        OnPropertyChanged(nameof(SaveMetadataCommand));
        OnPropertyChanged(nameof(CancelMetadataEditCommand));
        OnPropertyChanged(nameof(CloseComicInfoCommand));
        OnPropertyChanged(nameof(IsEditingMetadata));
        OnPropertyChanged(nameof(EditingComicInfo));
        OnPropertyChanged(nameof(SelectedInfoComic));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        ProxyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    // async void: an exception from the picker or the storage provider (e.g. an Android content URI which can't be
    // read) would end the process
    private async void OnImportClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            await OpenFilePickerAsync();
        }
        catch (Exception ex)
        {
            ShowImportError(ex);
        }
    }

    private async void OnImportFolderClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            await OpenFolderPickerAsync();
        }
        catch (Exception ex)
        {
            ShowImportError(ex);
        }
    }

    private void ShowImportError(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine($"LibraryView: Import failed: {ex}");
        if (DataContext is LibraryViewModel viewModel)
        {
            viewModel.ErrorMessage = string.Format(Loc.Instance.ImportFailed, ex.Message);
        }
    }

    private void OnComicInfoBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel && SelectedInfoComic is not null)
        {
            viewModel.CloseComicInfoCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnViewSeriesOnKomgaClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel && SelectedInfoComic is not null)
        {
            viewModel.ViewSeriesOnKomgaCommand.Execute(SelectedInfoComic);
            e.Handled = true;
        }
    }

    private void OnOpenBookOnlineClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel && SelectedInfoComic is not null)
        {
            viewModel.OpenBookOnlineCommand.Execute(SelectedInfoComic);
            e.Handled = true;
        }
    }

    private void OnOpenSeriesOnlineClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel && SelectedInfoComic is not null)
        {
            viewModel.OpenSeriesOnlineCommand.Execute(SelectedInfoComic);
            e.Handled = true;
        }
    }

    public async Task OpenFilePickerAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Instance.SelectComicFiles,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.Instance.ComicFilesFilter)
                {
                    Patterns = ComicConstants.ComicFilePickerPatterns
                },
                new FilePickerFileType(Loc.Instance.PdfFilesFilter)
                {
                    Patterns = ["*.pdf"]
                },
                new FilePickerFileType(Loc.Instance.AllFilesFilter)
                {
                    Patterns = ["*.*"]
                }
            ]
        });

        if (files.Count > 0 && DataContext is LibraryViewModel viewModel)
        {
            var paths = new List<string>();

            foreach (var file in files)
            {
                var localPath = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(localPath))
                {
                    // Desktop: use the local path directly
                    paths.Add(localPath);
                }
                else
                {
                    // Android/other platforms: copy file to local storage
                    var copiedPath = await CopyFileToLocalStorageAsync(file);
                    if (!string.IsNullOrEmpty(copiedPath))
                    {
                        paths.Add(copiedPath);
                    }
                }
            }
            
            if (paths.Count > 0)
            {
                await viewModel.ImportFilesCommand.ExecuteAsync(paths);
            }
        }
    }

    public async Task OpenFolderPickerAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || DataContext is not LibraryViewModel viewModel)
        {
            return;
        }

        var cloudLibraryService = App.Services?.GetService<ICloudLibraryService>();
        if (cloudLibraryService is null)
        {
            return;
        }

        var folder = await cloudLibraryService.SelectAndBookmarkFolderAsync(topLevel.StorageProvider);
        if (folder is null)
        {
            return;
        }

        string? seriesName = null;
        var owner = topLevel as Window;
        if (owner is not null)
        {
            var folderName = folder.Name;
            var prompt = new DirectoryImportSeriesPromptWindow(
                folderName,
                LibraryService.GetSuggestedSeriesNameFromDirectoryName(folderName));
            var promptResult = await prompt.ShowDialog<DirectoryImportSeriesPromptResult?>(owner);
            if (promptResult is null)
            {
                return;
            }
            if (promptResult.UseSeriesName)
            {
                seriesName = promptResult.SeriesName;
            }
        }

        await viewModel.ImportCloudFolderWithOptionsAsync(folder, seriesName);
    }

    /// <summary>
    /// Copies a file from a storage provider (e.g., Android content URI) to local app storage.
    /// </summary>
    private async Task<string?> CopyFileToLocalStorageAsync(IStorageFile file)
    {
        try
        {
            var libraryService = App.Services?.GetService<LibraryService>();
            if (libraryService is null)
            {
                return null;
            }

            var sanitizedName = LibraryService.SanitizeFileName(file.Name);
            var targetPath = Path.Combine(libraryService.ComicsDirectory, sanitizedName);
            
            // Ensure unique filename if file already exists
            var counter = 1;
            var baseName = Path.GetFileNameWithoutExtension(sanitizedName);
            var extension = Path.GetExtension(sanitizedName);
            while (File.Exists(targetPath))
            {
                targetPath = Path.Combine(libraryService.ComicsDirectory, $"{baseName}_{counter}{extension}");
                counter++;
            }

            await using var sourceStream = await file.OpenReadAsync();
            await using var targetStream = File.Create(targetPath);
            await sourceStream.CopyToAsync(targetStream);
            
            return targetPath;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to copy file to local storage: {ex.Message}");
            return null;
        }
    }
}

