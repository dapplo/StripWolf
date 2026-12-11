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
using System.Threading;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using StripWolf.Core.Services;

namespace StripWolf.Core.Android.Services;

/// <summary>
/// Keeps the app process running while comics are imported, also when the user leaves the app: without a
/// foreground service Android suspends or kills a background app, and an import of many files stopped halfway.
/// Android calls it a "foreground" service because it must show a notification, the work itself runs in the
/// background. The service is stopped as soon as the import queue is empty.
/// </summary>
public sealed class AndroidBackgroundWorkService : IBackgroundWorkService
{
    private readonly Lock _lock = new();
    private bool _isRunning;
    private bool _askedForNotificationPermission;

    public void Update(string title, string text, int done, int total)
    {
        var context = global::Android.App.Application.Context;
        lock (_lock)
        {
            ImportForegroundService.SetProgress(title, text, done, total);
            if (_isRunning)
            {
                ImportForegroundService.UpdateNotification(context);
                return;
            }

            try
            {
                var intent = new Intent(context, typeof(ImportForegroundService));
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    context.StartForegroundService(intent);
                }
                else
                {
                    context.StartService(intent);
                }
                _isRunning = true;
            }
            catch (Exception ex)
            {
                // E.g. ForegroundServiceStartNotAllowedException when the app is in the background already: the
                // import continues as long as Android lets the app run, and after a restart otherwise
                Logger.Warning($"[AndroidBackgroundWorkService] Failed to start the foreground service: {ex.Message}");
            }
        }

        AskForNotificationPermission();
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_isRunning)
            {
                return;
            }
            _isRunning = false;

            try
            {
                var context = global::Android.App.Application.Context;
                context.StopService(new Intent(context, typeof(ImportForegroundService)));
            }
            catch (Exception ex)
            {
                Logger.Warning($"[AndroidBackgroundWorkService] Failed to stop the foreground service: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Android 13+: without the permission the service still runs, only the progress notification isn't shown.
    /// Asked once per app start, when an import begins.
    /// </summary>
    private void AskForNotificationPermission()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || _askedForNotificationPermission)
        {
            return;
        }
        _askedForNotificationPermission = true;

        var activity = MainActivity.Current;
        if (activity is null)
        {
            return;
        }

        activity.RunOnUiThread(() =>
        {
            try
            {
                if (activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
                {
                    activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], 4711);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"[AndroidBackgroundWorkService] Failed to ask for the notification permission: {ex.Message}");
            }
        });
    }
}

/// <summary>
/// The foreground service with the import progress notification, see <see cref="AndroidBackgroundWorkService"/>
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class ImportForegroundService : Service
{
    private const string ChannelId = "stripwolf_imports";
    private const int NotificationId = 4711;

    private static readonly Lock ProgressLock = new();
    private static string _title = "StripWolf";
    private static string _text = string.Empty;
    private static int _done;
    private static int _total;

    private PowerManager.WakeLock? _wakeLock;

    internal static void SetProgress(string title, string text, int done, int total)
    {
        lock (ProgressLock)
        {
            _title = title;
            _text = text;
            _done = done;
            _total = total;
        }
    }

    internal static void UpdateNotification(Context context)
    {
        try
        {
            if (context.GetSystemService(NotificationService) is NotificationManager notificationManager)
            {
                notificationManager.Notify(NotificationId, BuildNotification(context));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"[ImportForegroundService] Failed to update the notification: {ex.Message}");
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var notification = BuildNotification(this);
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeDataSync);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }

        // The screen may go off during a long import: keep the CPU running (released when the service stops)
        if (_wakeLock is null && GetSystemService(PowerService) is PowerManager powerManager)
        {
            _wakeLock = powerManager.NewWakeLock(WakeLockFlags.Partial, "StripWolf:Import");
            _wakeLock?.SetReferenceCounted(false);
            // A limit, in case the service is never stopped (it is when the queue is empty)
            _wakeLock?.Acquire((long)TimeSpan.FromHours(3).TotalMilliseconds);
        }

        // Not restarted by Android after it was killed: the import continues when the app is started again
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        try
        {
            if (_wakeLock?.IsHeld == true)
            {
                _wakeLock.Release();
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"[ImportForegroundService] Failed to release the wake lock: {ex.Message}");
        }
        _wakeLock = null;
        base.OnDestroy();
    }

    private static Notification BuildNotification(Context context)
    {
        string title;
        string text;
        int done;
        int total;
        lock (ProgressLock)
        {
            title = _title;
            text = _text;
            done = _done;
            total = _total;
        }

        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            EnsureChannel(context, title);
            builder = new Notification.Builder(context, ChannelId);
        }
        else
        {
#pragma warning disable CA1422 // The constructor without channel is the only one before Android 8
            builder = new Notification.Builder(context);
#pragma warning restore CA1422
        }

        // Looked up by name: the generated Resource class lives in the project's root namespace
        var smallIcon = context.Resources?.GetIdentifier("ic_notification_import", "drawable", context.PackageName) ?? 0;
        builder.SetSmallIcon(smallIcon != 0 ? smallIcon : global::Android.Resource.Drawable.StatSysDownload)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetProgress(Math.Max(total, 1), Math.Min(done, Math.Max(total, 1)), total == 0);

        // Tapping the notification opens the app (its import list is in the Activity tab)
        var launchIntent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        if (launchIntent is not null)
        {
            var pendingIntentFlags = OperatingSystem.IsAndroidVersionAtLeast(23)
                ? PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent
                : PendingIntentFlags.UpdateCurrent;
            builder.SetContentIntent(PendingIntent.GetActivity(context, 0, launchIntent, pendingIntentFlags));
        }

        return builder.Build();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android26.0")]
    private static void EnsureChannel(Context context, string name)
    {
        if (context.GetSystemService(NotificationService) is not NotificationManager notificationManager ||
            notificationManager.GetNotificationChannel(ChannelId) is not null)
        {
            return;
        }

        // Low importance: no sound, no pop-up, only in the notification shade
        var channel = new NotificationChannel(ChannelId, name, NotificationImportance.Low);
        notificationManager.CreateNotificationChannel(channel);
    }
}
