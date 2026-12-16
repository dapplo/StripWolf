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
using System.Net;
using System.Text;
using System.Text.Json;

namespace StripWolf.Core.Services;

/// <summary>
/// The answer of an upload request to a StripWolf Server (docs/stripwolf-api.md of StripWolf Server, "Uploads")
/// </summary>
/// <param name="Status">The HTTP status</param>
/// <param name="Session">The upload session, when the server sent one</param>
/// <param name="Error">The server's message for a refusal (its <c>message</c>), else the reason phrase</param>
/// <param name="ServerOffset">The server's <c>Upload-Offset</c> header: where the next chunk starts</param>
public sealed record StripWolfUploadAnswer(HttpStatusCode Status, UploadSessionDto? Session, string? Error, long? ServerOffset)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;
}

public partial class KomgaApiService
{
    private const string UploadsPath = "api/stripwolf/v1/uploads";
    private const string UploadOffsetHeader = "Upload-Offset";
    private const int MaxUploadAnswerBytes = 1024 * 1024;

    /// <summary>
    /// <c>POST api/stripwolf/v1/uploads/check</c> (feature <see cref="StripWolfFeatures.UploadCheck"/>): the books the user sees on
    /// the server that are the same file, the same ISBN or the same other barcode number. Connection errors are thrown.
    /// </summary>
    /// <returns>The books found (empty: none), null when the server refused the check or answered something unexpected</returns>
    public async Task<IReadOnlyList<UploadDuplicateDto>?> CheckUploadAsync(UploadCheckDto check, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var json = JsonSerializer.Serialize(check, ContractsJson.Default.UploadCheckDto);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient!.PostAsync(UploadsPath + "/check", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning($"StripWolf Server refused the duplicate check: {(int)response.StatusCode} {response.ReasonPhrase}");
            return null;
        }

        try
        {
            var body = await HttpContentReader.ReadLimitedAsync(response.Content, MaxUploadAnswerBytes, cancellationToken);
            var result = body is null ? null : JsonSerializer.Deserialize(body, ContractsJson.Default.UploadCheckResultDto);
            return result?.Duplicates?.Where(duplicate => duplicate?.Book is not null).ToList();
        }
        catch (JsonException ex)
        {
            Logger.Warning($"StripWolf Server sent an unreadable duplicate check answer: {ex.Message}");
            return null;
        }
    }

    /// <summary><c>POST api/stripwolf/v1/uploads</c>: starts a resumable upload. Connection errors are thrown.</summary>
    public async Task<StripWolfUploadAnswer> StartUploadAsync(UploadCreateDto create, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var json = JsonSerializer.Serialize(create, ContractsJson.Default.UploadCreateDto);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient!.PostAsync(UploadsPath, content, cancellationToken);
        return await ReadUploadAnswerAsync(response, cancellationToken);
    }

    /// <summary>
    /// <c>PATCH api/stripwolf/v1/uploads/{id}?offset=N</c>: sends one chunk that starts at <paramref name="offset"/>. A 409 carries
    /// the server's offset in <see cref="StripWolfUploadAnswer.ServerOffset"/>. Connection errors are thrown.
    /// </summary>
    public async Task<StripWolfUploadAnswer> SendUploadChunkAsync(string uploadId, long offset, ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var url = $"{UploadsPath}/{Uri.EscapeDataString(uploadId)}?offset={offset.ToString(CultureInfo.InvariantCulture)}";
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) { Content = new ReadOnlyMemoryContent(chunk) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var response = await _httpClient!.SendAsync(request, cancellationToken);
        return await ReadUploadAnswerAsync(response, cancellationToken);
    }

    /// <summary>
    /// <c>POST api/stripwolf/v1/uploads/{id}/complete?background=true</c>: the server checks, identifies and stores the file in the
    /// background (202 with state <c>CHECKING</c>); <see cref="GetUploadAsync"/> tells how it ended. Connection errors are thrown.
    /// </summary>
    public async Task<StripWolfUploadAnswer> CompleteUploadAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.PostAsync($"{UploadsPath}/{Uri.EscapeDataString(uploadId)}/complete?background=true", null, cancellationToken);
        return await ReadUploadAnswerAsync(response, cancellationToken);
    }

    /// <summary><c>GET api/stripwolf/v1/uploads/{id}</c>: the session's offset and state. Connection errors are thrown.</summary>
    public async Task<StripWolfUploadAnswer> GetUploadAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"{UploadsPath}/{Uri.EscapeDataString(uploadId)}", cancellationToken);
        return await ReadUploadAnswerAsync(response, cancellationToken);
    }

    /// <summary><c>DELETE api/stripwolf/v1/uploads/{id}</c>: cancels a session (the server deletes the received bytes). Errors are only logged.</summary>
    public async Task CancelUploadAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        try
        {
            EnsureConfigured();
            using var response = await _httpClient!.DeleteAsync($"{UploadsPath}/{Uri.EscapeDataString(uploadId)}", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            Logger.Info($"Cancelling upload {uploadId} failed: {ex.Message}");
        }
    }

    private static async Task<StripWolfUploadAnswer> ReadUploadAnswerAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        long? offset = null;
        if (response.Headers.TryGetValues(UploadOffsetHeader, out var values)
            && long.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            offset = parsed;
        }

        var body = await HttpContentReader.ReadLimitedAsync(response.Content, MaxUploadAnswerBytes, cancellationToken);
        UploadSessionDto? session = null;
        string? error = null;
        if (body is { Length: > 0 })
        {
            try
            {
                if (response.IsSuccessStatusCode)
                {
                    session = JsonSerializer.Deserialize(body, ContractsJson.Default.UploadSessionDto);
                }
                else
                {
                    error = JsonSerializer.Deserialize(body, ContractsJson.Default.KomgaErrorDto)?.Message;
                }
            }
            catch (JsonException)
            {
                // e.g. the HTML error page of a proxy in front of the server
            }
        }

        if (!response.IsSuccessStatusCode && string.IsNullOrWhiteSpace(error))
        {
            error = $"{(int)response.StatusCode} {response.ReasonPhrase}";
        }

        return new StripWolfUploadAnswer(response.StatusCode, session, error, offset);
    }
}
