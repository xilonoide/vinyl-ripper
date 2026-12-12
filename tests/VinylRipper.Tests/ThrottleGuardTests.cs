using VinylRipper.Ripping;

namespace VinylRipper.Tests;

public class ThrottleGuardTests
{
    private DateTimeOffset _now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    private ThrottleGuard Guard() => new(Pause, () => _now);

    private static void Fail(ThrottleGuard guard, int times)
    {
        for (var i = 0; i < times; i++) guard.Finished(guard.Started(), throttled: true);
    }

    [Fact]
    public void A_streak_of_blocked_tracks_pauses()
    {
        var guard = Guard();

        Fail(guard, ThrottleGuard.Threshold - 1);
        Assert.Null(guard.PausedUntil);

        Fail(guard, 1);
        Assert.Equal(_now + Pause, guard.PausedUntil);
        Assert.False(guard.Blocked);

        _now += Pause;
        Assert.Null(guard.PausedUntil);
    }

    [Fact]
    public void Another_streak_after_the_pause_stops_it()
    {
        var guard = Guard();
        Fail(guard, ThrottleGuard.Threshold);
        _now += Pause;

        Fail(guard, ThrottleGuard.Threshold);

        Assert.True(guard.Blocked);
    }

    [Fact]
    public void A_track_that_works_forgets_the_streak_and_the_pause()
    {
        var guard = Guard();
        Fail(guard, ThrottleGuard.Threshold);
        _now += Pause;

        guard.Finished(guard.Started(), throttled: false);
        Fail(guard, ThrottleGuard.Threshold);

        Assert.False(guard.Blocked);
        Assert.NotNull(guard.PausedUntil);
    }

    [Fact]
    public void Tracks_already_running_when_the_pause_started_do_not_count_after_it()
    {
        var guard = Guard();
        var running = Enumerable.Range(0, 2).Select(_ => guard.Started()).ToList();
        Fail(guard, ThrottleGuard.Threshold);
        _now += Pause;

        foreach (var epoch in running) guard.Finished(epoch, throttled: true);
        Fail(guard, ThrottleGuard.Threshold - 1);

        Assert.False(guard.Blocked);
    }
}
