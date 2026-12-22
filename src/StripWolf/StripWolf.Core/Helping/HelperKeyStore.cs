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

using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Core.Services;
using StripWolf.Helpers;

namespace StripWolf.Core.Helping;

/// <summary>Keeps the server this app helps, with the helper's key, in an encrypted file beside the other credentials</summary>
public sealed class HelperKeyStore(SettingsService settings) : IHelperStore
{
    internal const string FileName = "helper.dat";

    public HelperSettings? Load()
    {
        if (settings.LoadPrivateFile(FileName) is not { } json)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(json, HelperKeyContext.Default.HelperSettings) is { Server.Length: > 0, Key.Length: > 0, Folders: not null } known ? known : null;
        }
        catch (JsonException ex)
        {
            Logger.Warning($"The settings of the server helper can't be read: {ex.Message}");
            return null;
        }
    }

    public void Save(HelperSettings helper) => settings.SavePrivateFile(FileName, JsonSerializer.Serialize(helper, HelperKeyContext.Default.HelperSettings));

    public void Delete() => settings.SavePrivateFile(FileName, null);
}

[JsonSerializable(typeof(HelperSettings))]
internal sealed partial class HelperKeyContext : JsonSerializerContext;
