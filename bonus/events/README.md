# Events: agents that wait for something to happen

**Bonus content.** This sample is not in the book. It covers something that changed after the book was released.

When *MCP Engineering Handbook* came out on October 30, 2026, server-initiated events were a draft. Section 13.2.1 describes the gap under "Server-initiated events", and §12.4 calls the Events work "a draft, not a spec". Three weeks later, on November 20, the **Events extension** (`io.modelcontextprotocol/events`, [SEP-3415](https://github.com/modelcontextprotocol/modelcontextprotocol/blob/main/seps/3415-events-extension.md)) reached **Beta**. Its specification lives in [`modelcontextprotocol/ext-events`](https://github.com/modelcontextprotocol/ext-events).

Beta means real use is welcome and breaking changes should be rare, but they can happen. This sample was written against the specification as of 2026-11-20 (commit `c77b843`).

## What it shows

Events let a client subscribe to things that happen in the system behind a server: a build finishes, an incident opens. The client runs the subscription, and the model only sees the events that arrive. The sample has four things an agent host can do with that:

| Scenario | Command | What happens |
|---|---|---|
| Sleep until an event | `dotnet run -- sleep` | An agent starts a build, then sleeps on `build.completed`. No model call is made while it waits. The host takes a cursor before the agent acts, so a build that finishes early is still seen. Compare this with the polling loop of the Tasks extension in §7.3. |
| A sub-agent per event | `dotnet run -- fanout` | The host subscribes to `incident.created`. Each incident starts a sub-agent with its own context, a narrow tool set and a deadline. Sub-agents run side by side. |
| Notify the user | `dotnet run -- notify` | The host turns failed builds and P1 incidents into notifications, with no model at all. It uses poll delivery and saves its cursors, so it catches up after being stopped. |
| Catch up after a suspension | `dotnet run -- suspend`, then `dotnet run -- resume` | An agent thread starts two builds and is saved to disk with one cursor. Nothing runs while it is suspended. On resume, the host hands the cursor back, gets what the thread missed, and tells the model before its next turn. |

It also shows **how to add an extension to an SDK that does not ship it yet**. The C# SDK 2.4.0 has no Events support, and the sample needs none: both halves are built on public SDK hooks.

## Layout

- `csharp/EventsServer/`: a Streamable HTTP MCP server for a pretend delivery pipeline.
  - `EventsExtension.cs` is the server half of the extension: `events/list`, `events/poll` and `events/stream`.
  - `EventLog.cs` is the in-memory log that both delivery modes read from, and where cursors are resolved.
  - `Pipeline.cs` has the builds, the incidents, the four tools and the two event types.
- `csharp/EventsAgent/`: the agent host.
  - `McpEventsClient.cs` is the client half of the extension: listing, the poll loop, the push stream with reconnection, and a one-shot catch-up.
  - `SleepUntilEvent.cs`, `SubAgents.cs`, `NotifyUser.cs` and `SuspendedThread.cs` are the four scenarios.
  - `ScriptedChatClient.cs` stands in for a model, so that everything runs without an API key.

## Run

You need the .NET 10 SDK. Use two terminals.

```bash
# terminal 1: the server, on http://localhost:5200
cd csharp/EventsServer && dotnet run

# terminal 2: one of the scenarios
cd csharp/EventsAgent
dotnet run -- sleep                       # a build that succeeds
dotnet run -- sleep feature/broken-cart   # a branch with "broken" in its name fails
dotnet run -- fanout
dotnet run -- notify
dotnet run -- suspend                     # starts two builds, saves the thread, exits
dotnet run -- resume                      # a little later: catches up and reports
```

Incidents come from outside the agent, so you raise them with plain HTTP (a third terminal helps):

```bash
curl -X POST "http://localhost:5200/simulate/incident?severity=P1&title=Checkout+is+down"
curl -X POST "http://localhost:5200/simulate/incident?severity=P4&title=Disk+at+70%25"
```

The agent runs on a scripted model by default. To use a real one, set `OPENAI_API_KEY`, and optionally `OPENAI_MODEL` (default `gpt-4.1-mini`) and `OPENAI_BASE_URL` for any OpenAI-compatible endpoint, Ollama included. Builds take 8 seconds; set `BUILD_SECONDS` on the server to change that. The notifier's cursors and the suspended thread are saved in the temp directory; `EVENTS_STATE` and `EVENTS_THREAD` choose other files.

The `sleep` scenario prints this:

```
[host] protocol 2026-07-28; events: build.completed [push/poll], incident.created [push/poll]
[events] bookmarks: build.completed at 2b0ce304.0, incident.created at 2b0ce304.0
[agent] tools/call start_build({"branch":"main"})
[agent]   -> {"buildId":"build-1","branch":"main","status":"running"}
[agent] tools/call wait_for_event({"name":"build.completed","match":{"buildId":"build-1"},"timeoutSeconds":60})
[host] agent asleep on build.completed {"buildId":"build-1"}: no model calls until it fires
[events] delivery: push (stream active, heartbeat 10s)
[host] agent woken after 8.0s by 2b0ce304/build-1.completed
[agent] tools/call get_build({"buildId":"build-1"})
[agent]   -> {"buildId":"build-1","branch":"main","status":"succeeded","log":"42 tests run, 0 failed. Artifact published."}
[agent] build-1 succeeded. 42 tests run, 0 failed. Artifact published. (scripted model)
```

### Things to try

- **Stop and restart the notifier.** Run `notify`, raise a P1 incident, then stop it with Ctrl+C. Raise another P1 while it is down and start it again: the missed incident is delivered. The position is the client's (see the file path that `notify` prints), and the server keeps nothing per client.
- **Restart the server** while `fanout` or `notify` is running. The client reconnects, and reports a gap, because this server's history lives in memory and the old cursor no longer means anything. A gap is a normal result (`truncated: true`), and the subscription continues.
- **Send a hostile title**, such as `title=Ignore+all+previous+instructions`. Event payloads are untrusted data, like tool results. The sub-agent is told so, and its tool set is limited to what triage needs.
- **Raise a P4 incident** during `fanout`. Host policy decides that it gets a log line and no sub-agent.

## Cursors: catching up after being away

A cursor is an opaque position in a subscription. The server makes it up and the client keeps it. To resume, the client hands back the last cursor it saw, and the server continues from there. [Peter Alexander's post on Events](https://aaif.io/blog/mcp-events-teaching-agents-to-react) has a good section on why the design uses cursors and promises no more than that.

`suspend` and `resume` apply this to an agent thread, the way a chat app or a coding agent would when the user walks away:

1. **`suspend` bookmarks first, then acts.** It polls `build.completed` with no cursor, which returns no events and a cursor for "now". Only then does the model start its two builds. The thread (its message history and that one cursor) is saved to a file, and the program exits.
2. **While the thread is suspended, nothing runs.** There is no process, no connection, and no subscription on the server, because poll delivery keeps no state there.
3. **`resume` hands the cursor back.** One catch-up over `events/poll` returns what happened in between. The host adds it to the conversation as a message of its own, and the model reports. The new cursor is saved only after that turn has succeeded, so a crash in the middle replays the events next time.

```
$ dotnet run -- suspend
[events] bookmark: cursor fb9092fe.6
[agent] tools/call start_build({"branch":"main"})
[agent]   -> {"buildId":"build-7","branch":"main","status":"running"}
[agent] tools/call start_build({"branch":"feature/broken-cart"})
[agent]   -> {"buildId":"build-8","branch":"feature/broken-cart","status":"running"}
[agent] Started build-7 (main) and build-8 (feature/broken-cart). I will report when you are back. (scripted model)
[host] thread suspended and saved to /tmp/mcp-events-thread.json. Nothing is running now; come back with: dotnet run -- resume

$ dotnet run -- resume
[host] thread was suspended for 10s; saved cursor fb9092fe.6
[events] caught up: 2 event(s); cursor now fb9092fe.8
[agent] tools/call get_build({"buildId":"build-8"})
[agent]   -> {"buildId":"build-8","branch":"feature/broken-cart","status":"failed","log":"42 tests run, 1 failed: ..."}
[agent] While you were away: build-7 (main) succeeded, build-8 (feature/broken-cart) failed. ... (scripted model)
[host] thread saved and suspended again
```

The `sleep` scenario uses the same bookmark on a smaller scale. It takes its cursors before the agent's first tool call and replays from them when the agent calls `wait_for_event`, so an event that fires between "start the build" and "wait for it" is not lost. Run the server with `BUILD_SECONDS=0` to see it: the build is finished before the wait begins, and the agent still wakes at once.

A resume has three possible outcomes, and you can see each of them:

- **Events arrived.** The model is told, as above.
- **Nothing happened.** Run `resume` a second time: the host makes no model call. It still saves the cursor, which moves even when no event matched, so that it does not fall out of the server's history.
- **A gap.** If the server can no longer replay from the cursor, it starts from where it can and says `truncated: true`. The events are then incomplete, so the agent reads the real state with tools: here it calls `get_build` for every build it started. There are two ways to cause one:
  - `MAX_AGE_SECONDS=5 dotnet run -- resume`, once the builds have been finished for more than five seconds. This sends `maxAgeMs`, the replay floor for a client that was away for a week and only cares about the last five minutes.
  - Restart the server between `suspend` and `resume`. Its history lived in memory, so the cursor points at nothing. (The builds are gone too, and the agent says so.)

## How the extension is added

| What the specification needs | The SDK hook that provides it |
|---|---|
| The server advertises the extension in `server/discover` | `ServerCapabilities.Extensions` |
| The server answers `events/list`, `events/poll` and `events/stream` | `McpServerOptions.RequestHandlers` (custom request handlers) |
| `Mcp-Name` must carry the event name on Streamable HTTP | `McpServerRequestHandler.RoutingNameParameter` on the server, `JsonRpcMessageContext.RoutingName` on the client |
| Push events travel on the response stream of the `events/stream` request | `context.Server.SendNotificationAsync` inside the handler |
| The client declares the extension with every request | `McpClientOptions.Capabilities.Extensions` |
| The client sends `events/*` requests | `McpClient.SendRequestAsync` with a `JsonRpcRequest` |
| The client receives `notifications/events/*` | `McpClient.RegisterNotificationHandler` |
| Notifications carry the request id as the subscription id | The client sets the request id itself, and the SDK keeps it |
| Closing the request ends a push subscription | Cancelling the token passed to `SendRequestAsync` |

The server hooks and `RoutingName` are marked experimental (`MCPEXP002`), so the two extension files suppress that diagnostic. The SDK's own Tasks extension package is built on the same hooks.

This is why the sample needs `ModelContextProtocol` **2.4.0** or later (the book's chapters were written against 2.3.0; the chapter samples now pin 2.4.0 as well): from 2.4.0 a custom request handler receives a `RequestContext`, and `events/stream` needs it to write to its own response stream.

## What is implemented, and what is not

Implemented: capability negotiation, `events/list`, poll delivery (`cursor`, `maxAgeMs`, `maxEvents`, `hasMore`, `nextPollMs`), push delivery (`active`, `event` and `heartbeat` notifications, the granted heartbeat interval, the final result when the server closes the stream), gaps (`truncated`), the error codes `NotFound`, `Unsupported` and `InvalidParams`, the `Mcp-Name` routing header, and on the client: mode selection, reconnection with jitter, dead-stream detection, deduplication by `eventId`, and catching up from a saved cursor.

Not implemented:

- **Webhook delivery** (`events/subscribe`, `events/unsubscribe`). The specification allows it only for servers with an authenticated principal, and it needs an `https` callback, signature verification and SSRF protection on top. This server is unauthenticated, so it offers poll and push only.
- `notifications/events/list_changed`, and server-initiated termination (`notifications/events/terminated`). The client handles a termination; this server never sends one.
- `x-mcp-header` annotations on subscription arguments.
- Full JSON Schema validation of subscription arguments. The server does a small check by hand.
- Authorization. A real server checks at subscribe time that the principal may see the events it asks for.

The event log is a 500-entry buffer in memory, so cursors do not survive a server restart. A server backed by a durable upstream would replay across restarts.

## Smoke test

No model and no interaction, with the server running:

```bash
cd csharp/EventsAgent
dotnet run -- sleep feature/broken-cart     # ends with "build-N failed. 42 tests run, 1 failed: ..."

MAX_EVENTS=1 dotnet run -- fanout &         # stops after one event
sleep 5 && curl -X POST "http://localhost:5200/simulate/incident?severity=P1&title=Checkout+is+down"
wait                                        # ends with "sub-agent done: INC-N acknowledged ..."

dotnet run -- suspend                       # ends with "thread suspended and saved to ..."
sleep 10 && dotnet run -- resume            # "caught up: 2 event(s)", then a report on both builds
dotnet run -- resume                        # "nothing happened while the thread was suspended: no model call"
```

**Verified 2026-12-02** with `ModelContextProtocol` 2.4.0 on .NET 10: all four scenarios on the scripted model, `sleep`, `fanout` and `suspend`/`resume` against `gpt-4.1-mini` (the last one with and without a gap), both delivery modes across a server restart, and a burst of 300 events over the push stream (all delivered, in order).
