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
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Core.Editing;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Views;

/// <summary>
/// The comic editor in its own window (desktop). One window per comic: opening a comic that is already being edited
/// brings its window to the front.
/// </summary>
public partial class EditorWindow : Window
{
    private static readonly Dictionary<string, EditorWindow> OpenWindows = new(StringComparer.OrdinalIgnoreCase);
    private string? _comicPath;

    public EditorWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Opens the editor for a comic, resuming an unsaved editor session of it
    /// </summary>
    public static async Task OpenAsync(string comicPath, Window? owner, EditorKomgaContext? komga = null)
    {
        var key = Path.GetFullPath(comicPath);
        if (OpenWindows.TryGetValue(key, out var existing))
        {
            existing.Activate();
            return;
        }

        var services = App.Services;
        if (services is null)
        {
            return;
        }

        var viewModel = CreateViewModel(services);
        var window = new EditorWindow { DataContext = viewModel, _comicPath = key };
        OpenWindows[key] = window;
        viewModel.CloseRequested += (_, _) => window.Close();
        if (owner is not null)
        {
            window.Show(owner);
        }
        else
        {
            window.Show();
        }

        await viewModel.OpenAsync(comicPath, komga: komga);
    }

    internal static EditorViewModel CreateViewModel(IServiceProvider services) =>
        new(services.GetRequiredService<ComicEditorService>(),
            services.GetService<PanelDetectionService>(),
            services.GetService<LibraryService>(),
            services.GetService<SettingsService>(),
            services.GetService<KomgaApiServiceFactory>());

    /// <summary>
    /// Opens the editor for a comic: in its own window on desktops, in the main view on tablets and phones
    /// </summary>
    public static async Task OpenFromAsync(Visual from, string comicPath, EditorKomgaContext? komga = null)
    {
        if (TopLevel.GetTopLevel(from) is Window window)
        {
            await OpenAsync(comicPath, window, komga);
            return;
        }

        if (App.Services is { } services && services.GetService<MainViewModel>() is { } main)
        {
            var editor = CreateViewModel(services);
            main.OpenEditor(editor);
            await editor.OpenAsync(comicPath, komga: komga);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_comicPath is not null)
        {
            OpenWindows.Remove(_comicPath);
        }

        if (DataContext is EditorViewModel viewModel)
        {
            try
            {
                viewModel.Close();
            }
            catch (Exception ex)
            {
                Logger.Warning($"EditorWindow: could not close the editor session: {ex.Message}");
            }

            viewModel.Dispose();
        }
    }
}
