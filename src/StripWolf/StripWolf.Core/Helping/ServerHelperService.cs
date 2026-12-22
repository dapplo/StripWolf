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
using StripWolf.Core.TextRecognition;
using StripWolf.Helpers;

namespace StripWolf.Core.Helping;

/// <summary>
/// "Help a server": while the desktop app is open it searches the comics of a StripWolf Server for barcodes and ISBNs, so the NAS does
/// not have to. Only registered on the desktop (<see cref="App.RegisterServerHelper"/>). Works in the background once it is paired; the
/// comics are read from a folder of this computer (the server's share), or through the server.
/// </summary>
public sealed class ServerHelperService
{
    /// <summary>How long the start waits for the text recognition: a download may take longer, the helper then starts without it</summary>
    private static readonly TimeSpan TextRecognitionStart = TimeSpan.FromSeconds(5);

    private readonly SettingsService _settings;
    private readonly ComicTextService _text;
    private readonly TextRecognitionService _recognition;
    private readonly ServerHelperProgram _program;
    private readonly HelperRunner _runner;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private Task? _running;
    private bool _couldReadText;

    public ServerHelperService(SettingsService settings, ComicTextService text, TextRecognitionService recognition, IPdfRenderer pdf, TimeProvider clock)
        : this(settings, text, recognition, new ServerHelperProgram(pdf, recognition, settings, new HomeNetwork()), clock,
            // a redirect is not followed: the key goes to the server it is from only
            new HttpClientHandler { AllowAutoRedirect = false })
    {
    }

    /// <summary>With another connection (the tests)</summary>
    internal ServerHelperService(SettingsService settings, ComicTextService text, TextRecognitionService recognition, ServerHelperProgram program, TimeProvider clock, HttpMessageHandler handler)
    {
        _settings = settings;
        _text = text;
        _recognition = recognition;
        _program = program;
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _runner = new HelperRunner(new HelperServerClient(http, "StripWolf/" + UpdateService.GetRawCurrentVersion().Split('+')[0], ServerHelperProgram.Buffer), program,
            new HelperKeyStore(settings), clock);
        recognition.Changed += (_, _) => OnTextRecognitionChanged();
    }

    /// <summary>What it does at this moment</summary>
    public HelperState State => _runner.State;

    /// <summary>Starts helping when a server is known; once per run of the app</summary>
    /// <param name="textRecognition">The text recognition being brought in line with the settings: books are fetched once it is ready</param>
    public void Start(Task textRecognition)
    {
        lock (_lock)
        {
            _running ??= Task.Run(async () =>
            {
                try
                {
                    await Task.WhenAny(textRecognition, Task.Delay(TextRecognitionStart, _stop.Token));
                    lock (_lock)
                    {
                        _couldReadText = _program.CanReadText;
                    }
                    await _runner.RunAsync(_stop.Token);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    // the app ends
                }
                catch (Exception ex)
                {
                    Logger.Error("The server helper stopped", ex);
                }
            });
        }
    }

    /// <summary>The app ends: the comics at hand go back to the server</summary>
    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        if (_running is { } running)
        {
            await running;
        }
    }

    /// <summary>Pairs with a server; what went wrong is <see cref="HelperState.Problem"/></summary>
    /// <param name="address">The server's address as it was typed, http:// may be left out</param>
    /// <param name="code">The code of the server's page "Helpers"</param>
    /// <param name="readText">Also read imprint pages, which downloads the text recognition</param>
    /// <param name="cancellationToken">Gives up</param>
    public async Task PairAsync(string? address, string? code, bool readText, CancellationToken cancellationToken = default)
    {
        await _runner.PairAsync(NormalizeAddress(address), code, StripWolfPairingService.GetDefaultDeviceName(), cancellationToken);
        if (_runner.State.Step != HelperSetupStep.Pair)
        {
            await SetReadTextAsync(readText);
        }
    }

    /// <summary>Whether imprint pages are read for the server; the download goes on in the background</summary>
    public bool ReadsText => _settings.LoadSettings().ReadImprintPagesForServer;

    public async Task SetReadTextAsync(bool readText)
    {
        await _settings.UpdateSettingsAsync(settings => settings.ReadImprintPagesForServer = readText);
        _ = _text.ApplySettingAsync();
    }

    /// <summary>Whether it also helps while the server is reached over the internet</summary>
    public bool HelpsOverInternet => _settings.LoadSettings().HelpServerOverInternet;

    public async Task SetHelpsOverInternetAsync(bool allowed)
    {
        await _settings.UpdateSettingsAsync(settings => settings.HelpServerOverInternet = allowed);
        await RestartAsync();
    }

    public Task<HelperPlace[]> FoldersAsync(CancellationToken cancellationToken = default) => _runner.FoldersAsync(cancellationToken);

    public Task<HelperPlace[]> SetFoldersAsync(IReadOnlyList<HelperPlace> folders, CancellationToken cancellationToken = default) => _runner.SetFoldersAsync(folders, cancellationToken);

    public Task SetSpeedAsync(string speed, CancellationToken cancellationToken = default) => _runner.SetSpeedAsync(speed, cancellationToken);

    public Task PauseAsync(CancellationToken cancellationToken = default) => _runner.PauseAsync(cancellationToken);

    public Task ResumeAsync(CancellationToken cancellationToken = default) => _runner.ResumeAsync(cancellationToken);

    /// <summary>Helps no more: server and app forget each other, and the text recognition goes when nothing else needs it</summary>
    public async Task LeaveAsync(CancellationToken cancellationToken = default)
    {
        await _runner.LeaveAsync(cancellationToken);
        await _settings.UpdateSettingsAsync(settings => settings.HelpServerOverInternet = false);
        await SetReadTextAsync(false);
    }

    /// <summary>The address the server is asked at; null when it is none</summary>
    internal static string? NormalizeAddress(string? address)
    {
        address = address?.Trim() ?? "";
        return PairingAddress.TryNormalize(address.Contains("://", StringComparison.Ordinal) ? address : "http://" + address, out var normalized, out _) ? normalized : null;
    }

    /// <summary>Downloaded or removed while helping: the server is told what kind of comics to send</summary>
    private void OnTextRecognitionChanged()
    {
        lock (_lock)
        {
            if (_running is null || _recognition.State == TextRecognitionState.Downloading || _couldReadText == _program.CanReadText)
            {
                return;
            }
            _couldReadText = _program.CanReadText;
        }
        _ = RestartAsync();
    }

    private async Task RestartAsync()
    {
        try
        {
            await _runner.RestartAsync(_stop.Token);
        }
        catch (OperationCanceledException)
        {
            // the app ends
        }
    }
}
