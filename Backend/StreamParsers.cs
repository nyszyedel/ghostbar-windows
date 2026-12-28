using System.Text.Json.Nodes;

namespace Ghostbar.Backend;

public interface IStreamParser
{
    string? Token(string line);

    /// <summary>What the model thinks before it answers.</summary>
    string? Thought(string line);

    /// <summary>Whether the model had to stop because the answer reached the maximum length.</summary>
    bool IsCutOff(string line);
}

static class SseLine
{
    public static string Payload(string line) =>
        line.StartsWith("data:") ? line[5..].Trim() : line;

    public static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public static JsonNode? At(JsonNode? node, string key) => node is JsonObject o ? o[key] : null;

    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

public class OllamaStreamParser : IStreamParser
{
    public string? Token(string line)
    {
        var j = SseLine.Parse(line);
        return SseLine.Str(SseLine.At(SseLine.At(j, "message"), "content")) ?? SseLine.Str(SseLine.At(j, "response"));
    }

    public string? Thought(string line) =>
        SseLine.Str(SseLine.At(SseLine.At(SseLine.Parse(line), "message"), "thinking"));

    public bool IsCutOff(string line) => SseLine.Str(SseLine.At(SseLine.Parse(line), "done_reason")) == "length";
}

public class AnthropicStreamParser : IStreamParser
{
    public string? Token(string line) => Delta(line, "text_delta", "text");

    public string? Thought(string line) => Delta(line, "thinking_delta", "thinking");

    public bool IsCutOff(string line) =>
        SseLine.Str(SseLine.At(SseLine.At(SseLine.Parse(SseLine.Payload(line)), "delta"), "stop_reason")) == "max_tokens";

    private static string? Delta(string line, string type, string key)
    {
        var j = SseLine.Parse(SseLine.Payload(line));
        if (SseLine.Str(SseLine.At(j, "type")) != "content_block_delta") return null;
        var delta = SseLine.At(j, "delta");
        return SseLine.Str(SseLine.At(delta, "type")) == type ? SseLine.Str(SseLine.At(delta, key)) : null;
    }
}

public class OpenAIStreamParser : IStreamParser
{
    public string? Token(string line) => NotEmpty(SseLine.At(Delta(line), "content"));

    /// <summary>DeepSeek, NVIDIA and vLLM call it reasoning_content, OpenRouter calls it reasoning.</summary>
    public string? Thought(string line)
    {
        var delta = Delta(line);
        return NotEmpty(SseLine.At(delta, "reasoning_content")) ?? NotEmpty(SseLine.At(delta, "reasoning"));
    }

    public bool IsCutOff(string line) => SseLine.Str(SseLine.At(Choice(line), "finish_reason")) == "length";

    private static JsonNode? Delta(string line) => SseLine.At(Choice(line), "delta");

    private static JsonNode? Choice(string line)
    {
        var choices = SseLine.At(SseLine.Parse(SseLine.Payload(line)), "choices") as JsonArray;
        return choices is { Count: > 0 } ? choices[0] : null;
    }

    private static string? NotEmpty(JsonNode? node) => SseLine.Str(node) is { Length: > 0 } text ? text : null;
}

static class StreamError
{
    public static bool TryParse(string line, out int status, out string body)
    {
        status = 0;
        body = SseLine.Payload(line);
        if (!body.StartsWith('{') && !body.StartsWith('[')) return false;
        var json = SseLine.Parse(body);
        if (json is JsonArray { Count: > 0 } array) json = array[0];
        if (SseLine.At(json, "error") is not JsonObject error) return false;
        var code = SseLine.At(error, "code");
        status = code is JsonValue v && v.TryGetValue<int>(out var n) && n >= 400 ? n : 500;
        return true;
    }
}

class ToolCallAccumulator
{
    private readonly SortedDictionary<int, JsonObject> calls = new();

    public void Add(string line)
    {
        var choices = SseLine.At(SseLine.Parse(SseLine.Payload(line)), "choices") as JsonArray;
        var delta = choices is { Count: > 0 } ? SseLine.At(choices[0], "delta") : null;
        if (SseLine.At(delta, "tool_calls") is not JsonArray deltas) return;

        foreach (var part in deltas.OfType<JsonObject>())
        {
            var index = SseLine.At(part, "index") is JsonValue v && v.TryGetValue<int>(out var i) ? i : calls.Count;
            if (!calls.TryGetValue(index, out var slot)) calls[index] = slot = new JsonObject();
            foreach (var (key, value) in part)
            {
                if (key == "index") continue;
                if (key == "function" && value is JsonObject function) MergeFunction(slot, function);
                else slot[key] = value?.DeepClone();
            }
        }
    }

    private static void MergeFunction(JsonObject slot, JsonObject function)
    {
        if (slot["function"] is not JsonObject target)
            slot["function"] = target = new JsonObject { ["name"] = "", ["arguments"] = "" };
        foreach (var (key, value) in function)
        {
            var text = SseLine.Str(value);
            if (key == "arguments") target["arguments"] = (SseLine.Str(target["arguments"]) ?? "") + text;
            else if (key == "name" && !string.IsNullOrEmpty(text)) target["name"] = text;
            else if (key != "name") target[key] = value?.DeepClone();
        }
    }

    public JsonArray Result => new(calls.Select(c =>
    {
        var call = (JsonObject)c.Value.DeepClone();
        if (string.IsNullOrEmpty(SseLine.Str(call["id"]))) call["id"] = $"call_{c.Key}";
        call["type"] = "function";
        if (call["function"] is JsonObject f && string.IsNullOrEmpty(SseLine.Str(f["arguments"]))) f["arguments"] = "{}";
        return (JsonNode)call;
    }).ToArray());
}
