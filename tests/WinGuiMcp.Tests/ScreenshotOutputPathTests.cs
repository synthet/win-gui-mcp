using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

// wgui-7zzf7: the MCP screenshot tool's outputPath is confined to the capture root (ADR-0002 M3). Accepted paths really
// capture: an 8x8 corner of the screen, with no window and no input.
public sealed class ScreenshotOutputPathTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "wgui-7zzf7-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;

    public ScreenshotOutputPathTests()
    {
        _root = Path.Combine(_tmp, "captures");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch (IOException) { }
    }

    private ToolService Service()
    {
        var windows = new WindowEnumerator();
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture()) { CaptureRoot = _root };
    }

    private Task<CallToolResult> Shoot(string via, string? outputPath)
    {
        var tools = new Phase1Tools(Service());
        return via == "screenshot"
            ? tools.Screenshot(regionX: 0, regionY: 0, regionWidth: 8, regionHeight: 8, outputPath: outputPath)
            : tools.ExecuteTool(via, new JsonObject
            {
                ["regionX"] = 0, ["regionY"] = 0, ["regionWidth"] = 8, ["regionHeight"] = 8, ["outputPath"] = outputPath
            });
    }

    private static JsonElement Json(CallToolResult result) => Assert.IsType<JsonElement>(result.StructuredContent);

    private string[] Files() => Directory.GetFiles(_tmp, "*", SearchOption.AllDirectories);

    /// <summary>Puts the temp folder in place of "&lt;tmp&gt;".</summary>
    private string Expand(string path) => path.Replace("<tmp>", _tmp);

    public static TheoryData<string, string> Refused()
    {
        var data = new TheoryData<string, string>();
        foreach (var via in new[] { "screenshot", "wingui.screenshot" })   // the second goes through execute_tool
        foreach (var path in new[]
                 {
                     @"<tmp>\outside.png", @"<tmp>\captures-evil\x.png", @"<tmp>\captures\..\outside.png", "../escape.png",
                     @"sub\..\..\escape.png", "/rooted.png", "shot.bmp", "shot.png.exe", "shot", "notes.txt:shot.png",
                     @"<tmp>\captures\shot.jpg", "", "   "
                 })
            data.Add(via, path);
        return data;
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_path_outside_the_root_or_not_png_is_refused_and_writes_nothing(string via, string outputPath)
    {
        var result = await Shoot(via, Expand(outputPath));
        Assert.True(result.IsError);
        Assert.Equal(ErrorCodes.InvalidArgument, Json(result).GetProperty("code").GetString());
        Assert.Empty(result.Content.OfType<ImageContentBlock>());
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData("screenshot", "sub/shot.png", @"sub\shot.png")]
    [InlineData("screenshot", @"<tmp>\captures\a\shot.PNG", @"a\shot.PNG")]
    [InlineData("capture", "sub/shot.png", @"sub\shot.png")]
    [InlineData("wingui.screenshot", @"<tmp>\captures\a\shot.PNG", @"a\shot.PNG")]
    public async Task A_path_inside_the_root_is_written_and_described_without_pixels(string via, string outputPath, string expected)
    {
        var result = await Shoot(via, Expand(outputPath));
        Assert.False(result.IsError, Json(result).GetRawText());

        var file = Assert.Single(Files());
        Assert.Equal(Path.Combine(_root, expected), file);
        var bytes = File.ReadAllBytes(file);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], bytes[..4]);

        var json = Json(result);
        Assert.Equal(file, json.GetProperty("path").GetString());
        Assert.Equal(bytes.Length, json.GetProperty("bytes").GetInt64());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), json.GetProperty("sha256").GetString());
        Assert.Equal(
            ["ok", "path", "bytes", "sha256", "mimeType", "width", "height", "origin", "scale", "captureMethod", "occluded", "frameHash"],
            json.EnumerateObject().Select(p => p.Name));
        Assert.Equal((8, 8), (json.GetProperty("width").GetInt32(), json.GetProperty("height").GetInt32()));
        Assert.Equal(json.GetRawText(), Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public async Task The_other_fields_match_the_result_without_outputPath()
    {
        var tools = new Phase1Tools(Service());
        var shot = await tools.Screenshot(regionX: 10, regionY: 20, regionWidth: 31, regionHeight: 17, scale: 0.5);
        var image = Json(shot);
        var file = Json(await tools.Screenshot(regionX: 10, regionY: 20, regionWidth: 31, regionHeight: 17, scale: 0.5, outputPath: "shot.png"));
        Assert.Equal(10, file.GetProperty("origin").GetProperty("x").GetInt32());
        foreach (var field in image.EnumerateObject().Where(field => field.Name != "frameHash"))
            Assert.Equal(field.Value.GetRawText(), file.GetProperty(field.Name).GetRawText());

        // The screen can change between the two captures, so each hash is compared with its own image.
        Assert.Equal(HashOf(Assert.Single(shot.Content.OfType<ImageContentBlock>()).DecodedData.ToArray()), image.GetProperty("frameHash").GetString());
        Assert.Equal(HashOf(File.ReadAllBytes(Path.Combine(_root, "shot.png"))), file.GetProperty("frameHash").GetString());
    }

    private static string HashOf(byte[] png)
    {
        using var stream = new MemoryStream(png);
        using var image = new System.Drawing.Bitmap(stream);
        return FrameHash.Of(image).Hash;
    }

    [Fact]
    public async Task An_existing_file_is_overwritten()
    {
        var path = Path.Combine(_root, "shot.png");
        File.WriteAllText(path, new string('x', 100_000));
        var result = await Shoot("screenshot", "shot.png");
        Assert.False(result.IsError);
        Assert.Equal(new FileInfo(path).Length, Json(result).GetProperty("bytes").GetInt64());
        Assert.Equal(0x89, File.ReadAllBytes(path)[0]);
    }

    [Theory]
    [InlineData("screenshot")]
    [InlineData("capture")]
    public async Task Without_outputPath_the_image_block_is_returned_and_nothing_is_written(string via)
    {
        var result = await Shoot(via, null);
        Assert.False(result.IsError);
        Assert.Single(result.Content.OfType<ImageContentBlock>());
        Assert.False(Json(result).TryGetProperty("path", out _));
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData("screenshot")]
    [InlineData("capture")]
    [InlineData("wingui.capture_window")]
    public async Task A_scenario_step_keeps_its_run_folder_under_any_tool_alias(string step)
    {
        var run = Path.Combine(_tmp, "run");
        Directory.CreateDirectory(run);
        var provider = new WinGuiToolStepProvider(Service(), new SnapshotSession(new SystemClock()), new WindowCapture()) { CaptureRoot = _root };
        var result = await provider.ExecuteAsync(
            new StepInvocation(step, new JsonObject { ["outputPath"] = "shot.png" }, DryRun: true, null, run), CancellationToken.None);
        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal(Path.Combine(run, "shot.png"), result.Output!["path"]?.ToString());
    }
}
