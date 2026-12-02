# Tool review: a skill for your agent, and a flawed server to try it on

**Bonus content.** This is not in the book. It turns the tool-design criteria from Chapters 2, 5 and 10 into something a coding agent can apply.

A coding agent now writes most tool code, and it writes a tool description the way it writes a code comment: `Gets tickets.` Chapter 2 argues that a tool is written for a model, which knows nothing about the tool except its name, description and input schema. The agent that wrote the tool knows this in principle and still doesn't apply it unless asked. The skill in this folder asks. It reviews a server's tools from the calling model's side and reports what it finds, with rewrites and with the eval tasks that would test them.

## What is here

- `mcp-tool-review/` is the skill, in the [Agent Skills](https://agentskills.io) format that §12.6 describes.
  - `SKILL.md` has the review procedure.
  - `references/rubric.md` has the checks, each with the book section that argues for it.
  - `references/sdk-notes.md` says how a rewrite is written in each SDK, and what each SDK does to error messages on the way to the model.
  - `scripts/tool_surface.py` captures what a server serves, measures it and calls its tools. It needs only Python 3.9.
- `csharp/HelpdeskFlawed/` is a support-desk server with a deliberately weak tool surface. The code runs and the data is fine. What is wrong is what a model sees and gets back.
- `csharp/HelpdeskRevised/` is the same server after the review, with comments that say which section each change comes from.

## Use the skill

In this repository, nothing needs installing: `AGENTS.md` points agents at the skill. Build the flawed server and ask your agent to review it:

```
cd csharp/HelpdeskFlawed && dotnet build
```

> Review the tools of the MCP server in bonus/tool-review/csharp/HelpdeskFlawed. It is a test instance with fixture data, so you may call any tool. Assume it will be published to hosts I don't control. Don't read HelpdeskRevised or the README.

For your own servers, copy the `mcp-tool-review` folder to where your agent loads skills from. For Claude Code that is `~/.claude/skills/` or a project's `.claude/skills/`. An agent without skill support can be told to follow `SKILL.md`.

You can also run the script alone, to see what a server serves:

```
python3 mcp-tool-review/scripts/tool_surface.py stdio -- dotnet csharp/HelpdeskFlawed/bin/Debug/net10.0/HelpdeskFlawed.dll
```

It asks for the tool list and calls nothing. With `--call 'name={"arg": "value"}'` before `stdio`, it calls that tool instead and prints the result as the model would get it.

## What is wrong with the flawed server

Try the review before you read this table. The IDs are the checks in `references/rubric.md`.

| | Flaw | Check |
|---|---|---|
| 1 | Three naming styles: `getTickets`, `ticket_search`, `SelectTicket` | N1 |
| 2 | `update` and `cleanup` don't say what they act on | N2 |
| 3 | `getTickets` and `ticket_search` both find tickets, and nothing says which to use | N3 |
| 4 | The server name is 47 characters long, and hosts prefix tool names with it | N5 |
| 5 | Descriptions restate the name: "Gets tickets.", "Search.", "Adds a comment." | D1, D2 |
| 6 | The valid statuses and priorities appear only in the server instructions, and the parameters are free strings | D4, S3 |
| 7 | The description of `create_ticket` tells the model to promote a paid plan | D8 |
| 8 | No parameter has a description | S1 |
| 9 | `ticket_search` takes an object nested four levels deep, and the generated schema marks its nullable fields as required | S2, S5 |
| 10 | The `filter` of `getTickets` is a private syntax (`status=open;priority=high`) that nothing documents | S7 |
| 11 | `create_ticket` wants a date in a format it doesn't state, and a customer GUID where a model would send an email address | S4 |
| 12 | `get_customer` needs exactly one of `id` and `email`, and doesn't say so | D5 |
| 13 | Listing seven tickets returns 8,099 characters: every field of every ticket, raw email headers included, with no limit | R1, R2 |
| 14 | `create_ticket` returns "Ticket created." without the ticket's ID, and the other writes return "OK" | R3, R6 |
| 15 | IDs are 36-character GUIDs | R4 |
| 16 | Every failure reads `An error occurred invoking 'update'.` | E2, E3, E4 |
| 17 | `SelectTicket` stores the chosen ticket in a static field, which every caller shares and no model can see | X1, X2 |
| 18 | `cleanup` permanently deletes tickets, is annotated read-only, has no preview, and its description hides what it does | A1, A3, D7 |
| 19 | `add_comment` emails the customer unless `internal` is set, and nothing says so | A5, D7 |
| 20 | The other seven tools have no annotations | A1 |

Rows 9 and 16 are worth a second look, because neither is visible in the source. The C# code for `ticket_search` declares nullable properties, and the schema the SDK generates for them says `required`. And the tools throw exceptions with sensible messages, which the SDK replaces: only the message of an `McpException` reaches the model. That is why the skill starts from the wire.

## How the skill was tested

I gave a fresh agent the skill and the flawed server and nothing else: not this README, not the table above, not the revised server. The header of `Program.cs` told it the surface was weak, but not how.

Its first report covered all 20 rows of the table. It also found things I hadn't planted:

- A negative `days` makes `cleanup` delete every closed ticket.
- `update` applies a valid status before it rejects an invalid priority, so a failed call leaves half a change behind.
- An unknown status in `ticket_search` returns an empty list where it should return an error.
- `get_customer` returns a billing address and CRM notes that no task needs.

The last two became rubric checks E6 and R10. The agent's complaints about the skill changed it as much as its findings did: the first report had 31 ungrouped findings in 55 KB, with no severity and no place for the tool list that results from the changes. With the revised skill the same agent produced 15 findings (4 high, 7 medium, 4 low) in 32 KB, with a resulting tool list it measured at 5,922 characters.

This is one agent, one model and one server, and the agent knew it was looking at a fixture. Section 10.1.5 calls a single run an anecdote, and that is what this is. Treat the skill as a checklist that has worked once. If it fails on one of your servers, open an issue on this repository.

## Before and after

Measured with `tool_surface.py` on both servers:

| | Flawed | Revised |
|---|---|---|
| Tools | 8 | 8 |
| `tools/list` result | 2,467 characters | 6,153 characters |
| Parameters without a description | 29 of 29 | 0 of 21 |
| Deepest argument nesting | 4 levels | 1 level |
| Listing all seven tickets | 8,099 characters | 651 characters |
| Updating a ticket with a status that doesn't exist | `An error occurred invoking 'update'.` | An error that says the tool did not run, and repeats the schema with the four valid values |
| Deleting old tickets | One call, annotated read-only | A preview that lists the tickets and returns a token, then a call that takes the token |

The revised tool list is two and a half times the size of the flawed one. Every conversation pays for that before the server has done anything (§10.2.6), and the review made it bigger, not smaller. What it buys is smaller results, fewer wasted calls and errors a model can recover from. Whether that trade is a good one is a question for an eval. The table doesn't answer it.

## What this doesn't show

I haven't measured the revised server against the flawed one with any model. The revision applies the rubric, and the rubric is a set of defects plus a set of hypotheses about how models behave. Section 10.1.3 says results don't port between models, and that applies to my rewrites too. The next step is the one the skill ends on: turn the hypotheses into eval tasks and run them, with `chapter10/eval-harness` as a starting point.

## Two things about the C# SDK that the fixture shows

Both are behavior of `ModelContextProtocol` 2.4.0.

- **An exception's message reaches the model only if it is an `McpException`.** Anything else becomes `An error occurred invoking '<tool>'.` That is a sound default, since it keeps internal details out of the conversation, and it means every error a model should recover from must be thrown as `McpException` or returned as a result with `IsError = true`.
- **Argument binding fails the same way.** A value outside an enum, a missing required argument or a wrong type fails before the tool method runs, and the model gets the generic message. `HelpdeskRevised` adds a call-tool filter that answers those failures with the tool's input schema.

Python and TypeScript differ: Python hides every exception except `ToolError` but serves validation errors in full, and TypeScript serves both. `mcp-tool-review/references/sdk-notes.md` has the comparison.
