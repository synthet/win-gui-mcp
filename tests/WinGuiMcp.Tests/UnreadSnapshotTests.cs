using FlaUI.Core.AutomationElements;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Tests;

/// <summary>
/// What a snapshot could not read must not look like something that is not there. No window is needed: every property
/// read of a null element fails, as for an element that has just vanished, and the test supplies the children.
/// </summary>
public sealed class UnreadSnapshotTests
{
    private static readonly AutomationElement Unreadable = null!;

    /// <summary>Walks a root; each entry answers one request for children, in order, and null is a failed one.</summary>
    private static UemNode Walk(string detail, AutomationElement[]?[] answers)
    {
        var next = 0;
        using var builder = new UiaSnapshotBuilder { ReadChildren = _ => answers[next++] ?? throw new TimeoutException() };
        var session = new SnapshotSession(new SystemClock());
        var window = session.RegisterWindow(100);
        var snapshot = session.SetSnapshotId(window, Guid.NewGuid());
        var index = 0;
        var root = builder.WalkElement(Unreadable, window, ref index, snapshot, 100, detail, includeOffscreen: true, 0, 32, session);
        Assert.Equal(answers.Length, next);
        return root;
    }

    [Fact]
    public void ChildrenThatCannotBeRead_MarkTheParent()
    {
        var root = Walk("control", [null]);
        Assert.Contains("incomplete", root.States ?? []);
        Assert.Null(root.Children);
    }

    /// <summary>A container without a name is kept only for what is in it, so a failed look inside says nothing.</summary>
    [Fact]
    public void AChildDroppedBecauseItCouldNotBeRead_MarksTheParent()
    {
        var root = Walk("control", [[Unreadable], null]);
        Assert.Contains("incomplete", root.States ?? []);
        Assert.Null(root.Children);
    }

    [Fact]
    public void OnlyTheParentOfTheGapIsMarked()
    {
        var root = Walk("content", [[Unreadable], null]);
        Assert.DoesNotContain("incomplete", root.States ?? []);
        Assert.Contains("incomplete", Assert.Single(root.Children!).States ?? []);
    }

    [Fact]
    public void ACompleteSnapshot_IsNotMarked()
    {
        Assert.DoesNotContain("incomplete", Walk("control", [[]]).States ?? []);
        // The child is empty and has no name: left out on purpose.
        Assert.DoesNotContain("incomplete", Walk("control", [[Unreadable], []]).States ?? []);
    }

    [Fact]
    public void AnElementThatCannotSayWhetherItIsAPassword_IsProtected() => Assert.True(UiaSnapshotBuilder.IsProtected(Unreadable));
}
