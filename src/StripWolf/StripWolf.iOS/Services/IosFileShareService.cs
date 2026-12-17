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


using System;
using System.Linq;
using System.Threading.Tasks;
using Foundation;
using StripWolf.Core.Services;
using UIKit;

namespace StripWolf.Core.iOS.Services;

/// <summary>
/// Opens the iOS share sheet (UIActivityViewController) for a comic file: AirDrop, Messages, Mail, Save to Files, other apps.
/// </summary>
public class IosFileShareService : IFileShareService
{
    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public Task ShareFileAsync(string filePath, string mimeType, string title)
    {
        var presenter = TopViewController();
        if (presenter is null)
        {
            throw new InvalidOperationException("No view controller to show the share sheet from");
        }

        var sheet = new UIActivityViewController(new NSObject[] { NSUrl.FromFilename(filePath) }, null);
        // An iPad shows the sheet as a popover, which needs an anchor: the middle of the screen, without an arrow
        if (sheet.PopoverPresentationController is { } popover && presenter.View is { } view)
        {
            popover.SourceView = view;
            popover.SourceRect = new CoreGraphics.CGRect(view.Bounds.GetMidX(), view.Bounds.GetMidY(), 0, 0);
            popover.PermittedArrowDirections = 0;
        }
        presenter.PresentViewController(sheet, true, null);
        return Task.CompletedTask;
    }

    private static UIViewController? TopViewController()
    {
        var window = UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIWindowScene>()
            .SelectMany(scene => scene.Windows)
            .FirstOrDefault(w => w.IsKeyWindow);
        var controller = window?.RootViewController;
        while (controller?.PresentedViewController is { } presented)
        {
            controller = presented;
        }
        return controller;
    }
}
