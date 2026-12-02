using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

// The Events extension (io.modelcontextprotocol/events, Beta, SEP-3415), client side,
// for an SDK that does not ship it. Three public hooks carry it: SendRequestAsync takes
// any method name, RegisterNotificationHandler takes any notification name, and
// JsonRpcMessageContext.RoutingName becomes the Mcp-Name header the spec asks for.
// RoutingName is an experimental SDK API, hence the pragma.
#pragma warning disable MCPEXP002

public sealed record EventType(
    string Name, string? Description, string[] Delivery, JsonElement InputSchema, JsonElement PayloadSchema);

// Cursor is the subscription's position after this event. Push delivery sends one with
// every event; poll delivery sends one per response, so it is null here.
public sealed record EventOccurrence(
    string EventId, string Name, DateTimeOffset Timestamp, JsonElement Data, string? Cursor);

// A subscription is its name and arguments. The cursor is the client's to keep: the
// server lists no subscriptions and remembers no positions. Persist it to resume later.
public sealed class EventSubscription(EventType type, JsonObject? arguments = null)
{
    public EventType Type => type;
    public JsonObject Arguments { get; } = arguments ?? [];
    public string? Cursor { get; set; }
    public long? MaxAgeMs { get; init; }                  // on resume, replay at most this far back
    public string? Delivery { get; init; }                // null lets the client choose
    public Action<string?>? CursorAdvanced { get; init; } // the place to persist the cursor
    public Action? Gap { get; init; }                     // truncated: events may have been missed
    public Action<string>? Trace { get; init; }
}

public static class McpEventsClient
{
    public const string ExtensionId = "io.modelcontextprotocol/events";
    private const string SubscriptionIdKey = "io.modelcontextprotocol/subscriptionId";

    private static readonly string[] StreamNotifications =
        ["active", "event", "heartbeat", "error", "terminated"];

    // Goes into McpClientOptions.Capabilities; the SDK then sends it with every request.
    public static ClientCapabilities Capabilities => new()
    {
        Extensions = new Dictionary<string, object> { [ExtensionId] = new JsonObject() },
    };

    // A client must not send events/* to a server that has not advertised the extension.
    public static bool SupportsEvents(this McpClient client) =>
        client.ServerCapabilities.Extensions?.ContainsKey(ExtensionId) is true;

    public static async Task<List<EventType>> ListEventsAsync(this McpClient client, CancellationToken cancellationToken = default)
    {
        var events = new List<EventType>();
        string? page = null;
        do
        {
            var parameters = page is null ? new JsonObject() : new JsonObject { ["cursor"] = page };
            var response = await client.SendRequestAsync(
                new JsonRpcRequest { Method = "events/list", Params = parameters }, cancellationToken);
            foreach (var e in response.Result!["events"]!.AsArray())
            {
                events.Add(new EventType(
                    (string)e!["name"]!, (string?)e["description"],
                    [.. e["delivery"]!.AsArray().Select(d => (string)d!)],
                    JsonSerializer.SerializeToElement(e["inputSchema"]),
                    JsonSerializer.SerializeToElement(e["payloadSchema"])));
            }
            page = (string?)response.Result["nextCursor"];
        } while (page is not null);
        return events;
    }

    // One catch-up for a client that was away: drain everything since subscription.Cursor
    // with events/poll, then return. With no cursor it bootstraps instead: no events come
    // back, only a cursor for "now" to save. Truncated means events were skipped.
    public static async Task<(List<EventOccurrence> Events, bool Truncated)> CatchUpAsync(
        this McpClient client, EventSubscription subscription, CancellationToken cancellationToken = default)
    {
        if (!subscription.Type.Delivery.Contains("poll"))
            throw new NotSupportedException($"'{subscription.Type.Name}' does not offer poll delivery.");

        var output = Channel.CreateUnbounded<EventOccurrence>();
        var (truncated, _) = await new Run(client, subscription, output.Writer).DrainAsync(cancellationToken);

        var events = new List<EventOccurrence>();
        while (output.Reader.TryRead(out var occurrence)) events.Add(occurrence);
        return (events, truncated);
    }

    // The client picks the delivery mode and runs the loop; the caller only sees events.
    // Cancel the token to end the subscription. A subscription the server rejects or
    // terminates ends the sequence with an McpProtocolException.
    public static IAsyncEnumerable<EventOccurrence> SubscribeAsync(
        this McpClient client, EventSubscription subscription, CancellationToken cancellationToken)
    {
        var delivery = subscription.Delivery
            ?? (subscription.Type.Delivery.Contains("push") ? "push" : "poll");
        if (!subscription.Type.Delivery.Contains(delivery))
            throw new NotSupportedException($"'{subscription.Type.Name}' does not offer {delivery} delivery.");

        var output = Channel.CreateUnbounded<EventOccurrence>();
        var run = new Run(client, subscription, output.Writer);
        _ = Task.Run(async () =>
        {
            try
            {
                await (delivery == "push" ? run.StreamAsync(cancellationToken) : run.PollAsync(cancellationToken));
            }
            catch (Exception ex)
            {
                output.Writer.TryComplete(ex is OperationCanceledException ? null : ex);
            }
        }, CancellationToken.None);
        return output.Reader.ReadAllAsync(cancellationToken);
    }

    private sealed class Run(McpClient client, EventSubscription subscription, ChannelWriter<EventOccurrence> output)
    {
        private readonly HashSet<string> _seen = [];

        // Poll: one self-contained request per round, at the pace the server asks for.
        public async Task PollAsync(CancellationToken cancellationToken)
        {
            subscription.Trace?.Invoke("delivery: poll");
            while (true)
            {
                var nextPollMs = 5000;
                try
                {
                    (_, nextPollMs) = await DrainAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    subscription.Trace?.Invoke($"poll failed ({ex.Message}); retrying");
                }

                // Wait as long as the server recommends, with a floor so that a bad server
                // cannot cause a tight loop.
                await Task.Delay(Math.Max(nextPollMs, 1000), cancellationToken);
            }
        }

        // Polls until the server reports no backlog. hasMore means there is more to fetch
        // right away, so those rounds do not wait.
        public async Task<(bool Truncated, int NextPollMs)> DrainAsync(CancellationToken cancellationToken)
        {
            var truncated = false;
            while (true)
            {
                var result = (await client.SendRequestAsync(Request("events/poll"), cancellationToken)).Result!;
                foreach (var occurrence in result["events"]!.AsArray()) Deliver(occurrence!);

                var skipped = (bool?)result["truncated"] ?? false;
                truncated |= skipped;
                Advance((string?)result["cursor"], skipped);

                if ((bool?)result["hasMore"] is not true)
                    return (truncated, (int?)result["nextPollMs"] ?? 5000);
            }
        }

        // Push: one long-lived events/stream request, reopened from the cursor when it dies.
        public async Task StreamAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                // The request id is the subscription id on every notification of this stream,
                // so choose it up front. The SDK keeps an id that is already set.
                var id = new RequestId($"events-{Guid.NewGuid():N}");
                var inbox = Channel.CreateUnbounded<JsonRpcNotification>();

                // Handlers are per client, not per request: route by subscription id. They
                // complete synchronously, which keeps notifications in arrival order.
                var handlers = StreamNotifications.Select(kind => client.RegisterNotificationHandler(
                    $"notifications/events/{kind}", (notification, _) =>
                    {
                        if (notification.Params?["_meta"]?[SubscriptionIdKey]?.ToString() == id.ToString())
                            inbox.Writer.TryWrite(notification);
                        return default;
                    })).ToList();

                using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var request = Request("events/stream", id);
                request.Params!["heartbeatMs"] = 10_000; // a suggestion; the server's grant decides

                // The request stays open for the life of the stream. Its completion, either
                // way, closes the inbox behind the notifications that came before it.
                _ = client.SendRequestAsync(request, connection.Token).ContinueWith(
                    sent => inbox.Writer.TryComplete(sent.Exception?.InnerException), CancellationToken.None);

                try
                {
                    var heartbeat = TimeSpan.FromSeconds(30);
                    while (true)
                    {
                        // Three silent heartbeat intervals mean the stream is dead.
                        using var silence = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
                        silence.CancelAfter(3 * heartbeat);
                        var notification = await inbox.Reader.ReadAsync(silence.Token);
                        var message = notification.Params!;

                        switch (notification.Method.Split('/')[^1])
                        {
                            case "active": // sent first, and again after a gap in mid-stream
                                heartbeat = TimeSpan.FromMilliseconds((long)message["heartbeatMs"]!);
                                Advance((string?)message["cursor"], (bool?)message["truncated"] ?? false);
                                subscription.Trace?.Invoke($"delivery: push (stream active, heartbeat {heartbeat.TotalSeconds:0}s)");
                                break;
                            case "event":
                                Deliver(message);
                                Advance((string?)message["cursor"], false);
                                break;
                            case "heartbeat": // nothing matched, but the position still moves
                                Advance((string?)message["cursor"], false);
                                break;
                            case "error": // one occurrence failed upstream; the stream goes on
                                subscription.Trace?.Invoke($"upstream error: {message["error"]?["message"]}");
                                break;
                            case "terminated": // the subscription itself is over
                                throw new McpProtocolException(
                                    $"Subscription terminated: {message["error"]?["message"]}",
                                    (McpErrorCode)(int)message["error"]!["code"]!);
                        }
                    }
                }
                catch (ChannelClosedException closed) when (closed.InnerException is not McpProtocolException)
                {
                    subscription.Trace?.Invoke("stream closed; reconnecting from the cursor");
                }
                catch (ChannelClosedException closed)
                {
                    throw closed.InnerException!; // the server refused the subscription
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    subscription.Trace?.Invoke("stream went silent; reconnecting from the cursor");
                }
                finally
                {
                    // Cancelling the request is the unsubscribe: the SDK aborts the HTTP
                    // stream, or sends notifications/cancelled on stdio.
                    connection.Cancel();
                    foreach (var handler in handlers) await handler.DisposeAsync();
                }

                // Jitter, so that a restarted server does not get every client back at once.
                await Task.Delay(Random.Shared.Next(500, 3000), cancellationToken);
            }
        }

        private JsonRpcRequest Request(string method, RequestId id = default)
        {
            var parameters = new JsonObject
            {
                ["name"] = subscription.Type.Name,
                ["arguments"] = subscription.Arguments.DeepClone(),
                ["cursor"] = subscription.Cursor, // null = start from now
            };
            if (subscription.MaxAgeMs is { } maxAge) parameters["maxAgeMs"] = maxAge;

            return new JsonRpcRequest
            {
                Id = id,
                Method = method,
                Params = parameters,
                Context = new JsonRpcMessageContext { RoutingName = subscription.Type.Name }, // Mcp-Name
            };
        }

        private void Advance(string? cursor, bool truncated)
        {
            if (truncated) subscription.Gap?.Invoke();
            if (cursor == subscription.Cursor) return;
            subscription.Cursor = cursor;
            subscription.CursorAdvanced?.Invoke(cursor);
        }

        // Delivery is at-least-once, so a replay after a reconnect can repeat an event.
        // eventId identifies it within this subscription. (The set is unbounded here; a
        // long-running client would cap it.)
        private void Deliver(JsonNode occurrence)
        {
            var eventId = (string)occurrence["eventId"]!;
            if (!_seen.Add(eventId)) return;
            output.TryWrite(new EventOccurrence(
                eventId, (string)occurrence["name"]!,
                DateTimeOffset.Parse((string)occurrence["timestamp"]!),
                JsonSerializer.SerializeToElement(occurrence["data"]),
                (string?)occurrence["cursor"]));
        }
    }
}
