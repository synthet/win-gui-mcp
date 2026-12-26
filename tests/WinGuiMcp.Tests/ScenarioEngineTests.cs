using System.Text.Json;
using System.Text.Json.Nodes;
using WinGuiMcp.Scenarios;

namespace WinGuiMcp.Tests;

internal sealed class FakeProvider : IScenarioStepProvider
{
    public List<StepInvocation> Calls { get; } = [];
    public int FlakyFailures { get; set; }
    public double Value { get; set; }

    public string Namespace => "fake";

    public StepDescriptor? Describe(string name) => name switch
    {
        "read" => new StepDescriptor("read", "returns the current value", ReadOnly: true),
        "write" => new StepDescriptor("write", "sets the value", ReadOnly: false),
        "flaky" => new StepDescriptor("flaky", "fails a few times", ReadOnly: true),
        "echo" => new StepDescriptor("echo", "returns its args", ReadOnly: true),
        "stuck" => new StepDescriptor("stuck", "times out with an unknown outcome", ReadOnly: true),
        _ => null
    };

    public IEnumerable<StepDescriptor> List() => new[] { "read", "write", "flaky", "echo", "stuck" }.Select(n => Describe(n)!);

    public Task<StepResult> ExecuteAsync(StepInvocation step, CancellationToken ct)
    {
        Calls.Add(step);
        switch (step.Name)
        {
            case "read":
                Value += 1;
                return Task.FromResult(StepResult.Success(new JsonObject { ["value"] = Value, ["items"] = new JsonArray(1, 2, 3) }));
            case "write":
                if (!step.DryRun && ScenarioExpression.TryNum(step.Args["value"], out var v)) Value = v;
                return Task.FromResult(StepResult.Success(new JsonObject { ["ok"] = true, ["dryRun"] = step.DryRun }));
            case "flaky":
                return Task.FromResult(FlakyFailures-- > 0
                    ? StepResult.Failure("Timeout", "not yet")
                    : StepResult.Success(new JsonObject { ["ready"] = true }));
            case "stuck":
                return Task.FromResult(StepResult.Failure("Timeout", "provider timed out", new JsonObject { ["outcomeUnknown"] = true }));
            default:
                return Task.FromResult(StepResult.Success(step.Args.DeepClone()));
        }
    }
}

public sealed class ScenarioEngineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-scn-").FullName;
    private readonly FakeProvider _fake = new();
    private readonly ScenarioEngine _engine;

    public ScenarioEngineTests()
    {
        var options = new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs") };
        options.ScenarioRoots.Add(_dir);
        _engine = new ScenarioEngine([_fake], options);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private ScenarioDocument Write(string name, string yaml)
    {
        var path = Path.Combine(_dir, name + ".scenario.yaml");
        File.WriteAllText(path, yaml);
        return ScenarioLoader.Load(path);
    }

    private Task<RunOutcome> Run(ScenarioDocument doc, bool allowWrites = false, bool dryRun = false, Dictionary<string, JsonNode?>? p = null) =>
        _engine.RunAsync(doc, new ScenarioRunOptions { AllowWrites = allowWrites, DryRun = dryRun, Params = p ?? new() }, CancellationToken.None);

    // ------------------------------------------------------------- expressions and YAML

    [Theory]
    [InlineData("1 + 2 * 3", 7.0)]
    [InlineData("(1 + 2) * 3", 9.0)]
    [InlineData("a - b", 3.0)]
    [InlineData("abs(-0.25) + round(0.126, 2)", 0.38)]
    [InlineData("len(items)", 3.0)]
    [InlineData("items[1] + obj.inner.x", 12.0)]
    public void Expression_EvaluatesArithmeticPathsAndFunctions(string expr, double expected)
    {
        var scope = JsonNode.Parse("""{"a":5,"b":2,"items":[1,2,3],"obj":{"inner":{"x":10}}}""")!.AsObject();
        Assert.Equal(expected, ScenarioExpression.Evaluate(expr, scope)!.GetValue<double>(), 6);
    }

    [Theory]
    [InlineData("a > 1 && b <= 2", true)]
    [InlineData("!(a == 5) || name != 'x'", true)]
    [InlineData("contains(name, 'DSC') && startsWith(name, 'dsc')", true)]
    [InlineData("missing == null", true)]
    [InlineData("a >= 6", false)]
    public void Expression_EvaluatesBooleans(string expr, bool expected)
    {
        var scope = JsonNode.Parse("""{"a":5,"b":2,"name":"DSC_8750.NEF"}""")!.AsObject();
        Assert.Equal(expected, ScenarioExpression.IsTruthy(ScenarioExpression.Evaluate(expr, scope)));
    }

    [Fact]
    public void Expression_RejectsUnknownFunctions()
    {
        var ex = Assert.Throws<ScenarioException>(() => ScenarioExpression.Evaluate("system('calc')", []));
        Assert.Equal(ScenarioErrorCodes.ScenarioInvalid, ex.Code);
    }

    [Fact]
    public void Interpolation_WholePlaceholderKeepsType_EmbeddedBecomesText()
    {
        var scope = JsonNode.Parse("""{"ev":0.5,"params":{"photo":"DSC_8750"}}""")!.AsObject();
        Assert.Equal(0.5, ScenarioInterpolation.ApplyString("${ev}", scope)!.GetValue<double>());
        Assert.Equal("set 0.5 on DSC_8750", ScenarioInterpolation.ApplyString("set ${ev} on ${params.photo}", scope)!.GetValue<string>());
    }

    [Fact]
    public void Yaml_PlainScalarsAreTyped_QuotedStayStrings()
    {
        var node = ScenarioLoader.YamlToJson("a: 5\nb: '5'\nc: true\nd: 0.25\ne: ~\nf: DSC_8750\n")!;
        Assert.Equal(5, node["a"]!.GetValue<int>());
        Assert.Equal("5", node["b"]!.GetValue<string>());
        Assert.True(node["c"]!.GetValue<bool>());
        Assert.Equal(0.25, node["d"]!.GetValue<double>());
        Assert.Null(node["e"]);
        Assert.Equal("DSC_8750", node["f"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("contains itself as a key", "? &a [*a]\n: 1\n")]
    [InlineData("contains itself", "a: &x [*x]\n")]
    [InlineData("contains itself in a mapping", "a: &x {b: *x}\n")]
    [InlineData("has a list as a key", "? [1, 2]\n: 1\n")]
    [InlineData("has an alias as a key", "a: &x [1]\n? *x\n: 1\n")]
    [InlineData("has a key twice", "a: 1\n'a': 2\n")]
    [InlineData("has a key twice, once with a tag", "a: 1\n!!str a: 2\n")]
    [InlineData("has an unknown alias", "a: *x\n")]
    [InlineData("has text after its value", "[1]\n]\n")]
    [InlineData("misses a brace", "scenario: s\nsteps:\n  - set: {a: 1\n  - log: hi\n")]
    [InlineData("starts with an end mark", "...\nscenario: s\n")]
    [InlineData("starts with an end mark and contains itself", "...\na: &x [*x]\n")]
    public void Yaml_ThatCannotBecomeJson_IsRefused(string what, string yaml)
    {
        var ex = Assert.Throws<ScenarioException>(() => ScenarioLoader.YamlToJson(yaml, what));
        Assert.Equal(ScenarioErrorCodes.ScenarioInvalid, ex.Code);
    }

    [Theory]
    [InlineData("[", "]", 64)] // with the outer mapping one more than allowed
    [InlineData("[", "]", 5_000)]
    [InlineData("[", "]", 100_000)]
    [InlineData("{a: ", "}", 100_000)]
    public void Yaml_NestedTooDeep_IsRefused(string open, string close, int depth)
    {
        var yaml = "a: " + string.Concat(Enumerable.Repeat(open, depth)) + string.Concat(Enumerable.Repeat(close, depth));
        var ex = Assert.Throws<ScenarioException>(() => ScenarioLoader.YamlToJson(yaml));
        Assert.Equal(ScenarioErrorCodes.ScenarioInvalid, ex.Code);
    }

    [Fact]
    public void Yaml_NestedAsDeepAsAllowed_Loads() =>
        Assert.NotNull(ScenarioLoader.YamlToJson("a: " + new string('[', 63) + new string(']', 63)));

    [Fact]
    public void Yaml_AliasIsCopiedToEachUse()
    {
        var node = ScenarioLoader.YamlToJson("a: &x { n: 1 }\nb: *x\nc: [*x, *x]\n")!;
        Assert.Equal(1, node["b"]!["n"]!.GetValue<int>());
        Assert.Equal(1, node["c"]![1]!["n"]!.GetValue<int>());
    }

    [Fact]
    public void Yaml_AliasAddsItsOwnLevels()
    {
        string Nested(int levels) => "a: &x " + new string('[', 40) + new string(']', 40) + "\nb: " + new string('[', levels) + "*x" + new string(']', levels) + "\n";
        Assert.NotNull(ScenarioLoader.YamlToJson(Nested(23)));
        Assert.Throws<ScenarioException>(() => ScenarioLoader.YamlToJson(Nested(24)));
    }

    [Fact]
    public void Yaml_ReadsAnchorsOnKeysBlockTextCommentsAndTheFirstDocumentOnly()
    {
        var node = ScenarioLoader.YamlToJson("# c\n&k name: |\n  one\n  two\nagain: *k\nempty:\nlist:\n- 1\n- - 2\n---\nother: 1\n")!;
        Assert.Equal("""{"name":"one\ntwo\n","again":"name","empty":null,"list":[1,[2]]}""", node.ToJsonString());
        Assert.Null(ScenarioLoader.YamlToJson(""));
        Assert.Null(ScenarioLoader.YamlToJson("# only a comment\n"));
    }

    [Theory]
    [InlineData("(", ")", 2_000)]
    [InlineData("!", "", 200_000)]
    [InlineData("- ", "", 2_000)]
    [InlineData("abs(", ")", 2_000)]
    [InlineData("items[", "]", 2_000)]
    public void Expression_NestedTooDeep_IsRefused(string open, string close, int depth)
    {
        string Nested(int n) => string.Concat(Enumerable.Repeat(open, n)) + "1" + string.Concat(Enumerable.Repeat(close, n));
        var ex = Assert.Throws<ScenarioException>(() => ScenarioExpression.Evaluate(Nested(depth), []));
        Assert.Equal(ScenarioErrorCodes.ScenarioInvalid, ex.Code);
        Assert.Contains("nested deeper", ex.Message);
        ScenarioExpression.Evaluate(Nested(open == "items[" ? 1 : 60), []);
    }

    [Fact]
    public void Yaml_SmallFileThatStandsForBillionsOfValues_IsRefused()
    {
        // Ten lists, each with ten uses of the one before.
        var yaml = "l0: &l0 [1]\n" + string.Concat(Enumerable.Range(1, 10).Select(i =>
            $"l{i}: &l{i} [{string.Join(", ", Enumerable.Repeat($"*l{i - 1}", 10))}]\n"));
        var ex = Assert.Throws<ScenarioException>(() => ScenarioLoader.YamlToJson(yaml));
        Assert.Equal(ScenarioErrorCodes.ScenarioInvalid, ex.Code);

        // As a key it kept the library busy without end. Here the values before it are few enough.
        var key = string.Join("\n", yaml.Split('\n').Take(5)) + "\n? *l4\n: 1\n";
        Assert.Contains("a key must be plain text", Assert.Throws<ScenarioException>(() => ScenarioLoader.YamlToJson(key)).Message);
    }

    [Fact]
    public void List_ShowsAUsableScenarioNextToBrokenFiles()
    {
        File.WriteAllText(Path.Combine(_dir, "itself.scenario.yaml"), "scenario: &x [*x]\n");
        File.WriteAllText(Path.Combine(_dir, "deep.scenario.json"), new string('[', 5_000) + new string(']', 5_000));
        File.WriteAllText(Path.Combine(_dir, "broken.scenario.json"), "{ not json");
        File.WriteAllText(Path.Combine(_dir, "brace.scenario.yaml"), "scenario: s\nsteps:\n  - set: {a: 1\n  - log: hi\n");
        File.WriteAllText(Path.Combine(_dir, "text.scenario.json"), """{"scenario":"s","steps":[{"log":"\ud800"}]}""");
        File.WriteAllText(Path.Combine(_dir, "key.scenario.json"), """{"scenario":"s","steps":[{"log":{"\ud800":1}}]}""");
        File.WriteAllText(Path.Combine(_dir, "type.scenario.yaml"), "scenario: s\nparams: { p: { required: 'yes' } }\nsteps:\n  - log: hi\n");
        Write("good", "scenario: good\nsteps:\n  - log: hi\n");

        var listed = JsonSerializer.SerializeToNode(_engine.ListScenarios())!.AsArray();

        Assert.Equal(8, listed.Count);
        Assert.Equal(7, listed.Count(s => s!["invalid"] is not null));
        Assert.Single(listed, s => s!["name"]?.GetValue<string>() == "good");
    }

    [Fact]
    public void Loader_ReportsAllStructuralProblems()
    {
        var path = Path.Combine(_dir, "bad.scenario.yaml");
        File.WriteAllText(path, "scenario: bad\nbogus: 1\nsteps:\n  - fake.read: {}\n    fake.write: {}\n  - id: x\n");
        var ex = Assert.Throws<ScenarioException>(() => ScenarioLoader.Load(path));
        Assert.Contains("unknown top-level key 'bogus'", ex.Message);
        Assert.Contains("found fake.read, fake.write", ex.Message);
        Assert.Contains("found none", ex.Message);
    }

    // ------------------------------------------------------------- engine

    [Theory]
    [InlineData(1, "")]
    [InlineData(1, "    continueOnError: true\n")]
    [InlineData(3, "    continueOnError: true\n")]
    public async Task Run_ScenarioThatCallsItself_IsStopped(int calls, string modifier)
    {
        var doc = Write("loop", "scenario: loop\nsteps:\n" +
            string.Concat(Enumerable.Repeat("  - call: { scenario: loop.scenario.yaml }\n" + modifier, calls)));
        var outcome = await Run(doc);
        Assert.Equal(ScenarioStatus.Invalid, outcome.Status);
        Assert.Equal(ScenarioErrorCodes.ScenarioInvalid, outcome.ErrorCode);
        Assert.Contains("call each other", outcome.ErrorMessage);
    }

    [Fact]
    public async Task Resume_CountsTheCallsBeforeThePause()
    {
        Write("child", "scenario: child\nsteps:\n  - log: hi\n");
        const string call = "  - call: { scenario: child.scenario.yaml }\n";
        var doc = Write("paused", "scenario: paused\nsteps:\n" + call + call + "  - checkpoint: go?\n" + call + call);
        var options = new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs"), MaxCalls = 3 };
        options.ScenarioRoots.Add(_dir);
        var engine = new ScenarioEngine([_fake], options);

        var paused = await engine.RunAsync(doc, new ScenarioRunOptions { Params = [] }, CancellationToken.None);
        Assert.Equal(ScenarioStatus.Paused, paused.Status);
        var resumed = await engine.ResumeAsync(paused.ResumeToken!, approve: true, null, CancellationToken.None);

        Assert.Equal(ScenarioStatus.Invalid, resumed.Status);
        Assert.Contains("more than 3 calls", resumed.ErrorMessage);
    }

    [Fact]
    public async Task Run_WithTooManyCalls_IsStopped()
    {
        // No circle: 3 levels with ten calls each are 1,110 calls.
        for (var level = 0; level < 3; level++)
            Write($"l{level}", $"scenario: l{level}\nsteps:\n" + string.Concat(Enumerable.Repeat(
                $"  - call: {{ scenario: l{level + 1}.scenario.yaml }}\n    continueOnError: true\n", 10)));
        Write("l3", "scenario: l3\nsteps:\n  - log: hi\n");
        var options = new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs"), MaxCalls = 100 };
        options.ScenarioRoots.Add(_dir);
        var outcome = await new ScenarioEngine([_fake], options).RunAsync(ScenarioLoader.Load(Path.Combine(_dir, "l0.scenario.yaml")),
            new ScenarioRunOptions { Params = [] }, CancellationToken.None);
        Assert.Equal(ScenarioStatus.Invalid, outcome.Status);
        Assert.Contains("more than 100 calls", outcome.ErrorMessage);
    }

    [Fact]
    public async Task Run_SavesVariablesAndPassesAssertions()
    {
        var doc = Write("pass", """
            scenario: pass
            params:
              want: { type: number, default: 2 }
            steps:
              - fake.read: {}
              - id: second
                fake.read: {}
                save: { v: $.value, first: '$.items[0]' }
              - assert: "v == params.want && first == 1"
              - set: { doubled: "${v * 2}" }
              - fake.echo: { msg: "got ${doubled}" }
                expect: "result.msg == 'got 4'"
            """);
        var outcome = await Run(doc);
        Assert.Equal(ScenarioStatus.Passed, outcome.Status);
        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal(4.0, outcome.Vars["doubled"]!.GetValue<double>());
        Assert.True(File.Exists(outcome.ReceiptPath));
    }

    [Fact]
    public async Task Run_FailedAssertionExitsOne()
    {
        var doc = Write("fail", "scenario: fail\nsteps:\n  - fake.read: {}\n    save: { v: $.value }\n  - assert: { expression: 'v > 10', message: 'value was ${v}' }\n");
        var outcome = await Run(doc);
        Assert.Equal(ScenarioStatus.Failed, outcome.Status);
        Assert.Equal(1, outcome.ExitCode);
        Assert.Equal(ScenarioErrorCodes.AssertionFailed, outcome.ErrorCode);
        Assert.Contains("value was 1", outcome.ErrorMessage);
    }

    [Fact]
    public async Task Run_WriteStepsAreBlockedWithoutAllowWrites()
    {
        var doc = Write("writes", "scenario: writes\nsteps:\n  - fake.read: {}\n  - fake.write: { value: 9 }\n");
        var blocked = await Run(doc);
        Assert.Equal(ScenarioStatus.Blocked, blocked.Status);
        Assert.Equal(2, blocked.ExitCode);
        Assert.Equal(ScenarioErrorCodes.WritesNotAllowed, blocked.ErrorCode);
        Assert.DoesNotContain(_fake.Calls, c => c.Name == "write");

        var allowed = await Run(doc, allowWrites: true);
        Assert.Equal(ScenarioStatus.Passed, allowed.Status);
        Assert.Equal(9, _fake.Value);
    }

    [Fact]
    public async Task DryRun_NeverActuates()
    {
        var doc = Write("dry", "scenario: dry\nsteps:\n  - fake.write: { value: 9 }\n  - checkpoint: ok?\n  - assert: 'false'\n");
        var outcome = await Run(doc, dryRun: true);
        Assert.Equal(ScenarioStatus.Passed, outcome.Status);
        Assert.All(_fake.Calls, c => Assert.True(c.DryRun));
        Assert.Equal(0, _fake.Value);
    }

    [Fact]
    public async Task Checkpoint_PausesAndResumesOnceFromTheNextStep()
    {
        var doc = Write("pause", """
            scenario: pause
            steps:
              - fake.read: {}
                save: { before: $.value }
              - checkpoint: { message: "Value is ${before}; continue?" }
              - fake.read: {}
                save: { after: $.value }
            """);
        var paused = await Run(doc);
        Assert.Equal(ScenarioStatus.Paused, paused.Status);
        Assert.Equal(3, paused.ExitCode);
        Assert.Equal("Value is 1; continue?", paused.CheckpointMessage);
        Assert.Single(_fake.Calls);

        var resumed = await _engine.ResumeAsync(paused.ResumeToken!, approve: true, null, CancellationToken.None);
        Assert.Equal(ScenarioStatus.Passed, resumed.Status);
        Assert.Equal(1.0, resumed.Vars["before"]!.GetValue<double>());   // vars survive the pause
        Assert.Equal(2.0, resumed.Vars["after"]!.GetValue<double>());
        Assert.Equal(2, _fake.Calls.Count);                                // step 1 not repeated

        var again = await Assert.ThrowsAsync<ScenarioException>(() => _engine.ResumeAsync(paused.ResumeToken!, true, null, CancellationToken.None));
        Assert.Equal(ScenarioErrorCodes.ResumeTokenInvalid, again.Code);   // single use
    }

    [Fact]
    public async Task Resume_RefusesChangedScenarioAndForgedToken()
    {
        var doc = Write("edit", "scenario: edit\nsteps:\n  - checkpoint: go?\n  - fake.read: {}\n");
        var paused = await Run(doc);
        var forged = paused.ResumeToken![..^4] + "beef";
        Assert.Equal(ScenarioErrorCodes.ResumeTokenInvalid,
            (await Assert.ThrowsAsync<ScenarioException>(() => _engine.ResumeAsync(forged, true, null, CancellationToken.None))).Code);

        var paused2 = await Run(doc);
        File.AppendAllText(doc.SourcePath, "  - fake.read: {}\n");
        var ex = await Assert.ThrowsAsync<ScenarioException>(() => _engine.ResumeAsync(paused2.ResumeToken!, true, null, CancellationToken.None));
        Assert.Contains("changed", ex.Message);
    }

    [Fact]
    public async Task Resume_RejectStopsTheRun()
    {
        var doc = Write("reject", "scenario: reject\nsteps:\n  - checkpoint: go?\n  - fake.read: {}\n");
        var paused = await Run(doc);
        var stopped = await _engine.ResumeAsync(paused.ResumeToken!, approve: false, null, CancellationToken.None);
        Assert.Equal(ScenarioStatus.Aborted, stopped.Status);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task Retry_RetriesThenSucceeds()
    {
        _fake.FlakyFailures = 2;
        var doc = Write("retry", "scenario: retry\nsteps:\n  - fake.flaky: {}\n    retry: { attempts: 3, backoffMs: [1, 1] }\n");
        Assert.Equal(ScenarioStatus.Passed, (await Run(doc)).Status);
        Assert.Equal(3, _fake.Calls.Count);
    }

    [Theory]
    [InlineData("  - fake.stuck: {}\n    retry: { attempts: 3, backoffMs: [1, 1] }\n")]
    [InlineData("  - wait_until: { do: { fake.stuck: {} }, until: \"true\", timeoutMs: 300, intervalMs: 1 }\n")]
    [InlineData("  - wait_until: { do: { call: { scenario: child } }, until: \"true\", timeoutMs: 300, intervalMs: 1 }\n")]
    public async Task AStepWithAnUnknownOutcomeIsNeverRepeated(string step)
    {
        Write("child", "scenario: child\nsteps:\n  - fake.stuck: {}\n");
        var result = await Run(Write("unknown", "scenario: unknown\nsteps:\n" + step));
        Assert.Equal(ScenarioStatus.Failed, result.Status);
        Assert.Equal("Timeout", result.ErrorCode);
        Assert.Single(_fake.Calls);
    }

    [Theory]
    [InlineData("continues", "false")]
    [InlineData("continues_then_fails", "true")]
    [InlineData("continues_then_meets_an_error", "true")]
    [InlineData("calls_one_that_continues", "false")]
    public async Task WaitUntil_DoesNotRepeatAChildThatContinuedAfterAnUnknownOutcome(string child, string until)
    {
        const string stuck = "steps:\n  - fake.stuck: {}\n    continueOnError: true\n";
        Write("continues", "scenario: continues\n" + stuck);
        Write("continues_then_fails", "scenario: continues_then_fails\n" + stuck + "  - fail: later\n");
        Write("continues_then_meets_an_error", "scenario: continues_then_meets_an_error\n" + stuck + "  - fake.missing: {}\n");
        Write("calls_one_that_continues", "scenario: calls_one_that_continues\nsteps:\n  - call: { scenario: continues }\n");

        var result = await Run(Write("polls", $"scenario: polls\nsteps:\n  - wait_until: {{ do: {{ call: {{ scenario: {child} }} }}, until: \"{until}\", timeoutMs: 300, intervalMs: 1 }}\n"));

        Assert.Single(_fake.Calls);
        Assert.Equal(ScenarioStatus.Failed, result.Status);
        Assert.True(result.OutcomeUnknown);
    }

    [Fact]
    public async Task WaitUntil_PassesWhenTheConditionHoldsAfterAnUnknownOutcome()
    {
        Write("child", "scenario: child\nsteps:\n  - fake.stuck: {}\n    continueOnError: true\n  - set: { done: 1 }\n");
        var result = await Run(Write("polls", "scenario: polls\nsteps:\n  - wait_until: { do: { call: { scenario: child } }, until: 'd == 1', timeoutMs: 300, intervalMs: 1 }\n    save: { d: $.done }\n"));
        Assert.True(result.Status == ScenarioStatus.Passed, result.ErrorMessage);
        Assert.Single(_fake.Calls);
    }

    [Fact]
    public async Task WaitUntil_StillPollsAfterAnEarlierStepWithAnUnknownOutcome()
    {
        var result = await Run(Write("polls", "scenario: polls\nsteps:\n  - fake.stuck: {}\n    continueOnError: true\n  - wait_until: { do: { fake.read: {} }, until: 'v >= 3', intervalMs: 1, timeoutMs: 2000 }\n    save: { v: $.value }\n"));
        Assert.True(result.Status == ScenarioStatus.Passed, result.ErrorMessage);
        Assert.Equal(4, _fake.Calls.Count);
    }

    [Fact]
    public async Task WaitUntil_PollsAStepUntilTheConditionHolds()
    {
        var doc = Write("wait", "scenario: wait\nsteps:\n  - wait_until: { do: { fake.read: {} }, until: 'v >= 3', intervalMs: 1, timeoutMs: 2000 }\n    save: { v: $.value }\n");
        var outcome = await Run(doc);
        Assert.True(outcome.Status == ScenarioStatus.Passed, outcome.ErrorMessage);
        Assert.Equal(3, _fake.Calls.Count);
    }

    [Fact]
    public async Task Secrets_AreRedactedFromReceiptsAndNotStoredOnPause()
    {
        var doc = Write("secret", """
            scenario: secret
            params:
              token: { type: string, secret: true, required: true }
            steps:
              - fake.echo: { auth: "Bearer ${params.token}" }
              - checkpoint: go?
            """);
        var paused = await Run(doc, p: new() { ["token"] = "s3cr3t-value" });
        var runDir = Path.GetDirectoryName(paused.ReceiptPath)!;
        Assert.DoesNotContain("s3cr3t-value", File.ReadAllText(paused.ReceiptPath!));
        Assert.DoesNotContain("s3cr3t-value", PausedState(paused).ToJsonString());

        var noSecret = await Assert.ThrowsAsync<ScenarioException>(() => _engine.ResumeAsync(paused.ResumeToken!, true, null, CancellationToken.None));
        Assert.Contains("Secret param 'token'", noSecret.Message);
    }

    /// <summary>The receipt is JSON, so a secret may not be cut out of a number, a true or the marks around a text.</summary>
    [Theory]
    [InlineData("123", "number")] // also part of a longer number
    [InlineData("true", "string")]
    [InlineData("null", "string")]
    [InlineData("\":\"", "string")]
    [InlineData("4711", "number")]
    public async Task ASecretThatLooksLikeJson_LeavesTheReceiptReadable(string secret, string type)
    {
        var doc = Write("odd-secret", $$"""
            scenario: odd-secret
            params:
              token: { type: {{type}}, secret: true, required: true }
            steps:
              - fake.echo: { handle: 9912345, ok: true, nothing: null, exact: "${params.token}", text: "a ${params.token} b" }
                save: { all: $ }
              - checkpoint: go?
            """);

        var outcome = await Run(doc, p: new() { ["token"] = type == "number" ? int.Parse(secret) : secret });

        Assert.True(outcome.Status == ScenarioStatus.Paused, outcome.ErrorMessage);
        var receipt = JsonNode.Parse(File.ReadAllText(outcome.ReceiptPath!))!;
        foreach (var shown in new[] { receipt["steps"]![0]!["args"]!, receipt["steps"]![0]!["output"]!, receipt["vars"]!["all"]!, outcome.Vars["all"]! })
        {
            Assert.Equal(9912345, (double)shown["handle"]!); // the caller may need it, and it is not the secret
            Assert.True((bool)shown["ok"]!);
            Assert.Null(shown["nothing"]);
            Assert.Equal("***", (string)shown["exact"]!);
            Assert.Equal("a *** b", (string)shown["text"]!);
        }
    }

    /// <summary>JSON writes these characters in another way, so a search in its text does not find them.</summary>
    [Theory]
    [InlineData("pa\"ss")]
    [InlineData("pa\\ss")]
    [InlineData("pa+ss&<")]
    [InlineData("пароль")]
    public async Task ASecretThatJsonEscapes_IsRedacted(string secret)
    {
        var doc = Write("escaped", """
            scenario: escaped
            params:
              token: { type: string, secret: true, required: true }
            steps:
              - fake.echo: { auth: "Bearer ${params.token}" }
                save: { sent: $.auth }
            """);

        var outcome = await Run(doc, p: new() { ["token"] = secret });

        var receipt = JsonNode.Parse(File.ReadAllText(outcome.ReceiptPath!))!;
        Assert.Equal("Bearer ***", (string)receipt["steps"]![0]!["args"]!["auth"]!);
        Assert.Equal("Bearer ***", (string)receipt["steps"]![0]!["output"]!["auth"]!);
        Assert.Equal("Bearer ***", (string)outcome.Vars["sent"]!);
    }

    [Fact]
    public async Task ASecretInsideAnotherOne_LeavesNoRest()
    {
        var doc = Write("two-secrets", """
            scenario: two-secrets
            params:
              short: { type: string, secret: true, required: true }
              long: { type: string, secret: true, required: true }
            steps:
              - set: { x: "${params.long}" }
            """);

        Assert.Equal("***", (string)(await Run(doc, p: new() { ["short"] = "abc", ["long"] = "abcdef" })).Vars["x"]!);
    }

    /// <summary>A secret may be an object or a list. Each text and number in it is one.</summary>
    [Theory]
    [InlineData("object", """{"user":"some-user","password":"pa+ss","pin":4711}""", "${params.creds.password}", "${params.creds.pin}")]
    [InlineData("array", """["pa+ss",4711]""", "${params.creds[0]}", "${params.creds[1]}")]
    [InlineData("string", """{"password":"pa+ss","pin":4711}""", "${params.creds.password}", "${params.creds.pin}")] // the CLI parses such a value
    public async Task ASecretWithParts_IsRedactedInEveryPart(string type, string value, string password, string pin)
    {
        var doc = Write("parts", $$"""
            scenario: parts
            params:
              creds: { type: {{type}}, secret: true, required: true }
            steps:
              - fake.echo: { whole: "${params.creds}", text: "as text ${params.creds}", password: "{{password}}", pin: "{{pin}}" }
                save: { all: $ }
            """);

        var outcome = await Run(doc, p: new() { ["creds"] = JsonNode.Parse(value) });

        Assert.True(outcome.Status == ScenarioStatus.Passed, outcome.ErrorMessage);
        // Not the whole receipt: its times and paths may contain these digits by chance.
        var step = JsonNode.Parse(File.ReadAllText(outcome.ReceiptPath!))!["steps"]![0]!;
        foreach (var part in new[] { step["args"]!, step["output"]!, outcome.Vars })
        {
            var shown = string.Join(' ', Texts(part));
            Assert.DoesNotContain("pa+ss", shown);
            Assert.DoesNotContain("4711", shown);
        }
        Assert.Equal("***", (string)outcome.Vars["all"]!["password"]!);
        Assert.Equal("***", (string)outcome.Vars["all"]!["pin"]!);
        // The whole secret in a text is JSON in a text, and JSON writes the plus sign in another way.
        Assert.DoesNotContain(JsonValue.Create("pa+ss").ToJsonString()[1..^1], (string)outcome.Vars["all"]!["text"]!);
    }

    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(field => Texts(field.Value)),
        JsonArray a => a.SelectMany(Texts),
        _ => [node?.ToString() ?? ""]
    };

    [Fact]
    public async Task ARejectedCheckpoint_DoesNotShowASavedSecret()
    {
        var doc = Write("reject-secret", """
            scenario: reject-secret
            params:
              token: { type: string, secret: true, required: true }
              url: { type: string }
            steps:
              - fake.echo: { auth: "Bearer ${params.token}", n: 5 }
                save: { sent: $.auth, n: $.n }
              - checkpoint: "Send ${params.token}?"
            """);
        var paused = await Run(doc, p: new() { ["token"] = "s3cr3t-value", ["url"] = "https://host/?key=s3cr3t-value" });
        Assert.Equal("Send ***?", paused.CheckpointMessage);

        var stopped = await _engine.ResumeAsync(paused.ResumeToken!, approve: false, null, CancellationToken.None);

        Assert.Equal(ScenarioStatus.Aborted, stopped.Status);
        Assert.Equal("Bearer ***", (string)stopped.Vars["sent"]!);
        Assert.Equal(5, (double)stopped.Vars["n"]!);
        var receipt = JsonNode.Parse(File.ReadAllText(stopped.ReceiptPath!))!;
        Assert.Equal("https://host/?key=***", (string)receipt["params"]!["url"]!);
        Assert.DoesNotContain("s3cr3t-value", receipt.ToJsonString());
    }

    private static string StatePath(RunOutcome paused) => Path.Combine(Path.GetDirectoryName(paused.ReceiptPath)!, "state.json");

    /// <summary>What is in the encrypted file.</summary>
    private static JsonObject PausedState(RunOutcome paused)
    {
        var content = (string)JsonNode.Parse(File.ReadAllText(StatePath(paused)))!["protected"]!;
        return JsonNode.Parse(WinGuiMcp.Platform.UserDataProtection.Unprotect(Convert.FromBase64String(content)))!.AsObject();
    }

    [Fact]
    public async Task ThePausedState_IsNotReadableInTheFile()
    {
        var doc = Write("readable", """
            scenario: readable
            params:
              token: { type: string, secret: true, required: true }
            steps:
              - fake.echo: { auth: "Bearer ${params.token}" }
                id: echo
                save: { sent: $.auth }
              - set: { plain: some-value }
              - checkpoint: go?
            """);

        var paused = await Run(doc, p: new() { ["token"] = "s3cr3t-value" });

        // Both are in the state, because the run needs them, but not to be read in the file.
        Assert.Equal("Bearer s3cr3t-value", (string)PausedState(paused)["vars"]!["sent"]!);
        Assert.Equal("some-value", (string)PausedState(paused)["vars"]!["plain"]!);
        Assert.Equal(["protected"], JsonNode.Parse(File.ReadAllText(StatePath(paused)))!.AsObject().Select(field => field.Key));
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(StatePath(paused))!))
            Assert.DoesNotContain("s3cr3t-value", File.ReadAllText(file));
        Assert.DoesNotContain("some-value", File.ReadAllText(StatePath(paused)));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("cut")]
    [InlineData("no base64")]
    [InlineData("no json")]
    [InlineData("a list")]
    public async Task ADamagedState_IsRefusedAndKept(string damage)
    {
        var paused = await Run(Write("damaged", "scenario: damaged\nsteps:\n  - checkpoint: go?\n  - fake.read: {}\n"));
        var content = Convert.FromBase64String((string)JsonNode.Parse(File.ReadAllText(StatePath(paused)))!["protected"]!);
        content[^1] ^= 1;
        File.WriteAllText(StatePath(paused), damage switch
        {
            "changed" => new JsonObject { ["protected"] = Convert.ToBase64String(content) }.ToJsonString(),
            "cut" => new JsonObject { ["protected"] = Convert.ToBase64String(content[..20]) }.ToJsonString(),
            "no base64" => """{"protected":"?"}""",
            "a list" => "[]",
            _ => "{"
        });

        var ex = await Assert.ThrowsAsync<ScenarioException>(() => _engine.ResumeAsync(paused.ResumeToken!, true, null, CancellationToken.None));

        Assert.Equal(ScenarioErrorCodes.ResumeTokenInvalid, ex.Code);
        Assert.Contains("cannot be read", ex.Message);
        Assert.True(File.Exists(StatePath(paused)));
        Assert.Empty(_fake.Calls);
    }

    /// <summary>The steps before it have been carried out, so there must be a receipt. The state must not be saved readable instead.</summary>
    [Fact]
    public async Task AStateThatCannotBeEncrypted_EndsTheRunWithAReceipt()
    {
        var options = new ScenarioEngineOptions
        {
            RunsDir = Path.Combine(_dir, "runs"),
            Protect = _ => throw new System.Security.Cryptography.CryptographicException("no profile")
        };
        var doc = Write("no-profile", "scenario: no-profile\nsteps:\n  - fake.read: {}\n  - checkpoint: go?\n  - fake.read: {}\n");

        var outcome = await new ScenarioEngine([_fake], options).RunAsync(doc, new ScenarioRunOptions(), CancellationToken.None);

        Assert.Equal(ScenarioStatus.Failed, outcome.Status);
        Assert.Equal(ScenarioErrorCodes.StepFailed, outcome.ErrorCode);
        Assert.Contains("no profile", outcome.ErrorMessage);
        Assert.Null(outcome.ResumeToken);
        Assert.Single(_fake.Calls);
        Assert.Equal(["ok", "failed"], JsonNode.Parse(File.ReadAllText(outcome.ReceiptPath!))!["steps"]!.AsArray().Select(step => (string)step!["status"]!));
        Assert.False(File.Exists(StatePath(outcome)));
    }

    /// <summary>Servers of different versions can use the same folder.</summary>
    [Fact]
    public async Task AStateOfAnOlderVersion_CanStillBeResumed()
    {
        var paused = await Run(Write("older", "scenario: older\nsteps:\n  - set: { x: 5 }\n  - checkpoint: go?\n  - fake.read: {}\n"));
        var state = PausedState(paused);
        state.Remove("calledSecrets");
        File.WriteAllText(StatePath(paused), state.ToJsonString());

        var resumed = await _engine.ResumeAsync(paused.ResumeToken!, true, null, CancellationToken.None);

        Assert.Equal(ScenarioStatus.Passed, resumed.Status);
        Assert.Equal(5, (double)resumed.Vars["x"]!);
    }

    /// <summary>A called scenario's secret cannot be passed again, so it has to be known after a pause, and after the next one.</summary>
    [Fact]
    public async Task TheSecretOfACalledScenario_StaysHiddenAfterEachPause()
    {
        Write("child", """
            scenario: child
            params:
              own: { type: string, secret: true, default: child-secret }
              given: { type: string, secret: true }
            steps:
              - set: { fromChild: "${params.own}", again: "${params.given}" }
            """);
        var doc = Write("pauses", """
            scenario: pauses
            params:
              token: { type: string, secret: true, required: true }
            steps:
              - call: { scenario: child, params: { given: "${params.token}" } }
                save: { got: $.fromChild, top: $.again }
              - checkpoint: go?
              - fake.echo: { first: "${got}" }
              - checkpoint: "Send ${got}?"
              - fake.echo: { second: "${got}" }
            """);
        var secret = new Dictionary<string, JsonNode?> { ["token"] = "s3cr3t-value" };

        var outcome = await Run(doc, p: new(secret));
        for (var pause = 1; pause <= 2; pause++)
        {
            Assert.Equal(ScenarioStatus.Paused, outcome.Status);
            // The scenario's own secret is passed again, so it is not saved as one. It is there as the value of a variable.
            Assert.Equal(["child-secret"], PausedState(outcome)["calledSecrets"]!.AsArray().Select(s => (string)s!));
            outcome = await _engine.ResumeAsync(outcome.ResumeToken!, true, secret, CancellationToken.None);
            Assert.DoesNotContain("child-secret", outcome.CheckpointMessage ?? "");
            foreach (var shown in new[] { File.ReadAllText(outcome.ReceiptPath!), outcome.Vars.ToJsonString() })
            {
                Assert.DoesNotContain("child-secret", shown);
                Assert.DoesNotContain("s3cr3t-value", shown);
            }
        }

        Assert.True(outcome.Status == ScenarioStatus.Passed, outcome.ErrorMessage);
        Assert.Equal("child-secret", (string)_fake.Calls[^1].Args["second"]!); // the run itself has the value
    }

    /// <summary>With the result of the real tool, and with a secret that is part of the base64 text by chance.</summary>
    [Fact]
    public async Task AnInlineImage_IsLeftOutOfTheReceiptButNotOfTheVariable()
    {
        var image = Convert.ToBase64String(Enumerable.Range(0, 3000).Select(i => (byte)(i * 7 + i / 256)).ToArray());
        Assert.Contains('+', image);
        var result = JsonNode.Parse(WinGuiMcp.Common.ToolResponse.Serialize(new WinGuiMcp.Capture.ScreenshotResponse
        {
            ImageBase64 = image, MimeType = "image/png", Width = 40, Height = 30, Origin = new(0, 0), Scale = 1, CaptureMethod = "test", Occluded = false, FrameHash = "00"
        }))!;
        var doc = Write("image", """
            scenario: image
            params:
              pin: { type: string, secret: true, required: true }
              shot: { type: object }
            steps:
              - fake.echo: "${params.shot}"
                save: { size: "$.imageBase64" }
              - assert: "len(size) == LENGTH"
            """.Replace("LENGTH", image.Length.ToString()));

        var outcome = await Run(doc, p: new() { ["pin"] = image.Substring(40, 4), ["shot"] = result });

        Assert.True(outcome.Status == ScenarioStatus.Passed, outcome.ErrorMessage);
        var output = JsonNode.Parse(File.ReadAllText(outcome.ReceiptPath!))!["steps"]![0]!["output"]!;
        Assert.Equal("(stripped)", (string)output["imageBase64"]!);
        Assert.Equal((int)result["width"]!, (int)output["width"]!);
    }

    /// <summary>The scenarios of one run share a receipt, and values go from one to the other.</summary>
    [Fact]
    public async Task ASecretThatCrossesACall_IsRedactedOnBothSides()
    {
        const string childSecret = "пароль";
        Write("child", """
            scenario: child
            params:
              given: { type: string }
              own: { type: string, secret: true, default: CHILD }
            steps:
              - fake.echo: { given: "${params.given}" }
              - set: { fromChild: "${params.own}", long: "LONG" }
            """.Replace("CHILD", childSecret).Replace("LONG", new string('x', 5000))); // so that the parent has the output only as cut JSON text
        var doc = Write("parent", """
            scenario: parent
            params:
              token: { type: string, secret: true, required: true }
            steps:
              - call: { scenario: child, params: { given: "${params.token}" } }
                save: { got: $.fromChild }
            """);

        var outcome = await Run(doc, p: new() { ["token"] = "s3cr3t-value" });

        Assert.True(outcome.Status == ScenarioStatus.Passed, outcome.ErrorMessage);
        Assert.Equal("***", (string)outcome.Vars["got"]!);
        // As written by JSON once, and once more for the text that holds JSON.
        var once = JsonValue.Create(childSecret).ToJsonString()[1..^1];
        var twice = JsonValue.Create(once).ToJsonString()[1..^1];
        var receipt = File.ReadAllText(outcome.ReceiptPath!);
        foreach (var secret in new[] { "s3cr3t-value", childSecret, once, twice })
            Assert.DoesNotContain(secret, receipt);
    }

    [Fact]
    public async Task AnOptionalSecretThatWasNotGiven_HidesNothing()
    {
        var doc = Write("optional", """
            scenario: optional
            params:
              token: { type: string, secret: true }
            steps:
              - set: { file: nullable.txt }
            """);
        Assert.Equal("nullable.txt", (string)(await Run(doc)).Vars["file"]!);
    }

    [Fact]
    public async Task ALongSecretNumber_IsRedactedAlsoWhenAToolReturnsItAsANumber()
    {
        var doc = Write("card", """
            scenario: card
            params:
              card: { type: string, secret: true, required: true }
              n: { type: string }
            steps:
              - fake.echo: { n: "${params.n}" }
                save: { n: $.n }
            """);
        var outcome = await Run(doc, p: new() { ["card"] = "12345678123456789", ["n"] = JsonNode.Parse("12345678123456789") });
        Assert.Equal("***", (string)outcome.Vars["n"]!);
        Assert.DoesNotContain("12345678123456789", File.ReadAllText(outcome.ReceiptPath!));
    }

    [Theory]
    [InlineData("number")]
    [InlineData("integer")]
    [InlineData("string")]
    public async Task ALongSecretNumber_IsRedactedInAText(string type)
    {
        var doc = Write("card-text", $"scenario: card-text\nparams:\n  card: {{ type: {type}, secret: true, required: true }}\nsteps:\n  - set: {{ shown: 'Card 41111111111111112 ok' }}\n");
        Assert.Equal("Card *** ok", (string)(await Run(doc, p: new() { ["card"] = JsonNode.Parse("41111111111111112") })).Vars["shown"]!);
    }

    [Fact]
    public async Task ASecretNumberOutOfRange_IsNotInTheError()
    {
        var doc = Write("range", "scenario: range\nparams:\n  pin: { type: number, secret: true, max: 10 }\nsteps:\n  - log: hi\n");
        var outcome = await Run(doc, p: new() { ["pin"] = 4711 });
        Assert.Contains("is outside", outcome.ErrorMessage);
        Assert.DoesNotContain("4711", outcome.ErrorMessage);
    }

    [Fact]
    public async Task TwoNamesWithASecret_StayTwo()
    {
        var doc = Write("names", """
            scenario: names
            params:
              a: { type: string, secret: true, required: true }
              b: { type: string, secret: true, required: true }
            steps:
              - fake.echo: { first-secret: 1, other-secret: 2 }
                save: { all: $ }
            """);
        var all = (await Run(doc, p: new() { ["a"] = "first-secret", ["b"] = "other-secret" })).Vars["all"]!.AsObject();
        Assert.Equal([1, 2], all.Select(field => (double)field.Value!));
    }

    /// <summary>JSON readers stop at 64 levels. The steps have been carried out, so the run must not end with an error because of that.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeeplyNestedResult_IsCutInTheReceiptAndTheAnswer(bool pause)
    {
        const int levels = 50;
        var doc = Write("deep", $$"""
            scenario: deep
            steps:
              - fake.echo: {{string.Concat(Enumerable.Repeat("{ a: ", levels))}}1{{string.Concat(Enumerable.Repeat(" }", levels))}}
                id: first
              - set: { x: "${steps}" }
              - set: { x: { b: { c: { d: { e: { f: "${x}" } } } } } }
              - set: { x: { b: { c: { d: { e: { f: "${x}" } } } } } }
              - set: { x: { b: { c: { d: { e: { f: "${x}" } } } } } }
              - fake.echo: { again: "${x}" }
            {{(pause ? "  - checkpoint: go?" : "")}}
              - set: { inside: "${x.b.c.d.e.f.b.c.d.e.f.b.c.d.e.f.first.output.{{string.Join('.', Enumerable.Repeat("a", levels))}}}" }
              - set: { short: 5 }
            """);

        var outcome = await Run(doc);
        if (pause)
        {
            Assert.Equal(ScenarioStatus.Paused, outcome.Status);
            AssertReadable(outcome);
            outcome = await _engine.ResumeAsync(outcome.ResumeToken!, true, null, CancellationToken.None);
        }

        Assert.True(outcome.Status == ScenarioStatus.Passed, outcome.ErrorMessage);
        AssertReadable(outcome);
        Assert.Equal(5, (double)outcome.Vars["short"]!);
        Assert.Equal(1, (double)outcome.Vars["inside"]!); // the run itself still has the whole value
    }

    /// <summary>With the usual limit of 64 levels, as a client does. The two levels around the answer are those of the MCP message.</summary>
    private static void AssertReadable(RunOutcome outcome)
    {
        var receipt = File.ReadAllText(outcome.ReceiptPath!);
        Assert.Contains("nested too deep", (string)Deepest(JsonNode.Parse(receipt)!["vars"]!["x"]!)!);
        Assert.Contains("nested too deep", (string)Deepest(JsonNode.Parse(receipt)!["steps"]![5]!["args"]!)!);
        Assert.Contains("nested too deep", (string)Deepest(JsonNode.Parse(receipt)!["steps"]![5]!["output"]!)!);
        var answer = $$$"""{"result":{"structuredContent":{{{WinGuiMcp.Common.ToolResponse.Serialize(ScenarioCommands.Shape(outcome))}}}}}""";
        Assert.Contains("nested too deep", (string)Deepest(JsonNode.Parse(answer)!["result"]!["structuredContent"]!["vars"]!["x"]!)!);
    }

    private static JsonNode? Deepest(JsonNode node) => node is JsonObject o ? Deepest(o.Last().Value!) : node;

    [Fact]
    public async Task UnknownStepOrParam_IsInvalidBeforeAnythingRuns()
    {
        var doc = Write("invalid", "scenario: invalid\nsteps:\n  - fake.read: {}\n  - fake.nope: {}\n");
        var outcome = await Run(doc, p: new() { ["extra"] = 1 });
        Assert.Equal(ScenarioStatus.Invalid, outcome.Status);
        Assert.Equal(4, outcome.ExitCode);
        Assert.Contains("unknown step 'fake.nope'", outcome.ErrorMessage);
        Assert.Contains("unknown param", outcome.ErrorMessage);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task Call_RunsSubScenarioAndRejectsNestedCheckpoints()
    {
        Write("child", "scenario: child\nparams:\n  n: { type: number }\nsteps:\n  - set: { out: '${params.n + 1}' }\n");
        Write("child-pause", "scenario: child-pause\nsteps:\n  - checkpoint: nope\n");
        var parent = Write("parent", "scenario: parent\nsteps:\n  - call: { scenario: child, params: { n: 41 } }\n    save: { answer: $.out }\n");
        var outcome = await Run(parent);
        Assert.Equal(ScenarioStatus.Passed, outcome.Status);
        Assert.Equal(42.0, outcome.Vars["answer"]!.GetValue<double>());

        var bad = Write("parent2", "scenario: parent2\nsteps:\n  - call: { scenario: child-pause }\n");
        Assert.Contains("checkpoint", (await Run(bad)).ErrorMessage);
    }

    // ------------------------------------------------------------- guards

    [Theory]
    [InlineData("SystemSettings.exe")]
    [InlineData("control.exe")]
    [InlineData("regedit.exe")]
    public void TargetGuard_AlwaysDeniesRestrictedApps(string process)
    {
        var owner = new WindowOwner(1, 1, process, "x", "x");
        var target = new ScenarioTarget([process], null);
        Assert.Equal(ScenarioErrorCodes.TargetNotAllowed,
            Assert.Throws<ScenarioException>(() => TargetGuard.EnsureWindowAllowed(target, owner, "click")).Code);
    }

    [Fact]
    public void TargetGuard_RequiresDeclaredTargetAndMatchingProcess()
    {
        var owner = new WindowOwner(1, 1, "notepad.exe", "Notepad", "Untitled - Notepad");
        Assert.Throws<ScenarioException>(() => TargetGuard.EnsureWindowAllowed(null, owner, "click"));
        Assert.Throws<ScenarioException>(() => TargetGuard.EnsureWindowAllowed(new ScenarioTarget(["lightroom.exe"], null), owner, "click"));
        TargetGuard.EnsureWindowAllowed(new ScenarioTarget(["notepad"], null), owner, "click");
        Assert.Throws<ScenarioException>(() => TargetGuard.EnsureLaunchAllowed(null, "ms-settings:display", null, "launch_app"));
    }
}
