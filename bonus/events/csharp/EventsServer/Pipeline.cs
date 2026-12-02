using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;

// The upstream system: a pretend delivery pipeline with builds and incidents. Tools are
// how an agent acts on it and reads authoritative state. Events are how the agent finds
// out that something happened without asking.
public sealed class Pipeline(EventLog log)
{
    private readonly ConcurrentDictionary<string, Build> _builds = new();
    private readonly ConcurrentDictionary<string, Incident> _incidents = new();
    private readonly TimeSpan _buildTime = TimeSpan.FromSeconds(
        double.TryParse(Environment.GetEnvironmentVariable("BUILD_SECONDS"), out var seconds) ? seconds : 8);
    private int _buildNumber, _incidentNumber;

    // Payloads stay minimal: enough to triage, and the tools return the rest.
    public static readonly EventType BuildCompleted = new(
        "build.completed",
        "Fires when a build finishes, successfully or not",
        ["push", "poll"],
        InputSchema: Schema(("buildId", "Only this build", null), ("status", "Only builds that ended this way", ["succeeded", "failed"])),
        PayloadSchema: Schema(("buildId", null, null), ("branch", null, null), ("status", null, ["succeeded", "failed"])));

    public static readonly EventType IncidentCreated = new(
        "incident.created",
        "Fires when a new incident is opened",
        ["push", "poll"],
        InputSchema: Schema(("severity", "Only incidents of this severity", ["P1", "P2", "P3", "P4"])),
        PayloadSchema: Schema(("incidentId", null, null), ("severity", null, ["P1", "P2", "P3", "P4"]), ("title", null, null)));

    public Build StartBuild(string branch)
    {
        var build = new Build($"build-{Interlocked.Increment(ref _buildNumber)}", branch);
        _builds[build.BuildId] = build;
        _ = FinishAsync(build);
        return build;
    }

    private async Task FinishAsync(Build build)
    {
        await Task.Delay(_buildTime);

        // Deterministic for demos: a branch with "broken" in its name fails.
        var failed = build.Branch.Contains("broken", StringComparison.OrdinalIgnoreCase);
        build.Status = failed ? "failed" : "succeeded";
        build.Log = failed
            ? "42 tests run, 1 failed: OrderServiceTests.Refund_Twice_Is_Rejected (expected 409, got 200)"
            : "42 tests run, 0 failed. Artifact published.";

        // eventId identifies the upstream event, so that clients can deduplicate on it. A
        // real upstream id (a Stripe evt_*, a GitHub delivery GUID) is unique already. This
        // pretend one restarts its numbering with the process, hence the epoch prefix.
        log.Append(BuildCompleted.Name, $"{log.Epoch}/{build.BuildId}.completed", new JsonObject
        {
            ["buildId"] = build.BuildId,
            ["branch"] = build.Branch,
            ["status"] = build.Status,
        });
        Console.WriteLine($"[pipeline] {build.BuildId} ({build.Branch}) {build.Status}");
    }

    public Incident CreateIncident(string severity, string title)
    {
        var incident = new Incident($"INC-{Interlocked.Increment(ref _incidentNumber)}", severity, title)
        {
            Description = $"Raised by monitoring at {DateTime.UtcNow:HH:mm:ss} UTC. Service: checkout-api. Runbook: restart the worker pool, then check the queue depth.",
        };
        _incidents[incident.IncidentId] = incident;

        log.Append(IncidentCreated.Name, $"{log.Epoch}/{incident.IncidentId}", new JsonObject
        {
            ["incidentId"] = incident.IncidentId,
            ["severity"] = incident.Severity,
            ["title"] = incident.Title,
        });
        Console.WriteLine($"[pipeline] {incident.IncidentId} {severity} opened: {title}");
        return incident;
    }

    public Build? FindBuild(string buildId) => _builds.GetValueOrDefault(buildId);
    public Incident? FindIncident(string incidentId) => _incidents.GetValueOrDefault(incidentId);

    private static JsonObject Schema(params (string Name, string? Description, string[]? Enum)[] properties)
    {
        var schema = new JsonObject();
        foreach (var (name, description, values) in properties)
        {
            var property = new JsonObject { ["type"] = "string" };
            if (description is not null) property["description"] = description;
            if (values is not null) property["enum"] = new JsonArray([.. values.Select(v => JsonValue.Create(v))]);
            schema[name] = property;
        }
        return new JsonObject { ["type"] = "object", ["properties"] = schema };
    }
}

public sealed record Build(string BuildId, string Branch)
{
    public string Status { get; set; } = "running";
    public string? Log { get; set; }
}

public sealed record Incident(string IncidentId, string Severity, string Title)
{
    public required string Description { get; init; }
    public bool Acknowledged { get; set; }
    public string? Note { get; set; }
}

[McpServerToolType]
public sealed class PipelineTools(Pipeline pipeline)
{
    [McpServerTool(Name = "start_build"), Description("Starts a build of a branch. Returns at once with the build id; the build finishes later and fires build.completed.")]
    public Build StartBuild([Description("Branch to build")] string branch) => pipeline.StartBuild(branch);

    [McpServerTool(Name = "get_build"), Description("Returns the current state of a build, including its log once it has finished.")]
    public object GetBuild(string buildId) =>
        pipeline.FindBuild(buildId) is { } build ? build : $"No build '{buildId}'.";

    [McpServerTool(Name = "get_incident"), Description("Returns the full incident record, including its description.")]
    public object GetIncident(string incidentId) =>
        pipeline.FindIncident(incidentId) is { } incident ? incident : $"No incident '{incidentId}'.";

    [McpServerTool(Name = "acknowledge_incident"), Description("Acknowledges an incident and records a triage note on it.")]
    public object AcknowledgeIncident(string incidentId, [Description("One or two sentences of triage")] string note)
    {
        if (pipeline.FindIncident(incidentId) is not { } incident) return $"No incident '{incidentId}'.";
        (incident.Acknowledged, incident.Note) = (true, note);
        Console.WriteLine($"[pipeline] {incidentId} acknowledged: {note}");
        return incident;
    }
}
