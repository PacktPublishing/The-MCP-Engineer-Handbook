# MCP Engineering Handbook — Companion Samples

This repository has the code samples for *MCP Engineering Handbook* by Peder Holdgaard Pedersen (Packt, 2026). The samples target the **2026-07-28 revision of the Model Context Protocol** and the v2 SDKs.

Most samples come in C#, Python and TypeScript. The book prints one of them, marked **canonical** in the table below. The other two are ports that behave the same way, so you can follow along in the language you prefer. Each sample's README says what it demonstrates, which section of the book it belongs to, how to run it, and the versions it was tested with.

## Prerequisites

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 10 | C# samples |
| [uv](https://docs.astral.sh/uv/) | current | Python samples (each project pins its own interpreter, 3.12 or later) |
| Node.js | 24 LTS (20 or later for the TypeScript samples alone) | TypeScript samples, the MCP Inspector (2.21.0 needs 24.22.1 or later on the 24 line, or 22.23.4 or later on the 22 line) and the everything server (needs 24) |
| [Ollama](https://ollama.com) | current | `chapter01/client` (`ollama pull qwen3:1.7b`) |

A few samples call a hosted model and need an API key. Their READMEs say which and how to set it.

## Getting started

1. Clone the repository and pick a sample from the table below, or start with `templates/hello-server`, a minimal server in all three languages that checks your toolchain.
2. Run it as its README describes. For a stdio server, that is usually one of these:

   ```
   cd csharp && dotnet run
   cd python && uv run python server.py
   cd typescript && npm ci && npm run build && npm start
   ```

3. To explore a server interactively, use the MCP Inspector:

   ```
   npx @modelcontextprotocol/inspector@2.21.0
   ```

   Add the server with **Add Servers** > **Add manually**, using the same command you'd run it with, then open the server's **Settings** and set **Protocol Era** to **Auto** before you connect. The Inspector defaults to the legacy 2025-11-25 handshake, so without this step you won't see the 2026-07-28 protocol the samples are written for.

   The book prints `@2.11.0`, and its figures show that version. Use 2.21.0 instead, even with your own servers: the steps above are the same, though some screens may look different from the figures. 2.11.0 is affected by several security advisories fixed in releases through 2.19.0, including:

   - [GHSA-vcc9-3xgm-p9v4](https://github.com/modelcontextprotocol/inspector/security/advisories/GHSA-vcc9-3xgm-p9v4): a malicious web page open in your browser while the Inspector runs could steal its API token and stored OAuth tokens.
   - [GHSA-q978-78c7-phqw](https://github.com/modelcontextprotocol/inspector/security/advisories/GHSA-q978-78c7-phqw): a remote MCP server could run code on your machine, on Windows and WSL.
   - [GHSA-6977-jcvm-w66h](https://github.com/modelcontextprotocol/inspector/security/advisories/GHSA-6977-jcvm-w66h): an untrusted MCP App could call tools its server had marked as not callable from the app.

   [Inspector 2.21.0](https://github.com/modelcontextprotocol/inspector/releases/tag/2.21.0) includes further fixes for untrusted MCP Apps, including [keyboard focus](https://github.com/modelcontextprotocol/inspector/security/advisories/GHSA-xxr8-v7rm-cqp9) and [download confirmation](https://github.com/modelcontextprotocol/inspector/security/advisories/GHSA-pm8r-w6jq-59hg).

## Working with a coding agent

If a coding agent writes your MCP code, point it at [`AGENTS.md`](AGENTS.md) first. Most MCP code on the public web predates the 2026-07-28 revision and the v2 SDKs, so an agent working from memory tends to produce v1-era code: the old handshake, `FastMCP`, `server.tool(...)`. `AGENTS.md` lists those traps next to the current form and a working sample for each, and its first sections can be copied into your own project. Agents that read `AGENTS.md` or `CLAUDE.md` pick it up on their own when they work in this repository.

## Layout

```
chapterNN/<sample-name>/
  README.md    what it demonstrates, the book section, how to run it, tested versions
  csharp/      .NET 10: dotnet run
  python/      uv: uv run python <script>.py
  typescript/  Node, ESM: npm ci && npm run build && npm start
templates/     walking skeletons (hello-server, hello-client) in all three languages
bonus/         material added after the book was released
AGENTS.md      what a coding agent needs to know before it writes MCP code for this revision
```

## Samples

Chapters 4, 8, 11 and 13 have no samples: they cover transports, architectures, security and the protocol's future in prose and diagrams rather than runnable code.

| Sample | Book section | Languages |
|---|---|---|
| `chapter01/stdio-server/` | §1.7 | C# (canonical), Python, TS |
| `chapter01/http-server/` | §1.7–1.8 | C# (canonical), Python, TS |
| `chapter01/client/` | §1.8 | C# only (by design; Ollama-wired, LLM API alternatives included) |
| `chapter02/long-running-operation/` | §2.6.4 | C# (canonical), Python, TS |
| `chapter03/demo-resource-server/` | shared by the chapter 3 samples | C# (canonical), Python, TS |
| `chapter03/resource-client-host/` | §3.3.1 | C# (canonical), Python, TS |
| `chapter03/model-resource-client/` | §3.3.3 | C# (canonical), Python, TS |
| `chapter03/resource-link-client/` | §3.3.4 | C# (canonical), Python, TS |
| `chapter05/progressive-disclosure/` | §5.1.2 | TS (canonical), C#, Python |
| `chapter05/preview-before-execute/` | §5.1.4 | C# (canonical), Python, TS |
| `chapter05/completions/` | §5.3.3 | Python (canonical), TS, C# |
| `chapter05/low-level-handlers/` | §5.4.1, §5.4.3 | TS and Python (canonical), C# |
| `chapter05/csharp-filters/` | §5.4.2 | C# only (by design) |
| `chapter05/mcpb-bundle/` | §5.5.1–5.5.2 | Node (bundle fixture) |
| `chapter06/schema-mapping/` | §6.2.2–6.2.3 | TS (canonical), C#, Python |
| `chapter06/mrtr-client/` | §6.2.5 | TS (canonical), C#, Python |
| `chapter06/task-injection/` | §6.2.11 | C# (canonical), Python, TS |
| `chapter07/tasks-polling/` | §7.3 | C# (client-side task methods) |
| `chapter07/health-dashboard/` | §7.4 | TS only (MCP Apps; ext-apps 2.0.3) |
| `chapter09/token-validation/` | §9.2.2, §9.2.4, §9.2.7 | C# (canonical) |
| `chapter09/stepup-client/` | §9.7.4 | C# (the union rule, plus the naive anti-pattern) |
| `chapter10/eval-harness/` | §10.1 | C# (canonical), plus a minimal TS version |
| `chapter10/otel-wiring/` | §10.2 | C# only (by design) |
| `chapter10/mcp-proxy/` | §10.4.3, §10.5 | C# (canonical) |
| `chapter12/agent-as-mcp/` | §12.3 | Python only (Microsoft Agent Framework's `as_mcp_server()`) |
| `chapter12/channel-pattern/` | §12.4 (and the §12.2 harness miniature) | C# (canonical: server, chat surface and harness) |
| `templates/hello-server/`, `templates/hello-client/` | — | toolchain skeletons, not referenced by the book |

## Bonus content

These are not in the book. They cover parts of MCP that changed after it was released on October 30, 2026, and ways of working that the book's samples don't show.

| Sample | What it covers | Languages |
|---|---|---|
| `bonus/events/` | The Events extension (Beta since 2026-11-20): an agent that sleeps until an event, a sub-agent per event, user notifications, a suspended thread that catches up from its cursor, and how to add an extension to an SDK that does not ship it yet | C# |
| `bonus/tool-review/` | An agent skill that reviews a server's tools the way a model meets them, using the criteria from Chapters 2, 5 and 10. Comes with a deliberately flawed server to try it on and the same server after the review | Skill (any agent), C# fixture |

## SDK versions

Versions are pinned exactly. Every project was rebuilt and smoke-tested on these pins on 2026-10-21, and the C# projects again after the move to 2.4.0 on 2026-12-02.

| Language | Package | Version |
|---|---|---|
| C# | `ModelContextProtocol` (plus `.AspNetCore` where used, and `.Extensions.Tasks` for the Tasks extension) | 2.4.0 |
| Python | `mcp` | 2.3.0 |
| TypeScript | `@modelcontextprotocol/server`, `@modelcontextprotocol/client` (and `core` where pinned) | 2.3.1 |

Exceptions and extras:
- C# projects that reference Microsoft.Extensions.AI packages directly pin 10.11.0, the version `ModelContextProtocol` 2.4.0 depends on (an older direct pin fails restore with NU1605).
- `chapter01/http-server` (TypeScript) is the exception to the 2.3.1 pin: it uses `@modelcontextprotocol/server` 2.5.0, with `@modelcontextprotocol/node` 2.1.2 for the Node HTTP adapter. The reason is under [Why these versions](#why-these-versions).
- `chapter07/health-dashboard` pins `@modelcontextprotocol/ext-apps` 2.0.3.
- `chapter12/agent-as-mcp` pins Microsoft Agent Framework to a git commit, because the latest release on PyPI still requires the v1 `mcp` package. Its README has the details.

Use the v2 TypeScript packages above, not the v1 monolith (`@modelcontextprotocol/sdk`).

### Why these versions

All three SDKs moved past their GA releases to clear security advisories. Samples get copied into real projects, so every sample is on a fixed release, even where it doesn't use the affected feature.

- **C#:** the book names 2.3.0, the release it was tested on. The samples now pin 2.4.0, the latest release, and the C# code printed in the book is unchanged on it.
  - `ModelContextProtocol.AspNetCore` 2.0.0–2.3.0 is affected by [GHSA-x863-g495-4cjc](https://github.com/modelcontextprotocol/csharp-sdk/security/advisories/GHSA-x863-g495-4cjc), fixed in 2.3.1: a stateful Streamable HTTP (or legacy SSE) session is bound to the user who opened it, but an authenticated user with no `NameIdentifier`, `sub` or UPN claim was treated like an anonymous one, so another such user holding the session ID could use the session. The advisory is published on the SDK repository; at the time of writing it isn't in the GitHub Advisory Database, so Dependabot doesn't flag it.
- **Python `mcp`:** 2.0.0–2.1.x are affected by [GHSA-84m7-p3x7-pcfv](https://github.com/advisories/GHSA-84m7-p3x7-pcfv) (unbounded session accumulation in the Streamable HTTP transport), fixed in 2.2.0. Four advisories published in November 2026 affect the same releases and are also fixed in 2.2.0:
  - [GHSA-qx49-fqc8-xw99](https://github.com/advisories/GHSA-qx49-fqc8-xw99): the OAuth client could send credentials to an authorization server the MCP server chose.
  - [GHSA-w4fh-qvv9-3v23](https://github.com/advisories/GHSA-w4fh-qvv9-3v23): server bearer authentication accepted tokens issued for a different resource server.
  - [GHSA-5h93-6whr-6q8j](https://github.com/advisories/GHSA-5h93-6whr-6q8j): the HTTP client transports followed cross-origin redirects with custom headers and bodies.
  - [GHSA-rwrf-2pqf-9j8j](https://github.com/advisories/GHSA-rwrf-2pqf-9j8j): the client fetched server-chosen `$ref` URLs while validating tool results against output schemas.
- **TypeScript:** fixed in 2.3.0.
  - `@modelcontextprotocol/server` 2.0.0–2.2.x has three advisories:
    - [GHSA-jm63-cq47-j5jp](https://github.com/advisories/GHSA-jm63-cq47-j5jp): a shared transport or server instance could deliver one HTTP client's messages to another.
    - [GHSA-46jr-4wx8-v453](https://github.com/advisories/GHSA-46jr-4wx8-v453): one request could exhaust server memory during validation.
    - [GHSA-rvq5-wwqv-78pq](https://github.com/advisories/GHSA-rvq5-wwqv-78pq): bearer authentication accepted tokens issued for another service.
  - `@modelcontextprotocol/client` 2.0.0–2.2.x is affected by [GHSA-6prh-2h8m-c8cw](https://github.com/advisories/GHSA-6prh-2h8m-c8cw): it followed cross-origin redirects.
  - `@modelcontextprotocol/client` 2.0.0–2.1.x is also affected by [GHSA-6qxp-vccf-f47h](https://github.com/advisories/GHSA-6qxp-vccf-f47h): the OAuth client could send credentials to an authorization server the MCP server names.
- **Transitive dependencies:** the lockfiles were refreshed on 2026-12-02 to pick up patched releases.
  - Every Python lockfile has `opentelemetry-api` 1.45.3 ([GHSA-xcq7-p3pf-p88h](https://github.com/advisories/GHSA-xcq7-p3pf-p88h), [GHSA-mf5v-w3w3-f6cg](https://github.com/advisories/GHSA-mf5v-w3w3-f6cg)).
  - The TypeScript lockfiles have `zod` 4.6.7 ([GHSA-mrhx-c7xc-m3w5](https://github.com/advisories/GHSA-mrhx-c7xc-m3w5)) and `cross-spawn` 7.1.2 ([GHSA-ghv9-86vm-4v8m](https://github.com/advisories/GHSA-ghv9-86vm-4v8m), Windows only).
  - `chapter01/http-server` (TypeScript) has `hono` 4.13.18 and, since 2026-12-17, `@hono/node-server` 2.1.13. Releases of `@hono/node-server` from 1.19.10 up to 2.1.3 are affected by [GHSA-rmxm-3fg6-px4f](https://github.com/advisories/GHSA-rmxm-3fg6-px4f), which is in `serveStatic`; the sample doesn't use it. The 2.x line needs `@modelcontextprotocol/node` 2.1.2, which requires `@modelcontextprotocol/server` 2.4.0 or later, so this sample is ahead of the other TypeScript samples.

Since 2.3.0, a TypeScript `McpServer` serves one connection at a time, so a server object shared across HTTP requests or sessions now fails instead of serving them. The samples create a server per connection by passing a factory to `serveStdio` or `createMcpHandler`; do the same in code you copy from them.

Two C# differences from 2.0.0 show up in the samples. Tools, prompts and resources now list in registration order (some samples still carry a `tools/list` ordering filter from when they came back in hash order; it's now redundant but harmless). And a modern `server/discover` result no longer advertises the deprecated `logging` capability; a legacy `initialize` result still does.

The move from 2.3.0 to 2.4.0 changes nothing the samples rely on. If you copy C# OAuth client code, note that 2.4.0 no longer falls back to the 2025-03-26 default authorization endpoints when a server publishes neither protected resource metadata nor authorization server metadata. Discovery fails instead, unless the host sets the `ModelContextProtocol.Authentication.AllowLegacyOAuthMetadataFallback` `AppContext` switch.

## SDK behavior notes

Checked against the pins above on 2026-10-21; the C# notes again on 2.4.0 on 2026-12-02.

- **Request metadata.** All three SDKs serve handshake-less 2026-07-28 requests, over stdio and HTTP. Each request needs `io.modelcontextprotocol/protocolVersion` and `io.modelcontextprotocol/clientCapabilities` in its `_meta`, or it fails with -32602. `io.modelcontextprotocol/clientInfo` is recommended but optional, as the specification says. `tools/list` responses carry `ttlMs` and `cacheScope` in all three.
- **Version negotiation defaults differ.**
  - The Python client probes for the modern protocol by default.
  - The C# client negotiates it with no option needed.
  - The TypeScript client defaults to the legacy handshake, so pass `versionNegotiation: { mode: 'auto' }`.
- **TypeScript stdio servers must use `serveStdio(factory)`.** If you wire up `server.connect(new StdioServerTransport())` by hand, the server doesn't answer `server/discover` (-32601), so negotiating clients fall back to the legacy 2025-11-25 protocol.
- **Python serves both eras on one stdio connection, decided by the first message.** A connection that starts with `server/discover` or a 2026-07-28 request is modern. A connection that starts with `initialize` negotiates 2025-11-25 and then rejects modern requests with -32600.
- **The C# Tasks extension is a separate package:** `ModelContextProtocol.Extensions.Tasks` (`.WithTasks(store)`, `CallToolAsTaskAsync`, `CallToolWithPollingAsync`). See `chapter07/tasks-polling/`.

## License

MIT; see [LICENSE](LICENSE).
