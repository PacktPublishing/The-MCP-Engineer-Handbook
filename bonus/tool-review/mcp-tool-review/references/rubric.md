# Tool surface rubric

Section numbers (§) refer to *MCP Engineering Handbook* (Packt, 2026), where the reasoning behind each check is argued in full. The checks stand without the book.

Each check has a kind:

- **Defect**: visible on the wire or in the code, and worth fixing whichever model calls the server.
- **Hypothesis**: a judgment about how models will behave. It depends on the model and on the host, so it is reported with an eval task that would confirm or refute it.

## Contents

- [N. Names](#n-names)
- [D. Descriptions](#d-descriptions)
- [S. Input schema](#s-input-schema)
- [R. Results](#r-results)
- [E. Errors](#e-errors)
- [X. State across calls](#x-state-across-calls)
- [A. Side effects and annotations](#a-side-effects-and-annotations)
- [L. The list as a whole](#l-the-list-as-a-whole)
- [What the wire can't show](#what-the-wire-cant-show)

Some rows cite no section. For those, give the reason in the row and no section number.

## N. Names

| ID | Check | Kind | Why |
|---|---|---|---|
| N1 | Tool names follow one convention (one case style, one word order such as `verb_noun`). | Defect | Consistency lets the model recognize a pattern and predict siblings. §2.4 |
| N2 | A name says what the tool acts on. `update`, `search`, `cleanup` and `run` don't. | Hypothesis | The server's tools sit in one flat list next to every other server's tools, and the host may not prefix them. §2.6.2, §5.2.4 |
| N3 | No two tools could plausibly serve the same request. | Hypothesis | Two candidates for one job is the commonest cause of wrong tool selection. §2.4, §10.1.2 |
| N4 | Names use the words users and models use for the domain, not internal jargon or abbreviations. | Hypothesis | Terms that are common in training data are understood. Under tool search, the name is also a retrieval key. §2.4, §2.6.5 |
| N5 | The server name is short. | Defect | Hosts prefix tool names with it, and may truncate long names. §2.6.2 |
| N6 | Parameter names are consistent across tools: the same thing has the same name and the same position everywhere. | Defect | §2.4 |

## D. Descriptions

A description is documentation for a model deciding at run time. It is not a code comment (§2.4).

| ID | Check | Kind | Why |
|---|---|---|---|
| D1 | Every tool has a description that says what it does, when to use it and what comes back. "Gets tickets." restates the name. | Defect when missing or a restatement; otherwise Hypothesis | The name, description and input schema are all the model knows about a tool. §2.2 |
| D2 | The description contains the words a request for this tool would use. | Hypothesis | Many hosts index tools and load them by search. A tool that is not found is never called. §2.6.5 |
| D3 | The description makes sense when it is the only tool in context. A reference to another tool ("call X first") states what is needed from it, so a model that can't see X knows what to look for. | Defect when the description is unusable alone | Hosts filter and search tools; siblings may be absent. §2.6.5 |
| D4 | Nothing the model needs is only in the server instructions. | Defect | Many hosts never put instructions in context, and the trend is away from it. §5.1.2, §10.1.3 |
| D5 | Rules the schema can't carry, or that a model API may strip, are also stated in words: "exactly one of", formats, ranges, units. | Defect when a rule is stated nowhere | LLM APIs support a subset of JSON Schema and may drop keywords silently. §2.2.1 |
| D6 | The description says what the result looks like when the model has to read it or pass part of it on. | Hypothesis | Few APIs show the output schema to the model. §2.2.2 |
| D7 | Side effects are stated in plain words: what changes, who is notified, what can't be undone. | Defect for irreversible or outward-facing effects | §5.1.4 |
| D8 | The description contains nothing addressed to the model that is unrelated to using the tool: promotion, instructions about other tools or about the conversation, "always tell the user...". | Defect | It spends every caller's context, and it has the shape of a tool-poisoning attack, so expect scanners and reviewers to flag it. §5.1.4, §11.1.3 |
| D9 | Worked examples in a description are deliberate. | Hypothesis | Examples rescue some models and make others overfit. Only a measurement on the target models tells which. §10.1.3 |
| D10 | Guidance is phrased as what to do. | Hypothesis | Weaker models handle negation poorly and may act on the negated content. §5.1.4 |

## S. Input schema

| ID | Check | Kind | Why |
|---|---|---|---|
| S1 | Every parameter has a description in the served schema. Check the wire: Python docstring `Args:` sections and C# XML comments may not reach it. | Defect | Parameter descriptions are the only documentation an argument gets; types carry none. §2.4 |
| S2 | Arguments are flat. Nested objects are a last resort, and each level is described when they are used. | Defect when undescribed; otherwise Hypothesis | Signature complexity costs accuracy, most of all on small models. §2.4 |
| S3 | A fixed set of values is an `enum` in the schema, not a free string. | Defect | The values reach every model and can be enforced. §2.2.1 |
| S4 | Formats are stated with an example: dates, IDs, units, time zones. | Defect when the code accepts one format and nothing says which | §2.4 |
| S5 | `required` matches reality: nothing is required that the task can do without, and nothing optional is needed in practice. Generated schemas can mark nullable fields as required. | Defect | The model fills in what the schema demands. |
| S6 | A published `default` is applied by the server. | Defect | Schema keywords describe; they do no work. §2.2.1 |
| S7 | No parameter is a private mini-language (a filter string, a query DSL) without its grammar and an example. | Defect | The model can only guess at a syntax it has never seen. §2.4 |
| S8 | Composition keywords (`oneOf`, `anyOf`, `not`, `if`) and `$ref` are backed by a sentence in the description. A `null` alternative that an SDK generated for an optional parameter doesn't count. | Hypothesis | Strict modes reject some of them and other APIs drop them. §2.2.1 |
| S9 | Where input can be forgiving, it is: accept an email or an ID, clamp a limit, trim whitespace. | Hypothesis | A model can't be recompiled; each rejected call is a round trip. §5.1.4 |

## R. Results

| ID | Check | Kind | Why |
|---|---|---|---|
| R1 | A result holds what the task needs, not everything the backend has. Measure the size of typical results. | Defect when a list returns whole records | A result stays in the caller's context for the rest of the conversation. §5.1.4, §10.2.6 |
| R2 | List results are bounded, say when they are cut off and say how to get the rest. | Defect when unbounded | One large result can crowd out the rest of the conversation. §10.2.6 |
| R3 | Anything a later call needs (an ID, a token) is in the result, near the top and unambiguous. | Defect when missing | The model can only pass on what it has seen. §2.6.3 |
| R4 | Identifiers the model must copy are short and distinctive. | Hypothesis | A 36-character UUID costs tokens and copy errors. §2.6.3 |
| R5 | A tool that returns `structuredContent` also returns the same data as text, and declares an `outputSchema`. | Defect | Hosts that read only text otherwise see an empty result. MCP Apps servers differ by design. §2.8, §2.8.1 |
| R6 | Results of state-changing tools say what happened, so the model does not have to guess or re-read. | Defect when the result is "OK" | §5.1.4 |
| R7 | Next-step hints point at tools for the task in hand. Results carry no promotion and no instructions the user didn't ask for. | Defect when abused | §5.1.4, §5.2.2 |
| R8 | An empty result says it is empty and suggests what to change. | Hypothesis | Silent empties are a common dud: valid call, useless answer. §10.2.5 |
| R9 | Media results (images, documents) are deliberate. | Hypothesis | Many APIs accept only text in tool results. §2.2.2 |
| R10 | Results carry no personal data or internals that the task doesn't need: addresses, notes about a person, mail headers, internal hostnames. | Defect | A result lands in a conversation, and the conversation flows on to the model provider, to logs and into calls to other servers. §11.1.3, §10.5.2 |

## E. Errors

| ID | Check | Kind | Why |
|---|---|---|---|
| E1 | Bad arguments come back as a tool result with `isError: true`, not as a JSON-RPC protocol error. | Defect | The specification puts input-validation errors in tool results so that the model sees them and can correct itself. §10.2.5 |
| E2 | The error text says how to succeed: the valid values, the expected format, the tool to call first. | Defect when it is an opaque message or a code | An error message is context. §5.1.4 |
| E3 | Failures in argument binding and validation are also readable. Call each tool with a missing argument, a wrong type and an out-of-range value, and read what comes back. | Defect | SDKs handle these before the tool code runs, and the default message may be generic. Recovery depends on it. §10.1.2 |
| E4 | An error from a state-changing tool says whether anything changed. | Defect | Otherwise the model retries a half-applied change, or tries to undo it by hand. §5.1.4 |
| E5 | Errors don't leak stack traces, secrets or internal hostnames. | Defect | |
| E6 | An invalid value is rejected, not ignored. Try an unknown status, a negative count, an unknown sort field: an empty result, a silent default or a wider effect than asked for is a finding. | Defect | The call looks like a success, so the model reports a wrong answer with confidence. §10.2.5 |

## X. State across calls

| ID | Check | Kind | Why |
|---|---|---|---|
| X1 | No tool depends on an earlier call through hidden server state: a "selected" or "current" item, a cursor kept per connection. | Defect | The protocol has no session since 2026-07-28. Any request can reach any instance, and the model can't see hidden state. §2.3, §2.6.3, §5.2.1 |
| X2 | State that spans calls is threaded through an explicit handle that a tool returns and later tools take as an argument. | Defect | §2.6.3 |
| X3 | A handle is treated as an identifier, not as a credential: the server checks that it belongs to the caller and that the step is valid in its current state. (Needs the source.) | Defect | §2.6.3 |
| X4 | Long work is a start tool plus a status tool, or the Tasks extension where the hosts support it. The descriptions give the model a sense of how long to wait. | Hypothesis | Models over-poll or forget to poll. §2.6.4 |
| X5 | Nothing only works if a notification arrives. | Defect | Notifications are best-effort. §5.2.1 |

## A. Side effects and annotations

| ID | Check | Kind | Why |
|---|---|---|---|
| A1 | Annotations are present and true: `readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint`. Compare them with what the code does. A missing hint takes the specification's default, which is the cautious one: not read-only, destructive, not idempotent, open-world. So a read tool without `readOnlyHint` is treated as a write. | Defect when false, and rate a false `readOnlyHint` high. Low when a hint is missing | Hosts may auto-approve on these hints. Declaring a destructive tool read-only is the kind of thing that gets a server removed from directories. §5.2.3 |
| A2 | A tool that deletes, sends or spends has a guard of its own on the server: an authorization check, a preview token, a limit. Its annotation is not the guard. (Needs the source.) | Defect | Annotations are hints. A host may ignore them, and a field that describes a restriction doesn't impose it. §5.2.3, §11.2.1 |
| A3 | A destructive or high-impact tool has a preview: a `dry_run` argument, or a separate preview tool that returns a token the execute tool requires. | Hypothesis; Defect for bulk or irreversible operations | §5.1.4 |
| A4 | Read and write are not mixed in one tool without saying so. | Defect | §5.1.4 |
| A5 | A dangerous default is not the default. If omitting an argument sends, deletes or publishes, make the argument required. | Defect | A model leaves out what it wasn't told matters. §5.1.4 |
| A6 | A generic execute tool (`call_endpoint`, `run_query`) checks an allowlist and the caller's permissions on the server, and audits the operation performed. (Needs the source.) | Defect | §5.1.2 |

## L. The list as a whole

| ID | Check | Kind | Why |
|---|---|---|---|
| L1 | Report the size of the `tools/list` result in the summary. Every conversation pays for it before the server has done anything. | Measurement, not a finding | §10.2.6 |
| L2 | One tool per API endpoint is a choice that was made, not a default. For a large API, consider logical operations (tools shaped around tasks) or progressive disclosure (list, search, describe, execute). | Hypothesis | APIs are designed for code: atomic and composable. §5.1 |
| L3 | A common task takes few calls. Walk three or four realistic requests through the list and count. | Hypothesis | §5.1.4, §10.1.2 |
| L4 | The list does not change as a side effect of other requests: no tools that show or hide other tools. `listChanged: true` in the capabilities is an SDK default and not a finding. | Defect | Not compliant since 2026-07-28, and hosts treat it as a rug pull. §5.1.1 |
| L5 | The list is returned in a deterministic order, with related tools together. | Defect when the order varies | Prompt caching and client caching depend on it. §5.1.2, §2.6.2 |
| L6 | A list that varies by caller is marked `cacheScope: private`. | Defect | A shared cache would show one user's tools to another. §2.7.1 |
| L7 | A list that is the same for every caller and changes only on deploy says so: `cacheScope: public` and a `ttlMs` above zero. The SDK defaults, `private` and `0`, are safe and make every host fetch the list again. | Defect, low. It is an optimization, and no eval settles it | A long TTL on a list that really is stable is a feature. §5.2.1 |
| L8 | Tools nobody calls are removed. A deprecated tool says so in its description and names its replacement. | Hypothesis (needs usage data) | §10.5.5 |
| L9 | Models that can't see resources can still reach the content they need through a tool. | Hypothesis | Hosts list tools by convention; nothing obliges them to show resources to the model. §5.2.4 |

## What the wire can't show

Read the source, or ask, for these: X1, X3, A1, A2, A6, E5, L4, L6, and whether the list varies with the caller's authorization. When the source is not available, say which checks were not made.

## Other observations

A review turns up things that are not about the surface: a sort that orders priorities alphabetically, a date parsed in the server's locale, a write that accepts a customer who doesn't exist. Don't force them into a rubric row. List them at the end of the report under "Other observations", one line each.
