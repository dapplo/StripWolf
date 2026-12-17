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

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The quick panel fix while reading in guided mode, and the panel part of the comic info: where the panels come from, and saving the
/// fixes into the file or sending them to the StripWolf Server the comic came from (<see cref="PanelFixService"/>).
/// </summary>
public partial class ReaderViewModel
{
    /// <summary>The open comic has a panel fix for at least one page</summary>
    private bool _comicHasPanelFixes;

    /// <summary>The panels of the current page being fixed, null when not fixing</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFixingPanels))]
    [NotifyPropertyChangedFor(nameof(PanelFixTitle))]
    private PanelFixEditor? _panelFix;

    /// <summary>The page being fixed already had a fix before (it can be undone)</summary>
    [ObservableProperty]
    private bool _panelFixPageHadFix;

    public bool IsFixingPanels => PanelFix is not null;

    public string PanelFixTitle => PanelFix is null
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelFixTitle, PanelFix.PageIndex + 1);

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

    #region Quick fix

    /// <summary>Starts fixing the panels of the current page, with the panels the reader shows now</summary>
    [RelayCommand]
    private async Task StartPanelFixAsync()
    {
        if (!IsGuidedMode || Comic is not { } comic || IsTwoPageMode)
        {
            return;
        }

        int page = CurrentPage;
        var panels = CurrentPagePanels is { } current && current.PageIndex == page ? current.Panels : [];
        // A page shown whole (no panels found, a cover) starts without boxes
        bool wholePage = panels.Count == 1 && panels[0] is { X: <= 0.001, Y: <= 0.001, Width: >= 0.999, Height: >= 0.999 };
        PanelFix = new PanelFixEditor(page, wholePage
            ? []
            : panels.Select(panel => new PanelFixBox { X = panel.X, Y = panel.Y, Width = panel.Width, Height = panel.Height }));
        PanelFixPageHadFix = (await _panelFixService.GetFixesAsync(comic.Id)).ContainsKey(page);
        IsControlsVisible = false;
    }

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

    /// <summary>Stores the fix (in the app; the file and the server only on request) and reads the page with it</summary>
    [RelayCommand]
    private async Task SavePanelFixAsync()
    {
        if (PanelFix is not { } fix || Comic is not { } comic)
        {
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

            await _panelFixService.SaveFixAsync(comic.Id, fix.PageIndex, pageName, fix.ToPanels());
            _comicHasPanelFixes = true;
            OnPropertyChanged(nameof(IsGuidedReadingAvailable));
        }
        catch (Exception ex)
        {
            Logger.Error("Reader: could not store the panel fix", ex);
            ErrorMessage = ex.Message;
            return;
        }

        PanelFix = null;
        await ReloadCurrentPagePanelsAsync();
    }

    /// <summary>Forgets the stored fix of the page: its panels come from the file or the detection again</summary>
    [RelayCommand]
    private async Task ResetPanelFixAsync()
    {
        if (PanelFix is not { } fix || Comic is not { } comic)
        {
            return;
        }

        await _panelFixService.RemoveFixAsync(comic.Id, fix.PageIndex);
        _comicHasPanelFixes = await _panelFixService.HasFixesAsync(comic.Id);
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
            _comicHasPanelData = true;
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
            PanelActionMessage = result.Outcome switch
            {
                PanelSendOutcome.Sent => string.Format(CultureInfo.CurrentCulture, Loc.Instance.PanelsSent, result.Pages),
                PanelSendOutcome.NotAllowed => Loc.Instance.PanelsSendNotAllowed,
                PanelSendOutcome.OtherFile => Loc.Instance.PanelsSendOtherFile,
                PanelSendOutcome.NotFound or PanelSendOutcome.NoServer => Loc.Instance.PanelsSendNotFound,
                _ => Loc.Instance.PanelsSendFailed
            };
        }
        finally
        {
            IsPanelActionRunning = false;
        }

        await RefreshPanelInfoAsync();
    }

    #endregion
}
