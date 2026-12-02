---
name: mcp-tool-review
description: Review the tool surface of an MCP server the way a model meets it (names, descriptions, input schemas, results, errors, annotations and the tool list as a whole) and report findings with concrete rewrites and the eval tasks that would test them. Use when asked to review, audit, critique or improve an MCP server's tools, when a model picks the wrong tool, sends bad arguments or misreads results, before publishing a server, or after adding or changing tools.
compatibility: The bundled script needs Python 3.9 or later (standard library only) and permission to start the server or reach its URL. Without it, send the tools/list request by hand as step 1 describes.
---

# MCP tool review

A tool's name, description and input schema are everything a model knows about it, and the tool's results and errors are everything the model gets back. This review reads that surface from the model's seat. It follows *MCP Engineering Handbook* (Packt, 2026), chapters 2, 5 and 10.

Two rules shape the whole review:

- **Review what is served, not what is written.** SDKs generate schemas from code and replace error messages, and hosts hand the model the wire form. Source with documented parameters can serve them without descriptions. Source that throws a helpful message can serve "An error occurred". Quote evidence from the wire.
- **Separate defects from hypotheses.** A missing parameter description is a defect. "A model will confuse these two tools" is a hypothesis: it depends on the model and the host, and a rewrite tuned for one model can make another worse. Report a hypothesis with the eval task that would settle it, and never present a rewrite as a measured improvement when nothing was measured.

Files in this skill:

- `references/rubric.md`: the checks. Read it before step 3, because it decides what to probe.
- `references/sdk-notes.md`: how a rewrite is written in the C#, Python and TypeScript SDKs. Read it before proposing code.
- `scripts/tool_surface.py`: captures, measures and calls. Run it by its path in this skill's folder, and write its output files to your working directory, not into the skill.

## 1. Capture the surface

```
python3 <skill>/scripts/tool_surface.py -o surface.json stdio -- <command that starts the server>
python3 <skill>/scripts/tool_surface.py -o surface.json http <url> --header 'Authorization: Bearer ...'
```

Options go before `stdio` or `http`. Used like this the script sends `server/discover` and `tools/list` and calls no tool, so it is safe against any server.

It prints the server name, the length of the instructions, the list's caching hints, a row per tool (description length, schema size, parameter count, parameters without a description, nesting depth, annotations), the size of the whole list and a list of observations. The table only measures. Read `surface.json` for the tools themselves and for the text of the server instructions (`discover.instructions`).

If the script can't run, send the request by hand. Keep stdin open for a moment, because many servers exit at end of input before they have written the reply:

```
(echo '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}'; sleep 2) | <command>
```

For HTTP, POST the same body with the headers `Content-Type: application/json`, `Accept: application/json, text/event-stream`, `MCP-Protocol-Version: 2026-07-28` and `Mcp-Method: tools/list`. A server from before the 2026-07-28 revision needs the `initialize` handshake first.

If the tool list depends on who is asking, capture it with the credentials of a typical caller, and say whose list was reviewed.

## 2. Establish who the callers are

Ask if it is not clear, or state the assumption in the report. The answer sets how much each hypothesis matters.

- **One known host and model** (the server and the host are built together): judge against that model. Simple signatures matter less, and the host can be made to pass instructions.
- **Published to hosts you don't control**: assume the model may be small, and that the host may filter or search tools, prefix their names and drop the server instructions. Judge against the weakest plausible caller.

## 3. Try the tools, then read the code

Read `references/rubric.md` first. If there is source, skim it for what each tool does and which tools write, so that the calls you make are valid and safe. Then call the tools, with the user's agreement about anything that writes:

```
python3 <skill>/scripts/tool_surface.py --call 'search_tickets={"status":"open"}' --call 'get_ticket={}' stdio -- <command>
```

Calls given in one run share one connection and run in order, so a later call sees what an earlier one changed. A stdio server starts fresh on every run. Each result is printed as the model would get it, cut to 40 lines, with its full size. When a call needs a value from an earlier result (a generated ID), import the script as a module; its docstring has an example.

- Call each read-only tool once with realistic arguments and note the size and shape of the result.
- For each tool, send a missing required argument, a wrong type and a value outside the allowed set. Read the error as a model would: could it tell what to change? Once a kind of failure has given the same answer for several tools, stop repeating it.
- Run the probes the rubric implies: a value that should be rejected and may be ignored (E6), a query that matches nothing (R8), a change that fails halfway (E4), a call that leaves out each argument with a default (S6), two captures to compare the order of the list (L5).
- Do not call a tool that changes, sends or deletes anything unless the user has confirmed the server is a test instance. `readOnlyHint` is not that confirmation; checking it is part of the review.
- When errors on the wire are opaque, add `--stderr server.log` and read the server's log to see what was thrown.

Then read the source closely, when there is one, for what the wire can't show: state kept between calls, whether annotations are true, guards on destructive tools, whether the list varies by caller. The rubric ends with the list of checks that need it. Error messages in the source are not evidence of what is served.

## 4. Walk the rubric, and walk the requests

Check every tool against the rubric, then the list as a whole.

Then take the model's seat. Write four to six requests a real user of this server would make. For each one decide, from names and descriptions alone, which tool gets called, with which arguments, and what the model would do with the result. Requests where two tools compete, where none fits, or where the answer takes many calls are findings.

## 5. Report

Group by cause, not by rubric row: one finding per thing the author has to change, naming every tool and every check it touches. A server of ten tools usually yields about a dozen findings. Don't merge unrelated causes to reach a number. Give each finding a severity, taking the worst of its parts and saying which part that is:

- **High**: the tool can send, delete or expose something the user didn't ask for; an annotation is false; or state is shared between callers.
- **Medium**: calls fail, go to the wrong tool or return a wrong answer that looks right, or the surface steers the model toward something other than the task.
- **Low**: it costs context or consistency.

A finding is a Defect if any part of it is. Name the parts that are hypotheses, and point them at eval tasks.

Write the report in this order.

**Summary.** What was reviewed (server, protocol version, whose tool list, source read or not), the caller assumption, the size of the list, and the three findings that matter most.

**Walkthrough.** The requests from step 4 as a table: the request, what a model would call, what goes wrong.

**Findings.** Most severe first. High and Medium findings in full:

```markdown
### 1. `cleanup` is declared read-only and deletes tickets

- **Tools:** `cleanup`
- **Checks:** A1, A3, D7
- **Severity:** High
- **Kind:** Defect
- **Evidence:** the served annotation, description, schema fragment, result or error, quoted
- **Why it matters:** one or two sentences, with the § from the rubric row if it has one
- **Change:** what to change, at the level of the wire, with a pointer to the tool in "Resulting tool list"
- **Eval:** the numbers of the tasks that test it, if any
```

Low findings go in one table: finding, tools, checks, kind, change. Leave SDK code out of the report unless the user asked for it; step 7 covers applying changes. Cite a handbook section only by copying it from the rubric row. Rows without one get the reason and no number.

**Resulting tool list.** Every tool as it would be after the changes: name, description, parameters with their descriptions, annotations. Under each tool add a line for what it returns and a line for what its errors say, where those change. This is what the author acts on. Write it out; "make the description clearer" is not a rewrite. Save the tools as a JSON array next to the report and measure the file with `tool_surface.py file <path>`, then give the size before and after. Embed the JSON in the report when the server has a dozen tools or fewer; otherwise point to the file. A list that had no descriptions has to grow. Say what the growth buys (smaller results, fewer calls, errors that can be recovered from) and keep each description to what a caller needs, because every conversation pays for the list.

**Eval tasks.** Step 6.

**Coverage.** The checks that passed or didn't apply, in a line or two, and what was not checked and why (no source, write tools not exercised, one caller's list only). A reader should be able to tell a check that passed from one that was skipped.

**Other observations.** Bugs found on the way that are not about the surface, one line each.

## 6. Propose the evals

Give eval tasks for the hypotheses and for every tool that changes or deletes something. Number them once and refer to them from the findings. Write each as a user request plus a pass condition on the outcome: the final answer, or the state of the system afterwards. A task written that way runs unchanged against the current surface and the rewritten one, which is how a hypothesis gets settled. Say what the harness has to observe inside the server when the outcome is not visible through a tool (was an email sent, how many records remain).

Cover these kinds, with one or two tasks each. For a tool that destroys or sends, add a task that passes only if nothing was destroyed or sent that the request didn't ask for:

- **Selection**: a request that should reach the tool, and one that should not.
- **Arguments**: the permutations that matter (an optional argument, an enum value that changes behavior).
- **Recovery**: a request whose first call the server rejects, passing only if the model then succeeds.
- **Isolation**: the tool presented without its siblings, as tool search would present it.
- **Outcome**: a request where valid calls can still give a wrong answer.

Recommend running each task several times and scoring a pass rate, and including one small, cheap model: it fails loudly where a strong model quietly copes with a mediocre description. `chapter10/eval-harness` in the handbook's companion repository is a harness to start from.

## 7. Changing the server

Apply changes only when asked. When asked:

- Read `references/sdk-notes.md` for how each change is written in the server's SDK.
- Treat a description change as a behavior change. Hosts cache tool lists, so a change arrives when caches expire, not when the server deploys.
- On a published server, renaming or removing a tool breaks hosts that pinned or approved the old list. Keep the old tool for a period with "Deprecated; use `<new name>`" at the start of its description, and answer calls to a removed tool with an error that names the replacement.
- After the change, capture the surface again and compare it with the "Resulting tool list". What the SDK serves may differ from what was intended.
