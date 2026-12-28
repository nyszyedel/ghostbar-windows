using System.Text.Json.Nodes;
using Ghostbar.Backend;

namespace Ghostbar.Tests;

[Collection("serial")]
public class ThoughtTests
{
    private const string Thinking = """data: {"choices":[{"delta":{"reasoning_content":"hmm"}}]}""";
    private const string Answer = """data: {"choices":[{"delta":{"content":"42"}}]}""";
    private const string CutOff = """data: {"choices":[{"delta":{},"finish_reason":"length"}]}""";

    private record Run(string Text, string Thoughts, string Errors, string Notices, bool? IsError);

    private static async Task<Run> Go(params string[] lines)
    {
        using var server = new FakeServer(FakeServer.Lines(lines));
        string text = "", thoughts = "", errors = "", notices = "";
        bool? isError = null;
        var callbacks = new ChatCallbacks(t => text += t, e => errors += e, n => notices += n, _ => { }, e => isError = e)
        {
            Thought = t => thoughts += t,
        };
        await new ChatRunner(new ModelRouter()).RunAsync([new JsonObject { ["role"] = "user", ["content"] = "hi" }], "a", ["a"],
            null, new BackendOptions(BackendType.OpenAI, server.Url, "k"), null, callbacks, CancellationToken.None);
        return new Run(text, thoughts, errors, notices, isError);
    }

    [Fact]
    public async Task ThoughtsAndAnswerAreSeparate() =>
        Assert.Equal(new Run("42", "hmm", "", "", false), await Go(Thinking, Answer));

    [Fact]
    public async Task OnlyThoughts_AreTheAnswer() =>
        Assert.Equal(new Run("hmm", "hmm", "", "", false), await Go(Thinking));

    [Fact]
    public async Task CutOffAnswer_IsKeptWithANotice()
    {
        var run = await Go(Answer, CutOff);

        Assert.Equal("42", run.Text);
        Assert.Contains("maximum length", run.Notices);
        Assert.False(run.IsError);
    }

    [Fact]
    public async Task CutOffWhileThinking_IsAnError()
    {
        var run = await Go(Thinking, CutOff);

        Assert.Equal("", run.Text);
        Assert.Contains("still thinking", run.Errors);
        Assert.True(run.IsError);
    }
}
