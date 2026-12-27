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

using System.Text.Json.Serialization;

namespace StripWolf.Core.Models;

/// <summary>
/// Application settings model
/// </summary>
public class AppSettings
{
    public List<KomgaServer> Servers { get; set; } = [];

    public int? ActiveServerId { get; set; }

    /// <summary>
    /// The id the next new Komga server gets. Ids used to be "highest id + 1", deleting the newest server and adding
    /// another one reused its id, and the new server inherited the downloads, pending progress and thumbnails of the old one.
    /// </summary>
    public int NextServerId { get; set; }

    public string? LastOpenedComicPath { get; set; }

    public int? LastOpenedComicId { get; set; }

    public string? ComicsDirectory { get; set; }

    /// <summary>
    /// The preferred language code (e.g., "en", "de", "fr"), or null for system default
    /// </summary>
    public string? LanguageCode { get; set; }

    /// <summary>
    /// Whether to use the system language setting
    /// </summary>
    public bool UseSystemLanguage { get; set; } = true;

    /// <summary>
    /// Behavior when the application starts.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<StartupBehavior>))]
    public StartupBehavior StartupBehavior { get; set; } = StartupBehavior.ContinueWhereLeftOff;

    public bool WasInReader { get; set; }

    public int LastTabIndex { get; set; }

    /// <summary>
    /// Whether the first-run welcome tour has already been completed or skipped.
    /// </summary>
    public bool? HasCompletedWelcomeExperience { get; set; }

    /// <summary>
    /// Whether the user has purchased the unlimited premium unlock.
    /// </summary>
    public bool IsUnlimitedUnlocked { get; set; } = false;

    /// <summary>
    /// Komga books that have been opened (max TrialService.MaxTrialLimit in trial), as "{serverId}:{bookId}"
    /// (see TrialService.GetKomgaViewKey): Komga book ids are alphanumeric strings and two servers can share one.
    /// This replaces the former "permanentViewedKomgaBookIds" (List&lt;int&gt;), which could never be filled because
    /// int.TryParse failed for every real Komga id. It got a new name on purpose: deserializing the old int array
    /// into a string list would throw and reset all settings, an unknown property is simply ignored by the
    /// deserializer (and dropped with the next save).
    /// </summary>
    public List<string> PermanentViewedKomgaBooks { get; set; } = [];

    /// <summary>
    /// Local comic paths/filenames that have been opened (Max 2 per format in trial).
    /// </summary>
    public List<string> PermanentViewedLocalPaths { get; set; } = [];

    /// <summary>
    /// Bookmarks for bookmarked cloud/external folders.
    /// </summary>
    public List<string> CloudFolderBookmarks { get; set; } = [];

    /// <summary>
    /// Preferred reading mode for the comic reader
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ReadingMode>))]
    public ReadingMode PreferredReadingMode { get; set; } = ReadingMode.Normal;

    /// <summary>
    /// Whether two-page mode shows the cover alone, so that the pages side by side face each other as in the book
    /// </summary>
    public bool ShowCoverAlone { get; set; } = true;

    /// <summary>
    /// Whether the reader shows the pages without their white border
    /// </summary>
    public bool CropWhiteBorders { get; set; }

    /// <summary>
    /// Handedness preference for zoomed/guided reading layout
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<Handedness>))]
    public Handedness Handedness { get; set; } = Handedness.RightHanded;

    /// <summary>
    /// Preferred reading direction mode for page order and next/previous controls.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ReadingDirectionMode>))]
    public ReadingDirectionMode PreferredReadingDirectionMode { get; set; } = ReadingDirectionMode.Automatic;

    /// <summary>
    /// Default zoom region size for zoomed reading mode (0.1 to 0.8)
    /// </summary>
    public double DefaultZoomRegionSize { get; set; } = 0.3;

    /// <summary>
    /// Whether to automatically enter fullscreen mode when opening a comic
    /// </summary>
    public bool UseFullScreenWhenReading { get; set; } = false;

    /// <summary>
    /// How many minutes after the last page turn or touch the reader keeps the screen on:
    /// <see cref="Services.ReaderScreenAwake.Off"/> (0) leaves it to the device's screen timeout,
    /// <see cref="Services.ReaderScreenAwake.Always"/> (-1) keeps it on as long as a comic is open
    /// </summary>
    public int KeepScreenOnMinutes { get; set; } = 10;

    /// <summary>
    /// Whether guided reading darkens the part of the zoomed area outside the current panel
    /// </summary>
    public bool DimOutsidePanel { get; set; } = true;

    /// <summary>
    /// Whether a comic with its own panel data (ACBF frames, e.g. saved by the comic editor) opens in guided reading,
    /// whatever the preferred reading mode is
    /// </summary>
    public bool GuidedReadingForPanelData { get; set; } = true;

    /// <summary>
    /// Whether page turning skips the pages that ComicInfo.xml marks as advertisement or preview (pages marked as
    /// deleted are always skipped)
    /// </summary>
    public bool SkipAdvertisementPages { get; set; } = true;

    /// <summary>
    /// Whether a page changed while reading (its type, its panels) is also changed on the StripWolf Server the comic came from; the
    /// last choice in the reader's page editor
    /// </summary>
    public bool SendPageEditsToServer { get; set; } = true;

    /// <summary>
    /// Whether page turning skips the pages a StripWolf Server marks as repeated (<c>skip</c>: a scanner's credit page that an
    /// admin chose to leave out). Only books from a StripWolf Server carry such marks; the files themselves are unchanged.
    /// </summary>
    public bool SkipServerMarkedPages { get; set; } = true;

    /// <summary>
    /// Whether the comic information shows the cover as a 3D book (standing, with its pages and back cover) that the user turns
    /// over with the mouse or a finger. Wide covers (a scan of back and front together) stay flat.
    /// </summary>
    public bool ShowCoversAs3DBooks { get; set; } = true;

    /// <summary>
    /// Theme to use for the application UI.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppThemePreference>))]
    public AppThemePreference AppTheme { get; set; } = AppThemePreference.System;

    /// <summary>
    /// Theme to use when converting EPUB pages into rendered images.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<EpubConversionTheme>))]
    public EpubConversionTheme EpubConversionTheme { get; set; } = EpubConversionTheme.System;

    /// <summary>
    /// Output resolution to use when converting EPUB pages into rendered images.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<EpubOutputResolution>))]
    public EpubOutputResolution EpubOutputResolution { get; set; } = EpubOutputResolution.Low;

    /// <summary>
    /// How PDF pages become images when reading and importing; the default keeps the quality of the PDF
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PdfPageQuality>))]
    public PdfPageQuality PdfPageQuality { get; set; } = PdfPageQuality.Original;

    /// <summary>
    /// How the reader decodes pages, High keeps the quality of the original on screen.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ReaderImageQuality>))]
    public ReaderImageQuality ReaderImageQuality { get; set; } = ReaderImageQuality.High;

    /// <summary>
    /// Controls whether unsupported formats are converted up front or rendered page-by-page while reading.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<UnsupportedFormatHandlingMode>))]
    public UnsupportedFormatHandlingMode UnsupportedFormatHandlingMode { get; set; } = UnsupportedFormatHandlingMode.ConvertOnImport;

    /// <summary>
    /// When enabled, deleting an external comic skips the confirmation and only removes it from the library.
    /// </summary>
    public bool SkipExternalDeleteConfirmation { get; set; }

    /// <summary>
    /// Whether the app reads the ISBN or UPC barcode of local comics in the background (back cover, front cover, pages 2 and 3)
    /// </summary>
    public bool ReadBarcodes { get; set; } = true;

    /// <summary>
    /// Whether the desktop app reads the ISBN printed on the imprint page of local comics without a readable barcode. Off by default:
    /// switching it on downloads the text recognition (<see cref="TextRecognition.TextRecognitionService"/>).
    /// </summary>
    public bool ReadImprintPages { get; set; }

    /// <summary>
    /// Whether the desktop app also reads imprint pages for the StripWolf Server it helps (<see cref="Helping.ServerHelperService"/>):
    /// needs the same download, whatever <see cref="ReadImprintPages"/> says about the own library.
    /// </summary>
    public bool ReadImprintPagesForServer { get; set; }

    /// <summary>
    /// Whether the desktop app also helps a StripWolf Server it reaches over the internet (<see cref="Helping.HomeNetwork"/>). Off by
    /// default: the pages of every comic it searches go through that connection.
    /// </summary>
    public bool HelpServerOverInternet { get; set; }

    /// <summary>Something needs the downloaded text recognition</summary>
    [JsonIgnore]
    public bool NeedsTextRecognition => ReadImprintPages || ReadImprintPagesForServer;

    /// <summary>
    /// Whether local comics are looked up in online catalogues by the ISBN or UPC of their barcode, to fill their empty details. Off
    /// by default: it sends the codes to these catalogues.
    /// </summary>
    public bool LookUpComicDetails { get; set; }

    /// <summary>
    /// The user's own keys for the online catalogues. Never in settings.json: <see cref="Services.SettingsService"/> keeps them in
    /// an encrypted file of their own.
    /// </summary>
    [JsonIgnore]
    public CatalogueKeys CatalogueKeys { get; set; } = new(null, null);

    public List<SectionLayoutSettings> LibrarySections { get; set; } = SectionLayoutSettings.CreateDefaultLibrarySections();

    public List<SectionLayoutSettings> KomgaSections { get; set; } = SectionLayoutSettings.CreateDefaultKomgaSections();

    public int KomgaParallelDownloads { get; set; } = 1;

    public bool AllowMeteredKomgaDownloads { get; set; }

    /// <summary>
    /// How many unread books after the one being read are kept downloaded, for every series read from a server; 0 is off
    /// </summary>
    public int NextBooksToDownload { get; set; }

    /// <summary>
    /// Since when (UTC) downloaded server books are removed from the device once they were read, null is off. The time keeps the
    /// comics that were already read when the option was switched on.
    /// </summary>
    public DateTime? RemoveReadDownloadsSince { get; set; }

    /// <summary>
    /// Number of books to load per page when browsing a Komga series
    /// </summary>
    public int KomgaSeriesPageSize { get; set; } = 20;

    /// <summary>
    /// Maximum number of search results (series and books) returned from Komga search
    /// </summary>
    public int KomgaSearchLimit { get; set; } = 10;

    /// <summary>
    /// Number of items shown in Keep Reading, On Deck, Recently Added Books and Recently Added Series panels
    /// </summary>
    public int KomgaSmartListSize { get; set; } = 10;

    /// <summary>
    /// Whether to synchronize reading progress with Komga
    /// </summary>
    public bool SyncReadProgress { get; set; } = true;

    /// <summary>
    /// Time of the last update check
    /// </summary>
    public DateTime? LastUpdateCheckTime { get; set; }

    /// <summary>
    /// Latest version available from the last update check
    /// </summary>
    public string? LatestAvailableVersion { get; set; }

    // SettingsChanged is raised for every saved change, also for the many which only concern one place (tab index,
    // last opened comic, trial lists). The listeners compare these keys to skip their (sometimes expensive) refresh.
    // Methods, not properties: System.Text.Json would serialize a get-only property into settings.json.

    /// <summary>
    /// Changes when the UI language changes
    /// </summary>
    public string GetLanguageKey() => $"{UseSystemLanguage}|{LanguageCode}";

    /// <summary>
    /// Changes when a server is added, removed or edited (not including the secrets)
    /// </summary>
    public string GetServerListKey() => string.Join(";", Servers.Select(s =>
        $"{s.Id}|{s.Name}|{s.BaseUrl}|{s.HomeUrl}|{s.Username}|{s.BypassSslValidation}|{s.Type}|{s.CustomHeaders.Count}")) + $"#{ActiveServerId}";

    /// <summary>
    /// Changes when a setting which the Komga tab shows changes (except the servers, see <see cref="GetServerListKey"/>)
    /// </summary>
    public string GetKomgaBrowsingKey() =>
        $"{SectionLayoutSettings.GetLayoutKey(KomgaSections)}|{KomgaParallelDownloads}|{KomgaSearchLimit}|{KomgaSmartListSize}|{KomgaSeriesPageSize}";

    /// <summary>
    /// Creates a deep copy of the settings
    /// </summary>
    public AppSettings Clone()
    {
        return new AppSettings
        {
            Servers = Servers.Select(s => new KomgaServer
            {
                Id = s.Id,
                Name = s.Name,
                BaseUrl = s.BaseUrl,
                HomeUrl = s.HomeUrl,
                HomeKeyHash = s.HomeKeyHash,
                Username = s.Username,
                Password = s.Password,
                ApiKey = s.ApiKey,
                CustomHeaders = s.CustomHeaders.Select(h => new KomgaHeader { Name = h.Name, Value = h.Value }).ToList(),
                LastConnected = s.LastConnected,
                // Was missing: the "bypass SSL validation" option was lost on every load/save
                BypassSslValidation = s.BypassSslValidation,
                Type = s.Type
            }).ToList(),
            ActiveServerId = ActiveServerId,
            NextServerId = NextServerId,
            LastOpenedComicPath = LastOpenedComicPath,
            LastOpenedComicId = LastOpenedComicId,
            ComicsDirectory = ComicsDirectory,
            LanguageCode = LanguageCode,
            UseSystemLanguage = UseSystemLanguage,
            StartupBehavior = StartupBehavior,
            WasInReader = WasInReader,
            LastTabIndex = LastTabIndex,
            HasCompletedWelcomeExperience = HasCompletedWelcomeExperience,
            IsUnlimitedUnlocked = IsUnlimitedUnlocked,
            PermanentViewedKomgaBooks = PermanentViewedKomgaBooks.ToList(),
            PermanentViewedLocalPaths = PermanentViewedLocalPaths.ToList(),
            CloudFolderBookmarks = CloudFolderBookmarks.ToList(),
            AppTheme = AppTheme,
            PreferredReadingMode = PreferredReadingMode,
            ShowCoverAlone = ShowCoverAlone,
            CropWhiteBorders = CropWhiteBorders,
            Handedness = Handedness,
            PreferredReadingDirectionMode = PreferredReadingDirectionMode,
            DefaultZoomRegionSize = DefaultZoomRegionSize,
            UseFullScreenWhenReading = UseFullScreenWhenReading,
            KeepScreenOnMinutes = KeepScreenOnMinutes,
            DimOutsidePanel = DimOutsidePanel,
            GuidedReadingForPanelData = GuidedReadingForPanelData,
            SkipAdvertisementPages = SkipAdvertisementPages,
            SendPageEditsToServer = SendPageEditsToServer,
            SkipServerMarkedPages = SkipServerMarkedPages,
            ShowCoversAs3DBooks = ShowCoversAs3DBooks,
            EpubConversionTheme = EpubConversionTheme,
            EpubOutputResolution = EpubOutputResolution,
            PdfPageQuality = PdfPageQuality,
            ReaderImageQuality = ReaderImageQuality,
            UnsupportedFormatHandlingMode = UnsupportedFormatHandlingMode,
            SkipExternalDeleteConfirmation = SkipExternalDeleteConfirmation,
            ReadBarcodes = ReadBarcodes,
            ReadImprintPages = ReadImprintPages,
            ReadImprintPagesForServer = ReadImprintPagesForServer,
            HelpServerOverInternet = HelpServerOverInternet,
            LookUpComicDetails = LookUpComicDetails,
            CatalogueKeys = CatalogueKeys,
            LibrarySections = LibrarySections.Select(section => section.Clone()).ToList(),
            KomgaSections = KomgaSections.Select(section => section.Clone()).ToList(),
            KomgaParallelDownloads = KomgaParallelDownloads,
            AllowMeteredKomgaDownloads = AllowMeteredKomgaDownloads,
            NextBooksToDownload = NextBooksToDownload,
            RemoveReadDownloadsSince = RemoveReadDownloadsSince,
            KomgaSeriesPageSize = KomgaSeriesPageSize,
            KomgaSearchLimit = KomgaSearchLimit,
            KomgaSmartListSize = KomgaSmartListSize,
            SyncReadProgress = SyncReadProgress,
            LastUpdateCheckTime = LastUpdateCheckTime,
            LatestAvailableVersion = LatestAvailableVersion
        };
    }
}
