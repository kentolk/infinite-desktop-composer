using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class LaunchAndMatchingTests
{
    private static WindowPlacement Window(LaunchProfile? profile = null, bool autoLaunch = true) =>
        new(Guid.NewGuid(), Guid.NewGuid(), new WindowMatchRule("editor"),
            new VirtualRect(new VirtualPoint(0, 0), new VirtualSize(640, 480)), autoLaunch: autoLaunch, launchProfile: profile);

    [Fact]
    public void Auto_launch_defaults_on_but_requires_an_enabled_attached_profile()
    {
        var placement = Window();
        var disabled = new LaunchProfile(Guid.NewGuid(), @"C:\Apps\editor.exe", isEnabled: false);
        var enabled = new LaunchProfile(Guid.NewGuid(), @"C:\Apps\editor.exe", isEnabled: true);

        Assert.True(placement.AutoLaunch);
        Assert.False(placement.CanAutoLaunch);
        Assert.False(placement.WithLaunchProfile(disabled).CanAutoLaunch);
        Assert.True(placement.WithLaunchProfile(enabled).CanAutoLaunch);
        Assert.False(placement.WithLaunchProfile(enabled).WithAutoLaunch(false).CanAutoLaunch);
    }

    [Fact]
    public void Launch_profiles_are_disabled_until_explicitly_permitted_and_own_their_arguments()
    {
        var args = new List<string> { "--file", "my notes.txt", "" };
        var profile = new LaunchProfile(Guid.NewGuid(), @"C:\Apps\editor.exe", args, @"C:\Work");
        args[0] = "changed";

        Assert.False(profile.IsEnabled);
        Assert.Equal(new[] { "--file", "my notes.txt", "" }, profile.Arguments);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)profile.Arguments).Clear());
        Assert.Throws<ArgumentException>(() => new LaunchProfile(Guid.Empty, "editor.exe"));
        Assert.Throws<ArgumentException>(() => new LaunchProfile(Guid.NewGuid(), " "));
        Assert.Throws<ArgumentException>(() => new LaunchProfile(Guid.NewGuid(), "editor.exe", [null!]));
    }

    [Fact]
    public void Launch_policy_stops_at_the_attempt_limit_and_never_overrides_user_permission()
    {
        var policy = new LaunchPolicy(3, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(2));
        var allowed = Window(new LaunchProfile(Guid.NewGuid(), "editor.exe", isEnabled: true));

        Assert.True(policy.AllowsAttempt(allowed, 0));
        Assert.True(policy.AllowsAttempt(allowed, 1));
        Assert.True(policy.AllowsAttempt(allowed, 2));
        Assert.False(policy.AllowsAttempt(allowed, 3));
        Assert.False(policy.AllowsAttempt(allowed, int.MaxValue));
        Assert.False(policy.AllowsAttempt(Window(), 0));
        Assert.False(policy.AllowsAttempt(allowed.WithAutoLaunch(false), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.AllowsAttempt(allowed, -1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Launch_attempt_budget_cannot_be_zero_negative_or_unbounded(int invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LaunchPolicy(invalid, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Launch_waits_and_delays_are_positive_and_capped()
    {
        foreach (var invalid in new[] { TimeSpan.Zero, TimeSpan.FromTicks(-1), TimeSpan.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new LaunchPolicy(2, invalid, TimeSpan.FromSeconds(5)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LaunchPolicy(2, TimeSpan.FromSeconds(1), invalid));
        }
    }

    [Fact]
    public void Matching_never_selects_an_arbitrary_window_when_more_than_one_candidate_exists()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var notFound = WindowMatchResult.FromCandidates([]);
        var unique = WindowMatchResult.FromCandidates([first]);
        var ambiguous = WindowMatchResult.FromCandidates([first, second]);

        Assert.Equal(WindowMatchStatus.NotFound, notFound.Status);
        Assert.Null(notFound.UniqueWindowId);
        Assert.Equal(WindowMatchStatus.Unique, unique.Status);
        Assert.Equal(first, unique.UniqueWindowId);
        Assert.Equal(WindowMatchStatus.Ambiguous, ambiguous.Status);
        Assert.Null(ambiguous.UniqueWindowId);
    }

    [Fact]
    public void Match_results_own_candidate_input_and_collapse_duplicate_observations_of_same_window()
    {
        var id = Guid.NewGuid();
        var candidates = new List<Guid> { id, id };
        var result = WindowMatchResult.FromCandidates(candidates);
        candidates.Add(Guid.NewGuid());

        Assert.Equal(WindowMatchStatus.Unique, result.Status);
        Assert.Single(result.CandidateWindowIds);
        Assert.Throws<NotSupportedException>(() => ((IList<Guid>)result.CandidateWindowIds).Clear());
        Assert.Throws<ArgumentException>(() => WindowMatchResult.FromCandidates([Guid.Empty]));
    }

    [Fact]
    public void Matching_rules_require_process_identity_and_validate_optional_criteria()
    {
        Assert.Throws<ArgumentException>(() => new WindowMatchRule(" "));
        Assert.Throws<ArgumentException>(() => new WindowMatchRule("editor", executablePath: " "));
        Assert.Throws<ArgumentException>(() => new WindowMatchRule("editor", windowClass: " "));
        Assert.ThrowsAny<ArgumentException>(() => new WindowMatchRule("editor", titlePattern: "["));
        var rule = new WindowMatchRule("editor", @"C:\Apps\editor.exe", "EditorClass", ".*notes.*", 10, "profile-a");
        Assert.Equal("profile-a", rule.AdditionalIdentity);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Placement_candidate_cannot_offer_a_nonfinite_score(double invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlacementCandidate(
            new VirtualRect(new VirtualPoint(0, 0), new VirtualSize(10, 10)), PlacementSource.SmartPlacement, invalid));
    }

    [Fact]
    public void Placement_candidates_reject_an_undefined_source()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlacementCandidate(
            new VirtualRect(new VirtualPoint(0, 0), new VirtualSize(10, 10)), (PlacementSource)99, 0));
    }
}
