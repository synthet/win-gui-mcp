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
        var metadata = JsonNode.Parse(ToolResponse.Serialize(screenshot))!.AsObject();
        metadata.Remove("imageBase64");
        var json = metadata.ToJsonString();
        return new CallToolResult
        {
            IsError = false,
            Content =
            [
                ImageContentBlock.FromBytes(Convert.FromBase64String(screenshot.ImageBase64), screenshot.MimeType),
                new TextContentBlock { Text = json }
            ],
            StructuredContent = JsonSerializer.Deserialize<JsonElement>(json)
        };
    }
}
