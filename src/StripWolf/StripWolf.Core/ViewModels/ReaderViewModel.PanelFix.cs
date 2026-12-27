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

using System.ComponentModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// Editing the page while reading, in every reading mode: its type (an advertisement, a scanner's page) and its panels, and back to the
/// same page. Also the panel part of the comic info: where the panels come from, and saving the fixes into the file or sending them to
/// the StripWolf Server the comic came from (<see cref="PanelFixService"/>).
/// </summary>
public partial class ReaderViewModel
{
    /// <summary>The open comic has a panel fix for at least one page</summary>
    private bool _comicHasPanelFixes;

    /// <summary>The page being edited, with its panels; null when not editing</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFixingPanels))]
    [NotifyPropertyChangedFor(nameof(PanelFixTitle))]
    [NotifyPropertyChangedFor(nameof(PageEditImage))]
    [NotifyPropertyChangedFor(nameof(CanSwitchEditedPage))]
    [NotifyPropertyChangedFor(nameof(IsEditingRightPage))]
    private PanelFixEditor? _panelFix;

    /// <summary>The page being fixed already had a fix before (it can be undone)</summary>
    [ObservableProperty]
    private bool _panelFixPageHadFix;

    public bool IsFixingPanels => PanelFix is not null;

    public string PanelFixTitle => PanelFix is null
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, Loc.Instance.PageEditTitle, ToDisplayPageNumber(PanelFix.PageIndex));

    /// <summary>The picture of the page being edited: in two-page mode the left or the right one</summary>
    public Bitmap? PageEditImage => PanelFix is null ? null : GetPageEditImage();

    private Bitmap? GetPageEditImage()
    {
        // The panels are parts of the whole page: until it is loaded nothing is shown instead of the page without its white border
        var image = IsEditingRightPage ? RightPageImage : CurrentPageImage;
        return IsCropped(image) ? null : image;
    }

    /// <summary>The panels of the page being edited are still searched</summary>
    [ObservableProperty]
    private bool _isLoadingPageEdit;

    /// <summary>The types a page can have, with "not set" first</summary>
    [ObservableProperty]
    private IReadOnlyList<PageTypeOption> _pageTypeOptions = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchEditedPage))]
    [NotifyPropertyChangedFor(nameof(IsEditedPageSkipped))]
    private PageTypeOption? _selectedPageType;

    /// <summary>The type the page had when its editor opened</summary>
    private ComicPageType? _editedPageOriginalType;

    /// <summary>Page turning skips pages of the selected type</summary>
    public bool IsEditedPageSkipped => SelectedPageType?.Value is { } type && IsSkippedType(type);

    /// <summary>Two pages show side by side and nothing was changed yet: the other one can be edited instead</summary>
    public bool CanSwitchEditedPage => PanelFix is { IsChanged: false } && IsTwoPageMode && RightPageImage is not null && !IsPageTypeChanged;

    public bool IsEditingTwoPages => IsTwoPageMode && RightPageImage is not null;

    public bool IsEditingRightPage => PanelFix is { } fix && fix.PageIndex == GetCurrentSpread().Right;

    private bool IsPageTypeChanged => SelectedPageType is { } selected && selected.Value != _editedPageOriginalType;

    /// <summary>The page can also be changed on the StripWolf Server the comic came from</summary>
    [ObservableProperty]
    private bool _canEditPageOnServer;

    /// <summary>Save also changes the page on the server; the last choice is remembered</summary>
    [ObservableProperty]
    private bool _editPageOnServer;

    /// <summary>Where the panels of the comic come from (ACBF in the file, detected), null when guided reading has none</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanelInfo))]
    private string? _panelSourceDisplay;

    /// <summary>The reader's own fixes and where they are not yet, null without fixes</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanelInfo))]
    private string? _panelFixDisplay;

    [ObservableProperty]
    private bool _canSavePanelsIntoFile;

    [ObservableProperty]
    private bool _canSendPanelsToServer;

    /// <summary>The outcome of the last save or send</summary>
    [ObservableProperty]
    private string? _panelActionMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SavePanelsIntoFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendPanelsToServerCommand))]
    private bool _isPanelActionRunning;

    public bool HasPanelInfo => PanelSourceDisplay is not null || PanelFixDisplay is not null;

    #region Page editor

    /// <summary>Opens the editor of the page shown now (of two pages: the left one)</summary>
    [RelayCommand]
    private Task StartPageEditAsync() => EditPageAsync(GetCurrentSpread().Left);

    /// <summary>In two-page mode: the other page</summary>
    [RelayCommand]
    private Task SwitchEditedPageAsync() =>
        CanSwitchEditedPage ? EditPageAsync(IsEditingRightPage ? GetCurrentSpread().Left : GetCurrentSpread().Right ?? CurrentPage) : Task.CompletedTask;

    private async Task EditPageAsync(int page)
    {
        if (Comic is not { } comic || !_isComicOpen || page < 0 || page >= comic.PageCount || (CurrentPageImage is null && !IsContinuousMode))
        {
            return;
        }

        _editedPageOriginalType = _pageTypes.TryGetValue(page, out var type) ? type : null;
        PageTypeOptions = PageTypeOption.CreateAll();
        SelectedPageType = PageTypeOptions.First(option => option.Value == _editedPageOriginalType);
        CanEditPageOnServer = _panelFixService.HasEditableServerBook(comic);
        EditPageOnServer = _settingsService.LoadSettings().SendPageEditsToServer;
        PanelFixPageHadFix = false;
        IsControlsVisible = false;
        var editor = new PanelFixEditor(page, []);
        PanelFix = editor;
        OnPropertyChanged(nameof(IsEditingTwoPages));
        if (CanEditPageOnServer)
        {
            _ = HideServerEditWithoutRightAsync(comic, editor);
        }

        IsLoadingPageEdit = true;
        try
        {
            bool hadFix = (await _panelFixService.GetFixesAsync(comic.Id)).ContainsKey(page)
                || (await _panelFixService.GetPageTypesAsync(comic.Id)).ContainsKey(page);
            var panels = CurrentPagePanels is { } current && current.PageIndex == page
                ? current.Panels
                : (await GetPagePanelsAsync(GetActiveReadPath(), page, await _comicReaderService.GetPageAsync(GetActiveReadPath(), page))).Panels;
            if (!ReferenceEquals(PanelFix, editor))
            {
                return;
            }

            PanelFixPageHadFix = hadFix;
            // A page shown whole (no panels found, a cover) starts without boxes
            bool wholePage = panels.Count == 1 && panels[0] is { X: <= 0.001, Y: <= 0.001, Width: >= 0.999, Height: >= 0.999 };
            editor.Load(wholePage
                ? []
                : panels.Select(panel => new PanelFixBox { X = panel.X, Y = panel.Y, Width = panel.Width, Height = panel.Height }));
        }
        catch (Exception ex)
        {
            // The page can still be edited, starting without panels
            Logger.Warning($"Reader: no panels for the page editor: {ex.Message}");
        }
        finally
        {
            if (PanelFix is null || ReferenceEquals(PanelFix, editor))
            {
                IsLoadingPageEdit = false;
            }
        }
    }

    /// <summary>The choice to change the server goes when the server says that the user may not</summary>
    private async Task HideServerEditWithoutRightAsync(Comic comic, PanelFixEditor editor)
    {
        if (!await _panelFixService.MayEditOnServerAsync(comic) && ReferenceEquals(PanelFix, editor))
        {
            CanEditPageOnServer = false;
        }
    }

    partial void OnPanelFixChanged(PanelFixEditor? oldValue, PanelFixEditor? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnPageEditorPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnPageEditorPropertyChanged;
        }

        // The editor needs the whole page: it opens on a page without its white border, or on one that is only in the column of
        // continuous scrolling
        if ((oldValue is null) != (newValue is null) && (IsContinuousMode || (IsNormalMode && IsCroppingBorders)))
        {
            _scrolledToPage = CurrentPage;
            ReloadPages();
        }
    }

    private void OnPageEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelFixEditor.IsChanged))
        {
            OnPropertyChanged(nameof(CanSwitchEditedPage));
        }
    }

    // The page picture can be replaced by a sharper one while it is edited, the old one is disposed then
    partial void OnCurrentPageImageChanged(Bitmap? value) => OnPropertyChanged(nameof(PageEditImage));

    partial void OnRightPageImageChanged(Bitmap? value) => OnPropertyChanged(nameof(PageEditImage));

    [RelayCommand]
    private void CancelPanelFix() => PanelFix = null;

    [RelayCommand]
    private void PanelFixAdd() => PanelFix?.AddCentered();

    [RelayCommand]
    private void PanelFixDelete() => PanelFix?.RemoveSelected();

    [RelayCommand]
    private void PanelFixEarlier() => PanelFix?.MoveSelected(-1);

    [RelayCommand]
    private void PanelFixLater() => PanelFix?.MoveSelected(1);

    [RelayCommand]
    private void PanelFixWholePage() => PanelFix?.Clear();

    /// <summary>
    /// Stores what was changed in the app (the file only on request), sends it to the server when that is chosen, and goes back to
    /// reading the same page
    /// </summary>
    [RelayCommand]
    private async Task SavePanelFixAsync()
    {
        if (PanelFix is not { } fix || Comic is not { } comic)
        {
            return;
        }

        // Only what the user changed: panels the detection found are not the user's
        bool panelsChanged = fix.IsChanged, typeChanged = IsPageTypeChanged;
        var type = SelectedPageType?.Value;
        bool sendToServer = CanEditPageOnServer && EditPageOnServer;
        if (CanEditPageOnServer && _settingsService.LoadSettings().SendPageEditsToServer != EditPageOnServer)
        {
            bool choice = EditPageOnServer;
            _ = _settingsService.UpdateSettingsAsync(settings => settings.SendPageEditsToServer = choice);
        }

        if (!panelsChanged && !typeChanged)
        {
            PanelFix = null;
            return;
        }

        try
        {
            string? pageName = null;
            var pageNames = await _comicReaderService.GetPageNamesAsync(GetActiveReadPath());
            if (fix.PageIndex < pageNames.Count)
            {
                pageName = pageNames[fix.PageIndex];
            }

            if (panelsChanged)
            {
                await _panelFixService.SaveFixAsync(comic.Id, fix.PageIndex, pageName, fix.ToPanels());
                _comicHasPanelFixes = true;
                OnPropertyChanged(nameof(IsGuidedReadingAvailable));
            }

            if (typeChanged)
            {
                await _panelFixService.SavePageTypeAsync(comic.Id, fix.PageIndex, pageName, type);
                await ReloadPageTypeFixesAsync(comic);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Reader: could not store the page's changes", ex);
            ErrorMessage = ex.Message;
            return;
        }

        PanelFix = null;
        if (sendToServer)
        {
            _ = SendPageEditAsync(comic, fix.PageIndex);
        }

        await ReloadCurrentPagePanelsAsync();
    }

    /// <summary>Sends the page's changes while the user reads on; only a failure is told</summary>
    private async Task SendPageEditAsync(Comic comic, int pageIndex)
    {
        PanelSendOutcome outcome;
        try
        {
            outcome = (await _panelFixService.SendToServerAsync(comic, pageIndex)).Outcome;
        }
        catch (Exception ex)
        {
            Logger.Error("Reader: could not send the page's changes to the server", ex);
            outcome = PanelSendOutcome.Failed;
        }

        if (outcome == PanelSendOutcome.Sent || !ReferenceEquals(Comic, comic) || !_isComicOpen)
        {
            return;
        }

        // The change stays in the app; the comic information offers to send it later
        var message = $"{Loc.Instance.PageEditOnlyHere} {DescribeFailure(outcome)}";
        await ShowPageNoticeAsync(message, TimeSpan.FromSeconds(8));
    }

    private async Task ShowPageNoticeAsync(string message, TimeSpan duration)
    {
        PageEditNotice = message;
        await Task.Delay(duration);
        if (PageEditNotice == message)
        {
            PageEditNotice = null;
        }
    }

    /// <summary>Told over the page for a few seconds: the server did not take the page's changes, or a bookmark was set by key</summary>
    [ObservableProperty]
    private string? _pageEditNotice;

    private static string DescribeFailure(PanelSendOutcome outcome) => outcome switch
    {
        PanelSendOutcome.NotAllowed => Loc.Instance.PanelsSendNotAllowed,
        PanelSendOutcome.OtherFile => Loc.Instance.PanelsSendOtherFile,
        PanelSendOutcome.NotFound or PanelSendOutcome.NoServer => Loc.Instance.PanelsSendNotFound,
        _ => Loc.Instance.PanelsSendFailed
    };

    /// <summary>Forgets the stored changes of the page: its type and panels come from the file or the detection again</summary>
    [RelayCommand]
    private async Task ResetPanelFixAsync()
    {
        if (PanelFix is not { } fix || Comic is not { } comic)
        {
            return;
        }

        await _panelFixService.RemoveFixAsync(comic.Id, fix.PageIndex);
        _comicHasPanelFixes = await _panelFixService.HasFixesAsync(comic.Id);
        await ReloadPageTypeFixesAsync(comic);
        OnPropertyChanged(nameof(IsGuidedReadingAvailable));
        PanelFix = null;
        await ReloadCurrentPagePanelsAsync();
    }

    private async Task ReloadCurrentPagePanelsAsync()
    {
        if (Comic is null || !IsGuidedMode)
        {
            return;
        }

        try
        {
            var pageData = await _comicReaderService.GetPageAsync(GetActiveReadPath(), CurrentPage);
            await DetectPanelsForCurrentPageAsync(pageData, CurrentPage);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Reader: could not show the fixed panels: {ex.Message}");
        }
    }

    #endregion

    #region Comic info

    private void ResetPanelInfo()
    {
        PanelSourceDisplay = null;
        PanelFixDisplay = null;
        CanSavePanelsIntoFile = false;
        CanSendPanelsToServer = false;
        PanelActionMessage = null;
    }

    /// <summary>Fills the panel part of the comic info</summary>
    private async Task RefreshPanelInfoAsync()
    {
        if (Comic is not { } comic)
        {
            ResetPanelInfo();
            return;
        }

        try
        {
            int acbfPages = HasPendingEpubConversion ? 0 : await _comicPanelDataService.CountPagesWithPanelDataAsync(GetActiveReadPath());
            PanelSourceDisplay = acbfPages > 0
                ? string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsFromFile, acbfPages)
                : _panelDetectionService.IsAvailable ? Loc.Instance.PanelsDetected : null;

            var summary = await _panelFixService.GetSummaryAsync(comic);
            if (summary.FixedPages == 0)
            {
                PanelFixDisplay = null;
                CanSavePanelsIntoFile = false;
                CanSendPanelsToServer = false;
                return;
            }

            var parts = new List<string> { string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsFixed, summary.FixedPages) };
            if (summary.CanSaveIntoFile && summary.NotInFile > 0)
            {
                parts.Add(string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsNotInFile, summary.NotInFile));
            }

            if (summary.CanSendToServer && summary.NotOnServer > 0)
            {
                parts.Add(string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsNotOnServer, summary.NotOnServer));
            }

            PanelFixDisplay = string.Join(" · ", parts);
            CanSavePanelsIntoFile = summary.CanSaveIntoFile && summary.NotInFile > 0;
            CanSendPanelsToServer = summary.CanSendToServer && summary.NotOnServer > 0;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Reader: could not read the panel state of the comic: {ex.Message}");
        }
    }

    private bool CanRunPanelAction() => !IsPanelActionRunning;

    /// <summary>Writes the fixes into the comic's CBZ as ACBF</summary>
    [RelayCommand(CanExecute = nameof(CanRunPanelAction))]
    private async Task SavePanelsIntoFileAsync()
    {
        if (Comic is not { } comic)
        {
            return;
        }

        IsPanelActionRunning = true;
        PanelActionMessage = null;
        try
        {
            int pages = await _panelFixService.SaveIntoFileAsync(comic);
            _comicHasPanelData = await _comicPanelDataService.HasPanelDataAsync(GetActiveReadPath());
            OnPropertyChanged(nameof(IsGuidedReadingAvailable));
            PanelActionMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsSaved, pages);
        }
        catch (Exception ex)
        {
            Logger.Error($"Reader: could not save the panels into {comic.FilePath}", ex);
            PanelActionMessage = string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsSaveFailed, ex.Message);
        }
        finally
        {
            IsPanelActionRunning = false;
        }

        await RefreshPanelInfoAsync();
    }

    /// <summary>Sends the fixes to the StripWolf Server the comic was downloaded from</summary>
    [RelayCommand(CanExecute = nameof(CanRunPanelAction))]
    private async Task SendPanelsToServerAsync()
    {
        if (Comic is not { } comic)
        {
            return;
        }

        IsPanelActionRunning = true;
        PanelActionMessage = null;
        try
        {
            var result = await _panelFixService.SendToServerAsync(comic);
            PanelActionMessage = result.Outcome == PanelSendOutcome.Sent
                ? string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsSent, result.Pages)
                : DescribeFailure(result.Outcome);
        }
        finally
        {
            IsPanelActionRunning = false;
        }

        await RefreshPanelInfoAsync();
    }

    #endregion
}

/// <summary>A page type to choose in the reader's page editor</summary>
/// <param name="Value">The type, null for a page without one</param>
public sealed record PageTypeOption(ComicPageType? Value, string DisplayName)
{
    /// <summary>"Not set" and every type, those a reader sets most first, in the app's language</summary>
    public static IReadOnlyList<PageTypeOption> CreateAll() =>
    [
        new(null, Loc.Instance.PageTypeNone),
        new(ComicPageType.Advertisement, Loc.Instance.PageTypeAdvertisement),
        new(ComicPageType.Story, Loc.Instance.PageTypeStory),
        new(ComicPageType.FrontCover, Loc.Instance.PageTypeFrontCover),
        new(ComicPageType.InnerCover, Loc.Instance.PageTypeInnerCover),
        new(ComicPageType.BackCover, Loc.Instance.PageTypeBackCover),
        new(ComicPageType.Editorial, Loc.Instance.PageTypeEditorial),
        new(ComicPageType.Letters, Loc.Instance.PageTypeLetters),
        new(ComicPageType.Roundup, Loc.Instance.PageTypeRoundup),
        new(ComicPageType.Preview, Loc.Instance.PageTypePreview),
        new(ComicPageType.Other, Loc.Instance.PageTypeOther),
        new(ComicPageType.Deleted, Loc.Instance.PageTypeDeleted)
    ];
}
