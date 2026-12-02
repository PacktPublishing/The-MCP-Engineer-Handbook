# How a rewrite is expressed in each SDK

Read this when a finding's rewrite has to become code. Everything here was run on 2026-12-02 against C# `ModelContextProtocol` 2.4.0, Python `mcp` 2.3.0 and TypeScript `@modelcontextprotocol/server` 2.3.1. On another version, check the served result with `scripts/tool_surface.py` and do not assert an API name from memory.

| | C# | Python (`MCPServer`) | TypeScript (`McpServer`) |
|---|---|---|---|
| Tool name | `[McpServerTool(Name = "search_tickets")]`. Without `Name`, the method name is served in snake_case | `@server.tool(name="search_tickets")`. Without `name`, the function name | First argument of `registerTool` |
| Parameter name | The C# parameter name as written (`ticketId`). Properties of a record or class are served in camelCase | The Python parameter name as written (`ticket_id`) | The key in the zod object |
| Tool description | `[Description("...")]` on the method | The docstring | `description` |
| Parameter description | `[Description("...")]` on the parameter | `Annotated[str, Field(description="...")]`. A docstring `Args:` section is **not** used: it stays in the tool description | `z.string().describe("...")` |
| Fixed set of values | An `enum` type. It is served as strings with the member names as written; `[JsonStringEnumMemberName("open")]` changes the spelling | `Literal["open", "closed"]` | `z.enum(["open", "closed"])` |
| Optional parameter | A default value: `string? query = null` | A default value: `note: str \| None = None` | `.optional()` |
| Annotations | `[McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]` | `@server.tool(annotations=ToolAnnotations(readOnlyHint=True, ...))`, with `ToolAnnotations` from `mcp_types` | `annotations: { readOnlyHint: true, ... }` in the `registerTool` options |
| An error the model can read | `throw new McpException("...")`, served as `An error occurred invoking '<tool>': ...`. Or return a `CallToolResult` with `IsError = true` | `raise ToolError("...")` from `mcp.server.mcpserver.exceptions`, served as `Error executing tool <tool>: ...` | Throw an `Error`, or return `{ isError: true, content: [...] }`. Both are served with the message |
| Any other exception | Message replaced by `An error occurred invoking '<tool>'.` | Message replaced by `Error executing tool <tool>` | Message served |
| A bad argument (wrong type, value outside the set, missing) | Fails before the tool runs, with the generic message above. A call-tool filter can replace it (below) | Served with the validation detail, naming the argument and the allowed values | Served as `Input validation error: ...`, naming the argument and the allowed values |

## Things the generated schema does that the source doesn't show

- **C#:** a parameter whose type is a record or class becomes a nested object. The `[Description]` on the parameter describes the object as a whole. Each property inside needs its own `[Description]` to be described, and a nullable property without a default is listed in `required`. Flat parameters avoid both.
- **C# and Python:** an optional parameter of a nullable type is served with `null` as an allowed type (`"type": ["string", "null"]` in C#, an `anyOf` with `{"type": "null"}` in Python). That is how the SDKs express it, and it is not a finding by itself. A non-nullable parameter with a default (`int limit = 10`) is served with its plain type and the default.
- **Python:** every property gets a generated `title`, and a tool that returns a value gets an `outputSchema` that wraps it in `{"result": ...}`.
- **All three** serve `ttlMs: 0` and `cacheScope: "private"` on `tools/list` unless told otherwise, and C# and Python declare `listChanged: true`. These are the SDKs' cautious defaults.

## C#: readable errors for bad arguments

Binding failures surface as `JsonException` (wrong type, value outside an enum) or `ArgumentException` (missing required argument) before the tool method runs. A call-tool filter can answer them. It assumes the tools throw `McpException` for their own errors, so these two types can only come from binding:

```csharp
builder.Services.AddMcpServer()
    .WithTools<TicketTools>()
    .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, cancellationToken) =>
    {
        try
        {
            return await next(request, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException &&
                                   request.MatchedPrimitive is McpServerTool tool)
        {
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock
                {
                    Text = $"{tool.ProtocolTool.Name} did not run, because the arguments don't match its input schema. " +
                           $"The schema is: {tool.ProtocolTool.InputSchema.GetRawText()}",
                }],
            };
        }
    }));
```

## Not covered

How to set `ttlMs` and `cacheScope` on a list result differs by SDK and was not checked for these notes. Look it up in the documentation of the installed version before proposing code for rubric check L7.
