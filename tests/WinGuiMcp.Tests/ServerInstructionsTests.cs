using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>wgui-b0iei: clients get usage guidance at initialize, and it names only things that exist.</summary>
public class ServerInstructionsTests
{
    /// <summary>Result fields the text mentions; they are not part of the input surface.</summary>
    private static readonly string[] ResultFields = ["target", "isNew", "origin"];

    private static IEnumerable<string> Names() =>
        Regex.Matches(ServerInstructions.Text + ServerInstructions.NothingProtected, "`([^`]+)`").Select(m => m.Groups[1].Value).Distinct();

    [Fact]
    public void EveryToolAndParameterNamedExists()
    {
        var methods = typeof(Phase1Tools).GetMethods()
            .Select(m => (Method: m, Tool: m.GetCustomAttribute<McpServerToolAttribute>()?.Name))
            .Where(m => m.Tool is not null).ToList();
        var known = methods.Select(m => m.Tool!)
            .Concat(methods.SelectMany(m => m.Method.GetParameters()).Select(p => p.Name!))
            .Concat(ResultFields).ToHashSet();

        var names = Names().Where(n => !n.Contains('-')).ToList();
        Assert.NotEmpty(names);
        Assert.Empty(names.Where(n => !known.Contains(n)));
    }

    [Fact]
    public async Task EveryWaitConditionNamedIsAccepted()
    {
        var conditions = Names().Where(n => n.Contains('-')).ToList();
        Assert.Equal(11, conditions.Count);
        foreach (var condition in conditions)
        {
            // No window and no target: a known condition fails for another reason, an unknown one by name.
            var ex = await Assert.ThrowsAsync<ToolException>(() =>
                TestServiceFactory.Create().WaitForAsync(0, condition, null, timeoutMs: 0));
            Assert.DoesNotContain("Unknown condition", ex.Error.Message);
        }
    }

    /// <summary>wgui-hvud3: without a protected window the agent is told, because it never sees the server's stderr.</summary>
    [Fact]
    public void TheAgentIsWarnedOnlyWhenNothingIsProtected()
    {
        Assert.Equal(ServerInstructions.Text + "\n\n" + ServerInstructions.NothingProtected, ServerInstructions.For(ProtectedWindows.None));
        Assert.Equal(ServerInstructions.Text, ServerInstructions.For(new ProtectedWindows(new Dictionary<nint, string>(), ["code"], h => h, _ => "")));
    }

    /// <summary>With nothing configured the result depends on who started the tests; instructions and stderr must agree.</summary>
    [Theory]
    [InlineData("some-app")]
    [InlineData(null)]
    public async Task InitializeResult_CarriesTheInstructions(string? configured)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "WinGuiMcp.dll"));
        start.Environment.Remove(ProtectedWindows.EnvironmentVariable);
        if (configured is not null)
            start.Environment[ProtectedWindows.EnvironmentVariable] = configured;
        using var server = Process.Start(start)!;
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await server.StandardInput.WriteLineAsync(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}""");
            await server.StandardInput.FlushAsync(timeout.Token);
            var line = await server.StandardOutput.ReadLineAsync(timeout.Token);
            using var doc = JsonDocument.Parse(line!);
            var sent = doc.RootElement.GetProperty("result").GetProperty("instructions").GetString();
            server.Kill();
            var warned = (await stderr.WaitAsync(timeout.Token)).Contains(ProtectedWindows.NothingProtectedWarning);
            if (configured is not null)
                Assert.False(warned);
            var expected = warned ? ServerInstructions.For(ProtectedWindows.None) : ServerInstructions.Text;
            Assert.Equal(expected.ReplaceLineEndings("\n"), sent!.ReplaceLineEndings("\n"));
        }
        finally
        {
            if (!server.HasExited)
                server.Kill();
        }
    }
}
