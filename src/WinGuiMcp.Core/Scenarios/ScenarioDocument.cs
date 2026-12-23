using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace WinGuiMcp.Scenarios;

public static class ScenarioErrorCodes
{
    public const string ScenarioInvalid = "ScenarioInvalid";
    public const string StepNotFound = "StepNotFound";
    public const string AssertionFailed = "AssertionFailed";
    public const string TargetNotAllowed = "TargetNotAllowed";
    public const string WritesNotAllowed = "WritesNotAllowed";
    public const string GuardFailed = "GuardFailed";
    public const string ResumeTokenInvalid = "ResumeTokenInvalid";
    public const string StepFailed = "StepFailed";
}

public sealed class ScenarioException(string code, string message, Dictionary<string, object?>? details = null) : Exception(message)
{
    public string Code { get; } = code;
    public Dictionary<string, object?>? Details { get; } = details;
}

public sealed record ScenarioParam(string Name, string Type, bool Required, JsonNode? Default, bool Secret, double? Min, double? Max, string? Description);

public sealed record ScenarioTarget(IReadOnlyList<string> Processes, string? TitlePattern);

public sealed record ScenarioStep(int Index, string? Id, string Action, JsonNode? Args, JsonObject Raw);

public sealed record ScenarioDocument(
    string Name,
    int Version,
    string? Description,
    ScenarioTarget? Target,
    IReadOnlyDictionary<string, ScenarioParam> Params,
    IReadOnlyList<string> Writes,
    JsonObject? OnError,
    IReadOnlyList<ScenarioStep> Steps,
    string SourcePath,
    string Sha256);

/// <summary>Loads *.scenario.yaml / *.scenario.json files. See docs/scenarios.md and schemas/scenario.schema.json.</summary>
public static class ScenarioLoader
{
    /// <summary>Keys a step may carry besides its single action key.</summary>
    public static readonly HashSet<string> StepModifiers = new(StringComparer.Ordinal)
        { "id", "save", "retry", "when", "note", "expect", "guard", "timeoutMs", "continueOnError" };

    public static readonly HashSet<string> ControlActions = new(StringComparer.Ordinal)
        { "set", "assert", "wait_until", "checkpoint", "call", "log", "fail" };

    private static readonly HashSet<string> TopLevelKeys = new(StringComparer.Ordinal)
        { "scenario", "version", "description", "target", "params", "writes", "on_error", "steps", "profile" };

    public static ScenarioDocument Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new ScenarioException(ScenarioErrorCodes.ScenarioInvalid, $"Scenario file not found: {full}");
        var bytes = File.ReadAllBytes(full);
        var text = Encoding.UTF8.GetString(bytes);
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return OrInvalid(full, () =>
        {
            var node = full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? ParseJson(text) : YamlToJson(text, full);
            return Parse(node as JsonObject ?? throw new ScenarioException(ScenarioErrorCodes.ScenarioInvalid, $"{full}: top level must be a mapping."),
                full, sha256);
        });
    }

    /// <summary>
    /// Any failure while reading a file's text means that the file is wrong. The parsers throw more than their own
    /// exception types, and one bad file must not break <c>list_scenarios</c>.
    /// </summary>
    private static T OrInvalid<T>(string sourceName, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not ScenarioException)
        {
            throw new ScenarioException(ScenarioErrorCodes.ScenarioInvalid, $"{sourceName}: {ex.Message}");
        }
    }

    public static ScenarioDocument Parse(JsonObject root, string sourcePath, string sha256)
    {
        var errors = new List<string>();
        foreach (var key in root.Select(kv => kv.Key).Where(k => !TopLevelKeys.Contains(k)))
            errors.Add($"unknown top-level key '{key}'");

        var name = Str(root["scenario"]);
        if (string.IsNullOrWhiteSpace(name)) errors.Add("'scenario' (a name) is required");
        var version = root["version"] is { } v && ScenarioExpression.TryNum(v, out var vd) ? (int)vd : 1;

        ScenarioTarget? target = null;
        if (root["target"] is JsonObject t)
        {
            var procs = t["processes"] is JsonArray pa ? pa.Select(p => Str(p) ?? "").Where(p => p.Length > 0).ToArray() : [];
            target = new ScenarioTarget(procs, Str(t["titlePattern"]));
        }
        else if (root["target"] is not null) errors.Add("'target' must be a mapping with 'processes' and/or 'titlePattern'");

        var parameters = new Dictionary<string, ScenarioParam>(StringComparer.Ordinal);
        if (root["params"] is JsonObject ps)
        {
            foreach (var (pname, pdef) in ps)
            {
                var d = pdef as JsonObject ?? new JsonObject { ["default"] = pdef?.DeepClone() };
                var type = Str(d["type"]) ?? "string";
                if (type is not ("string" or "number" or "integer" or "boolean" or "object" or "array"))
                    errors.Add($"param '{pname}': unknown type '{type}'");
                parameters[pname] = new ScenarioParam(pname, type, d["required"]?.GetValue<bool>() ?? false, d["default"]?.DeepClone(),
                    d["secret"]?.GetValue<bool>() ?? false, Num(d["min"]), Num(d["max"]), Str(d["description"]));
            }
        }

        var writes = root["writes"] is JsonArray wa ? wa.Select(w => Str(w) ?? "").ToArray() : [];
        var steps = new List<ScenarioStep>();
        if (root["steps"] is not JsonArray stepArray || stepArray.Count == 0)
            errors.Add("'steps' must be a non-empty list");
        else
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < stepArray.Count; i++)
            {
                if (stepArray[i] is not JsonObject s)
                {
                    errors.Add($"step {i + 1}: must be a mapping");
                    continue;
                }
                var actions = s.Select(kv => kv.Key).Where(k => !StepModifiers.Contains(k)).ToArray();
                if (actions.Length != 1)
                {
                    errors.Add($"step {i + 1}: needs exactly one action key, found {(actions.Length == 0 ? "none" : string.Join(", ", actions))}");
                    continue;
                }
                var id = Str(s["id"]);
                if (id is not null && !ids.Add(id)) errors.Add($"step {i + 1}: duplicate id '{id}'");
                if (s["save"] is { } save && save is not JsonObject) errors.Add($"step {i + 1}: 'save' must map variable names to $ paths");
                var action = actions[0];
                if (action == "checkpoint" && s[action] is not (JsonObject or JsonValue)) errors.Add($"step {i + 1}: checkpoint needs a message");
                steps.Add(new ScenarioStep(i, id, action, s[action]?.DeepClone(), s));
            }
        }

        if (errors.Count > 0)
            throw new ScenarioException(ScenarioErrorCodes.ScenarioInvalid, $"{Path.GetFileName(sourcePath)}: " + string.Join("; ", errors),
                new Dictionary<string, object?> { ["errors"] = errors, ["file"] = sourcePath });

        return new ScenarioDocument(name!, version, Str(root["description"]), target, parameters, writes,
            root["on_error"] as JsonObject, steps, sourcePath, sha256);
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : n?.ToString();
    private static double? Num(JsonNode? n) => ScenarioExpression.TryNum(n, out var d) ? d : null;

    private static JsonNode? ParseJson(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth, AllowDuplicateProperties = false });
        DecodeTexts(node);
        return node;
    }

    /// <summary>JsonNode decodes a text only when it is used; a broken one must show up now, not in the middle of a run.</summary>
    private static void DecodeTexts(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (_, value) in o) DecodeTexts(value);
                break;
            case JsonArray a:
                foreach (var item in a) DecodeTexts(item);
                break;
            case JsonValue v:
                v.TryGetValue(out string? _);
                break;
        }
    }

    // ------------------------------------------------------------------ YAML → JSON

    /// <summary>Levels of lists and mappings in a file, aliases included.</summary>
    internal const int MaxDepth = 64;

    /// <summary>Values in a YAML file after its aliases are copied; a small file can stand for billions.</summary>
    internal const int MaxValues = 100_000;

    public static JsonNode? YamlToJson(string yaml, string? sourceName = null)
    {
        var reader = new YamlReader(yaml, sourceName ?? "yaml");
        return OrInvalid(sourceName ?? "yaml", () =>
        {
            try
            {
                return reader.Read();
            }
            catch (InvalidOperationException ex) // from the parser, for a missing bracket for example; it names no place
            {
                throw new ScenarioException(ScenarioErrorCodes.ScenarioInvalid, $"{sourceName ?? "yaml"}: not valid YAML after line {reader.Line}: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Reads the parser's events instead of a YamlStream: that one hashes keys, which never ends for a small file whose
    /// aliases stand for billions of values. An alias is a copy of a value that is complete, so nothing contains itself.
    /// </summary>
    private sealed class YamlReader(string yaml, string sourceName)
    {
        private readonly Parser _parser = new(new StringReader(yaml));
        private readonly Dictionary<AnchorName, Value> _anchors = [];
        private int _values;

        /// <param name="Count">Values in it, itself included.</param>
        /// <param name="Levels">Levels of lists and mappings in it, itself included.</param>
        private readonly record struct Value(JsonNode? Node, int Count, int Levels);

        /// <summary>Where the last part that could be read ends.</summary>
        public long Line => _parser.Current?.End.Line ?? 0;

        /// <summary>The first document; null when there is none.</summary>
        public JsonNode? Read()
        {
            while (_parser.MoveNext())
            {
                if (_parser.Current is not DocumentStart)
                    continue;
                _parser.MoveNext();
                var root = ReadValue(1).Node;
                _parser.MoveNext(); // the end of the document; the next one reports text that does not belong there
                _parser.MoveNext();
                return root;
            }
            return null;
        }

        private Value ReadValue(int depth)
        {
            var start = _parser.Current!;
            if (start is AnchorAlias alias)
            {
                if (!_anchors.TryGetValue(alias.Value, out var known))
                    throw Invalid(start, $"alias '*{alias.Value}' is unknown here, or its value contains itself");
                Add(start, known.Count);
                CheckDepth(start, depth - 1 + known.Levels);
                return known with { Node = known.Node?.DeepClone() };
            }

            var before = _values;
            Add(start, 1);
            var anchor = ((NodeEvent)start).Anchor;
            if (!anchor.IsEmpty)
                _anchors.Remove(anchor); // until the value is complete

            JsonNode? node;
            var levels = 0;
            switch (start)
            {
                case SequenceStart:
                    CheckDepth(start, depth);
                    var array = new JsonArray();
                    while (_parser.MoveNext() && _parser.Current is not SequenceEnd)
                    {
                        var item = ReadValue(depth + 1);
                        array.Add(item.Node);
                        levels = Math.Max(levels, item.Levels);
                    }
                    node = array;
                    levels++;
                    break;
                case MappingStart:
                    CheckDepth(start, depth);
                    var obj = new JsonObject();
                    while (_parser.MoveNext() && _parser.Current is not MappingEnd)
                    {
                        if (_parser.Current is not Scalar key)
                            throw Invalid(_parser.Current!, "a key must be plain text, not a list, a mapping or an alias");
                        if (obj.ContainsKey(key.Value))
                            throw Invalid(key, $"duplicate key '{key.Value}'");
                        if (!key.Anchor.IsEmpty)
                            _anchors[key.Anchor] = new Value(ScalarToJson(key), 1, 0);
                        _parser.MoveNext();
                        var value = ReadValue(depth + 1);
                        obj.Add(key.Value, value.Node);
                        levels = Math.Max(levels, value.Levels);
                    }
                    node = obj;
                    levels++;
                    break;
                default:
                    node = ScalarToJson((Scalar)start);
                    break;
            }

            var result = new Value(node, _values - before, levels);
            if (!anchor.IsEmpty)
                _anchors[anchor] = result;
            return result;
        }

        private void Add(ParsingEvent at, int count)
        {
            _values += count;
            if (_values > MaxValues)
                throw Invalid(at, $"more than {MaxValues} values, counting each use of an alias");
        }

        private void CheckDepth(ParsingEvent at, int depth)
        {
            if (depth > MaxDepth)
                throw Invalid(at, $"nested deeper than {MaxDepth} levels");
        }

        private ScenarioException Invalid(ParsingEvent at, string what) =>
            new(ScenarioErrorCodes.ScenarioInvalid, $"{sourceName}: line {at.Start.Line}: {what}.");
    }

    private static JsonNode? ScalarToJson(Scalar s)
    {
        var text = s.Value;
        if (s.Style is not ScalarStyle.Plain)
            return JsonValue.Create(text);
        switch (text)
        {
            case "" or "~" or "null" or "Null" or "NULL": return null;
            case "true" or "True" or "TRUE": return JsonValue.Create(true);
            case "false" or "False" or "FALSE": return JsonValue.Create(false);
        }
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
            return l is >= int.MinValue and <= int.MaxValue ? JsonValue.Create((int)l) : JsonValue.Create(l);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !text.StartsWith('.') && text.Any(char.IsDigit))
            return JsonValue.Create(d);
        return JsonValue.Create(text);
    }
}
