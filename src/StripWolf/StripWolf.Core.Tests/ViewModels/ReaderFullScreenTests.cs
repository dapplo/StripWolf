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

using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// Full screen is the reader's from entering it until it is left: the next comic opens as the last one was read.
/// The comics opened here are not in the library: showing pages needs a running Avalonia application, full screen is decided before.
/// </summary>
public sealed class ReaderFullScreenTests
{
    private static async Task RunAsync(bool useFullScreenWhenReading, Func<ReaderViewModel, Task> test)
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.UseFullScreenWhenReading = useFullScreenWhenReading);
        var panelData = new ComicPanelDataService(host.Reader);
        var panelFix = new PanelFixService(host.Database, host.Reader, panelData, host.KomgaApiServiceFactory, host.Settings);
        var bookmarks = new PageBookmarkService(host.Database, host.KomgaApiServiceFactory, host.Settings);
        var barcodes = new ComicBarcodeService(host.Database, host.Reader, host.Library, host.Settings, host.AppEvents);
        var details = new ComicDetailsService(host.Database, host.Library, barcodes, new ComicLookupService(host.Database, host.Library, host.Settings, barcodes));
        var reader = new ReaderViewModel(host.Library, host.Reader,
            new KomgaSyncService(host.Library, host.KomgaApiServiceFactory, host.Settings, host.Database, bookmarks, new ReadingMarkService(host.Database, host.KomgaApiServiceFactory, host.Settings)), host.KomgaApiServiceFactory,
            new PanelDetectionService(), panelData, panelFix, bookmarks, host.Settings, host.EpubShadowConversion, host.Trial, host.AppEvents,
            new ReaderScreenAwake(new UnsupportedScreenAwakeService(), TimeProvider.System),
            new ComicDetailsViewModel(details, new ExternalLinkService(), new ComicBookCoverViewModel(host.Settings, host.Library, host.Reader, panelFix)));
        await test(reader);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NextComic_KeepsWhatTheReaderChose(bool useFullScreenWhenReading) => RunAsync(useFullScreenWhenReading, async reader =>
    {
        await reader.LoadComicAsync(1, TestContext.Current.CancellationToken);
        Assert.Equal(useFullScreenWhenReading, reader.IsFullScreen);
        reader.ToggleFullScreenCommand.Execute(null);
        // the window follows every change: not even for a moment may it switch while the next comic opens
        var changes = 0;
        reader.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(ReaderViewModel.IsFullScreen) ? 1 : 0;

        await reader.LoadComicAsync(2, TestContext.Current.CancellationToken);

        Assert.Equal(2, reader.ComicId);
        Assert.Equal(!useFullScreenWhenReading, reader.IsFullScreen);
        Assert.Equal(0, changes);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EnteringTheReaderAgain_FollowsTheSetting(bool useFullScreenWhenReading) => RunAsync(useFullScreenWhenReading, async reader =>
    {
        await reader.LoadComicAsync(1, TestContext.Current.CancellationToken);
        reader.ToggleFullScreenCommand.Execute(null);

        await reader.GoBackCommand.ExecuteAsync(null);
        Assert.False(reader.IsFullScreen);

        await reader.LoadComicAsync(2, TestContext.Current.CancellationToken);
        Assert.Equal(useFullScreenWhenReading, reader.IsFullScreen);
    });
}
