using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>wgui-ogs3n: the MCP screenshot result carries the PNG as an image block, never as base64 in the JSON.</summary>
public class ScreenshotResultTests
{
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static ScreenshotResponse Response(ScreenRect? windowRect) => new()
    {
        ImageBase64 = Convert.ToBase64String(TinyPng),
        MimeType = "image/png",
        Width = 1,
        Height = 2,
        Origin = new ScreenPoint(720, 232),
        Scale = 0.5,
        WindowRect = windowRect,
        CaptureMethod = WindowCapture.MethodWgc,
        Occluded = true,
        FrameHash = "0f"
    };

    [Fact]
    public void McpResult_HasOneImageBlockAndMetadataWithoutPixels()
    {
        var result = McpResults.Create(Response(new ScreenRect(712, 224, 40, 30)));

        Assert.False(result.IsError);
        Assert.Equal(2, result.Content.Count);
        var image = Assert.Single(result.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(TinyPng, image.DecodedData.ToArray());
        Assert.Equal(Convert.ToBase64String(TinyPng), Encoding.UTF8.GetString(image.Data.Span));

        var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
        var structured = Assert.IsType<JsonElement>(result.StructuredContent).GetRawText();
        Assert.Equal(text, structured);
        Assert.Equal(
            """{"ok":true,"mimeType":"image/png","width":1,"height":2,"origin":{"x":720,"y":232},"scale":0.5,"windowRect":{"x":712,"y":224,"width":40,"height":30},"captureMethod":"wgc","occluded":true,"frameHash":"0f"}""",
            text);
    }

    /// <summary>wgui-7682n: the image is copied once, for sending.</summary>
    [Fact]
    public void McpResult_CopiesALargeImageOnlyOnce()
    {
        McpResults.Create(Response(null)); // the first call also allocates what later calls reuse
        var response = Response(null) with { ImageBase64 = Convert.ToBase64String(new byte[3_000_000]) };

        var before = GC.GetAllocatedBytesForCurrentThread();
        McpResults.Create(response);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, response.ImageBase64.Length, response.ImageBase64.Length * 3L / 2);
    }

    [Fact]
    public void InProcessSerialization_KeepsBase64AndOmitsAMissingWindowRect()
    {
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(Response(windowRect: null)));
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(Convert.ToBase64String(TinyPng), doc.RootElement.GetProperty("imageBase64").GetString());
        Assert.False(doc.RootElement.TryGetProperty("windowRect", out _));
    }

    [Fact]
    public void ScreenshotErrors_AreStillPlainJsonErrors()
    {
        var ex = Assert.Throws<ToolException>(() => TestServiceFactory.Create().Screenshot(0, null, 1.0));
        var result = McpResults.Create(ex.Error);
        Assert.True(result.IsError);
        Assert.Empty(result.Content.OfType<ImageContentBlock>());
    }
}
