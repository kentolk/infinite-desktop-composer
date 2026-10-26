using System.Text.RegularExpressions;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class WindowMatchingTests
{
    private readonly WindowMatchingService matcher = new();
    private static RuntimeWindow Window(string process = "editor", string? path = @"C:\Apps\editor.exe", string? windowClass = "EditorClass", string title = "project.txt", string? identity = "document-1")
        => new(Guid.NewGuid(), 123, 42, process, path, windowClass, title, identity);

    [Fact]
    public void EveryConfiguredCriterionMustMatchWithoutPriorityTieBreaking()
    {
        var rule = new WindowMatchRule("EDITOR", @"c:/apps/EDITOR.EXE", "editorclass", "^project[.]txt$", 999, "document-1");
        var right = Window();
        var result = matcher.Match(rule, [right, Window(title: "other.txt"), Window(identity: "document-2"), Window(path: @"D:\editor.exe")]);
        Assert.Equal(WindowMatchStatus.Unique, result.Status);
        Assert.Equal(right.RuntimeId, result.UniqueWindowId);
    }

    [Fact]
    public void WindowClassIsAnIdentifierAndDoesNotNormalizePathSeparators()
    {
        Assert.Equal(WindowMatchStatus.NotFound, matcher.Match(new("editor", windowClass: "panel/sub"),
            [Window(windowClass: @"panel\sub")]).Status);
    }

    [Fact]
    public void TwoDifferentWindowsRemainAmbiguousEvenInSameProcess()
    {
        var first = Window(); var second = Window();
        var result = matcher.Match(new("editor", priority: int.MaxValue), [first, second]);
        Assert.Equal(WindowMatchStatus.Ambiguous, result.Status);
        Assert.Equal(new[] { first.RuntimeId, second.RuntimeId }, result.CandidateWindowIds);
        Assert.Null(result.UniqueWindowId);
    }

    [Fact]
    public void DuplicateEqualObservationCollapsesWithoutMutatingInputs()
    {
        var window = Window(); var input = new[] { window, window };
        Assert.Equal(window.RuntimeId, matcher.Match(new("editor"), input).UniqueWindowId);
        Assert.Equal(new[] { window, window }, input);
    }

    [Fact]
    public void ConflictingDuplicateRuntimeTokensAreRejected()
    {
        var first = Window();
        var second = new RuntimeWindow(first.RuntimeId, first.Handle, first.ProcessId, "other");
        Assert.Throws<ArgumentException>(() => matcher.Match(new("editor"), [first, second]));
    }

    [Theory]
    [InlineData("other", @"C:\Apps\editor.exe", "EditorClass", "project.txt", "document-1")]
    [InlineData("editor", @"D:\editor.exe", "EditorClass", "project.txt", "document-1")]
    [InlineData("editor", @"C:\Apps\editor.exe", "OtherClass", "project.txt", "document-1")]
    [InlineData("editor", @"C:\Apps\editor.exe", "EditorClass", "PROJECT.TXT", "document-1")]
    [InlineData("editor", @"C:\Apps\editor.exe", "EditorClass", "project.txt", "DOCUMENT-1")]
    public void KnownMismatchProvesAbsence(string process, string path, string windowClass, string title, string identity)
    {
        var result = matcher.Match(new("editor", @"C:\Apps\editor.exe", "EditorClass", "^project[.]txt$", additionalIdentity: "document-1"), [Window(process, path, windowClass, title, identity)]);
        Assert.Equal(WindowMatchStatus.NotFound, result.Status);
    }

    [Theory]
    [InlineData(null, "EditorClass", "document-1")]
    [InlineData(@"C:\Apps\editor.exe", null, "document-1")]
    [InlineData(@"C:\Apps\editor.exe", "EditorClass", null)]
    public void UnknownRequiredMetadataCannotBecomeNotFound(string? path, string? windowClass, string? identity)
    {
        Assert.Throws<WindowMatchIndeterminateException>(() => matcher.Match(new("editor", @"C:\Apps\editor.exe", "EditorClass", additionalIdentity: "document-1"), [Window(path: path, windowClass: windowClass, identity: identity)]));
    }

    [Fact]
    public void UnknownProcessCannotBecomeNotFoundWhenOtherCriteriaArePlausible()
    {
        Assert.Throws<WindowMatchIndeterminateException>(() => matcher.Match(new("editor", windowClass: "EditorClass"), [Window(process: WindowMatchingService.UnknownProcessName, path: null)]));
    }

    [Fact]
    public void KnownMismatchStillExcludesCandidateWithOtherMissingMetadata()
    {
        Assert.Equal(WindowMatchStatus.NotFound, matcher.Match(new("editor", @"C:\Apps\editor.exe", "EditorClass"), [Window(path: null, windowClass: "DifferentClass")]).Status);
    }

    [Fact]
    public void UncertainCandidateCannotHideBesideOneConfirmedMatch()
    {
        Assert.Throws<WindowMatchIndeterminateException>(() => matcher.Match(new("editor", @"C:\Apps\editor.exe"), [Window(), Window(path: null)]));
    }

    [Fact]
    public void MissingOptionalRuleCriteriaDoNotRequireRuntimeMetadata()
    {
        var window = Window(path: null, windowClass: null, identity: null);
        Assert.Equal(window.RuntimeId, matcher.Match(new("editor"), [window]).UniqueWindowId);
    }

    [Fact]
    public void NoCandidatesIsNotFound()
        => Assert.Equal(WindowMatchStatus.NotFound, matcher.Match(new("editor"), []).Status);

    [Fact]
    public void RegexTimeoutPropagatesRatherThanReportingAbsence()
    {
        var input = new string('a', 100000) + "!";
        Assert.Throws<RegexMatchTimeoutException>(() => matcher.Match(new("editor", titlePattern: "^(a+)+$"), [Window(title: input)]));
    }

    [Fact]
    public void InputValidationRejectsNulls()
    {
        Assert.Throws<ArgumentNullException>(() => matcher.Match(null!, []));
        Assert.Throws<ArgumentNullException>(() => matcher.Match(new("editor"), null!));
        Assert.Throws<ArgumentException>(() => matcher.Match(new("editor"), [null!]));
    }
}
