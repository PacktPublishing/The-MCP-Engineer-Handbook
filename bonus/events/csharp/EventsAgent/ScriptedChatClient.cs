using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

// A deterministic IChatClient, so that the sample runs without a model. It plays every
// agent in the sample by looking at the last tool result: the build agent (start_build,
// then wait_for_event, then get_build), the triage sub-agent (get_incident, then
// acknowledge_incident) and the suspended thread (start_build, and after the resume
// get_build). Swap in a real model with OPENAI_API_KEY.
sealed class ScriptedChatClient : IChatClient
{
    private int _callId;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var user = list.Last(m => m.Role == ChatRole.User).Text;
        var canWait = options?.Tools?.Any(t => t.Name == "wait_for_event") is true;

        // Tool results as JSON objects: every one so far, and the ones of this turn.
        var calls = list.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
        List<(string Call, JsonNode Json)> Results(IEnumerable<ChatMessage> from) =>
            [.. from.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
                .Select(r => (calls.Last(c => c.CallId == r.CallId).Name, Parse(Host.Text(r.Result))))];
        var results = Results(list);
        var turn = Results(list.Skip(list.FindLastIndex(m => m.Role == ChatRole.User)));
        List<JsonNode> Builds(string call) => [.. turn.Where(r => r.Call == call).Select(r => r.Json)];
        var lastCall = list[^1].Contents.OfType<FunctionResultContent>().Any() ? results[^1].Call : null;
        string Last(string property) => (string?)results.LastOrDefault(r => r.Json[property] is not null).Json?[property] ?? "";

        var message = lastCall switch
        {
            // The triage sub-agent: its user message is one incident event.
            null when Parse(user)["data"]?["incidentId"] is { } incidentId =>
                Call(("get_incident", new() { ["incidentId"] = incidentId.ToString() })),
            "get_incident" =>
                Call(("acknowledge_incident", new()
                {
                    ["incidentId"] = Last("incidentId"),
                    ["note"] = $"{Last("severity")} on checkout-api. Following the runbook: restart the worker pool, then check queue depth. (scripted model)",
                })),
            "acknowledge_incident" =>
                Say($"{Last("incidentId")} acknowledged with a triage note. (scripted model)"),

            // The resumed thread: its user message is the host's list of missed events.
            null when Parse(user)["host"] is not null => Resume(Parse(user), results),

            // Both build agents start with one start_build call per quoted branch.
            null =>
                Call([.. Regex.Matches(user, @"'([\w/.-]+)'").Select(m =>
                    ("start_build", new Dictionary<string, object?> { ["branch"] = m.Groups[1].Value }))]),
            "start_build" when canWait =>
                Call(("wait_for_event", new()
                {
                    ["name"] = "build.completed",
                    ["match"] = new Dictionary<string, string> { ["buildId"] = Last("buildId") },
                    ["timeoutSeconds"] = 60,
                })),
            "start_build" =>
                Say($"Started {string.Join(" and ", Builds("start_build").Select(b => $"{b["buildId"]} ({b["branch"]})"))}. I will report when you are back. (scripted model)"),
            "wait_for_event" =>
                Call(("get_build", new() { ["buildId"] = Last("buildId") })),
            _ => // get_build
                Say(Away(Parse(user)) + string.Join(" ", Builds("get_build").Select(b => b["buildId"] is null
                    ? "One build is unknown to the server."
                    : $"{b["buildId"]} ({b["branch"]}) {b["status"]}: {b["log"]?.ToString().TrimEnd('.') ?? "no log yet"}.")) + " (scripted model)"),
        };
        return Task.FromResult(new ChatResponse(message));
    }

    // After a resume: with a gap, read every build this thread started. Without one, the
    // events are complete, and only failed builds need their log.
    private ChatMessage Resume(JsonNode resumed, List<(string Call, JsonNode Json)> results)
    {
        var events = resumed["events"]!.AsArray().Select(e => e!["data"]!).ToList();
        var toRead = (bool)resumed["eventsMayHaveBeenSkipped"]!
            ? results.Where(r => r.Call == "start_build").Select(r => (string)r.Json["buildId"]!).ToList()
            : events.Where(e => (string?)e["status"] == "failed").Select(e => (string)e["buildId"]!).ToList();

        return toRead.Count > 0
            ? Call([.. toRead.Select(id => ("get_build", new Dictionary<string, object?> { ["buildId"] = id }))])
            : Say(Away(resumed) + "(scripted model)");
    }

    private static string Away(JsonNode resumed)
    {
        var events = resumed["events"]?.AsArray().Select(e => e!["data"]!).ToList() ?? [];
        return events.Count == 0 ? "" : $"While you were away: {string.Join(", ", events.Select(e => $"{e["buildId"]} ({e["branch"]}) {e["status"]}"))}. ";
    }

    private ChatMessage Call(params (string Name, Dictionary<string, object?> Arguments)[] calls) =>
        new(ChatRole.Assistant, [.. calls.Select(c =>
            (AIContent)new FunctionCallContent($"call_{Interlocked.Increment(ref _callId)}", c.Name, c.Arguments))]);

    private static ChatMessage Say(string text) => new(ChatRole.Assistant, text);

    // Tool results and host messages are JSON objects; anything else parses as empty.
    private static JsonNode Parse(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Scripted client is non-streaming.");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
