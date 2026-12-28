using System.Text.Json.Nodes;
using Ghostbar.Backend;
using Ghostbar.Tools;

namespace Ghostbar.Tests;

[Collection("serial")]
public class ToolBackendTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ghostbar-backends").FullName;

    public ToolBackendTests()
    {
        File.WriteAllText(Path.Combine(root, "a.txt"), "first content");
        File.WriteAllText(Path.Combine(root, "b.txt"), "second content");
    }

    public void Dispose() => Directory.Delete(root, true);

    private async Task<(string Text, bool? IsError, string Notices)> Run(BackendType type, FakeServer server)
    {
        string text = "", notices = "";
        bool? isError = null;
        await new ChatRunner(new ModelRouter()).RunAsync(
            [new JsonObject { ["role"] = "user", ["content"] = "compare a.txt and b.txt" }], "m", ["m"], null,
            new BackendOptions(type, server.Url, "k"), new ProjectTools(root, (_, _) => Task.FromResult(true)),
            new ChatCallbacks(t => text += t, e => text += e, n => notices += n, _ => { }, e => isError = e), CancellationToken.None);
        return (text, isError, notices);
    }

    [Fact]
    public async Task Ollama_RunsTools()
    {
        const string calls = """{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"read_file","arguments":{"path":"a.txt"}}},{"function":{"name":"read_file","arguments":{"path":"b.txt"}}}]},"done":false}""";
        using var server = new FakeServer(FakeServer.Sequence(
            FakeServer.Lines(calls, """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop"}"""),
            FakeServer.Lines("""{"message":{"role":"assistant","content":"They differ."},"done":true,"done_reason":"stop"}""")));

        Assert.Equal(("They differ.", false, ""), await Run(BackendType.Ollama, server));

        var bodies = server.Bodies.ToArray();
        Assert.Equal("list_dir", (string?)bodies[0]!["tools"]![0]!["function"]!["name"]);
        var messages = bodies[1]!["messages"]!.AsArray();
        var assistant = messages[^3]!;
        Assert.Equal("", (string?)assistant["content"]);
        Assert.Equal("b.txt", (string?)assistant["tool_calls"]![1]!["function"]!["arguments"]!["path"]);
        Assert.Equal("read_file", (string?)messages[^1]!["tool_name"]);
        Assert.Contains("first content", (string?)messages[^2]!["content"]);
        Assert.Contains("second content", (string?)messages[^1]!["content"]);
    }

    [Fact]
    public async Task Ollama_AnswersWithoutTools_IfTheModelHasNone()
    {
        using var server = new FakeServer(FakeServer.Sequence(
            FakeServer.Status(400, """{"error":"registry.ollama.ai/library/gemma:2b does not support tools"}"""),
            FakeServer.Lines("""{"message":{"role":"assistant","content":"Hi"},"done":true}""")));

        var (text, isError, notices) = await Run(BackendType.Ollama, server);

        Assert.Equal("Hi", text);
        Assert.False(isError);
        Assert.StartsWith("m cannot use tools", notices);
        Assert.Null(server.LastBody!["tools"]);
    }

    [Fact]
    public async Task Anthropic_RunsTools()
    {
        static string Start(int index, string block) =>
            $$"""data: {"type":"content_block_start","index":{{index}},"content_block":{{block}}}""";
        static string Json(int index, string part) =>
            "data: " + new JsonObject
            {
                ["type"] = "content_block_delta", ["index"] = index,
                ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = part },
            }.ToJsonString();
        using var server = new FakeServer(FakeServer.Sequence(
            FakeServer.Lines(
                Start(0, """{"type":"text","text":""}"""),
                """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Let me look."}}""",
                Start(1, """{"type":"tool_use","id":"toolu_1","name":"read_file","input":{}}"""),
                Json(1, ""), Json(1, "{\"path\":"), Json(1, "\"a.txt\"}"),
                Start(2, """{"type":"tool_use","id":"toolu_2","name":"list_dir","input":{}}"""),
                Json(2, ""),
                """data: {"type":"message_delta","delta":{"stop_reason":"tool_use"}}"""),
            FakeServer.Lines("""data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" Done."}}""")));

        Assert.Equal(("Let me look. Done.", false, ""), await Run(BackendType.Anthropic, server));

        var bodies = server.Bodies.ToArray();
        var tool = bodies[0]!["tools"]![1]!;
        Assert.Equal("read_file", (string?)tool["name"]);
        Assert.Equal("path", (string?)tool["input_schema"]!["required"]![0]);

        var messages = bodies[1]!["messages"]!.AsArray();
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => (string?)m!["role"]));
        var assistant = messages[1]!["content"]!.AsArray();
        Assert.Equal(["text", "tool_use", "tool_use"], assistant.Select(part => (string?)part!["type"]));
        Assert.Equal("a.txt", (string?)assistant[1]!["input"]!["path"]);
        Assert.Empty(assistant[2]!["input"]!.AsObject());
        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(["toolu_1", "toolu_2"], results.Select(part => (string?)part!["tool_use_id"]));
        Assert.Contains("first content", (string?)results[0]!["content"]);
    }
}
