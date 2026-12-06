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
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using StripWolf.Core.Controls;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Views;

/// <summary>
/// The comic editor: page strip, page canvas and the side panel (panels, page, metadata, save).
/// Hosted in its own window on desktops (<see cref="EditorWindow"/>).
/// </summary>
public partial class EditorView : UserControl
{
    private Window? _canvasWindow;

    public EditorView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
    }

    private EditorViewModel? ViewModel => DataContext as EditorViewModel;

    /// <summary>
    /// The canvas that shows the page now: the one in its own window when detached
    /// </summary>
    private EditorCanvas ActiveCanvas => _canvasWindow?.Content as EditorCanvas ?? Canvas;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // "This device" preset: the screen the editor is shown on, in physical pixels
        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            if (topLevel.Screens?.ScreenFromVisual(this) is { } screen)
            {
                ViewModel?.SetThisDeviceSize(screen.Bounds.Width, screen.Bounds.Height);
            }
            else
            {
                ViewModel?.SetThisDeviceSize((int)(topLevel.ClientSize.Width * topLevel.RenderScaling), (int)(topLevel.ClientSize.Height * topLevel.RenderScaling));
            }
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _canvasWindow?.Close();
        _canvasWindow = null;
    }

    #region Layout

    private bool? _isNarrow;

    /// <summary>
    /// Narrow screens (tablets upright, phones): the pages are a strip on top, the page in the middle, the side panel
    /// below it. Wide screens: pages left, page in the middle, side panel right.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        bool narrow = e.NewSize.Width < 1000;
        var sidePanelHeight = new GridLength(Math.Max(220, Math.Round(e.NewSize.Height * 0.36)));
        if (narrow == _isNarrow)
        {
            if (narrow)
            {
                MainGrid.RowDefinitions[2].Height = sidePanelHeight;
            }

            return;
        }

        _isNarrow = narrow;
        if (narrow)
        {
            MainGrid.ColumnDefinitions = new ColumnDefinitions("*");
            MainGrid.RowDefinitions = new RowDefinitions("130,*,220");
            MainGrid.RowDefinitions[2].Height = sidePanelHeight;
            Place(PageList, 0, 0);
            Place(CanvasHost, 1, 0);
            Place(SideTabs, 2, 0);
            PageList.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal });
            ScrollViewer.SetHorizontalScrollBarVisibility(PageList, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(PageList, ScrollBarVisibility.Disabled);
            PageList.Classes.Set("strip", true);
        }
        else
        {
            MainGrid.RowDefinitions = new RowDefinitions("*");
            MainGrid.ColumnDefinitions = new ColumnDefinitions("190,*,360");
            Place(PageList, 0, 0);
            Place(CanvasHost, 0, 1);
            Place(SideTabs, 0, 2);
            PageList.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
            ScrollViewer.SetHorizontalScrollBarVisibility(PageList, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(PageList, ScrollBarVisibility.Auto);
            PageList.Classes.Set("strip", false);
        }
    }

    private static void Place(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
    }

    #endregion

    #region Keyboard

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            HandleKey(viewModel, ActiveCanvas, e);
        }
    }

    /// <summary>
    /// The keyboard shortcuts of the editor, also used by the canvas window
    /// </summary>
    internal static void HandleKey(EditorViewModel viewModel, EditorCanvas canvas, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool inTextBox = e.Source is TextBox;

        switch (e.Key)
        {
            case Key.Z when control && !inTextBox:
                (shift ? viewModel.RedoCommand : viewModel.UndoCommand).Execute(null);
                break;
            case Key.Y when control && !inTextBox:
                viewModel.RedoCommand.Execute(null);
                break;
            case Key.PageDown:
                viewModel.NextPageCommand.Execute(null);
                break;
            case Key.PageUp:
                viewModel.PreviousPageCommand.Execute(null);
                break;
            case Key.Enter when !inTextBox:
                if (!canvas.FinishPolygon() && viewModel.IsCropTool)
                {
                    viewModel.ApplyCropCommand.Execute(null);
                }

                break;
            case Key.Escape:
                if (!canvas.CancelPolygon())
                {
                    viewModel.Tool = EditorTool.Panels;
                }

                break;
            case Key.Back when !inTextBox:
                canvas.CancelPolygon(lastPointOnly: true);
                break;
            case Key.Delete when !inTextBox:
                (control ? viewModel.DeletePageCommand : viewModel.DeletePanelCommand).Execute(null);
                break;
            case Key.R when !inTextBox && !control:
                (shift ? viewModel.RotateLeftCommand : viewModel.RotateRightCommand).Execute(null);
                break;
            case Key.U when !inTextBox && !control:
                viewModel.GoToFirstUncheckedCommand.Execute(null);
                break;
            case Key.N when !inTextBox && !control:
                viewModel.ReviewedAndNextCommand.Execute(null);
                break;
            case Key.V when !inTextBox && !control:
                viewModel.Tool = EditorTool.Panels;
                break;
            case Key.P when !inTextBox && !control:
                viewModel.Tool = EditorTool.Polygon;
                break;
            case Key.C when !inTextBox && !control:
                viewModel.Tool = EditorTool.Crop;
                break;
            case Key.D0 or Key.NumPad0 when !inTextBox:
                canvas.ResetZoom();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    #endregion

    #region Second window for the canvas

    private void OnDetachCanvasClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || _canvasWindow is not null || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var canvas = new EditorCanvas { DataContext = viewModel };
        var window = new Window
        {
            Title = viewModel.Title,
            Content = canvas,
            Width = 900,
            Height = 1100
        };
        window.KeyDown += (_, args) => HandleKey(viewModel, canvas, args);
        window.Closed += (_, _) =>
        {
            _canvasWindow = null;
            viewModel.IsCanvasDetached = false;
        };

        // On another screen when there is one, maximized there
        var current = owner.Screens.ScreenFromWindow(owner);
        var other = owner.Screens.All.FirstOrDefault(screen => !Equals(screen, current));
        if (other is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(other.WorkingArea.X + 40, other.WorkingArea.Y + 40);
            window.Opened += (_, _) => window.WindowState = WindowState.Maximized;
        }

        _canvasWindow = window;
        viewModel.IsCanvasDetached = true;
        window.Show();
    }

    private void OnAttachCanvasClicked(object? sender, RoutedEventArgs e)
    {
        _canvasWindow?.Close();
    }

    #endregion

    #region Save as

    private async void OnChooseKomgaFolderClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel is not { } viewModel || TopLevel.GetTopLevel(this) is not { } topLevel)
            {
                return;
            }

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.Instance.EditorKomgaFolder,
                AllowMultiple = false
            });
            if (folders.Count == 0)
            {
                return;
            }

            var path = folders[0].TryGetLocalPath();
            if (path is null)
            {
                // Android/iOS document folders have no path, files can't be written there with a path
                viewModel.ErrorMessage = Loc.Instance.EditorKomgaFolderNoPath;
                return;
            }

            await viewModel.SetKomgaFolderAsync(path);
        }
        catch (Exception ex)
        {
            Logger.Error("EditorView: could not choose the Komga folder", ex);
        }
    }

    private async void OnSaveAsClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            await SaveAsAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("EditorView: save as failed", ex);
            if (ViewModel is { } viewModel)
            {
                viewModel.ErrorMessage = ex.Message;
            }
        }
    }

    private async Task SaveAsAsync()
    {
        if (ViewModel is not { } viewModel || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        if (!topLevel.StorageProvider.CanSave)
        {
            // No save dialog on this platform: saved in the app and added to the library
            await viewModel.SaveInAppAsync();
            return;
        }

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrEmpty(viewModel.SuggestedFolder))
        {
            startFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(viewModel.SuggestedFolder);
        }

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.Instance.EditorSaveAs,
            SuggestedFileName = viewModel.SuggestedFileName,
            SuggestedStartLocation = startFolder,
            DefaultExtension = "cbz",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CBZ") { Patterns = ["*.cbz"], MimeTypes = ["application/vnd.comicbook+zip"] }]
        });
        if (file is null)
        {
            return;
        }

        var localPath = file.TryGetLocalPath();
        if (localPath is not null)
        {
            await viewModel.SaveAsAsync(localPath);
            return;
        }

        // No file system path (Android, iPad): saved in the app first, then copied to the chosen file
        await viewModel.SaveAsCopyAsync(async source =>
        {
            await using var target = await file.OpenWriteAsync();
            await using var stream = File.OpenRead(source);
            await stream.CopyToAsync(target);
        }, file.Name);
    }

    #endregion
}
