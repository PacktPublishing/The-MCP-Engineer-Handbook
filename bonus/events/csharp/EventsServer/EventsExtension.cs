using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

// The Events extension (io.modelcontextprotocol/events, Beta, SEP-3415), server side,
// for an SDK that does not ship it. Everything goes through two public hooks:
// capabilities.extensions to advertise it, and McpServerOptions.RequestHandlers to answer
// the events/* methods. Those hooks are experimental, hence the pragma.
#pragma warning disable MCPEXP002

// An event type as events/list describes it. Delivery is any subset of poll, push and
// webhook. This server offers no webhook: the spec reserves it for authenticated servers.
public sealed record EventType(
    string Name, string Description, string[] Delivery, JsonObject InputSchema, JsonObject PayloadSchema);

public static class EventsExtension
{
    public const string Id = "io.modelcontextprotocol/events";
    private const string SubscriptionIdKey = "io.modelcontextprotocol/subscriptionId";

    // The general-purpose error codes SEP-3415 adds to the core's allocated range.
    private const int NotFound = -32023, Unsupported = -32026;

    public static IMcpServerBuilder WithEvents(this IMcpServerBuilder builder, params EventType[] eventTypes)
    {
        builder.Services.AddOptions<McpServerOptions>().Configure<EventLog, IHostApplicationLifetime>(
            (options, log, lifetime) =>
            {
                // 1. Advertise the extension in the capabilities server/discover returns.
                //    An empty settings object means: events, without list_changed.
                options.Capabilities ??= new ServerCapabilities();
                options.Capabilities.Extensions ??= new Dictionary<string, object>();
                options.Capabilities.Extensions[Id] = new JsonObject();

                // 2. Answer the extension's methods. RoutingNameParameter makes the HTTP
                //    transport require an Mcp-Name header that matches params.name, which
                //    is the routing rule the Events spec sets for poll and stream.
                options.RequestHandlers ??= [];
                options.RequestHandlers.Add(new McpServerRequestHandler
                {
                    Method = "events/list",
                    Handler = (_, _) => new(List(eventTypes)),
                });
                options.RequestHandlers.Add(new McpServerRequestHandler
                {
                    Method = "events/poll",
                    RoutingNameParameter = "name",
                    Handler = (context, _) => new(Poll(eventTypes, log, context.Params)),
                });
                options.RequestHandlers.Add(new McpServerRequestHandler
                {
                    Method = "events/stream",
                    RoutingNameParameter = "name",
                    Handler = (context, requestAborted) =>
                        StreamAsync(eventTypes, log, context, requestAborted, lifetime.ApplicationStopping),
                });
            });
        return builder;
    }

    private static JsonNode List(EventType[] eventTypes) => new JsonObject
    {
        ["resultType"] = "complete",
        ["events"] = new JsonArray([.. eventTypes.Select(t => new JsonObject
        {
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["delivery"] = new JsonArray([.. t.Delivery.Select(d => JsonValue.Create(d))]),
            ["inputSchema"] = t.InputSchema.DeepClone(),
            ["payloadSchema"] = t.PayloadSchema.DeepClone(),
        })]),
    };

    // Poll: one self-contained request per subscription. The client sends the name, the
    // arguments and its cursor every time, so the server remembers nothing between polls.
    private static JsonNode Poll(EventType[] eventTypes, EventLog log, JsonNode? parameters)
    {
        var (name, arguments) = ValidateSubscription(eventTypes, parameters, "poll");
        var (position, truncated) = log.Resolve((string?)parameters?["cursor"], (long?)parameters?["maxAgeMs"]);
        var maxEvents = Math.Clamp((int?)parameters?["maxEvents"] ?? 50, 1, 100);

        var events = new JsonArray();
        var hasMore = false;
        foreach (var entry in log.ReadAfter(position))
        {
            if (Matches(entry, name, arguments))
            {
                if (events.Count == maxEvents) { hasMore = true; break; } // cursor stays before this one
                events.Add(Occurrence(entry));
            }
            position = entry.Seq;
        }

        return new JsonObject
        {
            ["resultType"] = "complete",
            ["events"] = events,
            ["cursor"] = log.Cursor(position), // advances even when nothing matched
            ["truncated"] = truncated,
            ["hasMore"] = hasMore,
            ["nextPollMs"] = 2000,
        };
    }

    // Push: one long-lived request per subscription. On Streamable HTTP the notifications
    // below travel on this request's own SSE response, which context.Server is bound to.
    private static async ValueTask<JsonNode?> StreamAsync(
        EventType[] eventTypes, EventLog log, RequestContext<JsonNode?> context,
        CancellationToken requestAborted, CancellationToken serverStopping)
    {
        var parameters = context.Params;
        var (name, arguments) = ValidateSubscription(eventTypes, parameters, "push"); // errors open no stream
        var (position, truncated) = log.Resolve((string?)parameters?["cursor"], (long?)parameters?["maxAgeMs"]);

        // The client suggests a heartbeat interval; the server's grant is authoritative.
        var heartbeat = TimeSpan.FromMilliseconds(Math.Clamp((long?)parameters?["heartbeatMs"] ?? 30_000, 1_000, 60_000));

        // Every message on the stream carries the request id, so that a client with
        // several streams can tell them apart.
        var requestId = context.JsonRpcRequest.Id.Id;
        JsonObject Meta() => new() { [SubscriptionIdKey] = requestId is long number ? number : requestId?.ToString() };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, serverStopping);
        Task SendAsync(string method, JsonObject message)
        {
            message["_meta"] = Meta();
            return context.Server.SendNotificationAsync<JsonNode>(method, message, cancellationToken: stop.Token);
        }

        try
        {
            await SendAsync("notifications/events/active", new JsonObject
            {
                ["cursor"] = log.Cursor(position),
                ["truncated"] = truncated,
                ["heartbeatMs"] = (long)heartbeat.TotalMilliseconds,
            });

            var lastSent = DateTime.UtcNow;
            while (true)
            {
                await log.WaitForAppendAsync(position, lastSent + heartbeat - DateTime.UtcNow, stop.Token);

                foreach (var entry in log.ReadAfter(position))
                {
                    position = entry.Seq;
                    if (!Matches(entry, name, arguments)) continue;

                    var occurrence = Occurrence(entry);
                    occurrence["cursor"] = log.Cursor(position); // the position after this event
                    await SendAsync("notifications/events/event", occurrence);
                    lastSent = DateTime.UtcNow;
                }

                // Nothing sent for a whole interval: a heartbeat shows the stream is alive
                // and moves the client's cursor past events that did not match.
                if (DateTime.UtcNow - lastSent >= heartbeat)
                {
                    await SendAsync("notifications/events/heartbeat", new JsonObject { ["cursor"] = log.Cursor(position) });
                    lastSent = DateTime.UtcNow;
                }
            }
        }
        catch (OperationCanceledException) when (serverStopping.IsCancellationRequested && !requestAborted.IsCancellationRequested)
        {
            // The server is closing the stream, so it can still write the final frame. When
            // the client aborts the request instead, which is how a client unsubscribes over
            // HTTP, the cancellation propagates and nothing more is sent.
            return new JsonObject { ["resultType"] = "complete", ["_meta"] = Meta() };
        }
    }

    private static (string Name, JsonObject Arguments) ValidateSubscription(
        EventType[] eventTypes, JsonNode? parameters, string mode)
    {
        var name = (string?)parameters?["name"] ?? throw Error(McpErrorCode.InvalidParams, "Missing event name");
        var type = eventTypes.FirstOrDefault(t => t.Name == name)
            ?? throw Error((McpErrorCode)NotFound, $"Unknown event '{name}'", ("kind", "event"));
        if (!type.Delivery.Contains(mode))
            throw Error((McpErrorCode)Unsupported, $"'{name}' does not offer {mode} delivery", ("feature", "deliveryMode"), ("value", mode));

        // A deliberately small check against inputSchema: known properties, string values,
        // enum membership. A real server would use a JSON Schema validator here.
        var arguments = parameters?["arguments"] as JsonObject ?? [];
        foreach (var (key, value) in arguments)
        {
            if (type.InputSchema["properties"]?[key] is not JsonObject property)
                throw Error(McpErrorCode.InvalidParams, $"'{name}' has no argument '{key}'");
            if (value is not JsonValue text || !text.TryGetValue<string>(out var s))
                throw Error(McpErrorCode.InvalidParams, $"Argument '{key}' must be a string");
            if (property["enum"] is JsonArray allowed && !allowed.Any(a => (string?)a == s))
                throw Error(McpErrorCode.InvalidParams, $"Argument '{key}' must be one of: {string.Join(", ", allowed)}");
        }
        return (name, arguments);
    }

    // In this sample every subscription argument is an equality filter on a payload field.
    private static bool Matches(LogEntry entry, string name, JsonObject arguments) =>
        entry.Name == name && arguments.All(argument => JsonNode.DeepEquals(entry.Data[argument.Key], argument.Value));

    private static JsonObject Occurrence(LogEntry entry) => new()
    {
        ["eventId"] = entry.EventId,
        ["name"] = entry.Name,
        ["timestamp"] = entry.Timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        ["data"] = entry.Data.DeepClone(),
    };

    // The SDK copies Exception.Data into the JSON-RPC error's data member.
    private static McpProtocolException Error(McpErrorCode code, string message, params (string Key, string Value)[] data)
    {
        var exception = new McpProtocolException(message, code);
        foreach (var (key, value) in data) exception.Data[key] = value;
        return exception;
    }
}
