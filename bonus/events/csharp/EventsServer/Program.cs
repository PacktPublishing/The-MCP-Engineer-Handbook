// An MCP server that offers the Events extension on an SDK that does not ship it yet.
// The tools are ordinary; the extension is added in EventsExtension.cs.
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5200");

// Leave the console to the [pipeline] lines. The SDK logs a request that its client
// cancelled as a warning, and for events/stream that is simply how a client unsubscribes.
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("ModelContextProtocol.Server.McpServer", LogLevel.Error);

builder.Services.AddSingleton<EventLog>();
builder.Services.AddSingleton<Pipeline>();

builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithTools<PipelineTools>()
    .WithEvents(Pipeline.BuildCompleted, Pipeline.IncidentCreated);

var app = builder.Build();
app.MapMcp();

// The outside world. Incidents are not something the agent causes, so they arrive
// through a plain HTTP endpoint and never through MCP:
//   curl -X POST "http://localhost:5200/simulate/incident?severity=P1&title=Checkout+is+down"
app.MapPost("/simulate/incident", (Pipeline pipeline, string? severity, string? title) =>
    severity is null or "P1" or "P2" or "P3" or "P4"
        ? Results.Ok(pipeline.CreateIncident(severity ?? "P2", title ?? "Queue depth is climbing"))
        : Results.BadRequest("severity must be P1, P2, P3 or P4"));

app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine("[pipeline] MCP server on http://localhost:5200"));
await app.RunAsync();
