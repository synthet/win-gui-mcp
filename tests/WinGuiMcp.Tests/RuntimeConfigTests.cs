using System.Text.Json;

namespace WinGuiMcp.Tests;

/// <summary>wgui-7682n: without this setting the server keeps several hundred MB after many screenshots.</summary>
public class RuntimeConfigTests
{
    [Fact]
    public void TheServer_GivesMemoryBack()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "WinGuiMcp.runtimeconfig.json");
        using var config = JsonDocument.Parse(File.ReadAllText(path));
        var properties = config.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");
        Assert.True(properties.TryGetProperty("System.GC.ConserveMemory", out var value),
            "src/WinGuiMcp/runtimeconfig.template.json must set System.GC.ConserveMemory.");
        Assert.Equal(9, value.GetInt32());
    }
}
