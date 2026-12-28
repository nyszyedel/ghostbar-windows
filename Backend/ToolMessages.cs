using System.Text.Json.Nodes;

namespace Ghostbar.Backend;

/// <summary>
/// A chat with tool calls is kept the way OpenAI writes it. Ollama and Anthropic get their own form of it.
/// </summary>
static class ToolMessages
{
    public static JsonArray ForOllama(JsonArray messages)
    {
        var names = new Dictionary<string, string>();
        var result = new JsonArray();
        foreach (var message in messages.OfType<JsonObject>())
        {
            var copy = (JsonObject)message.DeepClone();
            if (message["tool_calls"] is JsonArray calls)
            {
                foreach (var call in calls) names[Id(call)] = Name(call);
                copy["content"] = SseLine.Str(message["content"]) ?? "";
                copy["tool_calls"] = new JsonArray(calls.Select(call => (JsonNode)new JsonObject
                {
                    ["function"] = new JsonObject { ["name"] = Name(call), ["arguments"] = Arguments(call) },
                }).ToArray());
            }
            else if (IsToolResult(message))
            {
                copy.Remove("tool_call_id");
                copy["tool_name"] = names.GetValueOrDefault(SseLine.Str(message["tool_call_id"]) ?? "", "");
            }
            result.Add(copy);
        }
        return result;
    }

    public static JsonArray ForAnthropic(JsonArray messages)
    {
        var result = new JsonArray();
        JsonArray? toolResults = null;
        foreach (var message in messages.OfType<JsonObject>())
        {
            if (IsToolResult(message))
            {
                // All results of one step belong into a single message.
                if (toolResults == null) result.Add(new JsonObject { ["role"] = "user", ["content"] = toolResults = [] });
                toolResults.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = SseLine.Str(message["tool_call_id"]),
                    ["content"] = SseLine.Str(message["content"]),
                });
                continue;
            }
            toolResults = null;
            result.Add(message["tool_calls"] is JsonArray calls ? AnthropicToolUse(message, calls) : message.DeepClone());
        }
        return result;
    }

    public static JsonArray DefinitionsForAnthropic(JsonArray tools) =>
        new(tools.Select(tool => SseLine.At(tool, "function")).Select(function => (JsonNode)new JsonObject
        {
            ["name"] = SseLine.At(function, "name")?.DeepClone(),
            ["description"] = SseLine.At(function, "description")?.DeepClone(),
            ["input_schema"] = SseLine.At(function, "parameters")?.DeepClone(),
        }).ToArray());

    private static JsonObject AnthropicToolUse(JsonObject message, JsonArray calls)
    {
        var content = new JsonArray();
        // Anthropic rejects empty texts.
        if (SseLine.Str(message["content"]) is { } text && !string.IsNullOrWhiteSpace(text))
            content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (var call in calls)
            content.Add(new JsonObject
            {
                ["type"] = "tool_use", ["id"] = Id(call), ["name"] = Name(call), ["input"] = Arguments(call),
            });
        return new JsonObject { ["role"] = "assistant", ["content"] = content };
    }

    private static bool IsToolResult(JsonObject message) => SseLine.Str(message["role"]) == "tool";

    private static string Id(JsonNode? call) => SseLine.Str(SseLine.At(call, "id")) ?? "";

    private static string Name(JsonNode? call) => SseLine.Str(SseLine.At(SseLine.At(call, "function"), "name")) ?? "";

    /// <summary>OpenAI sends the arguments as text, the others as an object.</summary>
    private static JsonNode Arguments(JsonNode? call)
    {
        var text = SseLine.Str(SseLine.At(SseLine.At(call, "function"), "arguments")) ?? "";
        return SseLine.Parse(text) as JsonObject ?? new JsonObject();
    }
}
