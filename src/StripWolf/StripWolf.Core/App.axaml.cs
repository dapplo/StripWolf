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
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Markup.Xaml;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Core.TextRecognition;
using StripWolf.Core.Helping;
using StripWolf.Core.ViewModels;
using StripWolf.Core.Views;
using Microsoft.Extensions.DependencyInjection;
using Avalonia.Platform.Storage;
using System.Threading;

namespace StripWolf;

public partial class App : Application
{
    public static IServiceProvider? Services { get; private set; }

    /// <summary>
    /// Gets the current TopLevel instance.
    /// This is used to access platform services like ILauncher.
    /// </summary>
    public static Avalonia.Controls.TopLevel? TopLevel { get; set; }
    
    /// <summary>
    /// Action to register the platform-specific PDF renderer.
    /// Set this before Initialize() is called if you need a custom renderer (e.g., on Android).
    /// </summary>
    public static Action<IServiceCollection>? RegisterPdfRenderer { get; set; }

    /// <summary>
    /// Action to register the platform-specific off-screen WebView snapshot service.
    /// Set this before Initialize() is called if you need a custom renderer for EPUB pagination.
    /// </summary>
    public static Action<IServiceCollection>? RegisterWebViewSnapshotService { get; set; }

    /// <summary>
    /// Action to register platform-specific network connection inspection.
    /// </summary>
    public static Action<IServiceCollection>? RegisterNetworkConnectionService { get; set; }

    /// <summary>
    /// Action to register the platform-specific fullscreen service.
    /// Set this before Initialize() is called if you need a custom implementation (e.g., on Android).
    /// </summary>
    public static Action<IServiceCollection>? RegisterFullScreenService { get; set; }

    /// <summary>
    /// Custom registration of the text recognition engine (desktop); without it the app reads barcodes only
    /// </summary>
    public static Action<IServiceCollection>? RegisterTextRecognizer { get; set; }

    /// <summary>
    /// Registers "Help a server" (<see cref="ServerHelperService"/> and its view model, desktop); without it the settings don't offer it
    /// </summary>
    public static Action<IServiceCollection>? RegisterServerHelper { get; set; }

    /// <summary>
    /// Action to register the platform-specific service which keeps the screen on while reading.
    /// Without one the device's screen timeout simply applies.
    /// </summary>
    public static Action<IServiceCollection>? RegisterScreenAwakeService { get; set; }

    /// <summary>
    /// Action to register the platform-specific billing service.
    /// Set this before Initialize() is called if you need a custom implementation (e.g., on Android).
    /// </summary>
    public static Action<IServiceCollection>? RegisterBillingService { get; set; }

    /// <summary>
    /// Action to register the platform-specific update installer (the Android build from GitHub installs its own APK).
    /// Without it, updates are offered as a link to the release page.
    /// </summary>
    public static Action<IServiceCollection>? RegisterAppUpdateInstaller { get; set; }

    /// <summary>
    /// Platform specific share sheet (Android, iOS). Without one, <see cref="UnsupportedFileShareService"/> is used.
    /// </summary>
    public static Action<IServiceCollection>? RegisterFileShareService { get; set; }

    /// <summary>
    /// Platform specific service which keeps long work (imports) running in the background, e.g. an Android
    /// foreground service. Without one, <see cref="DefaultBackgroundWorkService"/> is used.
    /// </summary>
    public static Action<IServiceCollection>? RegisterBackgroundWorkService { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private Task _initializationTask = Task.CompletedTask;

    public override void OnFrameworkInitializationCompleted()
    {
        // Set up dependency injection
        var services = new ServiceCollection();
        ConfigureServices(services);
        Services = services.BuildServiceProvider();

        // Only the first instance cleans up (a second desktop instance already exited in Program.Main, see SingleInstance).
        // This must finish before a comic can be opened, otherwise it could delete the temporary directory of an EPUB
        // reading session.
        EpubToCbzConverterService.CleanupTemporaryDirectories();
        
        // Apply saved language settings before creating any UI
        ApplyLanguageSettings();
        ApplyThemeSettings();

        var mainViewModel = Services.GetRequiredService<MainViewModel>();

        if (SingleInstance.IsPrimary)
        {
            var activationManager = Services.GetRequiredService<ActivationManager>();
            activationManager.PathReceived += (path) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                {
                    BringMainWindowToFront();
                    try
                    {
                        await _initializationTask;
                        await mainViewModel.OpenFileAsync(path);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"App: Failed to open forwarded '{path}': {ex.Message}");
                    }
                });
            };
            activationManager.UriReceived += (uri) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                {
                    BringMainWindowToFront();
                    await OpenStripWolfLinkAsync(mainViewModel, uri);
                });
            };
            activationManager.ShowRequested += () => Avalonia.Threading.Dispatcher.UIThread.Post(BringMainWindowToFront);
            activationManager.StartServer();
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = mainViewModel
            };
            App.TopLevel = desktop.MainWindow;

            // Only the window in front keeps the screen on while reading. Android and iOS do this on their own: a
            // screen-on flag only counts while the app is visible.
            if (Services?.GetService<ReaderScreenAwake>() is { } screenAwake)
            {
                desktop.MainWindow.Activated += (_, _) => screenAwake.SetAppActive(true);
                desktop.MainWindow.Deactivated += (_, _) => screenAwake.SetAppActive(false);
            }
            
            // Handle shutdown to delete pending comics.
            // The handler is async void: without cancelling the shutdown the process ended at the first await,
            // so pending deletes were cut off (and the deleted comics came back on the next start).
            var shutdownCleanupDone = false;
            desktop.ShutdownRequested += async (sender, args) =>
            {
                if (shutdownCleanupDone)
                {
                    return;
                }

                args.Cancel = true;
                try
                {
                    // the comics searched for a server go back to it at once instead of after a few minutes
                    var cleanupTask = Task.WhenAll(mainViewModel.OnShutdownAsync(), Services?.GetService<ServerHelperService>()?.StopAsync() ?? Task.CompletedTask);
                    // Never hang on exit
                    await Task.WhenAny(cleanupTask, Task.Delay(TimeSpan.FromSeconds(5)));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"App: Shutdown cleanup failed: {ex.Message}");
                }
                finally
                {
                    if (SingleInstance.IsPrimary)
                    {
                        Services?.GetService<ActivationManager>()?.StopServer();
                        SingleInstance.Release();
                    }

                    shutdownCleanupDone = true;
                    desktop.Shutdown();
                }
            };

            // Handle command line arguments for opening files (or a stripwolf: link) at startup
            if (desktop.Args is { Length: > 0 } && PairingLink.IsStripWolfUri(desktop.Args[0]))
            {
                // A link is never a file: it must not reach OpenFileAsync
                var uri = desktop.Args[0];
                Avalonia.Threading.Dispatcher.UIThread.Post(async () => await OpenStripWolfLinkAsync(mainViewModel, uri));
            }
            else if (desktop.Args is { Length: > 0 })
            {
                // The Linux desktop file passes %u (for the stripwolf: links), files may then arrive as file:// URIs
                var filePath = string.IsNullOrWhiteSpace(desktop.Args[0]) ? desktop.Args[0] : ActivationArguments.ToLocalPath(desktop.Args[0]);
                if (!string.IsNullOrWhiteSpace(filePath))
                {
                    // Run on the UI thread (OpenFileAsync changes view model state which is bound to the UI,
                    // from a Task.Run this failed with an invalid thread exception which was swallowed),
                    // after the main view model finished initializing.
                    Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        try
                        {
                            await _initializationTask;
                            await Task.Delay(500);
                            await mainViewModel.OpenFileAsync(filePath);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"App: Failed to open '{filePath}': {ex.Message}");
                        }
                    });
                }
            }
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activityLifetime)
        {
            activityLifetime.MainViewFactory = () => new MainView
            {
                DataContext = mainViewModel
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            singleViewPlatform.MainView = new MainView
            {
                DataContext = mainViewModel
            };
        }

        // IActivatableLifetime is a platform feature, not something the application lifetime implements: on Android
        // (Avalonia 12 IActivityApplicationLifetime) "ApplicationLifetime is IActivatableLifetime" was always false, so
        // "Open with" brought StripWolf to the front but the file was never opened, and resuming never synced.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
        {
            activatable.Activated += async (s, e) =>
            {
                if (e.Kind == ActivationKind.Background)
                {
                    // Desktop never got this event before (macOS raises it whenever the app becomes active again),
                    // keep the resume sync to the mobile platforms where the app is really suspended.
                    if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
                    {
                        return;
                    }

                    // async void handler: an exception must not crash the app when it is resumed
                    try
                    {
                        await mainViewModel.OnAppResumedAsync();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"App: Resume handling failed: {ex.Message}");
                    }
                }
                else if (e is ProtocolActivatedEventArgs protocolArgs)
                {
                    // A stripwolf: link (Android intent filter, iOS/macOS CFBundleURLTypes). Other URIs are ignored.
                    var uri = protocolArgs.Uri.OriginalString;
                    if (PairingLink.IsStripWolfUri(uri))
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(async () => await OpenStripWolfLinkAsync(mainViewModel, uri));
                    }
                }
                else if (e is FileActivatedEventArgs fileArgs)
                {
                    if (fileArgs.Files is { Count: > 0 })
                    {
                        var firstFile = fileArgs.Files.OfType<IStorageFile>().FirstOrDefault();
                        if (firstFile is not null)
                        {
                            // See above: must run on the UI thread, after initialization
                            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                            {
                                try
                                {
                                    await _initializationTask;
                                    await Task.Delay(500);
                                    await mainViewModel.OpenStorageFileAsync(firstFile);
                                }
                                catch (Exception ex)
                                {
                                    // Console ends up in logcat on Android, Debug output doesn't in a release build
                                    Console.WriteLine($"App: Failed to open activated file: {ex}");
                                }
                            });
                        }
                    }
                }
            };
        }

        _initializationTask = mainViewModel.InitializeAsync();

        base.OnFrameworkInitializationCompleted();
    }
    
    /// <summary>
    /// Shows the pairing confirmation for a stripwolf: link, once the app is initialized (on the UI thread).
    /// </summary>
    private async Task OpenStripWolfLinkAsync(MainViewModel mainViewModel, string uri)
    {
        try
        {
            await _initializationTask;
            await mainViewModel.OpenStripWolfLinkAsync(uri);
        }
        catch (Exception ex)
        {
            // Console ends up in logcat on Android, Debug output doesn't in a release build. The link holds a one-time
            // code: it is not logged.
            Console.WriteLine($"App: Failed to handle a stripwolf: link: {ex.Message}");
        }
    }

    /// <summary>
    /// Shows the main window in front of the other windows, when a file was opened while StripWolf was already running.
    /// </summary>
    private void BringMainWindowToFront()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } mainWindow })
        {
            return;
        }

        if (mainWindow.WindowState == Avalonia.Controls.WindowState.Minimized)
        {
            mainWindow.WindowState = Avalonia.Controls.WindowState.Normal;
        }
        mainWindow.Activate();
    }

    /// <summary>
    /// Apply saved language settings before UI creation
    /// </summary>
    private void ApplyLanguageSettings()
    {
        try
        {
            var settingsService = Services!.GetRequiredService<SettingsService>();
            var settings = settingsService.LoadSettings();
            
            var localizationService = Services!.GetRequiredService<LocalizationService>();
            localizationService.SetLanguage(settings.UseSystemLanguage ? null : settings.LanguageCode);
        }
        catch
        {
            // If settings fail to load, use system default
        }
    }

    private void ApplyThemeSettings()
    {
        try
        {
            var settingsService = Services!.GetRequiredService<SettingsService>();
            ApplyTheme(settingsService.LoadSettings().AppTheme);
            settingsService.SettingsChanged += (_, settings) => ApplyTheme(settings.AppTheme);

            // PDF page quality for the reader and the import
            var pdfRenderer = Services!.GetRequiredService<IPdfRenderer>();
            PdfQuality.Apply(pdfRenderer, settingsService.LoadSettings().PdfPageQuality);
            settingsService.SettingsChanged += (_, settings) => PdfQuality.Apply(pdfRenderer, settings.PdfPageQuality);
        }
        catch
        {
            // If settings fail to load, use system default
        }
    }

    private void ApplyTheme(AppThemePreference theme)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            RequestedThemeVariant = theme switch
            {
                AppThemePreference.Light => ThemeVariant.Light,
                AppThemePreference.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        });
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Register services
        services.AddSingleton<DatabaseService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ICloudLibraryService, CloudLibraryService>();
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<ComicReaderService>();
        services.AddSingleton<PanelDetectionService>();
        services.AddSingleton<ComicPanelDataService>();
        services.AddSingleton<PanelFixService>();
        services.AddSingleton<KomgaApiServiceFactory>();
        services.AddSingleton<ComicConverterService>();
        services.AddSingleton<IExternalLinkService, ExternalLinkService>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<IAppEventsService, AppEventsService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ReaderScreenAwake>();
        services.AddSingleton<TrialService>();
        services.AddSingleton<ActivationManager>();
        services.AddSingleton<StripWolfPairingService>();

        if (RegisterBillingService != null)
        {
            RegisterBillingService(services);
        }

        // Register platform-specific PDF renderer
        // Use the custom registration action if set (e.g., for Android), otherwise default to nothing
        if (RegisterPdfRenderer != null)
        {
            RegisterPdfRenderer(services);
        }

        if (RegisterWebViewSnapshotService != null)
        {
            RegisterWebViewSnapshotService(services);
        }
        else
        {
            services.AddSingleton<IWebViewPaginationService, UnsupportedWebViewSnapshotService>();
        }

        services.AddSingleton<IWebViewSnapshotService>(serviceProvider =>
            serviceProvider.GetRequiredService<IWebViewPaginationService>());
        if (RegisterNetworkConnectionService is not null)
        {
            RegisterNetworkConnectionService(services);
        }
        else
        {
            services.AddSingleton<INetworkConnectionService, DefaultNetworkConnectionService>();
        }
        if (RegisterFullScreenService is not null)
        {
            RegisterFullScreenService(services);
        }
        else
        {
            services.AddSingleton<IFullScreenService, DefaultFullScreenService>();
        }
        if (RegisterScreenAwakeService is not null)
        {
            RegisterScreenAwakeService(services);
        }
        else
        {
            services.AddSingleton<IScreenAwakeService, UnsupportedScreenAwakeService>();
        }
        if (RegisterAppUpdateInstaller is not null)
        {
            RegisterAppUpdateInstaller(services);
        }
        else
        {
            services.AddSingleton<IAppUpdateInstaller, UnsupportedAppUpdateInstaller>();
        }
        if (RegisterFileShareService is not null)
        {
            RegisterFileShareService(services);
        }
        else
        {
            services.AddSingleton<IFileShareService, UnsupportedFileShareService>();
        }
        services.AddSingleton<PdfToCbzConverterService>();
        services.AddSingleton<EpubToCbzConverterService>();
        services.AddSingleton<EpubShadowConversionService>();
        services.AddSingleton<StripWolf.Core.Editing.ComicEditorService>();
        services.AddSingleton<LibraryService>();
        services.AddSingleton<ImportQueueService>();
        if (RegisterBackgroundWorkService is not null)
        {
            RegisterBackgroundWorkService(services);
        }
        else
        {
            services.AddSingleton<IBackgroundWorkService, DefaultBackgroundWorkService>();
        }
        services.AddSingleton<LocalImportService>();
        services.AddSingleton<KomgaSyncService>();
        services.AddSingleton<StripWolfCatalogueService>();
        services.AddSingleton<ServerUploadService>();
        services.AddSingleton<ComicBarcodeService>();
        services.AddSingleton<ComicLookupService>();
        if (RegisterTextRecognizer is not null)
        {
            RegisterTextRecognizer(services);
        }
        else
        {
            services.AddSingleton<ITextRecognizer, UnsupportedTextRecognizer>();
        }
        services.AddSingleton<TextRecognitionService>();
        services.AddSingleton<ComicTextService>();
        services.AddSingleton<ComicDetailsService>();
        RegisterServerHelper?.Invoke(services);

        // Register view models
        services.AddSingleton<ServerUploadViewModel>();
        services.AddSingleton<ComicBarcodeViewModel>();
        services.AddSingleton<ComicLookupViewModel>();
        // one per place that shows a comic's details (library, reader, server books): each has its own book
        services.AddTransient<ComicBookCoverViewModel>();
        services.AddTransient<ComicDetailsViewModel>();
        services.AddSingleton<LibraryViewModel>();
        services.AddSingleton<ReaderViewModel>();
        services.AddSingleton<KomgaViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ActivityViewModel>(sp => new ActivityViewModel(
            sp.GetRequiredService<LibraryViewModel>(),
            sp.GetRequiredService<KomgaViewModel>(),
            sp.GetRequiredService<EpubShadowConversionService>(),
            sp.GetRequiredService<SettingsService>()));
        services.AddSingleton<MainViewModel>();
    }
}
