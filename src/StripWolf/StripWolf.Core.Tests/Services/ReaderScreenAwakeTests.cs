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
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class ReaderScreenAwakeTests
{
    private readonly RecordingScreenAwakeService _screen = new();
    private readonly ManualTimeProvider _time = new();

    private ReaderScreenAwake Create() => new(_screen, _time);

    [Fact]
    public void StartReading_KeepsTheScreenOn_UntilTheTimeIsUp()
    {
        using var screenAwake = Create();

        screenAwake.StartReading(10);
        Assert.True(_screen.IsOn);

        _time.Advance(TimeSpan.FromMinutes(9));
        Assert.True(_screen.IsOn);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(_screen.IsOn);
        Assert.False(screenAwake.IsKeptOn);
    }

    [Fact]
    public void ReadingActivity_StartsTheTimeAgain()
    {
        using var screenAwake = Create();
        screenAwake.StartReading(5);

        _time.Advance(TimeSpan.FromMinutes(4));
        screenAwake.OnReadingActivity();
        _time.Advance(TimeSpan.FromMinutes(4));
        Assert.True(_screen.IsOn);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(_screen.IsOn);
    }

    [Fact]
    public void ReadingActivity_AfterTheTimeWasUp_KeepsTheScreenOnAgain()
    {
        using var screenAwake = Create();
        screenAwake.StartReading(5);
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.False(_screen.IsOn);

        screenAwake.OnReadingActivity();

        Assert.True(_screen.IsOn);
    }

    [Fact]
    public void StopReading_ReleasesTheScreenRightAway_AndActivityDoesNothingAfterwards()
    {
        using var screenAwake = Create();
        screenAwake.StartReading(10);

        screenAwake.StopReading();
        Assert.False(_screen.IsOn);

        screenAwake.OnReadingActivity();
        Assert.False(_screen.IsOn);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public void Off_NeverKeepsTheScreenOn()
    {
        using var screenAwake = Create();

        screenAwake.StartReading(ReaderScreenAwake.Off);
        screenAwake.OnReadingActivity();

        Assert.False(_screen.IsOn);
        Assert.Empty(_screen.Calls);
    }

    [Fact]
    public void Always_KeepsTheScreenOnWithoutATimer()
    {
        using var screenAwake = Create();

        screenAwake.StartReading(ReaderScreenAwake.Always);
        _time.Advance(TimeSpan.FromHours(5));

        Assert.True(_screen.IsOn);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public void AppInTheBackground_ReleasesTheScreen_BackInFrontKeepsItOnAgain()
    {
        using var screenAwake = Create();
        screenAwake.StartReading(10);

        screenAwake.SetAppActive(false);
        Assert.False(_screen.IsOn);
        screenAwake.OnReadingActivity();
        Assert.False(_screen.IsOn);

        screenAwake.SetAppActive(true);
        Assert.True(_screen.IsOn);
    }

    [Fact]
    public void AppInTheBackground_WithoutAComicOpen_DoesNotTouchTheScreen()
    {
        using var screenAwake = Create();

        screenAwake.SetAppActive(false);
        screenAwake.SetAppActive(true);

        Assert.Empty(_screen.Calls);
    }

    [Fact]
    public void ATimerCallbackThatIsLate_DoesNotReleaseAfterNewActivity()
    {
        using var screenAwake = Create();
        screenAwake.StartReading(5);
        _time.Advance(TimeSpan.FromMinutes(5), fireTimers: false);

        // Activity moves the time while the callback of the old time is already on its way
        screenAwake.OnReadingActivity();
        _time.FireCapturedCallbacks();

        Assert.True(_screen.IsOn);
    }

    private sealed class RecordingScreenAwakeService : IScreenAwakeService
    {
        public List<bool> Calls { get; } = [];

        public bool IsOn => Calls.Count > 0 && Calls[^1];

        public void SetKeepScreenOn(bool keepScreenOn) => Calls.Add(keepScreenOn);
    }

    /// <summary>
    /// A clock which only moves when the test says so, its timers fire on <see cref="Advance"/>
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private readonly List<ManualTimer> _captured = [];
        private DateTimeOffset _now = new(2026, 12, 19, 20, 0, 0, TimeSpan.Zero);

        public int ActiveTimers => _timers.Count(t => t.DueAt is not null);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by, bool fireTimers = true)
        {
            _now += by;
            foreach (var timer in _timers.Where(t => t.DueAt <= _now).ToList())
            {
                timer.DueAt = null;
                if (fireTimers)
                {
                    timer.Fire();
                }
                else
                {
                    _captured.Add(timer);
                }
            }
        }

        public void FireCapturedCallbacks()
        {
            foreach (var timer in _captured)
            {
                timer.Fire();
            }
            _captured.Clear();
        }

        private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? DueAt { get; set; }

            public void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
                return true;
            }

            public void Dispose()
            {
                DueAt = null;
                owner._timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
