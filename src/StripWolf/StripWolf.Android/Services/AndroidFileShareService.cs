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


using System.IO;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using StripWolf.Core.Services;

namespace StripWolf.Core.Android.Services;

/// <summary>
/// Opens the Android share sheet (ACTION_SEND) for a comic file. The file is offered through <see cref="ShareFileProvider"/>
/// with a read grant for the chosen app only. A file outside the provider's folders is first copied to the cache.
/// </summary>
public class AndroidFileShareService : IFileShareService
{
    /// <summary>
    /// Copies of files outside the app's own folders, see Resources/xml/share_file_paths.xml
    /// </summary>
    private static string ShareCacheDirectory => Path.Combine(Application.Context.CacheDir!.AbsolutePath, "shared");

    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public async Task ShareFileAsync(string filePath, string mimeType, string title)
    {
        var context = (Context?)MainActivity.Current ?? Application.Context;
        var authority = context.PackageName + ShareFileProvider.AuthoritySuffix;

        global::Android.Net.Uri uri;
        try
        {
            uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, authority, new Java.IO.File(filePath))!;
        }
        catch (Java.Lang.IllegalArgumentException)
        {
            // Not below a shared folder: share a copy from the cache, which is replaced by the next share
            if (Directory.Exists(ShareCacheDirectory))
            {
                Directory.Delete(ShareCacheDirectory, true);
            }
            Directory.CreateDirectory(ShareCacheDirectory);
            var copy = Path.Combine(ShareCacheDirectory, Path.GetFileName(filePath));
            await using (var source = File.OpenRead(filePath))
            await using (var target = File.Create(copy))
            {
                await source.CopyToAsync(target);
            }
            uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, authority, new Java.IO.File(copy))!;
        }

        var send = new Intent(Intent.ActionSend);
        send.SetType(mimeType);
        send.PutExtra(Intent.ExtraStream, uri);
        send.PutExtra(Intent.ExtraTitle, title);
        // ClipData carries the read grant to the app the user picks in the chooser
        send.ClipData = ClipData.NewRawUri(title, uri);
        send.AddFlags(ActivityFlags.GrantReadUriPermission);

        var chooser = Intent.CreateChooser(send, title)!;
        if (context is not Activity)
        {
            chooser.AddFlags(ActivityFlags.NewTask);
        }
        context.StartActivity(chooser);
    }
}

/// <summary>
/// Gives the app the user shares a comic with read access to that one file.
/// An own subclass, so it can't clash with a FileProvider from a library or the update installer's.
/// </summary>
[ContentProvider(new[] { "com.dapplo.StripWolf" + AuthoritySuffix }, Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/share_file_paths")]
public class ShareFileProvider : AndroidX.Core.Content.FileProvider
{
    public const string AuthoritySuffix = ".share";
}
