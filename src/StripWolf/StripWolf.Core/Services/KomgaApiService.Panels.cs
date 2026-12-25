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

using System.Net;
using System.Text;
using System.Text.Json;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Core.Services;

public partial class KomgaApiService
{
    /// <summary>
    /// <c>PUT api/stripwolf/v1/books/{id}/panels/{number}</c> (StripWolf Server, needs the "Edit panels" role): the panels of one page,
    /// in reading order, stored as edited panels that replace what the page had. Connection errors are thrown.
    /// </summary>
    /// <param name="bookId">The server's book id</param>
    /// <param name="pageNumber">1-based page number</param>
    /// <param name="update">The panels, normalized to 0..1 of the page; an empty list with reviewed true marks a page without panels</param>
    /// <returns>The HTTP status: 200 stored, 403 the user lacks the role, 404 the book or page is unknown, 400 refused panels</returns>
    public async Task<HttpStatusCode> PutPagePanelsAsync(string bookId, int pageNumber, PagePanelsUpdateDto update, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var json = JsonSerializer.Serialize(update, ContractsJson.Default.PagePanelsUpdateDto);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient!.PutAsync(
            $"api/stripwolf/v1/books/{Uri.EscapeDataString(bookId)}/panels/{pageNumber}", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning($"StripWolf Server refused the panels of page {pageNumber}: {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        return response.StatusCode;
    }

    /// <summary>
    /// <c>PUT api/stripwolf/v1/books/{id}/pages/{number}/type</c> (StripWolf Server, needs the "Edit panels" role): the type and
    /// double-page flag of one page; they win over the ComicInfo.xml's. Connection errors are thrown.
    /// </summary>
    /// <returns>The HTTP status: 200 or 204 stored, 403 the user lacks the role, 404 the book or page is unknown</returns>
    public async Task<HttpStatusCode> PutPageTypeAsync(string bookId, int pageNumber, PageTypeUpdateDto update, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var json = JsonSerializer.Serialize(update, ContractsJson.Default.PageTypeUpdateDto);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient!.PutAsync(
            $"{StripWolfApiRouter.StripWolfApiPath}books/{Uri.EscapeDataString(bookId)}/pages/{pageNumber}/type", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning($"StripWolf Server refused the type of page {pageNumber}: {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        return response.StatusCode;
    }

    /// <summary>
    /// Whether the user may change panels and page types on the StripWolf Server (<c>GET api/stripwolf/v1/users/me</c>: the "Edit
    /// panels" role, admins always may). Null when the server did not say. Connection errors are thrown.
    /// </summary>
    public async Task<bool?> CanEditPagesAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"{StripWolfApiRouter.StripWolfApiPath}users/me", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var user = await JsonSerializer.DeserializeAsync(stream, StripWolf.Server.Contracts.Json.KomgaJsonContext.Default.UserDto, cancellationToken);
        return user is null ? null : user.Roles.Contains(UserRoles.Admin) || user.Roles.Contains(UserRoles.PanelEdit);
    }
}
