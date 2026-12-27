using System.Text.Json.Nodes;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>wgui-2x3n5: when region-stable and region-changed hold. The images are made up; no window is captured.</summary>
public sealed class WaitForRegionTests
{
    private const string A = "0000000000000000000000000000000000000000000000000000000000000000";
    private const string NearA = "0000000000000000000000000000000000000000000000000000000000000007";
    private const string B = "ffffffff00000000000000000000000000000000000000000000000000000000";

    private static FrameLook Look(string hash, string method = WindowCapture.MethodWgc, int width = 100, bool occluded = false) =>
        new(new FrameHash(hash, 100, 100, 100), width, 50, method, occluded);

    [Fact]
    public void Stable_NeedsTheWholeQuietTime()
    {
        var wait = new RegionWait(stable: true, settleMs: 200);

        Assert.False(wait.Observe(Look(A), 0, 40));
        Assert.False(wait.Observe(Look(NearA), 239, 250)); // the first image may be from any moment up to 40
        Assert.True(wait.Observe(Look(A), 240, 260));
    }

    [Fact]
    public void Stable_StartsAgainAfterAChange()
    {
        var wait = new RegionWait(stable: true, settleMs: 200);

        Assert.False(wait.Observe(Look(A), 0, 10));
        Assert.False(wait.Observe(Look(B), 300, 310));
        Assert.False(wait.Observe(Look(B), 400, 410));
        Assert.True(wait.Observe(Look(B), 510, 520));
    }

    [Fact]
    public void Stable_WithoutAQuietTime_StillTakesTwoLooks()
    {
        var wait = new RegionWait(stable: true, settleMs: 0);

        Assert.False(wait.Observe(Look(A), 0, 10));
        Assert.True(wait.Observe(Look(A), 11, 20));
    }

    /// <summary>With longer pauses each look can hit the same moment of the blinking.</summary>
    [Theory]
    [InlineData(200, 40)]
    [InlineData(200, 60)]
    [InlineData(1000, 40)]
    [InlineData(1000, 50)]
    [InlineData(1000, 60)]
    public void Stable_IsNotFooledByBlinking(int settleMs, int captureMs)
    {
        for (var phase = 0; phase < 240; phase += 5)
        {
            var wait = new RegionWait(stable: true, settleMs);
            for (double now = phase; now < 5000;)
            {
                var shown = (int)(now + captureMs / 2.0) / 120 % 2 == 0 ? A : B;
                Assert.False(wait.Observe(Look(shown), now, now + captureMs), $"phase {phase}, at {now}");
                now += captureMs;
                now += wait.NextPause(now);
            }
        }
    }

    /// <summary>Each step is too small to count as a change; all of them together are one.</summary>
    [Fact]
    public void Stable_SeesASlowFade()
    {
        var wait = new RegionWait(stable: true, settleMs: 500);

        for (var i = 0; i < 20; i++)
            Assert.False(wait.Observe(Look(A) with { Frame = new FrameHash(A, i * 5, 0, 0) }, i * 100, i * 100));
    }

    [Fact]
    public void AnotherSize_IsAChange()
    {
        var stable = new RegionWait(stable: true, settleMs: 0);
        Assert.False(stable.Observe(Look(A), 0, 0));
        Assert.False(stable.Observe(Look(A, width: 120), 10, 10));

        var changed = new RegionWait(stable: false, settleMs: 0);
        Assert.False(changed.Observe(Look(A), 0, 0));
        Assert.True(changed.Observe(Look(A, width: 120), 10, 10));
    }

    /// <summary>Another method can cut the window at other edges, so its image differs although the window does not.</summary>
    [Fact]
    public void AnotherCaptureMethod_IsNoChange_AndNoRest()
    {
        var changed = new RegionWait(stable: false, settleMs: 0);
        Assert.False(changed.Observe(Look(A), 0, 0));
        Assert.False(changed.Observe(Look(B, WindowCapture.MethodPrintWindow), 10, 10));
        Assert.False(changed.Observe(Look(A), 20, 20));
        Assert.True(changed.Observe(Look(A, WindowCapture.MethodPrintWindow), 30, 30));

        var stable = new RegionWait(stable: true, settleMs: 0);
        Assert.False(stable.Observe(Look(A), 0, 0));
        Assert.False(stable.Observe(Look(A, WindowCapture.MethodPrintWindow), 10, 10));
    }

    [Fact]
    public void AnImageThatMayShowAnotherWindow_ProvesNothing()
    {
        var stable = new RegionWait(stable: true, settleMs: 0);
        var changed = new RegionWait(stable: false, settleMs: 0);
        for (var i = 0; i < 5; i++)
        {
            Assert.False(stable.Observe(Look(A, WindowCapture.MethodDesktop, occluded: true), i, i));
            Assert.False(changed.Observe(Look(i % 2 == 0 ? A : B, WindowCapture.MethodDesktop, occluded: true), i, i));
        }
    }

    /// <summary>Nobody knows what the window did while it was covered.</summary>
    [Fact]
    public void ACoveredMoment_EndsTheQuietTime()
    {
        var wait = new RegionWait(stable: true, settleMs: 200);

        Assert.False(wait.Observe(Look(A), 0, 0));
        Assert.False(wait.Observe(Look(A, occluded: true), 100, 100));
        Assert.False(wait.Observe(Look(A), 250, 250));
        Assert.True(wait.Observe(Look(A), 450, 450));
    }

    [Fact]
    public void ThePauses_GrowUntilAChange_AndEndWithTheQuietTime()
    {
        var changed = new RegionWait(stable: false, settleMs: 200);
        changed.Observe(Look(A), 0, 0);
        Assert.Equal([50, 100, 200, 400, 500, 500], Enumerable.Range(0, 6).Select(_ => changed.NextPause(0)));

        var stable = new RegionWait(stable: true, settleMs: 3000);
        stable.Observe(Look(A), 0, 0);
        Assert.Equal([50, 50, 50, 100, 200, 10], new[] { 0, 500, 1000, 1100, 1300, 2990 }.Select(now => stable.NextPause(now)));
        stable.Observe(Look(B), 5000, 5000);
        Assert.Equal(50, stable.NextPause(5000));
    }

    [Fact]
    public async Task Stable_ReturnsTheHashOfTheLastImage()
    {
        var looks = 0;
        var result = Json(await Service((_, _) => Look(looks++ < 3 ? (looks % 2 == 0 ? A : B) : NearA))
            .WaitForAsync(Window, "region-stable", null, 60000, settleMs: 100)); // generous: hundreds of tests start at the same time

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal("region-stable", result["condition"]!.GetValue<string>());
        Assert.Equal(NearA, result["frameHash"]!.GetValue<string>());
        Assert.True(result["elapsedMs"]!.GetValue<int>() >= 100);
        Assert.Null(result["target"]);
    }

    [Theory]
    [InlineData("region-stable", true)]
    [InlineData("region-changed", false)]
    public async Task ARegionThatNeverGetsThere_IsATimeout(string condition, bool moves)
    {
        var looks = 0;
        var error = await Assert.ThrowsAsync<ToolException>(() => Service((_, _) => Look(moves && looks++ % 2 == 0 ? B : A))
            .WaitForAsync(Window, condition, null, 700, settleMs: 100));

        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
    }

    [Fact]
    public async Task Changed_IsSeen_AndTheRegionIsPassedOn()
    {
        CaptureRegion? asked = null;
        var looks = 0;
        var arguments = new JsonObject
        {
            ["handle"] = Window, ["condition"] = "region-changed", ["regionX"] = 1, ["regionY"] = 2, ["regionWidth"] = 30, ["regionHeight"] = 40
        };

        var result = Json(await ToolCatalogRegistry.ExecuteToolAsync(
            Service((_, region) => { asked = region; return Look(looks++ < 2 ? A : B); }), "wait_for", arguments));

        Assert.Equal(B, result["frameHash"]!.GetValue<string>());
        Assert.Equal((1, 2, 30, 40), (asked!.X, asked.Y, asked.Width, asked.Height));
    }

    [Theory]
    [InlineData("element-exists", 5000, 0, 0, 10, 10)]
    [InlineData("region-changed", 5000, -1, 0, 10, 10)]
    [InlineData("region-changed", 5000, 0, -1, 10, 10)]
    [InlineData("region-stable", 5000, 0, 0, 0, 10)]
    [InlineData("region-stable", 5000, 0, 0, 10, 0)]
    [InlineData("region-stable", 200, 0, 0, 10, 10)]
    public async Task AWaitThatCannotWork_IsRefused(string condition, int timeoutMs, int x, int y, int width, int height)
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => Service((_, _) => throw new InvalidOperationException("looked"))
            .WaitForAsync(Window, condition, "x", timeoutMs, region: new CaptureRegion { X = x, Y = y, Width = width, Height = height }));

        Assert.Equal(ErrorCodes.InvalidArgument, error.Error.Code);
    }

    /// <summary>A dry run looks only at whether the region is complete and readable.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnIncompleteRegion_IsRefused(bool dryRun)
    {
        var arguments = new JsonObject { ["handle"] = Window, ["condition"] = "region-stable", ["regionX"] = 1 };

        var error = await Assert.ThrowsAsync<ToolException>(() =>
            ToolCatalogRegistry.ExecuteToolAsync(Service((_, _) => Look(A)), "wait_for", arguments, dryRun: dryRun));

        Assert.Equal(ErrorCodes.InvalidArgument, error.Error.Code);
    }

    [Fact]
    public async Task ACancelledWait_Ends()
    {
        using var cancel = new CancellationTokenSource(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service((_, _) => Look(A))
            .WaitForAsync(Window, "region-changed", null, 60000, cancellationToken: cancel.Token));
    }

    [Fact]
    public void AWindowThatIsGone_IsNoCaptureError() =>
        Assert.Equal(ErrorCodes.WindowGone, Assert.Throws<ToolException>(() => new WindowCapture().Look(1, null)).Error.Code);

    /// <summary>A high window handle is negative as an int. It is no request for the full desktop.</summary>
    [Fact]
    public void ANegativeHandle_IsAWindow() =>
        Assert.Equal(ErrorCodes.WindowGone, Assert.Throws<ToolException>(() => new WindowCapture().Capture(-2, null, 1.0)).Error.Code);

    [Fact]
    public async Task ACaptureError_EndsTheWait()
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => Service((_, _) => throw new ToolException(ErrorCodes.CaptureFailed, "minimized"))
            .WaitForAsync(Window, "region-stable", null, 5000));

        Assert.Equal(ErrorCodes.CaptureFailed, error.Error.Code);
    }

    /// <summary>The desktop window always exists, and it is never captured here.</summary>
    private static int Window => (int)NativeMethods.GetDesktopWindow();

    private static JsonObject Json(object result) => JsonNode.Parse(ToolResponse.Serialize(result))!.AsObject();

    private static ToolService Service(Func<nint, CaptureRegion?, FrameLook> look) => TestServiceFactory.Create(look);
}
