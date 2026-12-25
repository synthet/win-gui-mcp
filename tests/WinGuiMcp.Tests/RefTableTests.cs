using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Tests;

public class RefTableTests
{
    [Theory]
    [InlineData("w1e1", true)]
    [InlineData("w12e42", true)]
    [InlineData("w1", false)]
    [InlineData("e1", false)]
    public void RefFormat_ValidatesPattern(string value, bool expected) =>
        Assert.Equal(expected, RefFormat.IsValid(value));

    [Fact]
    public void Resolve_ReturnsStaleForOldSnapshot()
    {
        var table = new RefTable();
        var oldSnapshot = Guid.NewGuid();
        var node = new UemNode { Ref = "w1e1", Source = "uia", Role = "Button", Name = "OK" };

        table.Add(new RefEntry
        {
            Ref = "w1e1",
            Hwnd = 123,
            Element = null!,
            Bbox = new Bbox(0, 0, 10, 10),
            Source = "uia",
            Patterns = ["Invoke"],
            SnapshotId = oldSnapshot,
            Node = node
        });

        var ex = Assert.Throws<ToolException>(() => table.Resolve("w1e1", Guid.NewGuid()));
        Assert.Equal(ErrorCodes.ElementNotFound, ex.Error.Code);
        Assert.True(ex.Error.Details?["stale"] as bool?);
    }

    [Fact]
    public void FindElement_ReturnsNthMatch()
    {
        var table = new RefTable();
        var snapshotId = Guid.NewGuid();

        for (var i = 1; i <= 2; i++)
        {
            var node = new UemNode { Ref = $"w1e{i}", Source = "uia", Role = "Button", Name = "Save" };
            table.Add(new RefEntry
            {
                Ref = node.Ref,
                Hwnd = 1,
                Element = null!,
                Bbox = new Bbox(0, 0, 10, 10),
                Source = "uia",
                Patterns = [],
                SnapshotId = snapshotId,
                Node = node
            });
        }

        var second = table.FindElement(1, snapshotId, "name", "Save", "exact", 1, out var matchCount);
        Assert.Equal(2, matchCount);
        Assert.Equal("w1e2", second.Ref);
    }
}

/// <summary>wait_for gives the element it found a ref of its own, also when the snapshot holds that element already.</summary>
public class RefOutsideTheSnapshotTests
{
    [Fact]
    public void FindElement_CountsNoElementTwice()
    {
        var table = new RefTable();
        var snapshotId = Guid.NewGuid();
        Assert.False(table.HasSnapshot(snapshotId));
        foreach (var (number, inSnapshot) in new[] { (2, false), (1, true) })
        {
            var node = new UemNode { Ref = $"w1e{number}", Source = "uia", Role = "Button", Name = "Save" };
            table.Add(new RefEntry
            {
                Ref = node.Ref, Hwnd = 1, Element = null!, Bbox = new Bbox(0, 0, 10, 10), Source = "uia", Patterns = [],
                SnapshotId = snapshotId, Node = node, InSnapshot = inSnapshot
            });
            Assert.Equal(inSnapshot, table.HasSnapshot(snapshotId));
        }

        Assert.Equal("w1e1", table.FindElement(1, snapshotId, "name", "Save", "exact", 0, out var matchCount).Ref);
        Assert.Equal(1, matchCount);
        Assert.Equal("w1e2", table.Resolve("w1e2", snapshotId).Ref); // its ref still works
    }
}

public class SnapshotSessionTests
{
    [Fact]
    public void IdleTimeout_ClearsSession()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var session = new SnapshotSession(clock, TimeSpan.FromMinutes(1)) { IsOpen = _ => true }; // the window is made up
        session.RegisterWindow(100);
        session.SetSnapshotId(1, Guid.NewGuid());

        clock.Advance(TimeSpan.FromMinutes(2));
        session.EnsureNotExpired();

        Assert.Null(session.GetCurrentSnapshotId(1));
        Assert.Null(session.TryGetWindowIndex(100));
    }

    private static string AddRef(SnapshotSession session, int window, Guid snapshot)
    {
        var refValue = session.AllocateElementRef(window);
        session.RefTable.Add(new RefEntry
        {
            Ref = refValue, Hwnd = 100, Element = null!, Bbox = new Bbox(0, 0, 10, 10), Source = "uia", Patterns = [],
            SnapshotId = snapshot, Node = new UemNode { Ref = refValue, Source = "uia", Role = "Button", Name = "OK" }
        });
        return refValue;
    }

    private static ToolError Refused(SnapshotSession session, string refValue) =>
        Assert.Throws<ToolException>(() => session.RefTable.Resolve(refValue, session.GetCurrentSnapshotId(RefFormat.Parse(refValue).WindowIndex))).Error;

    /// <summary>wgui-9c1tl AC-1: an agent that kept an old ref is told to take a new snapshot, not that the ref never existed.</summary>
    [Fact]
    public void RefFromAnOlderSnapshot_IsStale()
    {
        var session = new SnapshotSession(new SystemClock());
        var window = session.RegisterWindow(100);
        var old = AddRef(session, window, session.SetSnapshotId(window, Guid.NewGuid()));
        var current = AddRef(session, window, session.SetSnapshotId(window, Guid.NewGuid()));

        var error = Refused(session, old);

        Assert.Equal(ErrorCodes.ElementNotFound, error.Code);
        Assert.Equal(old, error.Details!["ref"]);
        Assert.True(error.Details.GetValueOrDefault("stale") as bool?);
        Assert.Equal(current, session.RefTable.Resolve(current, session.GetCurrentSnapshotId(window)).Ref);
    }

    [Fact]
    public void RefOfAClosedWindowOrAnExpiredSession_IsStale()
    {
        var session = new SnapshotSession(new SystemClock());
        var window = session.RegisterWindow(100);
        var closed = AddRef(session, window, session.SetSnapshotId(window, Guid.NewGuid()));
        session.RemoveWindow(100);
        Assert.True(Refused(session, closed).Details!.GetValueOrDefault("stale") as bool?);

        window = session.RegisterWindow(100);
        var expired = AddRef(session, window, session.SetSnapshotId(window, Guid.NewGuid()));
        session.Clear();
        Assert.True(Refused(session, expired).Details!.GetValueOrDefault("stale") as bool?);
    }

    /// <summary>wgui-9c1tl AC-2: also for an element number that was given out, but for another window.</summary>
    [Fact]
    public void RefThatWasNeverIssued_IsNotFoundWithoutStale()
    {
        var session = new SnapshotSession(new SystemClock());
        var first = session.RegisterWindow(100);
        var second = session.RegisterWindow(200);
        AddRef(session, first, session.SetSnapshotId(first, Guid.NewGuid()));
        AddRef(session, second, session.SetSnapshotId(second, Guid.NewGuid()));
        session.SetSnapshotId(first, Guid.NewGuid());
        session.InvalidateRefs();

        foreach (var refValue in new[] { "w1e3", "w1e2", "w2e1", "w9e1", "w1e0" })
        {
            var error = Refused(session, refValue);
            Assert.Equal(ErrorCodes.ElementNotFound, error.Code);
            Assert.False(error.Details!.ContainsKey("stale"), refValue);
        }
    }

    private sealed class FakeClock(DateTimeOffset start) : IClock
    {
        private DateTimeOffset _now = start;
        public DateTimeOffset UtcNow => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    /// <summary>Every tool starts with EnsureNotExpired. Before, the refs of a closed window stayed until the session ended.</summary>
    [Fact]
    public void RefsOfAClosedWindow_AreStale()
    {
        var open = new HashSet<nint> { 100, 200 };
        var session = new SnapshotSession(new SystemClock()) { IsOpen = open.Contains };
        var snapshot = Guid.NewGuid();
        string Ref(nint handle)
        {
            var window = session.RegisterWindow(handle);
            session.SetSnapshotId(window, snapshot);
            var value = session.AllocateElementRef(window);
            session.RefTable.Add(new RefEntry
            {
                Ref = value, Hwnd = handle, Element = null!, Bbox = new Bbox(0, 0, 10, 10), Source = "uia", Patterns = [],
                SnapshotId = snapshot, Node = new UemNode { Ref = value, Source = "uia", Role = "Button", Name = "OK" }
            });
            return value;
        }
        var (closed, other) = (Ref(100), Ref(200));

        session.EnsureNotExpired();
        Assert.Equal(100, session.RefTable.Resolve(closed, snapshot).Hwnd); // still open

        open.Remove(100);
        session.EnsureNotExpired();

        var error = Assert.Throws<ToolException>(() => session.RefTable.Resolve(closed, null)).Error;
        Assert.Equal(ErrorCodes.ElementNotFound, error.Code);
        Assert.True(error.Details!["stale"] is true);
        Assert.Null(session.TryGetWindowIndex(100));
        Assert.Equal(200, session.RefTable.Resolve(other, snapshot).Hwnd);

        // Windows can give the handle to a new window. Its refs must not look like the old ones.
        open.Add(100);
        Assert.NotEqual(RefFormat.Parse(closed).WindowIndex, session.RegisterWindow(100));
    }
}
