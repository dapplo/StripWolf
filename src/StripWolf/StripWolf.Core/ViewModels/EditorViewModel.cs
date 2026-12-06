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
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Core.Data;
using StripWolf.Core.Editing;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// What a drag on the page canvas does
/// </summary>
public enum EditorTool
{
    /// <summary>Select, move and resize panels, drag on an empty spot draws a new rectangle panel</summary>
    Panels,

    /// <summary>Clicks add the points of a polygon panel, a click on the first point (or a double click) closes it</summary>
    Polygon,

    /// <summary>Drag the crop rectangle of the page</summary>
    Crop
}

/// <summary>
/// An image format in the save options, with its label
/// </summary>
public sealed record EditorFormatOption(EditorImageFormat Format, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A Komga library the editor can save into
/// </summary>
public sealed record EditorKomgaLibraryOption(KomgaServer Server, KomgaLibrary Library, string Label)
{
    public string Key => $"{Server.Id}/{Library.Id}";

    public override string ToString() => Label;
}

/// <summary>
/// A page in the page strip of the editor
/// </summary>
public sealed partial class EditorPageItem : ObservableObject
{
    public EditorPageItem(int index, EditorPage page)
    {
        Index = index;
        Page = page;
    }

    public int Index { get; }

    public EditorPage Page { get; }

    public string Number => (Index + 1).ToString(CultureInfo.CurrentCulture);

    public bool IsCombined => Page.Parts.Count > 1;

    public bool HasReviewedPanels => Page.PanelsReviewed;

    public int PanelCount => Page.Panels.Count;

    [ObservableProperty]
    private Bitmap? _thumbnail;
}

/// <summary>
/// A panel in the panel list of the current page
/// </summary>
public sealed class EditorPanelItem(int index, EditorPanel panel)
{
    public int Index { get; } = index;
    public EditorPanel Panel { get; } = panel;
    public string Number => (Index + 1).ToString(CultureInfo.CurrentCulture);
    public string Description => Panel.IsPolygon
        ? string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorPolygonPoints, Panel.Polygon!.Count)
        : string.Format(CultureInfo.CurrentCulture, "{0:0}% × {1:0}%", Panel.Width * 100, Panel.Height * 100);
}

/// <summary>
/// The comic editor: pages (rotate, combine, split, crop, reorder, delete, filters), panels (detect, draw, reorder)
/// stored as ACBF, all ComicInfo.xml metadata, and saving as a new CBZ in a chosen quality.
/// Every change is kept in the workspace, so an editor session can be resumed.
/// </summary>
public sealed partial class EditorViewModel : ViewModelBase, IDisposable
{
    private const int ThumbnailSize = 180;
    private const int PreviewSize = 2400;

    private readonly ComicEditorService _editorService;
    private readonly PanelDetectionService? _panelDetectionService;
    private readonly LibraryService? _libraryService;
    private readonly SettingsService? _settingsService;
    private readonly KomgaApiServiceFactory? _komgaApiServiceFactory;
    private readonly Dictionary<string, Bitmap> _thumbnailCache = new();
    private readonly SemaphoreSlim _thumbnailLock = new(1, 1);
    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _filterTimer;
    private int _previewVersion;
    private bool _isSyncing;
    private bool _disposed;

    public EditorViewModel(ComicEditorService editorService, PanelDetectionService? panelDetectionService, LibraryService? libraryService,
        SettingsService? settingsService = null, KomgaApiServiceFactory? komgaApiServiceFactory = null)
    {
        _settingsService = settingsService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _editorService = editorService;
        _panelDetectionService = panelDetectionService;
        _libraryService = libraryService;
        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _autosaveTimer.Tick += (_, _) =>
        {
            _autosaveTimer.Stop();
            SaveWorkspace();
        };

        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _filterTimer.Tick += (_, _) => ApplyFiltersNow();

        ScreenPresets = [new ScreenPreset(ScreenPreset.AsIsId, Loc.Instance.EditorKeepSize, 0, 0), .. ScreenPreset.KnownScreens, new ScreenPreset(ScreenPreset.CustomId, Loc.Instance.EditorCustomSize, 0, 0)];
        _selectedScreenPreset = ScreenPresets[0];
        FormatOptions =
        [
            new(EditorImageFormat.Keep, Loc.Instance.EditorFormatKeep),
            new(EditorImageFormat.Jpeg, "JPEG"),
            new(EditorImageFormat.WebP, "WebP"),
            new(EditorImageFormat.Png, "PNG")
        ];
        _selectedFormatOption = FormatOptions[0];
    }

    public EditorWorkspace? Workspace { get; private set; }

    public ComicEditor? Editor => Workspace?.Editor;

    public ObservableCollection<EditorPageItem> Pages { get; } = [];

    public ObservableCollection<EditorPanelItem> Panels { get; } = [];

    public ObservableCollection<EditorMetadataField> MetadataFields { get; } = [];

    public IReadOnlyList<ScreenPreset> ScreenPresets { get; private set; }

    public IReadOnlyList<EditorFormatOption> FormatOptions { get; }

    /// <summary>
    /// Raised when the canvas has to redraw (panels or crop changed)
    /// </summary>
    public event EventHandler? CanvasChanged;

    /// <summary>
    /// Raised when the editor is closed (discarded), the window closes then
    /// </summary>
    public event EventHandler? CloseRequested;

    #region Observable state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(HasPage), nameof(PageInfo), nameof(CanCombine), nameof(CanSplit))]
    private int _selectedPageIndex = -1;

    [ObservableProperty]
    private Bitmap? _pageImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCropTool), nameof(IsPanelsTool), nameof(IsPolygonTool))]
    private EditorTool _tool = EditorTool.Panels;

    [ObservableProperty]
    private int _selectedPanelIndex = -1;

    /// <summary>
    /// The crop being edited in the crop tool, normalized to the uncropped page
    /// </summary>
    [ObservableProperty]
    private NormalizedRect? _cropRect;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _hasUnsavedChanges;

    [ObservableProperty]
    private bool _isCanvasDetached;

    /// <summary>
    /// Shown in the main view (tablets) instead of its own window: it then has a close button
    /// </summary>
    [ObservableProperty]
    private bool _isEmbedded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomSize))]
    private ScreenPreset? _selectedScreenPreset;

    /// <summary>
    /// The chosen screen preset, "as is" when none is chosen (a ComboBox clears its selection when its list changes)
    /// </summary>
    private ScreenPreset CurrentScreenPreset => SelectedScreenPreset ?? ScreenPresets[0];

    [ObservableProperty]
    private int _customWidth = 1600;

    [ObservableProperty]
    private int _customHeight = 2560;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesQuality))]
    private EditorFormatOption _selectedFormatOption;

    public EditorImageFormat SelectedFormat => SelectedFormatOption.Format;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityText))]
    private int _quality = 85;

    public string QualityText => string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorQuality, Quality);

    [ObservableProperty]
    private bool _writeAcbf = true;

    [ObservableProperty]
    private bool _addToLibrary = true;

    [ObservableProperty]
    private bool _rightToLeft;

    // Filters of the current page
    [ObservableProperty]
    private double _brightness = 1;

    [ObservableProperty]
    private double _contrast = 1;

    [ObservableProperty]
    private double _sharpen;

    [ObservableProperty]
    private bool _grayscale;

    [ObservableProperty]
    private bool _autoLevels;

    [ObservableProperty]
    private bool _despeckle;

    public bool IsCropTool
    {
        get => Tool == EditorTool.Crop;
        set { if (value) Tool = EditorTool.Crop; }
    }

    public bool IsPanelsTool
    {
        get => Tool == EditorTool.Panels;
        set { if (value) Tool = EditorTool.Panels; }
    }

    public bool IsPolygonTool
    {
        get => Tool == EditorTool.Polygon;
        set { if (value) Tool = EditorTool.Polygon; }
    }

    public bool IsCustomSize => CurrentScreenPreset.Id == ScreenPreset.CustomId;

    public bool UsesQuality => SelectedFormat is EditorImageFormat.Jpeg or EditorImageFormat.WebP or EditorImageFormat.Keep;

    public bool HasPage => CurrentPage is not null;

    public EditorPage? CurrentPage =>
        Editor is { } editor && SelectedPageIndex >= 0 && SelectedPageIndex < editor.Pages.Count ? editor.Pages[SelectedPageIndex] : null;

    public bool CanCombine => Editor?.CanCombine(SelectedPageIndex) == true;

    public bool CanSplit => HasPage;

    public bool IsDetectionAvailable => _panelDetectionService?.IsAvailable == true;

    public string ComicName => Workspace is null ? string.Empty : Path.GetFileName(Workspace.Project.SourcePath);

    /// <summary>
    /// The file the editor session was started from
    /// </summary>
    public string SourcePath => Workspace?.Project.SourcePath ?? string.Empty;

    /// <summary>
    /// Desktops can show a file in their file manager
    /// </summary>
    public bool CanShowInFolder => FileLocation.IsSupported;

    /// <summary>
    /// The last comic saved in this session, null before the first save
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastSaved))]
    private string? _lastSavedPath;

    public bool HasLastSaved => CanShowInFolder && LastSavedPath is not null;

    [RelayCommand]
    private Task ShowSourceInFolderAsync() => ShowInFolderAsync(SourcePath);

    [RelayCommand]
    private Task ShowSavedInFolderAsync() => LastSavedPath is { } path ? ShowInFolderAsync(path) : Task.CompletedTask;

    private async Task ShowInFolderAsync(string path)
    {
        try
        {
            if (!await FileLocation.ShowInFolderAsync(path))
            {
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorFileMissing, path);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"EditorViewModel: could not show {path} in its folder", ex);
            ErrorMessage = Loc.Instance.EditorShowInFolderFailed;
        }
    }

    public string PageInfo
    {
        get
        {
            if (CurrentPage is not { } page || Editor is not { } editor)
            {
                return string.Empty;
            }

            var (width, height) = editor.PageSize(page);
            return string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorPageInfo, SelectedPageIndex + 1, Pages.Count, width, height);
        }
    }

    public bool CurrentPageReviewed
    {
        get => CurrentPage?.PanelsReviewed == true;
        set
        {
            if (CurrentPage is { } page && page.PanelsReviewed != value)
            {
                Editor!.SetReviewed(SelectedPageIndex, value);
            }
        }
    }

    public string? CurrentPageBookmark
    {
        get => CurrentPage?.Bookmark;
        set
        {
            if (CurrentPage is { } page && page.Bookmark != value)
            {
                Editor!.Change(() => page.Bookmark = string.IsNullOrWhiteSpace(value) ? null : value);
            }
        }
    }

    public IReadOnlyList<string> PageTypes { get; } = ["", .. Enum.GetNames<ComicPageType>()];

    public string CurrentPageType
    {
        get => CurrentPage?.Type?.ToString() ?? string.Empty;
        set
        {
            if (CurrentPage is not { } page)
            {
                return;
            }

            ComicPageType? type = Enum.TryParse<ComicPageType>(value, out var parsed) ? parsed : null;
            if (page.Type != type)
            {
                Editor!.Change(() => page.Type = type);
            }
        }
    }

    #endregion

    #region Open and close

    /// <summary>
    /// Opens a comic, or resumes the unsaved editor session of the same comic
    /// </summary>
    public async Task OpenAsync(string comicPath, bool resume = true, EditorKomgaContext? komga = null)
    {
        IsBusy = true;
        StatusMessage = Loc.Instance.EditorOpening;
        try
        {
            var full = Path.GetFullPath(comicPath);
            EditorWorkspace? workspace = null;
            if (resume)
            {
                workspace = await Task.Run(() => _editorService.FindWorkspaces()
                    .FirstOrDefault(w => string.Equals(w.Project.SourcePath, full, StringComparison.OrdinalIgnoreCase)));
            }

            var resumed = workspace is not null;
            workspace ??= await _editorService.OpenAsync(comicPath, new Progress<double>(value => Progress = value));
            if (komga is not null && workspace.Project.Komga is null)
            {
                workspace.Project.Komga = komga;
                SaveWorkspace();
            }

            Attach(workspace);
            if (resumed)
            {
                // Continue where the work stopped
                GoToFirstUnchecked();
            }

            StatusMessage = resumed ? Loc.Instance.EditorResumed : null;
        }
        catch (Exception ex)
        {
            Logger.Error($"EditorViewModel: could not open {comicPath}", ex);
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorOpenFailed, ex.Message);
            StatusMessage = null;
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
        }
    }

    private void Attach(EditorWorkspace workspace)
    {
        if (Workspace is not null)
        {
            Workspace.Editor.Changed -= OnEditorChanged;
        }

        Workspace = workspace;
        workspace.Editor.Changed += OnEditorChanged;
        RightToLeft = workspace.Project.RightToLeft;

        foreach (var field in MetadataFields)
        {
            field.Changed -= OnMetadataChanged;
        }

        MetadataFields.Clear();
        foreach (var field in EditorMetadataField.CreateAll(workspace.Project.ComicInfo))
        {
            field.Changed += OnMetadataChanged;
            MetadataFields.Add(field);
        }

        Title = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorWindowTitle, ComicName);
        OnPropertyChanged(nameof(Workspace));
        OnPropertyChanged(nameof(ComicName));
        OnPropertyChanged(nameof(SourcePath));
        SyncPages();
        SelectedPageIndex = Pages.Count > 0 ? 0 : -1;
        _ = RenderThumbnailsAsync();
        _ = LoadKomgaLibrariesAsync();
    }

    /// <summary>
    /// Start over: throws the edits away and opens the comic again
    /// </summary>
    [RelayCommand]
    private async Task StartOverAsync()
    {
        if (Workspace is not { } workspace)
        {
            return;
        }

        var source = workspace.Project.SourcePath;
        var komga = workspace.Project.Komga;
        workspace.Editor.Changed -= OnEditorChanged;
        _editorService.Discard(workspace, keepSource: true);
        Workspace = null;
        await OpenAsync(source, resume: false, komga);
    }

    /// <summary>
    /// Throws the editor session away and closes the editor
    /// </summary>
    [RelayCommand]
    private void Discard()
    {
        if (Workspace is { } workspace)
        {
            workspace.Editor.Changed -= OnEditorChanged;
            _autosaveTimer.Stop();
            _editorService.Discard(workspace);
            Workspace = null;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Leaves the editor (the close button when it is shown in the main view), the session is kept
    /// </summary>
    [RelayCommand]
    private void CloseEditor() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Called when the editor window closes: a saved session is removed, an unsaved one is kept to be resumed
    /// </summary>
    public void Close()
    {
        if (Workspace is not { } workspace)
        {
            return;
        }

        _autosaveTimer.Stop();
        if (HasUnsavedChanges)
        {
            SaveWorkspace();
        }
        else
        {
            _editorService.Discard(workspace);
        }
    }

    #endregion

    #region Change tracking

    private void OnEditorChanged(object? sender, EventArgs e)
    {
        HasUnsavedChanges = true;
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
        SyncPages();
    }

    private void OnMetadataChanged(object? sender, EventArgs e)
    {
        HasUnsavedChanges = true;
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
        if (sender is EditorMetadataField { Key: "Manga" } && Workspace is { } workspace)
        {
            RightToLeft = workspace.Project.ComicInfo.Manga == YesNo.Yes;
        }
    }

    partial void OnRightToLeftChanged(bool value)
    {
        if (Workspace is { } workspace && workspace.Project.RightToLeft != value)
        {
            workspace.Project.RightToLeft = value;
            HasUnsavedChanges = true;
            _autosaveTimer.Start();
        }
    }

    private void SaveWorkspace()
    {
        try
        {
            Workspace?.Save();
        }
        catch (Exception ex)
        {
            Logger.Warning($"EditorViewModel: could not save the editor session: {ex.Message}");
        }
    }

    /// <summary>
    /// Rebuilds the page strip after a change (thumbnails are reused when the page image didn't change)
    /// </summary>
    private void SyncPages()
    {
        if (Editor is not { } editor)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            var selected = SelectedPageIndex;
            Pages.Clear();
            for (int i = 0; i < editor.Pages.Count; i++)
            {
                var item = new EditorPageItem(i, editor.Pages[i]);
                if (_thumbnailCache.TryGetValue(Signature(editor.Pages[i]), out var thumbnail))
                {
                    item.Thumbnail = thumbnail;
                }

                Pages.Add(item);
            }

            SelectedPageIndex = Math.Clamp(selected, Pages.Count > 0 ? 0 : -1, Pages.Count - 1);
        }
        finally
        {
            _isSyncing = false;
        }

        OnPageChanged();
        _ = RenderThumbnailsAsync();
    }

    partial void OnSelectedPageIndexChanged(int value)
    {
        if (!_isSyncing)
        {
            StatusMessage = null;
            ErrorMessage = null;
            OnPageChanged();
        }
    }

    partial void OnToolChanged(EditorTool value)
    {
        CropRect = value == EditorTool.Crop && CurrentPage is { } page ? ComicEditor.GetCrop(page) ?? NormalizedRect.Full : null;
        _ = RenderPreviewAsync();
    }

    /// <summary>
    /// The selected page or its content changed
    /// </summary>
    private void OnPageChanged()
    {
        var page = CurrentPage;
        Panels.Clear();
        if (page is not null)
        {
            for (int i = 0; i < page.Panels.Count; i++)
            {
                Panels.Add(new EditorPanelItem(i, page.Panels[i]));
            }
        }

        SelectedPanelIndex = Math.Min(SelectedPanelIndex, Panels.Count - 1);
        if (Tool == EditorTool.Crop)
        {
            CropRect = page is null ? null : ComicEditor.GetCrop(page) ?? NormalizedRect.Full;
        }

        LoadFilters(page?.Filters ?? PageFilters.None);
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(HasPage));
        OnPropertyChanged(nameof(PageInfo));
        OnPropertyChanged(nameof(CanCombine));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(CurrentPageReviewed));
        OnPropertyChanged(nameof(CurrentPageBookmark));
        OnPropertyChanged(nameof(CurrentPageType));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        CanvasChanged?.Invoke(this, EventArgs.Empty);
        _ = RenderPreviewAsync();
    }

    #endregion

    #region Rendering

    private static string Signature(EditorPage page)
    {
        var builder = new StringBuilder();
        foreach (var part in page.Parts)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{part.SourceIndex}/{part.Rotation}/{part.Crop};");
        }

        builder.Append(CultureInfo.InvariantCulture, $"{page.Rotation}/{page.Crop}/{page.Filters}");
        return builder.ToString();
    }

    private async Task RenderPreviewAsync()
    {
        var version = ++_previewVersion;
        if (Workspace is not { } workspace || CurrentPage is not { } page)
        {
            PageImage = null;
            return;
        }

        // The crop tool shows the whole page, with the crop as rectangle on it
        var shown = page;
        if (Tool == EditorTool.Crop)
        {
            shown = page.Clone();
            if (shown.Parts.Count == 1)
            {
                shown.Parts[0].Crop = null;
            }
            else
            {
                shown.Crop = null;
            }
        }

        try
        {
            var bitmap = await Task.Run(() =>
            {
                using var image = PageRenderer.Render(workspace.Editor, shown, source => workspace.LoadSource(source, PreviewSize), (PreviewSize, PreviewSize));
                return ToBitmap(image);
            });
            if (version == _previewVersion && !_disposed)
            {
                PageImage = bitmap;
            }
            else
            {
                bitmap.Dispose();
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"EditorViewModel: could not render page {SelectedPageIndex + 1}: {ex.Message}");
        }
    }

    private async Task RenderThumbnailsAsync()
    {
        if (!await _thumbnailLock.WaitAsync(0))
        {
            // The running pass picks up the new pages: it checks the list again when it is done
            return;
        }

        try
        {
            bool renderedAny;
            do
            {
                renderedAny = false;
                foreach (var item in Pages.ToList())
                {
                    if (_disposed || Workspace is not { } workspace)
                    {
                        return;
                    }

                    var signature = Signature(item.Page);
                    if (_thumbnailCache.TryGetValue(signature, out var cached))
                    {
                        item.Thumbnail = cached;
                        continue;
                    }

                    var page = item.Page.Clone();
                    var bitmap = await Task.Run(() =>
                    {
                        using var image = PageRenderer.Render(workspace.Editor, page, source => workspace.LoadSource(source, ThumbnailSize * 2), (ThumbnailSize * 2, ThumbnailSize * 2));
                        return ToBitmap(image);
                    });
                    _thumbnailCache[signature] = bitmap;
                    item.Thumbnail = bitmap;
                    renderedAny = true;
                }
            }
            while (renderedAny && Pages.Any(item => item.Thumbnail is null));

            // Thumbnails of page states which are gone (e.g. while trying filters) are dropped
            var used = Pages.Select(item => Signature(item.Page)).ToHashSet();
            foreach (var stale in _thumbnailCache.Keys.Where(key => !used.Contains(key)).ToList())
            {
                var bitmap = _thumbnailCache[stale];
                _thumbnailCache.Remove(stale);
                Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"EditorViewModel: could not render the thumbnails: {ex.Message}");
        }
        finally
        {
            _thumbnailLock.Release();
        }
    }

    private static Bitmap ToBitmap(Image<Rgba32> image)
    {
        using var stream = new MemoryStream();
        image.Save(stream, new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Bit32, SupportTransparency = false });
        stream.Position = 0;
        return new Bitmap(stream);
    }

    #endregion

    #region Page commands

    [RelayCommand]
    private void SelectPage(EditorPageItem? item)
    {
        if (item is not null)
        {
            SelectedPageIndex = item.Index;
        }
    }

    [RelayCommand]
    private void NextPage()
    {
        if (SelectedPageIndex < Pages.Count - 1)
        {
            SelectedPageIndex++;
        }
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (SelectedPageIndex > 0)
        {
            SelectedPageIndex--;
        }
    }

    [RelayCommand]
    private void RotateLeft() => RotateCurrent(270);

    [RelayCommand]
    private void RotateRight() => RotateCurrent(90);

    [RelayCommand]
    private void Rotate180() => RotateCurrent(180);

    private void RotateCurrent(int degrees)
    {
        if (HasPage)
        {
            Editor!.Rotate(SelectedPageIndex, degrees);
        }
    }

    [RelayCommand]
    private void DeletePage()
    {
        if (HasPage)
        {
            Editor!.Delete([SelectedPageIndex]);
        }
    }

    [RelayCommand]
    private void MovePageLeft()
    {
        if (SelectedPageIndex > 0)
        {
            var target = SelectedPageIndex - 1;
            Editor!.Move(SelectedPageIndex, target);
            SelectedPageIndex = target;
        }
    }

    [RelayCommand]
    private void MovePageRight()
    {
        if (HasPage && SelectedPageIndex < Pages.Count - 1)
        {
            var target = SelectedPageIndex + 1;
            Editor!.Move(SelectedPageIndex, target);
            SelectedPageIndex = target;
        }
    }

    /// <summary>
    /// Moves a page to another position (drag and drop in the page strip)
    /// </summary>
    public void MovePage(int from, int to)
    {
        if (Editor is { } editor && from != to)
        {
            editor.Move(from, to);
            SelectedPageIndex = Math.Clamp(to, 0, Pages.Count - 1);
        }
    }

    [RelayCommand]
    private void CombineWithNext()
    {
        if (CanCombine)
        {
            Editor!.Combine(SelectedPageIndex);
        }
    }

    [RelayCommand]
    private void SplitPage()
    {
        if (HasPage)
        {
            Editor!.Split(SelectedPageIndex);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Editor?.Undo();

    private bool CanUndo() => Editor?.CanUndo == true;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Editor?.Redo();

    private bool CanRedo() => Editor?.CanRedo == true;

    #endregion

    #region Crop

    /// <summary>
    /// The crop tool moved the crop rectangle (not applied until <see cref="ApplyCrop"/>)
    /// </summary>
    public void UpdateCrop(NormalizedRect crop) => CropRect = crop;

    [RelayCommand]
    private void ApplyCrop()
    {
        if (HasPage && CropRect is { } crop)
        {
            Editor!.SetCrop(SelectedPageIndex, crop);
            Tool = EditorTool.Panels;
        }
    }

    [RelayCommand]
    private void ResetCrop()
    {
        if (HasPage)
        {
            Editor!.SetCrop(SelectedPageIndex, null);
            CropRect = NormalizedRect.Full;
        }
    }

    /// <summary>
    /// Crops the page to its content: the area which differs from the colour of the page border
    /// </summary>
    [RelayCommand]
    private async Task AutoCropAsync()
    {
        if (Workspace is not { } workspace || CurrentPage is not { } page)
        {
            return;
        }

        var uncropped = page.Clone();
        if (uncropped.Parts.Count == 1)
        {
            uncropped.Parts[0].Crop = null;
        }
        else
        {
            uncropped.Crop = null;
        }

        var crop = await Task.Run(() =>
        {
            using var image = PageRenderer.Render(workspace.Editor, uncropped, source => workspace.LoadSource(source, 1200), (1200, 1200));
            return ContentBounds.Find(image);
        });
        CropRect = crop;
        Tool = EditorTool.Crop;
        CropRect = crop;
        CanvasChanged?.Invoke(this, EventArgs.Empty);
    }

    #endregion

    #region Panels

    [RelayCommand]
    private async Task DetectPanelsAsync()
    {
        if (HasPage)
        {
            await DetectAsync([SelectedPageIndex], overwriteReviewed: true);
        }
    }

    /// <summary>
    /// Detects the panels of every page which wasn't reviewed yet
    /// </summary>
    [RelayCommand]
    private async Task DetectAllPanelsAsync()
    {
        if (Editor is { } editor)
        {
            await DetectAsync(Enumerable.Range(0, editor.Pages.Count).Where(i => !editor.Pages[i].PanelsReviewed).ToList(), overwriteReviewed: false);
        }
    }

    private async Task DetectAsync(IReadOnlyList<int> pageIndices, bool overwriteReviewed)
    {
        if (Workspace is not { } workspace || _panelDetectionService is not { IsAvailable: true } detection)
        {
            StatusMessage = Loc.Instance.EditorDetectionUnavailable;
            return;
        }

        IsBusy = true;
        int applied = 0;
        try
        {
            for (int n = 0; n < pageIndices.Count; n++)
            {
                StatusMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorDetectingPanels, n + 1, pageIndices.Count);
                Progress = n / (double)pageIndices.Count;
                if (pageIndices[n] >= workspace.Project.Pages.Count)
                {
                    continue;
                }

                var page = workspace.Project.Pages[pageIndices[n]].Clone();
                var key = $"{workspace.DirectoryPath}|editor|{Guid.NewGuid():N}";
                var data = await Task.Run(() =>
                {
                    using var image = PageRenderer.Render(workspace.Editor, page, source => workspace.LoadSource(source, 2000), (2000, 2000));
                    using var stream = new MemoryStream();
                    image.Save(stream, new PngEncoder { CompressionLevel = PngCompressionLevel.BestSpeed });
                    return stream.ToArray();
                });
                var info = await detection.DetectPanelsAsync(key, 0, data, RightToLeft);
                detection.ClearCache(key);
                var panels = info.IsSplashPage
                    ? []
                    : info.Panels.Select(p => EditorPanel.FromRect(p.X, p.Y, p.Width, p.Height)).ToList();

                // Each page is shown (and can be edited) as soon as it is detected. The page is looked up again, as
                // pages may have been moved, changed or undone meanwhile: a page the user already edited is left alone
                int target = FindUnchangedPage(page, pageIndices[n], overwriteReviewed);
                if (target >= 0)
                {
                    Editor!.Change(() =>
                    {
                        Editor.Pages[target].Panels = panels;
                        Editor.Pages[target].PanelsReviewed = false;
                    });
                    applied++;
                }
            }

            StatusMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorPanelsDetected, applied);
        }
        catch (Exception ex)
        {
            Logger.Error("EditorViewModel: panel detection failed", ex);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
        }
    }

    /// <summary>
    /// The index of the page that was detected, when it still looks the same (layout and panels), preferring its old place
    /// </summary>
    private int FindUnchangedPage(EditorPage detected, int preferredIndex, bool overwriteReviewed)
    {
        if (Editor is not { } editor)
        {
            return -1;
        }

        var layout = LayoutSignature(detected);
        var panels = PanelSignature(detected);
        bool Matches(EditorPage page) => (overwriteReviewed || !page.PanelsReviewed) && page.PanelsReviewed == detected.PanelsReviewed &&
                                         LayoutSignature(page) == layout && PanelSignature(page) == panels;

        if (preferredIndex < editor.Pages.Count && Matches(editor.Pages[preferredIndex]))
        {
            return preferredIndex;
        }

        return editor.Pages.FindIndex(Matches);
    }

    private static string LayoutSignature(EditorPage page)
    {
        var layout = page.Clone();
        layout.Panels = [];
        layout.PanelsReviewed = false;
        layout.Type = null;
        layout.Bookmark = null;
        return JsonSerializer.Serialize(layout, StripWolfJsonContext.Default.EditorPage);
    }

    private static string PanelSignature(EditorPage page) =>
        JsonSerializer.Serialize(new EditorPage { Panels = page.Panels }, StripWolfJsonContext.Default.EditorPage);

    /// <summary>
    /// A panel drawn on the canvas, it follows the selected panel in the reading order (or goes to the end)
    /// </summary>
    public void AddPanel(EditorPanel panel)
    {
        if (!HasPage || panel.Width < EditorGeometry.MinimumPanelSize || panel.Height < EditorGeometry.MinimumPanelSize)
        {
            return;
        }

        int at = SelectedPanelIndex >= 0 ? SelectedPanelIndex + 1 : Panels.Count;
        Editor!.InsertPanel(SelectedPageIndex, panel, at);
        SelectedPanelIndex = at;
    }

    /// <summary>
    /// A panel moved or resized on the canvas
    /// </summary>
    public void UpdatePanel(int panelIndex, EditorPanel panel)
    {
        if (HasPage && panelIndex >= 0 && panelIndex < Panels.Count)
        {
            Editor!.ReplacePanel(SelectedPageIndex, panelIndex, panel);
            SelectedPanelIndex = panelIndex;
        }
    }

    [RelayCommand]
    private void DeletePanel()
    {
        if (HasPage && SelectedPanelIndex >= 0 && SelectedPanelIndex < Panels.Count)
        {
            var index = SelectedPanelIndex;
            Editor!.RemovePanel(SelectedPageIndex, index);
            SelectedPanelIndex = Math.Min(index, Panels.Count - 1);
        }
    }

    [RelayCommand]
    private void MovePanelUp()
    {
        if (HasPage && SelectedPanelIndex > 0)
        {
            var index = SelectedPanelIndex;
            Editor!.MovePanel(SelectedPageIndex, index, index - 1);
            SelectedPanelIndex = index - 1;
        }
    }

    [RelayCommand]
    private void MovePanelDown()
    {
        if (HasPage && SelectedPanelIndex >= 0 && SelectedPanelIndex < Panels.Count - 1)
        {
            var index = SelectedPanelIndex;
            Editor!.MovePanel(SelectedPageIndex, index, index + 1);
            SelectedPanelIndex = index + 1;
        }
    }

    /// <summary>
    /// Moves a panel to another position in the reading order (drag and drop in the panel list)
    /// </summary>
    public void MovePanel(int from, int to)
    {
        if (HasPage && from != to)
        {
            Editor!.MovePanel(SelectedPageIndex, from, to);
            SelectedPanelIndex = Math.Clamp(to, 0, Panels.Count - 1);
        }
    }

    [RelayCommand]
    private void SplitPanelVertically() => SplitSelectedPanel(vertical: true);

    [RelayCommand]
    private void SplitPanelHorizontally() => SplitSelectedPanel(vertical: false);

    private void SplitSelectedPanel(bool vertical)
    {
        if (HasPage && SelectedPanelIndex >= 0 && SelectedPanelIndex < Panels.Count)
        {
            Editor!.SplitPanel(SelectedPageIndex, SelectedPanelIndex, 0.5, vertical);
        }
    }

    [RelayCommand]
    private void MergeWithNextPanel()
    {
        if (HasPage && SelectedPanelIndex >= 0 && SelectedPanelIndex < Panels.Count - 1)
        {
            Editor!.MergePanels(SelectedPageIndex, SelectedPanelIndex, SelectedPanelIndex + 1);
        }
    }

    /// <summary>
    /// Turns the selected rectangle into a polygon (its 4 corners) so the corners can be moved, or a polygon back into
    /// its bounding rectangle
    /// </summary>
    [RelayCommand]
    private void TogglePolygon()
    {
        if (!HasPage || SelectedPanelIndex < 0 || SelectedPanelIndex >= Panels.Count)
        {
            return;
        }

        var panel = Panels[SelectedPanelIndex].Panel;
        var changed = panel.IsPolygon
            ? EditorPanel.FromRect(panel.X, panel.Y, panel.Width, panel.Height)
            : EditorPanel.FromPolygon(panel.Outline);
        Editor!.ReplacePanel(SelectedPageIndex, SelectedPanelIndex, changed);
    }

    [RelayCommand]
    private void SortPanels()
    {
        if (CurrentPage is { } page)
        {
            Editor!.SetPanels(SelectedPageIndex, ComicEditor.SortRows(page.Panels.Select(p => p.Clone()), RightToLeft), reviewed: true);
        }
    }

    [RelayCommand]
    private void ClearPanels()
    {
        if (HasPage)
        {
            Editor!.SetPanels(SelectedPageIndex, [], reviewed: true);
            SelectedPanelIndex = -1;
        }
    }

    /// <summary>
    /// Marks the panels of the page as checked and goes to the next page
    /// </summary>
    [RelayCommand]
    private void ReviewedAndNext()
    {
        if (CurrentPage is { PanelsReviewed: false })
        {
            Editor!.SetReviewed(SelectedPageIndex, true);
        }

        NextPage();
    }

    /// <summary>
    /// Selects the first page whose panels weren't checked yet
    /// </summary>
    [RelayCommand]
    private void GoToFirstUnchecked()
    {
        if (Editor is not { } editor)
        {
            return;
        }

        int index = editor.Pages.FindIndex(page => !page.PanelsReviewed);
        if (index < 0)
        {
            StatusMessage = Loc.Instance.EditorAllChecked;
            return;
        }

        SelectedPageIndex = index;
    }

    partial void OnSelectedPanelIndexChanged(int value) => CanvasChanged?.Invoke(this, EventArgs.Empty);

    partial void OnPageImageChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        if (oldValue is not null)
        {
            // After the canvas switched to the new image
            Dispatcher.UIThread.Post(oldValue.Dispose, DispatcherPriority.Background);
        }
    }

    #endregion

    #region Filters

    private bool _loadingFilters;

    private void LoadFilters(PageFilters filters)
    {
        _filterTimer.Stop();
        _loadingFilters = true;
        try
        {
            Brightness = filters.Brightness;
            Contrast = filters.Contrast;
            Sharpen = filters.Sharpen;
            Grayscale = filters.Grayscale;
            AutoLevels = filters.AutoLevels;
            Despeckle = filters.Despeckle;
        }
        finally
        {
            _loadingFilters = false;
        }
    }

    private PageFilters CurrentFilters => new()
    {
        Brightness = Math.Round(Brightness, 2),
        Contrast = Math.Round(Contrast, 2),
        Sharpen = Math.Round(Sharpen, 1),
        Grayscale = Grayscale,
        AutoLevels = AutoLevels,
        Despeckle = Despeckle
    };

    partial void OnBrightnessChanged(double value) => ApplyFilters();
    partial void OnContrastChanged(double value) => ApplyFilters();
    partial void OnSharpenChanged(double value) => ApplyFilters();
    partial void OnGrayscaleChanged(bool value) => ApplyFilters();
    partial void OnAutoLevelsChanged(bool value) => ApplyFilters();
    partial void OnDespeckleChanged(bool value) => ApplyFilters();

    /// <summary>
    /// Sliders change their value many times while dragged: the filters are applied (one undo step) when they rest
    /// </summary>
    private void ApplyFilters()
    {
        if (_loadingFilters)
        {
            return;
        }

        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void ApplyFiltersNow()
    {
        _filterTimer.Stop();
        if (CurrentPage is not { } page || page.Filters == CurrentFilters)
        {
            return;
        }

        Editor!.SetFilters([SelectedPageIndex], CurrentFilters);
    }

    [RelayCommand]
    private void ApplyFiltersToAllPages()
    {
        if (Editor is { } editor)
        {
            editor.SetFilters(Enumerable.Range(0, editor.Pages.Count), CurrentFilters);
        }
    }

    [RelayCommand]
    private void ResetFilters()
    {
        if (HasPage)
        {
            Editor!.SetFilters([SelectedPageIndex], PageFilters.None);
        }
    }

    #endregion

    #region Save

    /// <summary>
    /// The suggested file name for "save as"
    /// </summary>
    public string SuggestedFileName
    {
        get
        {
            if (Workspace is not { } workspace)
            {
                return "comic.cbz";
            }

            var name = Path.GetFileNameWithoutExtension(workspace.Project.SourcePath);
            var suffix = CurrentScreenPreset.IsAsIs ? Loc.Instance.EditorFileSuffix : CurrentScreenPreset.Name;
            // Preset names contain characters like " which file names can't have
            return SafeName($"{name} ({suffix})") + ".cbz";
        }
    }

    public string SuggestedFolder => Workspace is null ? string.Empty : Path.GetDirectoryName(Workspace.Project.SourcePath) ?? string.Empty;

    public EditorSaveOptions CreateSaveOptions()
    {
        var preset = CurrentScreenPreset;
        var options = preset.Id switch
        {
            ScreenPreset.CustomId => new EditorSaveOptions { MaxWidth = Math.Max(100, CustomWidth), MaxHeight = Math.Max(100, CustomHeight) },
            _ => EditorSaveOptions.ForPreset(preset)
        };
        return options with { Format = SelectedFormat, Quality = Quality, WriteAcbf = WriteAcbf };
    }

    /// <summary>
    /// Adds a "this device" preset with the size of the screen the editor is shown on (portrait)
    /// </summary>
    public void SetThisDeviceSize(int width, int height)
    {
        if (width <= 0 || height <= 0 || ScreenPresets.Any(p => p.Id == ScreenPreset.ThisDeviceId))
        {
            return;
        }

        var preset = new ScreenPreset(ScreenPreset.ThisDeviceId, Loc.Instance.EditorThisDevice, Math.Min(width, height), Math.Max(width, height));
        var selected = CurrentScreenPreset;
        ScreenPresets = [ScreenPresets[0], preset, .. ScreenPresets.Skip(1)];
        OnPropertyChanged(nameof(ScreenPresets));
        SelectedScreenPreset = selected;
    }

    /// <summary>
    /// Saves the comic as a new CBZ (never over the original), optionally adds it to the library
    /// </summary>
    public Task<bool> SaveAsAsync(string outputPath) => SaveCoreAsync(outputPath, null);

    /// <summary>
    /// Saves the comic in the app and copies it to a file without file system path (Android, iPad).
    /// The copy in the app is what is added to the library.
    /// </summary>
    public Task<bool> SaveAsCopyAsync(Func<string, Task> copyTo, string fileName) =>
        SaveCoreAsync(Path.Combine(_editorService.OutputDirectory, Path.GetFileName(fileName)), copyTo);

    /// <summary>
    /// Saves the comic in the app and adds it to the library, for platforms without a save dialog
    /// </summary>
    public Task<bool> SaveInAppAsync()
    {
        AddToLibrary = true;
        return SaveCoreAsync(Path.Combine(_editorService.OutputDirectory, SuggestedFileName), null);
    }

    private async Task<bool> SaveCoreAsync(string outputPath, Func<string, Task>? copyTo)
    {
        if (Workspace is not { } workspace)
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = Loc.Instance.EditorSaving;
        try
        {
            SaveWorkspace();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            await _editorService.SaveAsync(workspace, outputPath, CreateSaveOptions(), new Progress<double>(value => Progress = value));
            if (copyTo is not null)
            {
                await copyTo(outputPath);
            }

            HasUnsavedChanges = false;
            if (AddToLibrary && _libraryService is not null)
            {
                await _libraryService.ImportLocalComicAsync(outputPath);
            }
            else if (copyTo is not null)
            {
                File.Delete(outputPath);
            }

            StatusMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorSaved, Path.GetFileName(outputPath));
            LastSavedPath = File.Exists(outputPath) ? Path.GetFullPath(outputPath) : null;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"EditorViewModel: could not save {outputPath}", ex);
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorSaveFailed, ex.Message);
            StatusMessage = null;
            return false;
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
        }
    }

    #region Komga

    /// <summary>
    /// The Komga libraries the comic can be saved into
    /// </summary>
    public ObservableCollection<EditorKomgaLibraryOption> KomgaLibraries { get; } = [];

    public bool HasKomga => KomgaLibraries.Count > 0;

    [ObservableProperty]
    private EditorKomgaLibraryOption? _selectedKomgaLibrary;

    /// <summary>
    /// The folder of the selected library on this device (e.g. a network share), remembered per library
    /// </summary>
    [ObservableProperty]
    private string? _komgaFolder;

    /// <summary>
    /// The folder inside the library (Komga makes a series of every folder)
    /// </summary>
    [ObservableProperty]
    private string? _komgaSubfolder;

    private async Task LoadKomgaLibrariesAsync()
    {
        if (_settingsService is null || _komgaApiServiceFactory is null || KomgaLibraries.Count > 0)
        {
            return;
        }

        try
        {
            var servers = _settingsService.LoadSettings().Servers;
            foreach (var server in servers)
            {
                try
                {
                    var libraries = await _komgaApiServiceFactory.GetForServer(server).GetLibrariesAsync();
                    foreach (var library in libraries)
                    {
                        KomgaLibraries.Add(new EditorKomgaLibraryOption(server, library, servers.Count > 1 ? $"{server.Name} · {library.Name}" : library.Name));
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warning($"EditorViewModel: could not load the libraries of Komga server {server.Name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"EditorViewModel: could not load the Komga libraries: {ex.Message}");
        }

        OnPropertyChanged(nameof(HasKomga));
        var komga = Workspace?.Project.Komga;
        SelectedKomgaLibrary = KomgaLibraries.FirstOrDefault(o => komga is not null && o.Server.Id == komga.ServerId && o.Library.Id == komga.LibraryId)
                               ?? KomgaLibraries.FirstOrDefault();
    }

    partial void OnSelectedKomgaLibraryChanged(EditorKomgaLibraryOption? value)
    {
        if (value is null)
        {
            return;
        }

        KomgaFolder = _settingsService?.LoadSettings().KomgaLibraryFolders.GetValueOrDefault(value.Key);
        var komga = Workspace?.Project.Komga;
        KomgaSubfolder = komga is not null && komga.ServerId == value.Server.Id && komga.LibraryId == value.Library.Id
            ? komga.RelativeFolder.Replace('/', Path.DirectorySeparatorChar)
            : Workspace?.Project.ComicInfo.Series ?? string.Empty;
    }

    /// <summary>
    /// Remembers the folder of the selected library
    /// </summary>
    public async Task SetKomgaFolderAsync(string folder)
    {
        KomgaFolder = folder;
        if (SelectedKomgaLibrary is { } library && _settingsService is not null)
        {
            await _settingsService.UpdateSettingsAsync(settings => settings.KomgaLibraryFolders[library.Key] = folder);
        }
    }

    /// <summary>
    /// Saves the comic as a new file in the folder of the Komga library and asks Komga to scan the library.
    /// Komga has no upload: its library folder has to be reachable from this device (e.g. a network share).
    /// </summary>
    [RelayCommand]
    private async Task SaveToKomgaAsync()
    {
        if (SelectedKomgaLibrary is not { } target || string.IsNullOrWhiteSpace(KomgaFolder))
        {
            ErrorMessage = Loc.Instance.EditorKomgaChooseFolder;
            return;
        }

        if (!Directory.Exists(KomgaFolder))
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.EditorKomgaFolderMissing, KomgaFolder);
            return;
        }

        var subfolder = string.Join(Path.DirectorySeparatorChar, (KomgaSubfolder ?? string.Empty)
            .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != "." && part != "..")
            .Select(SafeName));
        var folder = Path.Combine(KomgaFolder, subfolder);
        var path = UniquePath(Path.Combine(folder, SuggestedFileName));
        if (!await SaveCoreAsync(path, null))
        {
            return;
        }

        bool scanned = false;
        try
        {
            scanned = await _komgaApiServiceFactory!.GetForServer(target.Server).ScanLibraryAsync(target.Library.Id);
        }
        catch (Exception ex)
        {
            Logger.Warning($"EditorViewModel: could not start the scan of the Komga library {target.Library.Name}: {ex.Message}");
        }

        StatusMessage = string.Format(CultureInfo.CurrentCulture,
            scanned ? Loc.Instance.EditorKomgaSavedScanning : Loc.Instance.EditorKomgaSavedNoScan,
            Path.GetFileName(path), target.Library.Name);
    }

    /// <summary>
    /// A file name that doesn't exist yet: the original comic (and anything else) is never overwritten
    /// </summary>
    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} {i}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }

    #endregion

    partial void OnSelectedScreenPresetChanged(ScreenPreset? value) => OnPropertyChanged(nameof(SuggestedFileName));

    #endregion

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _autosaveTimer.Stop();
        _filterTimer.Stop();
        if (Workspace is { } workspace)
        {
            workspace.Editor.Changed -= OnEditorChanged;
        }

        // The views may still render once (e.g. while the main view switches back to the library): the bitmaps are
        // taken out of the bindings first and disposed afterwards
        foreach (var item in Pages)
        {
            item.Thumbnail = null;
        }

        Pages.Clear();
        Panels.Clear();
        PageImage = null;
        var thumbnails = _thumbnailCache.Values.ToList();
        _thumbnailCache.Clear();
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var bitmap in thumbnails)
            {
                bitmap.Dispose();
            }
        }, DispatcherPriority.Background);
        _thumbnailLock.Dispose();
    }
}
