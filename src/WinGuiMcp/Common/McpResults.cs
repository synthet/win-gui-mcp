using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using WinGuiMcp.Capture;

namespace WinGuiMcp.Common;

internal static class McpResults
{
    public static CallToolResult Create(object payload)
    {
        if (payload is ScreenshotResponse screenshot)
            return CreateScreenshot(screenshot);

        var json = ToolResponse.Serialize(payload);
        return new CallToolResult
        {
            IsError = payload is ToolError,
            Content = [new TextContentBlock { Text = json }],
            StructuredContent = JsonSerializer.Deserialize<JsonElement>(json)
        };
    }

    /// <summary>The PNG goes in an image block, which clients can show; the JSON keeps only the metadata.</summary>
    private static CallToolResult CreateScreenshot(ScreenshotResponse screenshot)
    {
        // Without the image from the start: it can be several MB, and each copy of it stays in memory for a while.
        var metadata = JsonNode.Parse(ToolResponse.Serialize(screenshot with { ImageBase64 = string.Empty }))!.AsObject();
        metadata.Remove("imageBase64");
        var json = metadata.ToJsonString();
        return new CallToolResult
        {
            IsError = false,
            Content =
            [
                new ImageContentBlock { Data = Encoding.ASCII.GetBytes(screenshot.ImageBase64), MimeType = screenshot.MimeType },
                new TextContentBlock { Text = json }
            ],
            StructuredContent = JsonSerializer.Deserialize<JsonElement>(json)
        };
    }
}
