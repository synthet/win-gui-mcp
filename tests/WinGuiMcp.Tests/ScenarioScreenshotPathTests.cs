using System.Text.Json.Nodes;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using Xunit;

namespace WinGuiMcp.Tests;

// wgui-bbf78: scenario screenshot outputPath is confined (ADR-0002). The refusals run before any capture,
// so no desktop is needed; each refusal is checked to have written nothing.
public sealed class ScenarioScreenshotPathTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "wgui-bbf78-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _run;

    public ScenarioScreenshotPathTests()
    {
        _root = Path.Combine(_tmp, "captures");
        _run = Path.Combine(_tmp, "runs", "r1");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_run);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch (IOException) { }
    }

    private WinGuiToolStepProvider Provider() =>
        new(TestServiceFactory.Create(), new SnapshotSession(new SystemClock()), new WindowCapture()) { CaptureRoot = _root };

    private Task<StepResult> Shot(string outputPath, bool dryRun = false) =>
        Provider().ExecuteAsync(
            new StepInvocation("screenshot", new JsonObject { ["outputPath"] = outputPath }, dryRun, null, _run),
            CancellationToken.None);

    private void AssertNothingWritten() =>
        Assert.Empty(Directory.EnumerateFiles(_tmp, "*", SearchOption.AllDirectories));

    [Fact]
    public async Task Absolute_path_outside_capture_root_is_InvalidArgument()
    {
        var r = await Shot(Path.Combine(_tmp, "outside.png"));
        Assert.False(r.Ok);
        Assert.Equal(ErrorCodes.InvalidArgument, r.ErrorCode);
        Assert.Contains("capture root", r.ErrorMessage);
        AssertNothingWritten();
    }

    [Fact]
    public async Task Sibling_folder_sharing_the_root_prefix_is_outside()
    {
        var r = await Shot(_root + "-evil" + Path.DirectorySeparatorChar + "x.png");
        Assert.Equal(ErrorCodes.InvalidArgument, r.ErrorCode);
        AssertNothingWritten();
    }

    [Theory]
    [InlineData("shot.bmp")]
    [InlineData("shot.png.exe")]
    [InlineData("shot")]
    [InlineData("notes.txt:shot.png")]
    public async Task Non_png_path_is_InvalidArgument(string outputPath)
    {
        var r = await Shot(outputPath);
        Assert.Equal(ErrorCodes.InvalidArgument, r.ErrorCode);
        AssertNothingWritten();
    }

    [Fact]
    public async Task Absolute_non_png_inside_root_is_InvalidArgument()
    {
        var r = await Shot(Path.Combine(_root, "shot.jpg"));
        Assert.Equal(ErrorCodes.InvalidArgument, r.ErrorCode);
        AssertNothingWritten();
    }

    [Theory]
    [InlineData("../escape.png")]
    [InlineData("sub/../../escape.png")]
    [InlineData("..\\..\\captures\\escape.png")]
    public async Task Relative_path_escaping_the_run_folder_is_InvalidArgument(string outputPath)
    {
        var r = await Shot(outputPath);
        Assert.Equal(ErrorCodes.InvalidArgument, r.ErrorCode);
        Assert.Contains("run folder", r.ErrorMessage);
        AssertNothingWritten();
    }

    [Fact]
    public async Task Relative_path_resolves_in_the_run_folder()
    {
        var r = await Shot("sub/notepad.png", dryRun: true);
        Assert.True(r.Ok, r.ErrorMessage);
        Assert.Equal(Path.Combine(_run, "sub", "notepad.png"), r.Output!["path"]!.ToString());
    }

    [Fact]
    public async Task Absolute_path_inside_capture_root_is_accepted()
    {
        var target = Path.Combine(_root, "a", "shot.PNG");
        var r = await Shot(target, dryRun: true);
        Assert.True(r.Ok, r.ErrorMessage);
        Assert.Equal(target, r.Output!["path"]!.ToString());
    }

    [Fact]
    public void Resolver_rejects_before_capture_with_the_same_rules()
    {
        Assert.Equal(Path.Combine(_run, "x.png"), CapturePaths.ResolveScenarioOutput("x.png", _run, _root));
        var ex = Assert.Throws<ToolException>(() => CapturePaths.ResolveScenarioOutput(Path.Combine(_run, "x.png"), _run, _root));
        Assert.Equal(ErrorCodes.InvalidArgument, ex.Error.Code); // absolute paths go by the capture root, even into the run folder
    }
}
