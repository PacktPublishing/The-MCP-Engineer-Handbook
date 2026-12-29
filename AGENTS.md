# Guide for coding agents

This repository holds the code samples for *MCP Engineering Handbook* (Packt, 2026). They target the **2026-07-28 revision** of the Model Context Protocol and the **v2 SDKs** for C#, Python and TypeScript.

Read the first section before you write any MCP code, here or in another project.

## Your MCP knowledge is probably out of date

Most MCP code on the public web was written for the 2025 revisions and the v1 SDKs, and that is likely what you learned from. The 2026-07-28 revision removed the session and the handshake, and the v2 SDKs renamed or removed the APIs you would reach for first. Code written from memory tends to compile against nothing, or to run on the legacy protocol without saying so.

Everything in this guide was checked on 2026-12-02 against the pinned versions: C# `ModelContextProtocol` 2.4.0, Python `mcp` 2.3.0, TypeScript `@modelcontextprotocol/server` and `@modelcontextprotocol/client` 2.3.1. If the project in front of you pins something else, check the installed package before trusting a line of it. The samples named in the right-hand column are working code for each row.

| If you are about to write | Write this instead | Working example |
|---|---|---|
| An `initialize` request and an `initialized` notification before the first call | Nothing. There is no handshake. Send the request, with the envelope described below | `templates/hello-server/README.md` |
| `Mcp-Session-Id`, or server state kept per connection | An explicit ID that a tool returns and later calls pass back as an argument | `chapter02/long-running-operation/` |
| TypeScript: `import ... from '@modelcontextprotocol/sdk/...'` | `@modelcontextprotocol/server` and `@modelcontextprotocol/client`, two packages | `templates/hello-server/typescript/` |
| TypeScript: `server.tool(name, schema, handler)` | `server.registerTool(name, { description, inputSchema: z.object({...}) }, handler)`. `tool` no longer exists | `templates/hello-server/typescript/src/server.ts` |
| TypeScript: `server.connect(new StdioServerTransport())` | `serveStdio(() => server)` from `@modelcontextprotocol/server/stdio`. The hand-wired form serves the legacy protocol only | `templates/hello-server/typescript/src/server.ts` |
| TypeScript: `new Client(info)` with no options | `new Client(info, { versionNegotiation: { mode: 'auto' } })`. Without it the client opens with the legacy handshake | `templates/hello-client/typescript/src/client.ts` |
| TypeScript: `setRequestHandler(ListToolsRequestSchema, ...)` | `setRequestHandler('tools/list', ...)`. Handlers are keyed by method name | `chapter05/low-level-handlers/typescript/` |
| Python: `from mcp.server.fastmcp import FastMCP` | `from mcp.server import MCPServer`. The module is gone | `templates/hello-server/python/server.py` |
| Python: `@server.list_tools()` and `@server.call_tool()` on the low-level `Server` | `Server(name, on_list_tools=..., on_call_tool=...)`. The decorators are gone | `chapter05/low-level-handlers/python/server.py` |
| Python: `ClientSession` over `stdio_client(...)`, then `session.initialize()` | `async with Client(transport) as client:` from `mcp.client`. It negotiates the version itself | `chapter03/resource-client-host/python/host.py` |
| A server request to the client for sampling or roots | Both are deprecated, so don't build on them. A server that needs a model calls a model API itself | (none) |
| `elicitation/create` sent from server to client in the middle of a tool call | An `input_required` result, which the client answers by retrying the call | `chapter06/mrtr-client/` |
| Tasks as a core protocol feature | The Tasks extension, a separate package in C# | `chapter07/tasks-polling/` |
| A tool that shows or hides other tools | A tool list that never changes as a side effect of another request. It may differ by the caller's authorization. Put discovery inside tools | `chapter05/progressive-disclosure/` |

## The protocol in brief (2026-07-28)

- **Stateless.** Every request stands alone and may reach any server instance. There is no session.
- **Every request carries an envelope** in `params._meta`: `io.modelcontextprotocol/protocolVersion` and `io.modelcontextprotocol/clientCapabilities` are required, and `io.modelcontextprotocol/clientInfo` is optional. A request without the required keys gets error `-32602`.
- **`server/discover`** replaces the handshake for a client that wants to know what a server supports. It returns `supportedVersions`, `capabilities` and, optionally, `instructions`.
- **Streamable HTTP** needs these headers on a POST: `Content-Type: application/json`, `Accept: application/json, text/event-stream`, `MCP-Protocol-Version: 2026-07-28`, `Mcp-Method: <the body's method>`, and `Mcp-Name: <tool name>` on `tools/call`. A header that is missing or disagrees with the body is error `-32020` with HTTP 400. Leave out `MCP-Protocol-Version` and a dual-era server treats the request as legacy, which shows up as a confusing "Missing session ID".
- **Results carry `resultType`**: `complete`, or `input_required` when a tool needs something from the user first (elicitation). The client gathers the answer and retries the call.
- **List results carry `ttlMs` and `cacheScope`.** A list that differs per user must be `private`.
- **Legacy clients still exist.** A connection that opens with `initialize` is served the 2025-11-25 revision. The SDK entry points in the table above serve both; the hand-wired ones serve legacy only.
- **Tool schemas are JSON Schema 2020-12.** `structuredContent` may be any JSON value, and a tool that returns it should return the same data as text too.

A raw smoke test for a stdio server, with no handshake:

```
{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
```

## Per SDK

### C# (`ModelContextProtocol` 2.4.0, .NET 10)

- The v1-style API still works: `AddMcpServer().WithStdioServerTransport().WithTools<T>()`, `[McpServerToolType]`, `[McpServerTool]`, `[Description]` on the method and on each parameter.
- A stdio server must log to stderr: `builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace)`. Anything on stdout corrupts the protocol stream.
- HTTP is `WithHttpTransport()` plus `app.MapMcp()`, from `ModelContextProtocol.AspNetCore`. See `chapter01/http-server/csharp/`.
- Clients: `await McpClient.CreateAsync(new StdioClientTransport(...))` or `new HttpClientTransport(...)`. There is no `IMcpClient` interface.
- **Only the message of an `McpException` reaches the model.** For any other exception thrown by a tool, the model gets `An error occurred invoking '<tool>'.` and nothing else. Throw `McpException` with a message that says how to succeed, or return a `CallToolResult` with `IsError = true`.
- **Argument binding failures are opaque too.** A value outside an enum, a missing required argument or a wrong type fails before the tool method runs, with the same generic message. `bonus/tool-review/csharp/HelpdeskRevised/Program.cs` has a call-tool filter that turns them into an error the model can act on.
- Annotations are properties of the attribute: `[McpServerTool(Name = "get_ticket", ReadOnly = true, OpenWorld = false)]`.
- A parameter whose type is a record or class is served as a nested object. Its properties are described only when each carries its own `[Description]`, and a nullable property without a default is listed as `required`. Prefer flat parameters.
- An enum parameter is served as a string `enum` with the member names as written (`Open`). Put `[JsonStringEnumMemberName("open")]` on a member to change its spelling on the wire.
- A tool asks for user input by throwing `InputRequiredException`. See `chapter05/csharp-filters/DocumentTools.cs`.
- Tasks live in `ModelContextProtocol.Extensions.Tasks`.
- A project that references `Microsoft.Extensions.AI` packages directly must pin 10.11.0, or restore fails with NU1605.

### Python (`mcp` 2.3.0, Python 3.12 or later, uv)

- `MCPServer(name=..., version=...)`, `@server.tool()`, then `server.run()` for stdio or `server.run(transport="streamable-http")`. The HTTP endpoint is `/mcp` by default.
- **A docstring's `Args:` section is not turned into parameter descriptions.** It stays in the tool description, and the parameters are served with a title only. Use `Annotated[str, Field(description="...")]`, as `chapter05/preview-before-execute/python/server.py` does.
- **Only the message of a `ToolError` reaches the model.** Raise `ToolError` from `mcp.server.mcpserver.exceptions` with a message that says how to succeed. For any other exception the model gets `Error executing tool <tool>` and nothing else. Argument validation errors are served with their detail.
- Annotations: `@server.tool(annotations=ToolAnnotations(readOnlyHint=True))`. `ToolAnnotations` and the other protocol types come from the `mcp_types` package.
- `Client(...)` from `mcp.client` takes a transport, `StdioServerParameters`, a URL or a server object (in-process, which is handy in tests).
- A tool asks for user input by returning an `InputRequiredResult`. See `chapter06/mrtr-client/python/demo_server.py`.

### TypeScript (`@modelcontextprotocol/server` and `/client` 2.3.1, Node 20 or later, ESM)

- Set `"type": "module"`, and `module: NodeNext` in `tsconfig.json`. Import `z` from `zod` (v4).
- A server instance serves one connection. Entry points take a factory: `serveStdio(() => server)` and `createMcpHandler(() => server)`.
- HTTP on Node needs `@modelcontextprotocol/node` for `toNodeHandler`, and it does no Host or Origin checking unless you add it. See `chapter01/http-server/typescript/`.
- `InMemoryTransport.createLinkedPair()` connects legacy-era instances only.
- An `Error` thrown by a tool handler is served to the model with its message, and so are argument validation errors. Don't put internals in exception messages.
- A tool asks for user input by returning `inputRequired({ <key>: inputRequired.elicit({...}) })`. See `chapter06/mrtr-client/typescript/src/demo-server.ts`.

## Check what you built

Build it, run it and read what it serves. A server that compiles can still serve the legacy protocol, or a tool whose parameters have no descriptions.

```
python3 bonus/tool-review/mcp-tool-review/scripts/tool_surface.py stdio -- <command that starts the server>
```

The script prints the negotiated protocol version and a row per tool: description length, parameters without a description, nesting depth and annotations. Add `--call 'tool_name={"arg": "value"}'` before `stdio` to call a tool and see the result, or the error, as a model would get it. It needs only Python 3.9. The MCP Inspector (use the version pinned in the [quickstart](README.md#getting-started)) does the same interactively; set **Protocol Era** to **Auto** in the server's settings, because it defaults to the legacy handshake.

To review a server's tools for how well a model can use them, follow `bonus/tool-review/mcp-tool-review/SKILL.md`.

## Working in this repository

- **Layout:** `chapterNN/<sample>/{csharp,python,typescript}/` with one `README.md` per sample. `templates/` has minimal servers and a client. `bonus/` has material added after the book was released.
- **Versions are pinned exactly, on purpose.** Don't bump a package as a side effect of another change. `README.md` explains each pin.
- **One language per sample is canonical**, marked in the table in `README.md`: its code is printed in the book. Keep the structure, names and comments of canonical code as they are, and if a fix has to change them, say so, because the book then differs from the repository.
- **Each sample stands alone.** No shared helper projects, and as few dependencies as the sample allows.
- **Before you say a change is done**, build the project and run the smoke test from the sample's `README.md`. Report the commands you ran and what they printed.
- Run commands: `dotnet run` (C#), `uv run python <file>.py` (Python), `npm ci && npm run build && npm start` (TypeScript).

## Using this guide in another project

Everything above "Working in this repository" applies to any project on the 2026-07-28 revision. Copy those sections into the project's own `AGENTS.md` or `CLAUDE.md`, drop the example column or point it at a clone of this repository, and update the versions and the date after checking them against what the project installs.
