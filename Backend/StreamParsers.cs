using System.Text.Json.Nodes;

namespace Ghostbar.Backend;

public interface IStreamParser
{
    string? Token(string line);

    /// <summary>What the model thinks before it answers.</summary>
    string? Thought(string line);

    /// <summary>Whether the model had to stop because the answer reached the maximum length.</summary>
    bool IsCutOff(string line);

    /// <summary>Parts of tool calls in the form of OpenAI, where the arguments may arrive in pieces.</summary>
    JsonArray? ToolCalls(string line);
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

    /// <summary>Ollama sends whole calls, with the arguments as an object and without an index.</summary>
    public JsonArray? ToolCalls(string line)
    {
        if (SseLine.At(SseLine.At(SseLine.Parse(line), "message"), "tool_calls") is not JsonArray calls) return null;
        return new JsonArray(calls.Select(call => SseLine.At(call, "function")).Select(function => (JsonNode)new JsonObject
        {
            ["function"] = new JsonObject
            {
                ["name"] = SseLine.Str(SseLine.At(function, "name")),
                ["arguments"] = SseLine.At(function, "arguments")?.ToJsonString() ?? "{}",
            },
        }).ToArray());
    }
}

public class AnthropicStreamParser : IStreamParser
{
    public string? Token(string line) => Delta(line, "text_delta", "text");

    public string? Thought(string line) => Delta(line, "thinking_delta", "thinking");

    public bool IsCutOff(string line) =>
        SseLine.Str(SseLine.At(SseLine.At(SseLine.Parse(SseLine.Payload(line)), "delta"), "stop_reason")) == "max_tokens";

    /// <summary>The first event of a call has its name, the ones after it the arguments as pieces of JSON.</summary>
    public JsonArray? ToolCalls(string line)
    {
        var j = SseLine.Parse(SseLine.Payload(line));
        var block = SseLine.At(j, "content_block");
        if (SseLine.Str(SseLine.At(block, "type")) == "tool_use")
        {
            var function = new JsonObject { ["name"] = SseLine.Str(SseLine.At(block, "name")) };
            return Part(j, new JsonObject { ["id"] = SseLine.Str(SseLine.At(block, "id")), ["function"] = function });
        }
        return Delta(line, "input_json_delta", "partial_json") is { } arguments
            ? Part(j, new JsonObject { ["function"] = new JsonObject { ["arguments"] = arguments } })
            : null;
    }

    private static JsonArray Part(JsonNode? j, JsonObject call)
    {
        call["index"] = SseLine.At(j, "index")?.DeepClone();
        return new JsonArray(call);
    }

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

    public JsonArray? ToolCalls(string line) => SseLine.At(Delta(line), "tool_calls") as JsonArray;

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

    public void Add(JsonArray? parts)
    {
        foreach (var part in (parts ?? []).OfType<JsonObject>())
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
