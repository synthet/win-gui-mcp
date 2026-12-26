using System.Runtime.Loader;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

public sealed class PluginLoadingTests
{
    /// <summary>
    /// The aliases of the plugin manifests load on first use. A second caller at that moment must wait for them instead of
    /// taking the alias for an unknown tool. Each round loads the library again, because the catalog is loaded once per copy.
    /// </summary>
    [Fact]
    public void CallersAtTheSameTime_AllKnowTheAliasesOfThePlugins()
    {
        for (var round = 0; round < 5; round++)
        {
            var copy = new AssemblyLoadContext($"catalog {round}", isCollectible: true);
            var resolve = copy.LoadFromAssemblyPath(typeof(ToolCatalogRegistry).Assembly.Location).GetType(typeof(ToolCatalogRegistry).FullName!)!
                .GetMethod(nameof(ToolCatalogRegistry.ResolveToolAndArguments))!;
            const int callers = 8;
            var answers = new string?[callers];
            using var start = new Barrier(callers);
            var threads = Enumerable.Range(0, callers).Select(i => new Thread(() =>
            {
                start.SignalAndWait();
                try { answers[i] = resolve.Invoke(null, ["Button.Click", null])!.ToString(); }
                catch (Exception ex) { answers[i] = (ex.InnerException ?? ex).GetType().Name; }
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            copy.Unload();
            Assert.All(answers, a => Assert.StartsWith("(click,", a));
        }
    }
}
