using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;

// Scenario 3: a notification for the user.
//
// Not every event should wake a model. Here the host turns two subscriptions into user
// notifications with no model call at all. Nothing is waiting on these events, so the
// host uses poll delivery, which holds no connection. It also saves each cursor to disk.
// Stop this program, cause an event, start it again: the saved cursor replays what was
// missed, because the position belongs to the client and the server keeps none.
static class NotifyUser
{
    public static async Task RunAsync(McpClient client, List<EventType> eventTypes, CancellationToken cancellationToken)
    {
        var statePath = Environment.GetEnvironmentVariable("EVENTS_STATE")
            ?? Path.Combine(Path.GetTempPath(), "mcp-events-notify.json");
        var cursors = File.Exists(statePath)
            ? JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(statePath))!
            : [];
        var gate = new Lock();
        Host.Log("host", $"cursors: {statePath} ({(cursors.Count == 0 ? "none saved, starting from now" : "resuming")})");

        await Task.WhenAll(
            WatchAsync("build.completed", new JsonObject { ["status"] = "failed" }, data =>
                $"Build {Text(data, "buildId")} failed on {Text(data, "branch")}"),
            WatchAsync("incident.created", new JsonObject { ["severity"] = "P1" }, data =>
                $"P1 incident {Text(data, "incidentId")}: {Text(data, "title")}"));

        async Task WatchAsync(string name, JsonObject arguments, Func<JsonElement, string> describe)
        {
            // The client's key for a subscription is what it listens for: name and arguments.
            var key = $"{name}?{string.Join("&", arguments.Select(a => $"{a.Key}={a.Value}"))}";
            var subscription = new EventSubscription(eventTypes.Single(t => t.Name == name), arguments)
            {
                Delivery = "poll",
                Cursor = cursors.GetValueOrDefault(key),
                MaxAgeMs = 60 * 60 * 1000, // after a long absence, replay at most the last hour
                CursorAdvanced = cursor =>
                {
                    lock (gate)
                    {
                        cursors[key] = cursor;
                        File.WriteAllText(statePath, JsonSerializer.Serialize(cursors));
                    }
                },
                Gap = () => Host.Log("events", $"{name}: gap, some events were not replayed"),
                Trace = text => Host.Log("events", $"{name}: {text}"),
            };
            Host.Log("host", $"watching {key}");

            await foreach (var occurrence in client.SubscribeAsync(subscription, cancellationToken))
            {
                // A desktop host would raise a toast here. \a rings the terminal bell.
                Host.Log("NOTIFY", $"\a{describe(occurrence.Data)}  ({occurrence.Timestamp.ToLocalTime():HH:mm:ss})");
            }
        }
    }

    private static string Text(JsonElement data, string property) =>
        Host.Clean(data.TryGetProperty(property, out var value) ? value.GetString() : "?", 80);
}
