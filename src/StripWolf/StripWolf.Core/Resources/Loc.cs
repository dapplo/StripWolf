using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;
using StripWolf.Core.Models;

namespace StripWolf.Core.Resources;

/// <summary>
/// Provides localized strings for the UI. Bind to this class in XAML.
/// </summary>
public class Loc : INotifyPropertyChanged
{
    private static readonly ResourceManager ResourceManager = new("StripWolf.Core.Resources.Strings", typeof(Loc).Assembly);
    private static readonly Loc _instance = new();

    public static Loc Instance => _instance;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Call this when the culture changes to refresh all bindings
    /// </summary>
    public void RefreshLocalization()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private string GetString([CallerMemberName] string? key = null)
    {
        if (key == null) return string.Empty;
        try
        {
            return ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;
        }
        catch
        {
            return key;
        }
    }

    // Main Titles
    public string Settings => GetString();
    public string Library => GetString();
    public string Komga => GetString();
    public string Activity => GetString();
    public string Reader => GetString();
    public string Refresh => GetString();

    // Navigation
    public string Back => GetString();
    public string Home => GetString();
    public string WelcomeExperienceBack => GetString();
    public string WelcomeExperienceNext => GetString();
    public string WelcomeExperienceSkip => GetString();
    public string WelcomeExperienceFinish => GetString();

    // Settings Sections
    public string LanguageSettings => GetString();
    public string UiSettings => GetString();
    public string LibrarySettings => GetString();
    public string KomgaSettings => GetString();
    public string ReadingSettings => GetString();
    public string SectionLayout => GetString();
    public string ServerConfiguration => GetString();
    public string AuthenticationTitle => GetString();
    public string ApiKeyTitle => GetString();
    public string Or => GetString();
    public string UsernamePasswordTitle => GetString();
    public string About => GetString();
    public string KomgaServers => GetString();
    public string KomgaBrowsingAndDownloads => GetString();
    public string SupportMe => GetString();

    // Setting Labels
    public string Language => GetString();
    public string StartupBehavior => GetString();
    public string DefaultReadingMode => GetString();
    public string DefaultReadingDirection => GetString();
    public string Handedness => GetString();
    public string UseFullScreenWhenReading => GetString();
    public string DimOutsidePanel => GetString();
    public string AppTheme => GetString();
    public string EpubConversionTheme => GetString();
    public string EpubOutputResolution => GetString();
    public string UnsupportedFormatHandling => GetString();
    public string KomgaParallelDownloads => GetString();
    public string KomgaSeriesPageSize => GetString();
    public string KomgaSearchLimit => GetString();
    public string KomgaSmartListSize => GetString();
    public string AllowMeteredKomgaDownloads => GetString();
    public string SkipExternalDeleteConfirmation => GetString();
    public string Name => GetString();
    public string ServerUrl => GetString();
    public string Username => GetString();
    public string Password => GetString();
    public string CustomHttpHeaders => GetString();

    // Setting Values / Options
    public string ContinueWhereLeftOff => GetString();
    public string LibraryView => GetString();
    public string ReadingModeNormal => GetString();
    public string ReadingModeZoomed => GetString();
    public string ReadingModeContinuous => GetString();
    public string ReadingModeContinuousTitle => GetString();
    public string ReadingModeContinuousDescription => GetString();
    public string ShowCoverAlone => GetString();
    public string ShowCoverAloneEnabled => GetString();
    public string ShowCoverAloneDisabled => GetString();
    public string ShowCoverAloneDescription => GetString();
    public string CropWhiteBorders => GetString();
    public string CropWhiteBordersEnabled => GetString();
    public string CropWhiteBordersDisabled => GetString();
    public string CropWhiteBordersDescription => GetString();
    public string ReadingModeGuided => GetString();
    public string ReadingDirectionAutomatic => GetString();
    public string ReadingDirectionLeftToRight => GetString();
    public string ReadingDirectionRightToLeft => GetString();
    public string ReadingDirectionLeftToRightReversedPages => GetString();
    public string ReadingDirectionRightToLeftReversedPages => GetString();
    public string HandednessRight => GetString();
    public string HandednessLeft => GetString();
    public string ThemeSystem => GetString();
    public string ThemeLight => GetString();
    public string ThemeDark => GetString();
    public string ResolutionLow => GetString();
    public string ResolutionMedium => GetString();
    public string ResolutionHigh => GetString();
    public string UnsupportedFormatHandlingConvertOnImport => GetString();
    public string UnsupportedFormatHandlingConvertWhileReading => GetString();
    public string UseFullScreenWhenReadingEnabled => GetString();
    public string UseFullScreenWhenReadingDisabled => GetString();
    public string DimOutsidePanelEnabled => GetString();
    public string DimOutsidePanelDisabled => GetString();
    public string SkipExternalDeleteConfirmationEnabled => GetString();
    public string SkipExternalDeleteConfirmationDisabled => GetString();
    public string AllowMeteredKomgaDownloadsEnabled => GetString();
    public string AllowMeteredKomgaDownloadsDisabled => GetString();
    public string Shown => GetString();
    public string Hidden => GetString();
    public string Expanded => GetString();
    public string Collapsed => GetString();
    public string Browsing => GetString();
    public string Edit => GetString();
    public string Delete => GetString();
    public string Cancel => GetString();

    // Setting Hints
    public string LanguageDescription => GetString();
    public string StartupBehaviorHint => GetString();
    public string ReadingModeNormalDescription => GetString();
    public string ReadingModeZoomedDescription => GetString();
    public string ReadingModeGuidedDescription => GetString();
    public string ReadingDirectionDescription => GetString();
    public string HandednessDescription => GetString();
    public string UseFullScreenWhenReadingDescription => GetString();
    public string KeepScreenOn => GetString();
    public string KeepScreenOnOff => GetString();
    public string KeepScreenOnMinutesOption => GetString();
    public string KeepScreenOnAlways => GetString();
    public string KeepScreenOnDescription => GetString();
    public string DimOutsidePanelDescription => GetString();
    public string GuidedReadingForPanelData => GetString();
    public string GuidedReadingForPanelDataDescription => GetString();
    public string PdfPageQuality => GetString();
    public string PdfPageQualityOriginal => GetString();
    public string PdfPageQualityHigh => GetString();
    public string PdfPageQualityStandard => GetString();
    public string PdfPageQualityDescription => GetString();
    public string SkipAdvertisementPages => GetString();
    public string SkipAdvertisementPagesEnabled => GetString();
    public string SkipAdvertisementPagesDisabled => GetString();
    public string SkipAdvertisementPagesDescription => GetString();
    public string SkipServerMarkedPages => GetString();
    public string SkipServerMarkedPagesEnabled => GetString();
    public string SkipServerMarkedPagesDisabled => GetString();
    public string SkipServerMarkedPagesDescription => GetString();
    public string ShowCoversAs3DBooks => GetString();
    public string ShowCoversAs3DBooksEnabled => GetString();
    public string ShowCoversAs3DBooksDisabled => GetString();
    public string ShowCoversAs3DBooksDescription => GetString();
    public string TurnBookHint => GetString();
    public string ShowBookFullScreen => GetString();
    public string AppThemeDescription => GetString();
    public string EpubConversionThemeDescription => GetString();
    public string EpubOutputResolutionDescription => GetString();
    public string UnsupportedFormatHandlingDescription => GetString();
    public string KomgaParallelDownloadsDescription => GetString();
    public string KomgaSeriesPageSizeDescription => GetString();
    public string KomgaSearchLimitDescription => GetString();
    public string KomgaSmartListSizeDescription => GetString();
    public string AllowMeteredKomgaDownloadsDescription => GetString();
    public string NextBooks => GetString();
    public string NextBooksOff => GetString();
    public string NextBooksOne => GetString();
    public string NextBooksOption => GetString();
    public string NextBooksDescription => GetString();
    public string RemoveReadDownloadsEnabled => GetString();
    public string RemoveReadDownloadsDisabled => GetString();
    public string RemoveReadDownloadsDescription => GetString();
    public string SkipExternalDeleteConfirmationDescription => GetString();
    public string SectionLayoutDescription => GetString();
    public string AppDescription => GetString();
    public string ProjectOnGitHub => GetString();
    public string DonateWithPayPal => GetString();
    public string DonateWithKoFi => GetString();
    public string AddServerHint => GetString();
    public string ApiKeyHint => GetString();
    public string CustomHeadersHint => GetString();

    // Library View
    public string SearchPlaceholder => GetString();
    public string SearchResults => GetString();
    public string SeriesResults => GetString();
    public string BookResults => GetString();
    public string NoResults => GetString();
    public string NoComicsFound => GetString();
    public string Sort => GetString();
    public string SyncReadProgress => GetString();
    public string SyncReadProgressEnabled => GetString();
    public string SyncReadProgressDisabled => GetString();
    public string SyncReadProgressDescription => GetString();
    public string KomgaSyncStatus => GetString();
    public string SetAsBrowsingServer => GetString();
    public string ConfirmDeleteServer => GetString();
    public string ConfirmDeleteServerMessage => GetString();
    public string ImportComic => GetString();
    public string ImportFolder => GetString();
    public string OpenFolder => GetString();
    public string Importing => GetString();
    public string NoNewComics => GetString();
    public string NoNewComicsHint => GetString();
    public string ConfirmExternalDelete => GetString();
    public string ConfirmExternalDeleteMessage => GetString();
    public string RemoveFromLibraryKeepFile => GetString();
    public string DeletePermanently => GetString();

    // Section Keys
    public string SectionContinueReading => GetString();
    public string SectionNewComics => GetString();
    public string SectionFavorites => GetString();
    public string WantToRead => GetString();
    public string WantToReadSeries => GetString();
    public string SetAside => GetString();
    public string SetSeriesAside => GetString();
    public string SetAsideHint => GetString();
    public string ReadingHistory => GetString();
    public string HistoryEmpty => GetString();
    public string HistoryPage => GetString();
    public string HistoryPages => GetString();
    public string HistoryFinished => GetString();
    public string HistoryClear => GetString();
    public string HistoryClearQuestion => GetString();
    public string HistoryRemove => GetString();
    public string HistoryRemoveFailed => GetString();
    public string HistoryShowMore => GetString();
    public string Today => GetString();
    public string Yesterday => GetString();
    public string SectionSeries => GetString();
    public string SectionRead => GetString();
    public string SectionKeepReading => GetString();
    public string SectionOnDeck => GetString();
    public string SectionRecentlyAddedBooks => GetString();
    public string SectionRecentlyAddedSeries => GetString();
    public string SectionLibraries => GetString();
    public string SectionReadLists => GetString();
    public string SeriesDescription => GetString();
    public string KomgaHome => GetString();

    // Comic Info & Metadata
    public string ComicInformation => GetString();
    public string Title => GetString();
    public string Series => GetString();
    public string Number => GetString();
    public string Pages => GetString();
    public string Format => GetString();
    public string FileSize => GetString();
    public string Summary => GetString();
    public string SummaryPlaceholder => GetString();
    public string Writer => GetString();
    public string Creators => GetString();
    public string Publisher => GetString();
    public string Genre => GetString();
    public string Tags => GetString();
    public string NotConvertedYet => GetString();
    public string PagesDisplay => GetString();
    public string TotalPagesDisplay => GetString();
    public string ComicCountDisplay => GetString();
    public string ReadCountDisplay => GetString();
    public string LoadMoreSeries => GetString();
    public string LoadMoreBooks => GetString();

    // Actions
    public string ReadNow => GetString();
    public string ConvertNow => GetString();
    public string Converting => GetString();
    public string Favorite => GetString();
    public string MarkRead => GetString();
    public string EditMetadata => GetString();
    public string DeleteComic => GetString();
    public string SaveChanges => GetString();
    public string Undo => GetString();
    public string Deleting => GetString();
    public string DeleteStatusSingle => GetString();
    public string DeleteStatusPlural => GetString();
    public string DeleteActionUndo => GetString();
    public string DeleteActionUndoMultiple => GetString();
    public string ViewSeriesOnKomga => GetString();
    public string OpenBookOnline => GetString();
    public string OpenSeriesOnline => GetString();
    public string ReadNowAction => GetString();
    public string MarkReadAction => GetString();
    public string DeleteComicAction => GetString();
    public string Show => GetString();
    public string Hide => GetString();
    public string ContinueReadingAction => GetString();
    public string HandednessAction => GetString();
    public string ReadingDirectionAction => GetString();
    public string ShowComicInfo => GetString();
    public string AddServer => GetString();
    public string ShowHidePassword => GetString();
    public string HeaderName => GetString();
    public string Value => GetString();
    public string AddHeader => GetString();
    public string Save => GetString();
    public string TestConnection => GetString();
    public string ConfigureServer => GetString();
    public string NotConnected => GetString();
    public string AddToReadList => GetString();
    public string Download => GetString();
    public string DownloadSeries => GetString();

    // Reader View
    public string ReadingModeNormalTitle => GetString();
    public string ReadingModeZoomedTitle => GetString();
    public string ReadingModeGuidedTitle => GetString();
    public string FitMode => GetString();
    public string FullScreen => GetString();
    public string EndOfComic => GetString();
    public string EndOfComicQuestion => GetString();
    public string GuidedReadingHintTitle => GetString();
    public string GuidedReadingHintMessage => GetString();
    public string GuidedReadingHintAccept => GetString();
    public string GuidedReadingHintDecline => GetString();
    public string KomgaSyncPromptTitle => GetString();
    public string KomgaSyncPromptMessage => GetString();
    public string KomgaSyncPromptAccept => GetString();
    public string KomgaSyncPromptDecline => GetString();
    public string OpenNextInSeries => GetString();
    public string NoNextComic => GetString();
    public string BackToLibrary => GetString();
    public string TwoPageMode => GetString();
    public string SaveOriginalPage => GetString();

    // Activity View
    public string Downloads => GetString();
    public string PauseAll => GetString();
    public string ResumeAll => GetString();
    public string RetryFailed => GetString();
    public string CancelAll => GetString();
    public string Downloading => GetString();
    public string Queued => GetString();
    public string Failed => GetString();
    public string Imports => GetString();
    public string EpubConversions => GetString();
    public string PagesReady => GetString();
    public string Waiting => GetString();
    public string ImportNotificationTitle => GetString();
    public string ImportSummary => GetString();
    public string ImportSummaryFailed => GetString();
    public string ImportSourceUnavailable => GetString();
    public string ClearFinishedImports => GetString();
    public string ShowAllImports => GetString();
    public string NoServersConfigured => GetString();

    // Errors
    public string Error => GetString();
    public string FailedToLoad => GetString();
    public string FailedToDownload => GetString();
    public string FailedToConnect => GetString();

    // Placeholders
    public string ApiKeyPlaceholder => GetString();
    public string UsernamePlaceholder => GetString();
    public string PasswordPlaceholder => GetString();

    public string BypassSslValidation => GetString();
    public string BypassSslValidationHint => GetString();
    public string HomeAddressLabel => GetString();
    public string HomeAddressHint => GetString();
    public string InvalidHomeAddress => GetString();
    public string HomeAddressReached => GetString();
    public string HomeAddressNotReached => GetString();
    public string HomeAddressOtherServer => GetString();
    public string HomeAddressNotSupported => GetString();

    // Update Checker
    public string NewerVersionAvailable => GetString();
    public string CheckForUpdates => GetString();
    public string UpdateAvailable => GetString();
    public string UpdatePopupMessage => GetString();
    public string BringMeThere => GetString();
    public string InstallUpdate => GetString();
    public string UpdatePopupMessageInstall => GetString();
    public string UpdateDownloading => GetString();
    public string UpdateReadyToInstall => GetString();
    public string UpdateDownloadFailed => GetString();
    public string UpdateNoDownloadFound => GetString();
    public string UpdateStatusChecking => GetString();
    public string UpdateStatusUpToDate => GetString();
    public string UpdateStatusCheckFailed => GetString();
    public string UpdateStatusConnectionError => GetString();
    public string Ok => GetString();

    // Reader errors
    public string ReaderErrorLoadComic => GetString();
    public string ReaderErrorLoadPage => GetString();
    public string ReaderErrorNotReadable => GetString();
    public string ReaderPreparingFirstPage => GetString();
    public string ReaderPreparingPages => GetString();
    public string ReaderNoPages => GetString();

    // Import
    public string SelectComicFiles => GetString();
    public string ComicFilesFilter => GetString();
    public string PdfFilesFilter => GetString();
    public string AllFilesFilter => GetString();
    public string ImportFailed => GetString();
    public string NotAComicFile => GetString();

    // Welcome Experience
    public string WelcomeExperience => GetString();
    public string WelcomeExperienceProgress => GetString();
    public string WelcomeExperienceIntroTitle => GetString();
    public string WelcomeExperienceIntroDescription => GetString();
    public string WelcomeExperienceQuickSetup => GetString();
    public string WelcomeExperienceQuickSetupHint => GetString();
    public string WelcomeExperienceLicenseRequired => GetString();
    public string WelcomeExperienceReviewLicense => GetString();
    public string WelcomeExperienceLicenseAccepted => GetString();
    public string WelcomeExperienceLicenseTitle => GetString();
    public string WelcomeExperienceLicenseSummary => GetString();
    public string WelcomeExperienceLicenseAsIs => GetString();
    public string WelcomeExperienceOpenGplLink => GetString();
    public string WelcomeExperienceDecline => GetString();
    public string WelcomeExperienceAcceptLicense => GetString();
    public string WelcomeExperienceLibraryTitle => GetString();
    public string WelcomeExperienceLibraryDescription => GetString();
    public string WelcomeExperienceImportTitle => GetString();
    public string WelcomeExperienceImportDescription => GetString();
    public string WelcomeExperienceKomgaTitle => GetString();
    public string WelcomeExperienceKomgaDescription => GetString();
    public string WelcomeExperienceActivityTitle => GetString();
    public string WelcomeExperienceActivityDescription => GetString();
    public string WelcomeExperienceSettingsTitle => GetString();
    public string WelcomeExperienceSettingsDescription => GetString();
    public string WelcomeExperienceSupportTitle => GetString();
    public string WelcomeExperienceSupportDescription => GetString();
    public string WelcomeExperienceSupportCta => GetString();
    public string WelcomeExperienceLibraryHint => GetString();
    public string WelcomeExperienceImportHint => GetString();
    public string WelcomeExperienceImportPointer => GetString();
    public string WelcomeExperienceKomgaHint => GetString();
    public string WelcomeExperienceActivityHint => GetString();
    public string WelcomeExperienceSettingsHint => GetString();
    public string WelcomeExperienceSupportHint => GetString();

    // Google Play Store Trial limits and stats translations
    public string TrialUnlockPremiumFeatures => GetString();
    public string TrialReachedLimitsDesc => GetString();
    public string TrialUnlimitedLocalImports => GetString();
    public string TrialUnlimitedKomga => GetString();
    public string TrialStatsDashboard => GetString();
    public string TrialSupportsDevelopment => GetString();
    public string TrialUnlockButton => GetString();
    public string TrialKeepTesting => GetString();
    public string TrialLimitReachedError => GetString();
    public string TrialEdition => GetString();
    public string TrialUpgradeDesc => GetString();
    public string TrialLocked => GetString();
    public string TrialKomgaLimitsDesc => GetString();
    public string TrialLocalLimitsTitle => GetString();
    public string TrialPremiumEdition => GetString();
    public string TrialAllFeaturesUnlocked => GetString();
    public string TrialUnlocked => GetString();
    public string TrialPersonalReadingStats => GetString();
    public string TrialLicenceAndStats => GetString();
    public string TrialViews => GetString();
    public string TrialPagesRead => GetString();
    public string TrialComicsOpened => GetString();
    public string TrialLocalImports => GetString();
    public string TrialKomgaDownloads => GetString();
    public string TrialKomgaServerIntegration => GetString();

    // Komga sync state, the comic stores a RemoteSyncState code
    public string KomgaSyncPending => GetString();
    public string KomgaSyncSynced => GetString();
    public string KomgaSyncUpdatedFromKomga => GetString();
    public string KomgaSyncInSync => GetString();
    public string KomgaSyncServerNotFound => GetString();
    public string KomgaSyncNetworkError => GetString();
    public string KomgaSyncFailed => GetString();
    public string KomgaFileReplaced => GetString();
    public string KomgaFileReplacedShort => GetString();
    public string UpdateFromKomga => GetString();
    public string UpdatingFromKomga => GetString();
    public string UpdateFromKomgaFailed => GetString();
    public string KomgaBookNotOnServer => GetString();

    /// <summary>
    /// The text shown for a Komga sync state, null when the comic was never synced
    /// </summary>
    public string? GetKomgaSyncStateText(RemoteSyncState state) => state switch
    {
        RemoteSyncState.Pending => KomgaSyncPending,
        RemoteSyncState.Synced => KomgaSyncSynced,
        RemoteSyncState.UpdatedFromServer => KomgaSyncUpdatedFromKomga,
        RemoteSyncState.InSync => KomgaSyncInSync,
        RemoteSyncState.ServerNotFound => KomgaSyncServerNotFound,
        RemoteSyncState.NetworkError => KomgaSyncNetworkError,
        RemoteSyncState.Failed => KomgaSyncFailed,
        _ => null
    };

    // Reader image quality
    public string ReaderImageQuality => GetString();
    public string ReaderImageQualityDescription => GetString();
    public string ReaderImageQualityHigh => GetString();
    public string ReaderImageQualityOriginal => GetString();
    public string ReaderImageQualitySaveMemory => GetString();

    // Texts which were hard-coded in English before
    public string StreamingFile => GetString();
    public string ImportFailedForFile => GetString();
    public string WaitingToConvertEpub => GetString();
    public string ConvertingEpubProgress => GetString();
    public string ConvertFailedForComic => GetString();
    public string FailedToReadFolder => GetString();
    public string ActionFailed => GetString();
    public string UpdateReadStatusFailed => GetString();
    public string UpdateFavoriteFailed => GetString();
    public string ServerNameAndUrlRequired => GetString();
    public string ServerCredentialsRequired => GetString();
    public string ServerUrlRequired => GetString();
    public string ConnectionFailedWithReason => GetString();
    public string ConnectionErrorWithReason => GetString();
    public string SaveServerFailed => GetString();
    public string DeleteServerFailed => GetString();
    public string SetBrowsingServerFailed => GetString();
    public string SwitchKomgaServerFailed => GetString();
    public string KomgaInitFailed => GetString();
    public string KomgaLoadLibrariesFailed => GetString();
    public string KomgaLoadSeriesFailed => GetString();
    public string KomgaOfflineCatalogue => GetString();
    public string KomgaLoadBooksFailed => GetString();
    public string KomgaLoadReadListsFailed => GetString();
    public string KomgaLoadReadListBooksFailed => GetString();
    public string KomgaNoReadLists => GetString();
    public string KomgaImportFailedForFile => GetString();
    public string DownloadPausedNoConnection => GetString();
    public string DownloadFailedAfterRetries => GetString();
    public string ReaderPreparingNextPage => GetString();
    public string ReaderPreparingRequestedPage => GetString();
    public string SelectComicFolder => GetString();
    public string ConnectionTestNotConfigured => GetString();
    public string ConnectionTestCancelled => GetString();
    public string ConnectionTestTimedOut => GetString();
    public string KomgaServerNeedsUpdate => GetString();
    public string KomgaServerNeedsUpdateWithVersion => GetString();
    public string KomgaDownloadHttpError => GetString();
    public string KomgaDownloadTimedOut => GetString();
    public string KomgaDownloadEmptyChunk => GetString();
    public string ReportIssue => GetString();
    public string ServerNamePlaceholder => GetString();
    public string DownloadSkipsExisting => GetString();
    public string DownloadAllMissing => GetString();
    public string DownloadUnreadMissing => GetString();
    public string LoadingKomga => GetString();
    public string LoadingReadLists => GetString();
    public string ApplySeriesNameToAll => GetString();
    public string SeriesNameLabel => GetString();
    public string ResetToFolderName => GetString();
    public string ImportFolderSeriesHint => GetString();
    public string ImportAction => GetString();
    public string ChooseSeriesDownloadFor => GetString();
    public string ChooseReadListFor => GetString();
    public string Completed => GetString();
    public string Books => GetString();
    public string LoadMoreReadLists => GetString();
    public string FailedToOpenDirectory => GetString();
    public string ConnectionFailed => GetString();
    public string ConnectionSuccessful => GetString();
    public string TestingConnection => GetString();
    public string InvalidUrl => GetString();
    public string NoSupportedFilesFound => GetString();
    public string ConvertingEpub => GetString();

    // Comic editor
    public string DetailsKeptInApp => GetString();
    public string ReleaseDate => GetString();
    public string EditorEditComic => GetString();
    public string EditorWindowTitle => GetString();
    public string EditorOpening => GetString();
    public string EditorResumed => GetString();
    public string EditorOpenFailed => GetString();
    public string EditorRedo => GetString();
    public string EditorRotateLeft => GetString();
    public string EditorRotateRight => GetString();
    public string EditorRotate180 => GetString();
    public string EditorCombine => GetString();
    public string EditorCombineTip => GetString();
    public string EditorSplit => GetString();
    public string EditorSplitTip => GetString();
    public string EditorMovePageLeft => GetString();
    public string EditorMovePageRight => GetString();
    public string EditorDeletePage => GetString();
    public string EditorToolPanels => GetString();
    public string EditorToolPanelsTip => GetString();
    public string EditorToolPolygon => GetString();
    public string EditorToolPolygonTip => GetString();
    public string EditorToolCrop => GetString();
    public string EditorToolCropTip => GetString();
    public string EditorDetachCanvas => GetString();
    public string EditorDetachCanvasTip => GetString();
    public string EditorCanvasDetached => GetString();
    public string EditorAttachCanvas => GetString();
    public string EditorCombinedPage => GetString();
    public string EditorTabPanels => GetString();
    public string EditorTabPage => GetString();
    public string EditorTabMetadata => GetString();
    public string EditorTabSave => GetString();
    public string EditorPanelsHint => GetString();
    public string EditorDetectPage => GetString();
    public string EditorDetectAll => GetString();
    public string EditorSortPanels => GetString();
    public string EditorClearPanels => GetString();
    public string EditorPanelsReviewed => GetString();
    public string EditorReviewedNext => GetString();
    public string EditorPanelEarlier => GetString();
    public string EditorPanelLater => GetString();
    public string EditorSplitPanelVertically => GetString();
    public string EditorSplitPanelHorizontally => GetString();
    public string EditorMergePanels => GetString();
    public string EditorTogglePolygon => GetString();
    public string EditorDeletePanel => GetString();
    public string EditorPolygonPoints => GetString();
    public string EditorDetectionUnavailable => GetString();
    public string EditorDetectingPanels => GetString();
    public string EditorPanelsDetected => GetString();
    public string EditorPageInfo => GetString();
    public string EditorPageType => GetString();
    public string EditorBookmark => GetString();
    public string EditorCrop => GetString();
    public string EditorCropHint => GetString();
    public string EditorAutoCrop => GetString();
    public string EditorApplyCrop => GetString();
    public string EditorResetCrop => GetString();
    public string EditorFilters => GetString();
    public string EditorFiltersHint => GetString();
    public string EditorBrightness => GetString();
    public string EditorContrast => GetString();
    public string EditorSharpen => GetString();
    public string EditorAutoLevels => GetString();
    public string EditorDespeckle => GetString();
    public string EditorGrayscale => GetString();
    public string EditorFiltersAllPages => GetString();
    public string EditorResetFilters => GetString();
    public string EditorRightToLeft => GetString();
    public string EditorPageSize => GetString();
    public string EditorKeepSize => GetString();
    public string EditorCustomSize => GetString();
    public string EditorThisDevice => GetString();
    public string EditorPageSizeHint => GetString();
    public string EditorImageFormat => GetString();
    public string EditorFormatKeep => GetString();
    public string EditorQuality => GetString();
    public string EditorFormatHint => GetString();
    public string EditorWriteAcbf => GetString();
    public string EditorAddToLibrary => GetString();
    public string EditorSaveAs => GetString();
    public string EditorSaveAsHint => GetString();
    public string EditorSaving => GetString();
    public string EditorSaved => GetString();
    public string EditorSaveFailed => GetString();
    public string EditorFileSuffix => GetString();
    public string EditorSession => GetString();
    public string EditorSessionHint => GetString();
    public string EditorStartOver => GetString();
    public string EditorDiscard => GetString();
    public string EditorBack => GetString();
    public string EditorEditComicButton => GetString();
    public string EditorEditComicTip => GetString();
    public string EditorChooseComic => GetString();
    public string EditorSaveToLibrary => GetString();
    public string EditorSaveToLibraryTip => GetString();
    public string EditorShowInFolderFailed => GetString();
    public string EditorOriginalFile => GetString();
    public string EditorShowInFolder => GetString();
    public string EditorShowSavedInFolder => GetString();
    public string EditorFileMissing => GetString();
    public string EditorFirstUnchecked => GetString();
    public string EditorFirstUncheckedTip => GetString();
    public string EditorAllChecked => GetString();
    public string EditorContinueSession => GetString();
    public string EditorChooseComicItem => GetString();

    /// <summary>
    /// The label of a ComicInfo.xml field in the editor (resource "Meta_" + element name), the element name when there is none
    /// </summary>
    public string GetMetadataLabel(string element)
    {
        try
        {
            return ResourceManager.GetString("Meta_" + element, CultureInfo.CurrentUICulture) ?? element;
        }
        catch
        {
            return element;
        }
    }

    // Pairing with a StripWolf Server
    public string PairWithServer => GetString();
    public string PairingTitle => GetString();
    public string PairingIntro => GetString();
    public string PairingServerAddress => GetString();
    public string PairingShortCode => GetString();
    public string PairingDeviceName => GetString();
    public string PairingDeviceNameHint => GetString();
    public string PairingConfirmQuestion => GetString();
    public string PairingLinkHint => GetString();
    public string PairingPlainHttpWarning => GetString();
    public string PairingExistingServer => GetString();
    public string PairingConnect => GetString();
    public string PairingConnecting => GetString();
    public string PairingClose => GetString();
    public string PairingSucceeded => GetString();
    public string PairingInvalidLink => GetString();
    public string PairingInvalidAddress => GetString();
    public string PairingInvalidShortCode => GetString();
    public string PairingCodeInvalid => GetString();
    public string PairingRateLimited => GetString();
    public string PairingRateLimitedMinutes => GetString();
    public string PairingNotStripWolfServer => GetString();
    public string PairingUnreachable => GetString();
    public string PairingCertificateError => GetString();
    public string PairingTimedOut => GetString();
    public string PairingServerError => GetString();
    public string StripWolfServerDetected => GetString();
    public string ServerTypeLabel => GetString();
    public string ServerTypeKomga => GetString();
    public string ServerTypeStripWolf => GetString();
    public string ServerTypeHint => GetString();
    public string NotAStripWolfServer => GetString();

    // Upload to a StripWolf Server
    public string UploadToServer => GetString();
    public string UploadTarget => GetString();
    public string UploadHashing => GetString();
    public string UploadChecking => GetString();
    public string UploadUploading => GetString();
    public string UploadStoring => GetString();
    public string UploadDuplicatesFound => GetString();
    public string UploadCannotCheck => GetString();
    public string UploadAnyway => GetString();
    public string UploadReasonFile => GetString();
    public string UploadReasonIsbn => GetString();
    public string UploadReasonGtin => GetString();
    public string UploadDone => GetString();
    public string UploadStillStoring => GetString();
    public string UploadFailed => GetString();
    public string UploadTooLarge => GetString();
    public string UploadCancelled => GetString();
    public string UploadOtherRunning => GetString();
    public string Bookmarks => GetString();
    public string BookmarksOwn => GetString();
    public string BookmarksInFile => GetString();
    public string BookmarkPage => GetString();
    public string BookmarkAddPage => GetString();
    public string BookmarkRemovePage => GetString();
    public string BookmarkRemove => GetString();
    public string BookmarkNote => GetString();
    public string BookmarkSet => GetString();
    public string BookmarkRemoved => GetString();
    public string PageEditAction => GetString();
    public string PageEditTitle => GetString();
    public string PageEditOnServer => GetString();
    public string PageEditOtherPage => GetString();
    public string PageEditSkipped => GetString();
    public string PageEditOnlyHere => GetString();
    public string PageTypeNone => GetString();
    public string PageTypeAdvertisement => GetString();
    public string PageTypeStory => GetString();
    public string PageTypeFrontCover => GetString();
    public string PageTypeInnerCover => GetString();
    public string PageTypeBackCover => GetString();
    public string PageTypeEditorial => GetString();
    public string PageTypeLetters => GetString();
    public string PageTypeRoundup => GetString();
    public string PageTypePreview => GetString();
    public string PageTypeOther => GetString();
    public string PageTypeDeleted => GetString();
    public string PanelFixHint => GetString();
    public string PanelFixAdd => GetString();
    public string PanelFixEarlier => GetString();
    public string PanelFixLater => GetString();
    public string PanelFixWholePage => GetString();
    public string PanelFixReset => GetString();
    public string PanelsSection => GetString();
    public string PanelsFromFile => GetString();
    public string PanelsDetected => GetString();
    public string PanelsFixed => GetString();
    public string PanelsNotInFile => GetString();
    public string PanelsNotOnServer => GetString();
    public string PanelsSaveIntoFile => GetString();
    public string PanelsSendToServer => GetString();
    public string PanelsSaved => GetString();
    public string PanelsSaveFailed => GetString();
    public string PanelsSent => GetString();
    public string PanelsSendNotAllowed => GetString();
    public string PanelsSendOtherFile => GetString();
    public string PanelsSendNotFound => GetString();
    public string PanelsSendFailed => GetString();
    public string Share => GetString();
    public string ShareSendSection => GetString();
    public string ShareToApps => GetString();
    public string SaveCopy => GetString();
    public string ShareServerSection => GetString();
    public string ShareFileMissing => GetString();
    public string ShareFailed => GetString();
    public string ShareSaved => GetString();
    public string ShareSaveFailed => GetString();
    public string UploadComparing => GetString();
    public string UploadThisCopy => GetString();
    public string UploadServerCopy => GetString();
    public string UploadQualityUnknown => GetString();
    public string UploadQualityPages => GetString();
    public string UploadQualityPerPage => GetString();
    public string UploadQualityBetter => GetString();
    public string UploadQualityWorse => GetString();
    public string UploadQualitySame => GetString();
    public string UploadQualityCannotCompare => GetString();
    public string UploadQualityHigherResolution => GetString();
    public string UploadQualityLessCompressed => GetString();
    public string UploadQualityLowerResolution => GetString();
    public string UploadQualityMoreCompressed => GetString();
    public string UploadQualityFewerPages => GetString();
    public string UploadQualityPdf => GetString();
    public string UploadQualityNoSizes => GetString();
    public string UploadReplaceOnServer => GetString();
    public string UploadReplaced => GetString();
    public string Barcode => GetString();
    public string Gtin => GetString();
    public string GtinPlaceholder => GetString();
    public string ReadBarcode => GetString();
    public string ReadingBarcode => GetString();
    public string NoBarcodeFound => GetString();
    public string BarcodeNotRead => GetString();
    public string ReadBarcodesEnabled => GetString();
    public string ReadBarcodesDisabled => GetString();
    public string ReadBarcodesDescription => GetString();
    public string ReadImprintPagesEnabled => GetString();
    public string ReadImprintPagesDisabled => GetString();
    public string ReadImprintPagesDescription => GetString();
    public string TextRecognitionDownloading => GetString();
    public string TextRecognitionReady => GetString();
    public string TextRecognitionDownloadFailed => GetString();
    public string TextRecognitionDoesNotRun => GetString();
    public string TextRecognitionDoesNotRunWindows => GetString();
    public string ReadingImprintPage => GetString();
    public string NoBarcodeOrImprintFound => GetString();
    public string LookUpDetails => GetString();
    public string LookupCatalogues => GetString();
    public string LookupRunning => GetString();
    public string LookupFilled => GetString();
    public string LookupNothingNew => GetString();
    public string LookupUnknown => GetString();
    public string LookupUnavailable => GetString();
    public string LookupNeedsCode => GetString();
    public string LookupNeedsMetron => GetString();
    public string LookupFailed => GetString();
    public string LookUpDetailsEnabled => GetString();
    public string LookUpDetailsDisabled => GetString();
    public string LookUpDetailsDescription => GetString();
    public string MetronToken => GetString();
    public string MetronTokenDescription => GetString();
    public string GoogleBooksKey => GetString();
    public string GoogleBooksKeyDescription => GetString();
    public string GetKey => GetString();
    public string RecentCountNew => GetString();
    public string RecentNewSince => GetString();
    public string RecentMarkSeen => GetString();
    public string RecentMarkSeenHint => GetString();
    public string RecentMarkedSeen => GetString();
    public string RecentListsFailed => GetString();
    public string PagerRange => GetString();
    public string PagerPrevious => GetString();
    public string PagerNext => GetString();
    public string HelpServer => GetString();
    public string HelpServerIntro => GetString();
    public string HelpServerAddress => GetString();
    public string HelpServerCode => GetString();
    public string HelpServerCodeHint => GetString();
    public string HelpServerReadText => GetString();
    public string HelpServerReadTextHint => GetString();
    public string HelpServerConnect => GetString();
    public string HelpServerOf => GetString();
    public string HelpServerProblemAddress => GetString();
    public string HelpServerProblemCode => GetString();
    public string HelpServerProblemUnreachable => GetString();
    public string HelpServerProblemTooOld => GetString();
    public string HelpServerProblemRemoved => GetString();
    public string HelpServerPhaseConnecting => GetString();
    public string HelpServerPhaseWorking => GetString();
    public string HelpServerPhaseWaiting => GetString();
    public string HelpServerPhaseServerPaused => GetString();
    public string HelpServerPhaseUnreachable => GetString();
    public string HelpServerPhaseOtherVersion => GetString();
    public string HelpServerPhasePaused => GetString();
    public string HelpServerUpdateApp => GetString();
    public string HelpServerUpdateServer => GetString();
    public string HelpServerPausedThereHint => GetString();
    public string HelpServerPause => GetString();
    public string HelpServerResume => GetString();
    public string HelpServerSpeed => GetString();
    public string HelpServerSpeedQuiet => GetString();
    public string HelpServerSpeedBalanced => GetString();
    public string HelpServerSpeedFast => GetString();
    public string HelpServerDone => GetString();
    public string HelpServerPace => GetString();
    public string HelpServerFromFolders => GetString();
    public string HelpServerThroughServer => GetString();
    public string HelpServerMinutes => GetString();
    public string HelpServerLeft => GetString();
    public string HelpServerLeftIn => GetString();
    public string HelpServerNothingLeft => GetString();
    public string HelpServerNow => GetString();
    public string HelpServerStepReading => GetString();
    public string HelpServerStepBarcode => GetString();
    public string HelpServerStepText => GetString();
    public string HelpServerStepFree => GetString();
    public string HelpServerLast => GetString();
    public string HelpServerNoCode => GetString();
    public string HelpServerFolders => GetString();
    public string HelpServerFoldersHint => GetString();
    public string HelpServerNoFolders => GetString();
    public string HelpServerBrowse => GetString();
    public string HelpServerFolderMissing => GetString();
    public string HelpServerFoldersMissing => GetString();
    public string HelpServerFolderOther => GetString();
    public string HelpServerPhaseAway => GetString();
    public string HelpServerAwayHint => GetString();
    public string HelpServerOverInternet => GetString();
    public string HelpServerOverInternetHint => GetString();
    public string HelpServerFoldersSaved => GetString();
    public string HelpServerSaveFolders => GetString();
    public string HelpServerLeave => GetString();
    public string HelpServerLeaveConfirm => GetString();
}
