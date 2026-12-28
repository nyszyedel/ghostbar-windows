using System.Text.Json.Nodes;

namespace Ghostbar.Backend;

public interface IToolExecutor
{
    JsonArray Definitions { get; }
    Task<string> ExecuteAsync(string name, string arguments, CancellationToken ct);
}

public record ChatCallbacks(Action<string> Token, Action<string> Error, Action<string> Notice, Action<string> ModelUsed, Action<bool> End)
{
    public Action<string> Thought { get; init; } = _ => { };
}

public class ChatRunner(ModelRouter router)
{
    private const string CutOffNotice = "The answer reached the maximum length and is not complete. Write \"continue\" for the rest.";
    private const string EmptyAnswer = "The backend answered but sent no text. Check the model name.";
    private const string OnlyThoughts = "The model reached its maximum length while it was still thinking. Ask for less at once or choose another model.";

    public int MaxToolRounds { get; init; } = 15;

    public async Task RunAsync(JsonArray history, string selected, IReadOnlyList<string> order, IReadOnlyList<string>? images,
        BackendOptions o, IToolExecutor? tools, ChatCallbacks cb, CancellationToken ct)
    {
        try
        {
            var msgs = BackendClient.PrepareMessages(history, images, o);
            var toolDefs = tools?.Definitions;
            for (var round = 0; ; round++)
            {
                var result = await RequestWithFallbackAsync(msgs, selected, order, o, toolDefs, cb, ct);
                if (result.Cancelled) return;
                if (!result.Ok)
                {
                    cb.Error(result.Error);
                    cb.End(true);
                    return;
                }
                if (result.ToolCalls.Count == 0 || tools == null)
                {
                    if (result.CutOff) cb.Notice(CutOffNotice);
                    cb.End(false);
                    return;
                }
                if (result.CutOff)
                {
                    cb.Notice(CutOffNotice);
                    cb.End(true);
                    return;
                }
                if (round >= MaxToolRounds)
                {
                    cb.Notice($"Stopped after {MaxToolRounds} tool steps.");
                    cb.End(true);
                    return;
                }

                msgs.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = result.Text.Length > 0 ? result.Text : null,
                    ["tool_calls"] = result.ToolCalls.DeepClone(),
                });
                foreach (var call in result.ToolCalls.OfType<JsonObject>())
                {
                    var function = call["function"] as JsonObject;
                    var name = SseLine.Str(function?["name"]) ?? "";
                    var arguments = SseLine.Str(function?["arguments"]) ?? "{}";
                    var output = await tools.ExecuteAsync(name, arguments, ct);
                    msgs.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = SseLine.Str(call["id"]),
                        ["content"] = output,
                    });
                }
                selected = result.Model;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Nobody waits for this task, so without this the chat would show a running answer forever.
            BackendClient.Log($"chat failed: {e}");
            cb.Error($"Something went wrong: {e.Message}");
            cb.End(true);
        }
    }

    private async Task<StreamResult> RequestWithFallbackAsync(JsonArray msgs, string selected, IReadOnlyList<string> order,
        BackendOptions o, JsonArray? tools, ChatCallbacks cb, CancellationToken ct)
    {
        var candidates = router.Candidates(selected, order);
        if (candidates.Count == 0)
            return new StreamResult(false, 0, "No models available. Open Settings and press Test.", "", "", [], false);

        StreamResult? last = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var model = candidates[i];
            cb.ModelUsed(model);
            var result = await BackendClient.StreamOnceAsync(msgs, model, o, tools, cb.Token, cb.Thought, ct);
            if (tools != null && HasNoTools(result))
            {
                cb.Notice($"{model} cannot use tools, so it only knows the folder structure and the README.");
                result = await BackendClient.StreamOnceAsync(msgs, model, o, null, cb.Token, cb.Thought, ct);
            }
            if (result.Cancelled) return result;
            if (result.Ok && (result.Text.Length > 0 || result.ToolCalls.Count > 0))
            {
                router.Succeed(model);
                return result with { Model = model };
            }

            var empty = result.Ok;
            if (empty) result = result with { Ok = false, Error = result.CutOff ? OnlyThoughts : EmptyAnswer };
            if (result.Text.Length > 0) return result;

            var failure = empty
                ? new ModelFailure(FailureAction.Switch, TimeSpan.Zero, "empty answer")
                : result.Status > 0
                    ? router.Classify(result.Status, result.Body)
                    : new ModelFailure(FailureAction.Stop, TimeSpan.Zero, "connection failed");
            BackendClient.Log($"model {model} failed: {failure.Reason} action={failure.Action}");
            if (failure.Action == FailureAction.Stop) return result;

            router.Fail(model, failure);
            last = result;
            if (i + 1 < candidates.Count) cb.Notice($"{model}: {failure.Reason}, switching to {candidates[i + 1]}");
        }

        if (candidates.Count > 1) cb.Notice($"All {candidates.Count} models failed.");
        return last!;
    }

    /// <summary>Ollama rejects a request with tools if the model does not know them.</summary>
    private static bool HasNoTools(StreamResult result) =>
        result.Status == 400 && result.Body.Contains("does not support tools", StringComparison.OrdinalIgnoreCase);
}
