using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using ComStub = WinGuiMcp.Tests.RepeatedInputTests.ComStub;

namespace WinGuiMcp.Tests;

/// <summary>
/// A snapshot takes what it reads of each child from the cache, but never whether it is a password field, nor its text.
/// Headless: the elements are made up.
/// </summary>
public sealed class SnapshotCacheTests : IDisposable
{
    private const int ValuePattern = 10002, RangeValuePattern = 10003, ControlType = 30003, Name = 30005, IsPassword = 30019, Value = 30045, RangeValue = 30047;
    private const int EditControl = 50004;

    private readonly UIA3Automation _automation = new();
    private readonly List<string> _calls = [];

    public SnapshotCacheTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    /// <summary>Answers a live read and a cached one differently. A property that is not listed is not supported.</summary>
    private AutomationElement Element(string name, Dictionary<int, object> live, Dictionary<int, object> cached, params int[] patterns)
    {
        var text = ComStub.Create<IUIAutomationValuePattern>((method, _) => throw new NotSupportedException(method));
        var range = ComStub.Create<IUIAutomationRangeValuePattern>((method, _) => throw new NotSupportedException(method));
        return new AutomationElement(new UIA3FrameworkAutomationElement(_automation, ComStub.Create<IUIAutomationElement>((method, args) =>
        {
            var id = (int)args[0]!;
            _calls.Add($"{name} {(method.StartsWith("GetCached") ? "cached" : "live")} {id}");
            return method switch
            {
                "GetCurrentPattern" or "GetCachedPattern" => !patterns.Contains(id) ? null : id == ValuePattern ? text : range,
                "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" => Answer(live, id),
                "GetCachedPropertyValueEx" => Answer(cached, id),
                _ => throw new NotSupportedException(method)
            };
        })));
    }

    private object Answer(Dictionary<int, object> answers, int id) =>
        !answers.TryGetValue(id, out var answer) ? _automation.NotSupportedValue
        : answer is Exception ex ? throw ex
        : answer;

    private UemNode Walk(AutomationElement root, params AutomationElement[] children)
    {
        using var builder = new UiaSnapshotBuilder { ReadChildren = e => ReferenceEquals(e, root) ? children : [] };
        var session = new SnapshotSession(new SystemClock());
        var window = session.RegisterWindow(100);
        var index = 0;
        return builder.WalkElement(root, window, ref index, session.SetSnapshotId(window, Guid.NewGuid()), 100, "control", includeOffscreen: true, 0, 32, session);
    }

    private AutomationElement Root() => Element("root", new() { [ControlType] = 50032, [Name] = "now" }, new() { [ControlType] = 50032, [Name] = "before" });

    public static TheoryData<object?> PasswordAnswers => new() { true, new COMException("gone", unchecked((int)0x80040201)) };

    /// <summary>The cache knows nothing of the password; a live read says that it is one, or fails.</summary>
    [Theory]
    [MemberData(nameof(PasswordAnswers))]
    public void APasswordField_IsNotRead_WhateverTheCacheSays(object isPassword)
    {
        var field = Element("field",
            new() { [IsPassword] = isPassword, [Value] = "secret", [RangeValue] = 7.0 },
            new() { [ControlType] = EditControl, [Name] = "PIN", [IsPassword] = false, [Value] = "secret", [RangeValue] = 7.0 },
            ValuePattern, RangeValuePattern);

        var node = Assert.Single(Walk(Root(), field).Children!);

        Assert.Equal("PIN", node.Name);
        Assert.Null(node.Value);
        Assert.Null(node.PatternValues);
        Assert.DoesNotContain($"field live {Value}", _calls);
        Assert.DoesNotContain($"field cached {Value}", _calls);
    }

    [Fact]
    public void AnotherField_GivesItsPresentText()
    {
        var field = Element("field",
            new() { [IsPassword] = false, [Value] = "present" },
            new() { [ControlType] = EditControl, [Name] = "City", [Value] = "old" },
            ValuePattern);

        Assert.Equal("present", Assert.Single(Walk(Root(), field).Children!).Value);
    }

    [Fact]
    public void ASearchWithoutAnEnd_IsAnError()
    {
        var root = Root();
        using var builder = new UiaSnapshotBuilder { ReadChildren = _ => [root] };

        Assert.Throws<InvalidOperationException>(() => builder.FirstBelow(root, _ => false));
    }

    [Fact]
    public void ASearch_GoesOnAfterAnElementThatHasVanished()
    {
        var (root, vanished, other) = (Root(), Element("vanished", [], []), Element("other", [], []));
        using var builder = new UiaSnapshotBuilder
        {
            ReadChildren = e => ReferenceEquals(e, root) ? [vanished, other]
                : ReferenceEquals(e, vanished) ? throw new COMException("gone", unchecked((int)0x80040201)) : []
        };

        Assert.Same(other, builder.FirstBelow(root, e => ReferenceEquals(e, other)));
        // A new one may have taken its place, so this does not show that something is gone.
        Assert.ThrowsAny<Exception>(() => builder.FirstBelow(root, _ => false, whole: true));
    }

    /// <summary>That is what makes it faster: an element without a value needs no call of its own.</summary>
    [Fact]
    public void TheRestOfAChild_ComesFromTheCache()
    {
        var button = Element("button", [], new() { [ControlType] = 50000, [Name] = "OK" });

        Assert.Equal("OK", Assert.Single(Walk(Root(), button).Children!).Name);
        Assert.DoesNotContain(_calls, c => c.StartsWith("button live"));
    }

    /// <summary>With <c>rootRef</c> the root comes from an earlier snapshot, and so does what it has cached.</summary>
    [Fact]
    public void TheRoot_IsReadLive()
    {
        Assert.Equal("now", Walk(Root()).Name);
        Assert.DoesNotContain(_calls, c => c.StartsWith("root cached"));
        Assert.False(CacheRequest.IsCachingActive); // nothing on this thread reads from the cache afterwards
    }
}
