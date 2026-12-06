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


using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace StripWolf.Core.Services;

/// <summary>
/// Shows a file in the file manager of the desktop, with the file selected where the platform can.
/// No command line is built from the path: Windows uses the shell API, macOS/Linux pass it as a single argument.
/// </summary>
public static class FileLocation
{
    /// <summary>
    /// Only desktops have a file manager to show a file in
    /// </summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>
    /// Opens the folder of the file with the file selected; false when the file doesn't exist or this isn't possible here,
    /// an exception when no file manager could be started
    /// </summary>
    public static async Task<bool> ShowInFolderAsync(string filePath)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            await ShowOnWindowsAsync(fullPath);
            return true;
        }

        if (OperatingSystem.IsMacOS())
        {
            // Finder reveals (selects) the file
            return await RunAsync("open", "-R", fullPath) == 0;
        }

        // Linux: the file manager D-Bus interface selects the file (Nautilus, Dolphin, Nemo, Caja, Thunar...), xdg-open
        // of the folder when there is none. Commas separate dbus-send array items, so they are escaped in the URI.
        var uri = new Uri(fullPath).AbsoluteUri.Replace(",", "%2C", StringComparison.Ordinal);
        if (await RunAsync("dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "--type=method_call",
                "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems", "array:string:" + uri, "string:") == 0)
        {
            return true;
        }

        if (await RunAsync("xdg-open", File.Exists(fullPath) ? Path.GetDirectoryName(fullPath)! : fullPath) != 0)
        {
            throw new InvalidOperationException("No file manager could be started");
        }

        return true;
    }

    /// <summary>
    /// Runs a program with the arguments passed one by one (no shell, no command line parsing), the exit code or -1
    /// </summary>
    private static async Task<int> RunAsync(string program, params string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return -1;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            Logger.Warning($"FileLocation: {program} failed: {ex.Message}");
            return -1;
        }
    }

    /// <summary>
    /// SHOpenFolderAndSelectItems on an STA thread with COM initialized: Explorer opens the parent folder with the file selected
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static Task ShowOnWindowsAsync(string fullPath)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int initialized = CoInitializeEx(IntPtr.Zero, CoInitApartmentThreaded);
            var pidl = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(fullPath, IntPtr.Zero, out pidl, 0, out _));
                // No child items: the parent folder of pidl is opened and the item itself selected
                Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0));
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
            finally
            {
                if (pidl != IntPtr.Zero)
                {
                    ILFree(pidl);
                }

                if (initialized >= 0)
                {
                    CoUninitialize();
                }
            }
        })
        {
            IsBackground = true,
            Name = "ShowInFolder"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private const uint CoInitApartmentThreaded = 0x2;

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint itemCount, IntPtr items, uint flags);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);
}
