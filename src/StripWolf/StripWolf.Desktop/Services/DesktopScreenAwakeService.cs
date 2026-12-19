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
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace StripWolf.Core.Services;

/// <summary>
/// Desktop implementation of <see cref="IScreenAwakeService"/>, with what each OS offers for this (video players
/// and browsers use the same): a display power request on Windows, an IOKit power assertion on macOS and the
/// freedesktop.org ScreenSaver inhibition over D-Bus on Linux (GNOME, KDE, Xfce, ...). None of them changes the
/// user's power settings, and each is given back when the app ends.
/// </summary>
public sealed class DesktopScreenAwakeService : IScreenAwakeService
{
    private const string Reason = "Reading a comic";

    private readonly Lock _lock = new();
    private readonly IScreenAwakeService _platform = OperatingSystem.IsWindows() ? new WindowsDisplayRequest()
        : OperatingSystem.IsMacOS() ? new MacPowerAssertion()
        : OperatingSystem.IsLinux() ? new LinuxScreenSaverInhibition()
        : new UnsupportedScreenAwakeService();
    private bool _keepScreenOn;

    /// <inheritdoc />
    public void SetKeepScreenOn(bool keepScreenOn)
    {
        lock (_lock)
        {
            // The OS calls count (each request needs its own release), so only changes go through
            if (_keepScreenOn == keepScreenOn)
            {
                return;
            }
            _keepScreenOn = keepScreenOn;
            try
            {
                _platform.SetKeepScreenOn(keepScreenOn);
            }
            catch (Exception ex)
            {
                // Missing on this OS version or desktop: the screen timeout simply applies
                Debug.WriteLine($"DesktopScreenAwakeService: Could not {(keepScreenOn ? "keep the screen on" : "release the screen")}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Windows: a power request (PowerCreateRequest / PowerSetRequest with PowerRequestDisplayRequired), not tied to a
    /// thread like SetThreadExecutionState, so the reader's timer can release it from any thread.
    /// </summary>
    private sealed class WindowsDisplayRequest : IScreenAwakeService
    {
        private const uint PowerRequestContextVersion = 0;
        private const uint PowerRequestContextSimpleString = 0x1;
        private const int PowerRequestDisplayRequired = 0;
        private static readonly IntPtr InvalidHandleValue = new(-1);

        private IntPtr _request;

        public void SetKeepScreenOn(bool keepScreenOn)
        {
            if (_request == IntPtr.Zero)
            {
                if (!keepScreenOn)
                {
                    return;
                }

                // The reason string is shown by "powercfg /requests"; it is kept for the lifetime of the request (the app)
                var context = new ReasonContext
                {
                    Version = PowerRequestContextVersion,
                    Flags = PowerRequestContextSimpleString,
                    SimpleReasonString = Marshal.StringToHGlobalUni("StripWolf: " + Reason)
                };
                var request = PowerCreateRequest(ref context);
                if (request == IntPtr.Zero || request == InvalidHandleValue)
                {
                    Marshal.FreeHGlobal(context.SimpleReasonString);
                    throw new InvalidOperationException($"PowerCreateRequest failed ({Marshal.GetLastPInvokeError()})");
                }
                _request = request;
            }

            var succeeded = keepScreenOn
                ? PowerSetRequest(_request, PowerRequestDisplayRequired)
                : PowerClearRequest(_request, PowerRequestDisplayRequired);
            if (succeeded == 0)
            {
                throw new InvalidOperationException($"Power request failed ({Marshal.GetLastPInvokeError()})");
            }
        }

        /// <summary>
        /// REASON_CONTEXT: the union holds a simple string here, the two extra pointers give it the size of its
        /// larger (detailed) member
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ReasonContext
        {
            public uint Version;
            public uint Flags;
            public IntPtr SimpleReasonString;
            public IntPtr Reserved1;
            public IntPtr Reserved2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int PowerSetRequest(IntPtr powerRequest, int requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int PowerClearRequest(IntPtr powerRequest, int requestType);
    }

    /// <summary>
    /// macOS: an IOKit power assertion of the type PreventUserIdleDisplaySleep (as video players use)
    /// </summary>
    private sealed class MacPowerAssertion : IScreenAwakeService
    {
        private const string IoKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
        private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const uint AssertionLevelOn = 255;
        private const uint StringEncodingUtf8 = 0x08000100;

        private uint? _assertionId;

        public void SetKeepScreenOn(bool keepScreenOn)
        {
            if (keepScreenOn && _assertionId is null)
            {
                var type = CreateCfString("PreventUserIdleDisplaySleep");
                var name = CreateCfString("StripWolf: " + Reason);
                try
                {
                    var result = IOPMAssertionCreateWithName(type, AssertionLevelOn, name, out var assertionId);
                    if (result != 0)
                    {
                        throw new InvalidOperationException($"IOPMAssertionCreateWithName failed ({result})");
                    }
                    _assertionId = assertionId;
                }
                finally
                {
                    CFRelease(type);
                    CFRelease(name);
                }
            }
            else if (!keepScreenOn && _assertionId is { } assertionId)
            {
                _assertionId = null;
                IOPMAssertionRelease(assertionId);
            }
        }

        private static IntPtr CreateCfString(string value)
        {
            var utf8 = Marshal.StringToCoTaskMemUTF8(value);
            try
            {
                var cfString = CFStringCreateWithCString(IntPtr.Zero, utf8, StringEncodingUtf8);
                return cfString != IntPtr.Zero ? cfString : throw new InvalidOperationException("CFStringCreateWithCString failed");
            }
            finally
            {
                Marshal.FreeCoTaskMem(utf8);
            }
        }

        [DllImport(IoKit)]
        private static extern int IOPMAssertionCreateWithName(IntPtr assertionType, uint assertionLevel, IntPtr assertionName, out uint assertionId);

        [DllImport(IoKit)]
        private static extern int IOPMAssertionRelease(uint assertionId);

        [DllImport(CoreFoundation)]
        private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, IntPtr cString, uint encoding);

        [DllImport(CoreFoundation)]
        private static extern void CFRelease(IntPtr cf);
    }

    /// <summary>
    /// Linux: org.freedesktop.ScreenSaver Inhibit / UnInhibit on the session bus, which the common desktops offer
    /// (GNOME through its screensaver proxy, KDE, Xfce, ...). The desktop drops the inhibition by itself when the
    /// app ends, as it belongs to the D-Bus connection.
    /// </summary>
    private sealed class LinuxScreenSaverInhibition : IScreenAwakeService
    {
        private const string Service = "org.freedesktop.ScreenSaver";
        private const string ObjectPath = "/org/freedesktop/ScreenSaver";

        private readonly SemaphoreSlim _gate = new(1, 1);
        private volatile bool _wanted;
        private uint? _cookie;

        public void SetKeepScreenOn(bool keepScreenOn)
        {
            // D-Bus calls are asynchronous: the latest wish wins, whatever order the calls finish in
            _wanted = keepScreenOn;
            _ = ApplyAsync();
        }

        private async Task ApplyAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_wanted && _cookie is null)
                {
                    _cookie = await InhibitAsync().ConfigureAwait(false);
                }
                else if (!_wanted && _cookie is { } cookie)
                {
                    _cookie = null;
                    await UnInhibitAsync(cookie).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                // No session bus or no screensaver service (e.g. a bare window manager): the screen timeout applies
                Debug.WriteLine($"DesktopScreenAwakeService: D-Bus screensaver inhibition failed: {ex.Message}");
            }
            finally
            {
                _gate.Release();
            }
        }

        private static Task<uint> InhibitAsync()
        {
            var connection = DBusConnection.Session;
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(Service, ObjectPath, Service, "Inhibit", "ss");
            writer.WriteString("StripWolf");
            writer.WriteString(Reason);
            return connection.CallMethodAsync(writer.CreateMessage(), static (Message message, object? _) => message.GetBodyReader().ReadUInt32(), null);
        }

        private static Task UnInhibitAsync(uint cookie)
        {
            var connection = DBusConnection.Session;
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(Service, ObjectPath, Service, "UnInhibit", "u");
            writer.WriteUInt32(cookie);
            return connection.CallMethodAsync(writer.CreateMessage());
        }
    }
}
