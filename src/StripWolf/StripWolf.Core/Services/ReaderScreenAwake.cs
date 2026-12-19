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


namespace StripWolf.Core.Services;

/// <summary>
/// Keeps the screen on while a comic is open in the reader, for a chosen time after the last reading activity
/// (page turn, tap, key, wheel). When that time has passed without activity, when the reader is left or when the
/// app is no longer in front, the screen goes back to the device's own timeout. So a reader who falls asleep or
/// forgets the device doesn't keep the screen on for hours.
/// </summary>
public sealed class ReaderScreenAwake : IDisposable
{
    /// <summary>
    /// Setting value: keep the screen on as long as a comic is open in the reader, without a time limit.
    /// </summary>
    public const int Always = -1;

    /// <summary>
    /// Setting value: never keep the screen on, the device's own timeout applies.
    /// </summary>
    public const int Off = 0;

    private readonly IScreenAwakeService _screenAwakeService;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private ITimer? _timer;
    private DateTimeOffset _releaseAt;
    private int _minutes;
    private bool _isReading;
    private bool _isAppActive = true;
    private bool _isKeptOn;

    public ReaderScreenAwake(IScreenAwakeService screenAwakeService, TimeProvider timeProvider)
    {
        _screenAwakeService = screenAwakeService;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Whether the screen is kept on right now.
    /// </summary>
    public bool IsKeptOn
    {
        get
        {
            lock (_lock)
            {
                return _isKeptOn;
            }
        }
    }

    /// <summary>
    /// A comic is open in the reader: keeps the screen on for <paramref name="minutes"/> from now on, every reading
    /// activity (<see cref="OnReadingActivity"/>) starts that time again.
    /// </summary>
    /// <param name="minutes">Minutes after the last activity, <see cref="Always"/> or <see cref="Off"/>.</param>
    public void StartReading(int minutes)
    {
        lock (_lock)
        {
            _isReading = true;
            _minutes = minutes;
            KeepOnOrRelease();
        }
    }

    /// <summary>
    /// The reader saw activity (page turn, tap, key, wheel): the screen stays on for the full time again.
    /// Does nothing when no comic is open.
    /// </summary>
    public void OnReadingActivity()
    {
        lock (_lock)
        {
            if (_isReading)
            {
                KeepOnOrRelease();
            }
        }
    }

    /// <summary>
    /// The app came to the front (<c>true</c>) or went to the background / lost the focus (<c>false</c>).
    /// In the background the screen goes back to the device's timeout, back in front it is kept on again.
    /// </summary>
    public void SetAppActive(bool isActive)
    {
        lock (_lock)
        {
            if (_isAppActive == isActive)
            {
                return;
            }
            _isAppActive = isActive;
            KeepOnOrRelease();
        }
    }

    /// <summary>
    /// The reader was left: the screen goes back to the device's own timeout right away.
    /// </summary>
    public void StopReading()
    {
        lock (_lock)
        {
            _isReading = false;
            KeepOnOrRelease();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        StopReading();
    }

    /// <summary>
    /// Keeps the screen on and (re)starts the time, or releases it when it shouldn't be kept on. Called under the lock.
    /// </summary>
    private void KeepOnOrRelease()
    {
        if (!_isReading || !_isAppActive || _minutes == Off)
        {
            Release();
            return;
        }

        // The platform services ignore a repeated "on", setting it every time also restores it when the platform
        // lost it (e.g. a recreated Android activity)
        _isKeptOn = true;
        _screenAwakeService.SetKeepScreenOn(true);

        if (_minutes == Always)
        {
            DisposeTimer();
            return;
        }

        var dueTime = TimeSpan.FromMinutes(_minutes);
        _releaseAt = _timeProvider.GetUtcNow() + dueTime;
        if (_timer is null)
        {
            _timer = _timeProvider.CreateTimer(_ => OnTimeUp(), null, dueTime, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer.Change(dueTime, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimeUp()
    {
        lock (_lock)
        {
            // An activity can move the time while this call was already on its way: only release when it is up
            if (_timer is not null && _timeProvider.GetUtcNow() >= _releaseAt)
            {
                Release();
            }
        }
    }

    private void Release()
    {
        DisposeTimer();
        if (!_isKeptOn)
        {
            return;
        }
        _isKeptOn = false;
        _screenAwakeService.SetKeepScreenOn(false);
    }

    private void DisposeTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
