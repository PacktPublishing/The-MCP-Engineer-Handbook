using System.ClientModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

// Four things an agent host can do with MCP events. Start EventsServer first, then:
//   dotnet run -- sleep [branch]   an agent that sleeps until its build finishes
//   dotnet run -- fanout           a sub-agent for every incident that opens
//   dotnet run -- notify           notifications for the user, with no model at all
//   dotnet run -- suspend          an agent thread that starts builds, then is saved and exits
//   dotnet run -- resume           the same thread, catching up from its saved cursor
var serverUrl = Environment.GetEnvironmentVariable("EVENTS_SERVER") ?? "http://localhost:5200";

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };

// Declaring the extension here is the client's half of the negotiation.
await using var client = await McpClient.CreateAsync(
    new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(serverUrl), Name = "pipeline" }),
    new McpClientOptions { Capabilities = McpEventsClient.Capabilities },
    cancellationToken: shutdown.Token);

if (!client.SupportsEvents())
{
    Console.Error.WriteLine($"[host] {serverUrl} does not advertise {McpEventsClient.ExtensionId}.");
    return 1;
}

var eventTypes = await client.ListEventsAsync(shutdown.Token);
Host.Log("host", $"protocol {client.NegotiatedProtocolVersion}; events: " +
    string.Join(", ", eventTypes.Select(t => $"{t.Name} [{string.Join("/", t.Delivery)}]")));

try
{
    switch (args.FirstOrDefault())
    {
        case "sleep":
            await SleepUntilEvent.RunAsync(client, eventTypes, args.ElementAtOrDefault(1) ?? "main", shutdown.Token);
            return 0;
        case "fanout":
            await SubAgents.RunAsync(client, eventTypes, shutdown.Token);
            return 0;
        case "notify":
            await NotifyUser.RunAsync(client, eventTypes, shutdown.Token);
            return 0;
        case "suspend":
            await SuspendedThread.SuspendAsync(client, eventTypes, shutdown.Token);
            return 0;
        case "resume":
            await SuspendedThread.ResumeAsync(client, eventTypes, shutdown.Token);
            return 0;
        default:
            Console.Error.WriteLine("usage: dotnet run -- sleep [branch] | fanout | notify | suspend | resume");
            return 1;
    }
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
    return 0; // Ctrl+C: cancelling the token is also what ends every subscription
}

static class Host
{
    private static readonly Lock Gate = new();

    public static void Log(string who, string text)
    {
        lock (Gate) Console.WriteLine($"[{who}] {text}");
    }

    // Event payloads and tool results come from outside. Before they reach a terminal,
    // drop control characters, so that a crafted title cannot send escape sequences.
    public static string Clean(string? text, int max = 200)
    {
        var clean = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= max ? clean : clean[..max] + "...";
    }

    // The text of a tool result, for the trace. MCP tools hand back a CallToolResult.
    public static string Text(object? result) => result switch
    {
        JsonElement { ValueKind: JsonValueKind.Object } element when element.TryGetProperty("content", out var content) =>
            string.Concat(content.EnumerateArray().Select(c => c.TryGetProperty("text", out var t) ? t.GetString() : "")),
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString()!,
        JsonElement element => JsonSerializer.Serialize(element),
        TextContent text => text.Text,
        _ => result?.ToString() ?? "",
    };

    // A model loop that prints every tool call as it happens.
    public static IChatClient CreateLoop(string who, int maxRoundTrips) =>
        new ChatClientBuilder(CreateChatClient())
            .UseFunctionInvocation(configure: f =>
            {
                f.MaximumIterationsPerRequest = maxRoundTrips;
                f.FunctionInvoker = async (context, cancellationToken) =>
                {
                    Log(who, $"tools/call {context.Function.Name}({JsonSerializer.Serialize(context.Arguments)})");
                    var result = await context.Function.InvokeAsync(context.Arguments, cancellationToken);
                    Log(who, $"  -> {Clean(Text(result))}");
                    return result;
                };
            })
            .Build();

    // Scripted by default, so that the sample runs and smoke-tests without a model. Set
    // OPENAI_API_KEY (plus OPENAI_BASE_URL for any OpenAI-compatible endpoint, Ollama
    // included) to put a real model in the loop.
    private static IChatClient CreateChatClient()
    {
        var key = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (string.IsNullOrEmpty(key)) return new ScriptedChatClient();

        var baseUrl = Environment.GetEnvironmentVariable("OPENAI_BASE_URL");
        var options = baseUrl is null ? null : new OpenAI.OpenAIClientOptions { Endpoint = new Uri(baseUrl) };
        return new OpenAI.Chat.ChatClient(ModelName, new ApiKeyCredential(key), options).AsIChatClient();
    }

    private static string ModelName => Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-4.1-mini";

    public static string ModelLabel =>
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENAI_API_KEY"))
            ? "scripted (no model; set OPENAI_API_KEY, optionally OPENAI_BASE_URL/OPENAI_MODEL)"
            : ModelName;
}
