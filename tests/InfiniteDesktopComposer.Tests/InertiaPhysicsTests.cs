using InfiniteDesktopComposer.Application.Motion;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class InertiaPhysicsTests
{
    [Fact]
    public void Release_estimates_signed_screen_velocity_in_pixels_per_millisecond()
    {
        var tracker = new PanVelocityTracker();
        Assert.True(tracker.Record(new ScreenPoint(100, -200), 0));

        Assert.True(tracker.TryRelease(new ScreenPoint(120, -230), 10, out var velocity));

        Assert.Equal(2, velocity!.X);
        Assert.Equal(-3, velocity.Y);
    }

    [Fact]
    public void Release_caps_vector_speed_without_changing_diagonal_direction()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);

        Assert.True(tracker.TryRelease(new ScreenPoint(60, 80), 10, out var velocity));

        Assert.Equal(4.8, velocity!.X, 12);
        Assert.Equal(6.4, velocity.Y, 12);
    }

    [Fact]
    public void Velocity_capping_handles_large_finite_coordinates_without_overflow()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);

        Assert.True(tracker.TryRelease(new ScreenPoint(6e200, -8e200), 10, out var velocity));

        Assert.Equal(4.8, velocity!.X, 12);
        Assert.Equal(-6.4, velocity.Y, 12);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7.999)]
    public void Release_requires_at_least_eight_milliseconds_of_positive_history(double duration)
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);

        Assert.False(tracker.TryRelease(new ScreenPoint(100, 0), duration, out var velocity));
        Assert.Null(velocity);
    }

    [Fact]
    public void Eight_milliseconds_is_sufficient_for_release_estimation()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);

        Assert.True(tracker.TryRelease(new ScreenPoint(8, 0), 8, out var velocity));
        Assert.Equal(1, velocity!.X);
    }

    [Fact]
    public void Equal_timestamp_samples_replace_endpoint_without_inventing_time()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);
        tracker.Record(new ScreenPoint(10, 0), 10);
        tracker.Record(new ScreenPoint(20, 0), 10);

        Assert.True(tracker.TryRelease(new ScreenPoint(30, 0), 10, out var velocity));
        Assert.Equal(3, velocity!.X);

        tracker.Record(new ScreenPoint(0, 0), 100);
        tracker.Record(new ScreenPoint(1_000, 0), 100);
        Assert.False(tracker.TryRelease(new ScreenPoint(2_000, 0), 100, out velocity));
        Assert.Null(velocity);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Invalid_sample_invalidates_existing_estimator(double invalidTimestamp)
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);
        tracker.Record(new ScreenPoint(10, 0), 10);

        Assert.False(tracker.Record(new ScreenPoint(10, 0), invalidTimestamp));
        Assert.False(tracker.TryRelease(new ScreenPoint(20, 0), 20, out var velocity));
        Assert.Null(velocity);
    }

    [Fact]
    public void Missing_sample_invalidates_existing_estimator()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);
        tracker.Record(new ScreenPoint(10, 0), 10);

        Assert.False(tracker.Record(null!, 11));
        Assert.False(tracker.TryRelease(new ScreenPoint(20, 0), 20, out var velocity));
        Assert.Null(velocity);
    }

    [Fact]
    public void Invalid_release_cannot_reuse_prior_velocity()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);
        tracker.Record(new ScreenPoint(10, 0), 10);

        Assert.False(tracker.TryRelease(new ScreenPoint(20, 0), 5, out var velocity));
        Assert.Null(velocity);
        Assert.False(tracker.TryRelease(new ScreenPoint(20, 0), 20, out velocity));
    }

    [Fact]
    public void Release_after_more_than_a_hundred_milliseconds_idle_has_no_fling()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);
        tracker.Record(new ScreenPoint(100, 0), 10);

        Assert.False(tracker.TryRelease(new ScreenPoint(100, 0), 111, out var velocity));
        Assert.Null(velocity);
    }

    [Fact]
    public void Samples_older_than_a_hundred_milliseconds_do_not_distort_release_speed()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(-1_000, 0), 0);
        tracker.Record(new ScreenPoint(0, 0), 20);

        Assert.True(tracker.TryRelease(new ScreenPoint(100, 0), 120, out var velocity));
        Assert.Equal(1, velocity!.X);
    }

    [Fact]
    public void Sample_history_retains_at_most_fifteen_distinct_timestamps()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(-1_000, 0), 0);
        for (var time = 1; time <= 14; time++)
            tracker.Record(new ScreenPoint(time, 0), time);

        Assert.True(tracker.TryRelease(new ScreenPoint(15, 0), 15, out var velocity));
        Assert.Equal(1, velocity!.X);
    }

    [Fact]
    public void Reset_and_release_both_consume_old_history()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(0, 0), 0);
        tracker.Record(new ScreenPoint(10, 0), 10);
        tracker.Reset();
        Assert.False(tracker.TryRelease(new ScreenPoint(20, 0), 20, out _));

        tracker.Record(new ScreenPoint(0, 0), 0);
        Assert.True(tracker.TryRelease(new ScreenPoint(10, 0), 10, out _));
        Assert.False(tracker.TryRelease(new ScreenPoint(20, 0), 20, out var velocity));
        Assert.Null(velocity);
    }

    [Fact]
    public void Stationary_history_has_no_release_velocity()
    {
        var tracker = new PanVelocityTracker();
        tracker.Record(new ScreenPoint(-12, 8), 0);

        Assert.False(tracker.TryRelease(new ScreenPoint(-12, 8), 100, out var velocity));
        Assert.Null(velocity);
    }

    [Fact]
    public void Motion_integrates_exponential_decay_instead_of_using_endpoint_velocity()
    {
        var motion = new InertiaMotion(new PanVelocity(1, -0.5), 100);

        Assert.True(motion.TryAdvance(100 + 1000.0 / 60, out var frame));

        Assert.Equal(15.990736450143961, frame!.OffsetX, 10);
        Assert.Equal(-7.995368225071981, frame.OffsetY, 10);
        Assert.False(frame.Stopped);
        Assert.True(motion.IsActive);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(240)]
    public void Refresh_rates_reach_the_same_exact_per_axis_stopping_distance(int refreshRate)
    {
        var motion = new InertiaMotion(new PanVelocity(1, -0.5), 0);
        InertiaFrame? frame = null;
        for (var index = 1; index <= refreshRate * 2 && motion.IsActive; index++)
            Assert.True(motion.TryAdvance(index * 1000.0 / refreshRate, out frame));

        Assert.False(motion.IsActive);
        Assert.NotNull(frame);
        Assert.True(frame.Stopped);
        Assert.Equal(195.88652151426362, frame.OffsetX, 9);
        Assert.Equal(-95.94441870086382, frame.OffsetY, 9);
    }

    [Fact]
    public void Slow_subpixel_motion_retains_fractional_displacement_until_exact_stop()
    {
        var motion = new InertiaMotion(new PanVelocity(0.03, 0), 0);
        Assert.True(motion.TryAdvance(1000.0 / 240, out var first));
        Assert.InRange(first!.OffsetX, 0.12, 0.125);

        InertiaFrame? frame = first;
        for (var index = 2; index < 100 && motion.IsActive; index++)
            motion.TryAdvance(index * 1000.0 / 240, out frame);

        Assert.False(motion.IsActive);
        Assert.True(frame!.Stopped);
        Assert.Equal(1.998842056267996, frame.OffsetX, 11);
        Assert.Equal(0, frame.OffsetY);
    }

    [Fact]
    public void Each_axis_stops_at_its_own_threshold_time()
    {
        var motion = new InertiaMotion(new PanVelocity(0.05, 0.03), 0);
        motion.TryAdvance(60, out _);
        Assert.True(motion.TryAdvance(120, out var intermediate));
        Assert.True(motion.IsActive);
        Assert.False(intermediate!.Stopped);
        Assert.Equal(1.998842056267996, intermediate.OffsetY, 11);
        motion.TryAdvance(180, out _);
        Assert.True(motion.TryAdvance(240, out var terminal));

        Assert.True(terminal!.Stopped);
        Assert.Equal(5.996526168803989, terminal.OffsetX, 11);
        Assert.Equal(intermediate.OffsetY, terminal.OffsetY);
        Assert.False(motion.TryAdvance(241, out var after));
        Assert.Null(after);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.02, -0.02)]
    [InlineData(-0.019, 0.019)]
    public void Velocity_at_or_below_per_axis_stop_threshold_starts_inactive(double x, double y)
    {
        var motion = new InertiaMotion(new PanVelocity(x, y), 0);

        Assert.False(motion.IsActive);
        Assert.False(motion.TryAdvance(16, out var frame));
        Assert.Null(frame);
    }

    [Fact]
    public void Motion_caps_directly_supplied_velocity_vectors()
    {
        var motion = new InertiaMotion(new PanVelocity(6e200, -8e200), 0);

        Assert.True(motion.TryAdvance(1000.0 / 60, out var frame));

        Assert.Equal(76.75553496069102, frame!.OffsetX, 9);
        Assert.Equal(-102.34071328092135, frame.OffsetY, 9);
    }

    [Fact]
    public void Same_time_ticks_do_not_simulate_time_or_cancel_active_motion()
    {
        var motion = new InertiaMotion(new PanVelocity(1, 0), 100);
        Assert.False(motion.TryAdvance(100, out var sameTime));
        Assert.Null(sameTime);
        Assert.True(motion.IsActive);
        Assert.True(motion.TryAdvance(110, out var before));
        Assert.False(motion.TryAdvance(110, out sameTime));
        Assert.Null(sameTime);
        Assert.True(motion.TryAdvance(120, out var after));

        var uninterrupted = new InertiaMotion(new PanVelocity(1, 0), 100);
        uninterrupted.TryAdvance(120, out var expected);
        Assert.True(after!.OffsetX > before!.OffsetX);
        Assert.Equal(expected!.OffsetX, after.OffsetX, 11);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Invalid_advance_does_not_change_trajectory_or_time_origin(double invalidTimestamp)
    {
        var motion = new InertiaMotion(new PanVelocity(1, -0.1), 0);
        motion.TryAdvance(10, out _);

        Assert.False(motion.TryAdvance(invalidTimestamp, out var invalid));
        Assert.Null(invalid);
        Assert.True(motion.IsActive);
        Assert.True(motion.TryAdvance(20, out var actual));

        var uninterrupted = new InertiaMotion(new PanVelocity(1, -0.1), 0);
        uninterrupted.TryAdvance(20, out var expected);
        Assert.Equal(expected!.OffsetX, actual!.OffsetX, 11);
        Assert.Equal(expected.OffsetY, actual.OffsetY, 11);
    }

    [Fact]
    public void Integration_caps_each_step_at_sixty_milliseconds_without_catching_up()
    {
        var motion = new InertiaMotion(new PanVelocity(1, 0), 0);

        Assert.True(motion.TryAdvance(120, out var capped));
        Assert.Equal(51.832076610309343, capped!.OffsetX, 10);
        Assert.True(motion.TryAdvance(140, out var actual));

        var expectedMotion = new InertiaMotion(new PanVelocity(1, 0), 0);
        expectedMotion.TryAdvance(60, out _);
        expectedMotion.TryAdvance(80, out var expected);
        Assert.Equal(expected!.OffsetX, actual!.OffsetX, 10);
    }

    [Fact]
    public void Tick_gap_of_exactly_two_hundred_fifty_milliseconds_is_still_capped_motion()
    {
        var motion = new InertiaMotion(new PanVelocity(1, 0), 0);

        Assert.True(motion.TryAdvance(250, out var frame));

        Assert.Equal(51.832076610309343, frame!.OffsetX, 10);
        Assert.False(frame.Stopped);
        Assert.True(motion.IsActive);
    }

    [Fact]
    public void Larger_tick_gap_stops_without_any_extra_displacement()
    {
        var motion = new InertiaMotion(new PanVelocity(1, -1), 0);
        motion.TryAdvance(10, out var before);

        Assert.True(motion.TryAdvance(260.001, out var stopped));

        Assert.True(stopped!.Stopped);
        Assert.Equal(before!.OffsetX, stopped.OffsetX);
        Assert.Equal(before.OffsetY, stopped.OffsetY);
        Assert.False(motion.IsActive);
        Assert.False(motion.TryAdvance(261, out var after));
        Assert.Null(after);
    }

    [Fact]
    public void Initial_large_tick_gap_stops_with_zero_displacement()
    {
        var motion = new InertiaMotion(new PanVelocity(1, 1), 0);

        Assert.True(motion.TryAdvance(251, out var stopped));

        Assert.True(stopped!.Stopped);
        Assert.Equal(0, stopped.OffsetX);
        Assert.Equal(0, stopped.OffsetY);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Public_physics_values_reject_nonfinite_data(double invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PanVelocity(invalid, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PanVelocity(1, invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InertiaFrame(invalid, 1, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InertiaFrame(1, invalid, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InertiaMotion(new PanVelocity(1, 1), invalid));
    }

    [Fact]
    public void Motion_rejects_a_missing_velocity()
    {
        Assert.Throws<ArgumentNullException>(() => new InertiaMotion(null!, 0));
    }
}
