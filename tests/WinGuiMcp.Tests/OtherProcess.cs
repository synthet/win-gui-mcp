using System.Diagnostics;

namespace WinGuiMcp.Tests;

/// <summary>
/// A separate process with <paramref name="windows"/> small windows at the same place, shown without activation. It never
/// handles messages, so for UIA it is a hung application.
/// </summary>
internal sealed class OtherProcess : IDisposable
{
    private const string Script = """
        Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(uint ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);'
        1..COUNT | ForEach-Object { [Console]::Out.WriteLine([W.U]::CreateWindowExW(0x08000000, 'STATIC', "WinGuiMcp modal test $_", 2415919104, 60, 300, 120, 60, 0, 0, 0, 0)) }
        [void][Console]::In.Read()
        """;
    private readonly Process _process;

    public IReadOnlyList<nint> Handles { get; }

    public OtherProcess(int windows)
    {
        var script = Script.Replace("COUNT", windows.ToString());
        _process = Process.Start(new ProcessStartInfo("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        })!;
        Handles = Enumerable.Range(0, windows).Select(_ => nint.Parse(_process.StandardOutput.ReadLine()!)).ToList();
        Assert.DoesNotContain(0, Handles);
    }

    public void Dispose()
    {
        _process.Kill();
        _process.Dispose();
    }
}
