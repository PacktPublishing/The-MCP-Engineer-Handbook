#!/usr/bin/env python3
"""Capture an MCP server's tool surface as served, measure it, and try its tools.

A review starts from what the server puts on the wire, because that is what a host
hands to the model. SDKs generate schemas from code and rewrite error messages, so the
source can look fine while the served surface is missing parameter descriptions or
returns errors with no detail.

Usage:
    tool_surface.py [options] stdio -- <command> [args...]
    tool_surface.py [options] http <url> [--header 'Name: value' ...]
    tool_surface.py file <surface.json or a JSON array of tools>

Options (they go before `stdio` or `http`):
    -o FILE            also write the raw surface as JSON: the server/discover result
                       (with the server instructions) and the tools
    --timeout N        seconds to wait for each response (default 20)
    --call NAME=JSON   call tool NAME with the JSON object as its arguments and print the
                       result as a model would get it. NAME alone sends no arguments.
                       Repeatable; the calls run in order on one connection, so a later
                       call sees what an earlier one changed. The table is not printed.
    --max-lines N      print at most N lines of each call result (default 40, 0 for all).
                       The size of the whole result is always shown.
    --stderr FILE      stdio only: write the server's log (its stderr) to FILE, replacing
                       what was there. With --call, the log covers the calls only.

`file` measures a saved surface without a server. Use it to measure a rewritten tool
list before any code changes, and compare the two tables.

The script speaks the 2026-07-28 revision first (no handshake, the `_meta` envelope on
every request) and falls back to the 2025-11-25 `initialize` handshake for older
servers. It uses only the Python standard library. Without --call it sends
`server/discover` and `tools/list` and nothing else, so it is safe to point at any
server. With --call it does what the tool does: call tools that write only on a test
instance.

The module can be imported when one call needs a value from an earlier result (run
Python with -B so that no bytecode is written next to the script):

    import re, sys; sys.path.insert(0, "<skill folder>/scripts"); import tool_surface as ts
    server = ts.Stdio(["dotnet", "Server.dll"], timeout=20); ids = iter(range(1, 999))
    made = ts.call(server, ids, "tools/call", {"name": "create_ticket", "arguments": {...}}, modern=True)
    ticket = re.search(r"tkt_\\w+", made["content"][0]["text"]).group()
    print(ts.call(server, ids, "tools/call", {"name": "get_ticket", "arguments": {"ticketId": ticket}}, modern=True))
    server.close()
"""

from __future__ import annotations

import argparse
import json
import queue
import re
import subprocess
import sys
import threading
import urllib.error
import urllib.request

MODERN = "2026-07-28"
LEGACY = "2025-11-25"
CLIENT = {"name": "tool-surface", "version": "1.0.0"}
ENVELOPE = {
    "io.modelcontextprotocol/protocolVersion": MODERN,
    "io.modelcontextprotocol/clientCapabilities": {},
    "io.modelcontextprotocol/clientInfo": CLIENT,
}


class RpcError(Exception):
    pass


# --- transports -------------------------------------------------------------


class Stdio:
    def __init__(self, command: list[str], timeout: float, stderr_path: str | None = None):
        self.timeout = timeout
        self.log = open(stderr_path, "w", encoding="utf-8") if stderr_path else None
        self.proc = subprocess.Popen(
            command,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=self.log or subprocess.DEVNULL,
            text=True,
            encoding="utf-8",
        )
        self.lines: queue.Queue[str | None] = queue.Queue()
        threading.Thread(target=self._pump, daemon=True).start()

    def _pump(self) -> None:
        assert self.proc.stdout is not None
        for line in self.proc.stdout:
            self.lines.put(line)
        self.lines.put(None)

    def send(self, message: dict, modern: bool) -> None:
        assert self.proc.stdin is not None
        self.proc.stdin.write(json.dumps(message) + "\n")
        self.proc.stdin.flush()

    def request(self, message: dict, modern: bool) -> dict:
        self.send(message, modern)
        while True:
            try:
                line = self.lines.get(timeout=self.timeout)
            except queue.Empty:
                raise RpcError(f"no response to {message['method']} within {self.timeout:g}s")
            if line is None:
                raise RpcError(f"server exited before answering {message['method']}")
            try:
                reply = json.loads(line)
            except json.JSONDecodeError:
                continue  # a log line on stdout; a stdio server should not do this, but skip it
            if isinstance(reply, dict) and reply.get("id") == message["id"]:
                return reply

    def close(self) -> None:
        try:
            if self.proc.stdin:
                self.proc.stdin.close()
            self.proc.terminate()
            self.proc.wait(timeout=5)
        except Exception:
            self.proc.kill()
        if self.log:
            self.log.close()


class Http:
    def __init__(self, url: str, headers: list[str], timeout: float):
        self.url = url
        self.timeout = timeout
        self.extra = {k.strip(): v.strip() for k, v in (h.split(":", 1) for h in headers)}
        self.session: str | None = None

    def _post(self, message: dict, modern: bool) -> tuple[str, str]:
        headers = {
            "Content-Type": "application/json",
            "Accept": "application/json, text/event-stream",
            **self.extra,
        }
        if modern:
            # The body's method (and the tool name, for tools/call) is repeated in headers
            # so that gateways can route without parsing JSON. A mismatch is error -32020.
            headers["MCP-Protocol-Version"] = MODERN
            headers["Mcp-Method"] = message["method"]
            if message["method"] == "tools/call":
                headers["Mcp-Name"] = message["params"]["name"]
        else:
            if self.session:
                headers["Mcp-Session-Id"] = self.session
            if message["method"] != "initialize":
                headers["MCP-Protocol-Version"] = LEGACY
        request = urllib.request.Request(
            self.url, data=json.dumps(message).encode(), headers=headers, method="POST"
        )
        try:
            with urllib.request.urlopen(request, timeout=self.timeout) as response:
                self.session = response.headers.get("Mcp-Session-Id") or self.session
                return response.headers.get("Content-Type", ""), response.read().decode()
        except urllib.error.HTTPError as error:
            return error.headers.get("Content-Type", ""), error.read().decode()
        except (urllib.error.URLError, TimeoutError) as error:
            raise RpcError(f"cannot reach {self.url}: {error}")

    def send(self, message: dict, modern: bool) -> None:
        self._post(message, modern)

    def request(self, message: dict, modern: bool) -> dict:
        content_type, body = self._post(message, modern)
        candidates = [body]
        if "text/event-stream" in content_type:
            candidates = [l[5:].strip() for l in body.splitlines() if l.startswith("data:")]
        for candidate in candidates:
            try:
                reply = json.loads(candidate)
            except json.JSONDecodeError:
                continue
            if isinstance(reply, dict) and ("result" in reply or "error" in reply):
                return reply
        raise RpcError(f"unreadable response to {message['method']}: {body[:200]!r}")

    def close(self) -> None:
        pass


# --- protocol ---------------------------------------------------------------


def call(transport, ids, method: str, params: dict | None, modern: bool) -> dict:
    """Send one request and return its result. Raises RpcError on a JSON-RPC error."""
    params = dict(params or {})
    if modern:
        params["_meta"] = ENVELOPE
    message = {"jsonrpc": "2.0", "id": next(ids), "method": method, "params": params}
    reply = transport.request(message, modern)
    if "error" in reply:
        error = reply["error"]
        raise RpcError(f"{method}: {error.get('code')} {error.get('message')}")
    return reply["result"]


def handshake(transport, ids) -> dict:
    """The 2025-11-25 opening. Not used on the 2026-07-28 revision."""
    result = call(
        transport, ids, "initialize",
        {"protocolVersion": LEGACY, "capabilities": {}, "clientInfo": CLIENT},
        modern=False,
    )
    transport.send({"jsonrpc": "2.0", "method": "notifications/initialized"}, False)
    return result


def list_tools(transport, ids, modern: bool) -> tuple[list[dict], dict]:
    tools: list[dict] = []
    cursor = None
    first: dict = {}
    while True:
        result = call(transport, ids, "tools/list", {"cursor": cursor} if cursor else None, modern)
        first = first or result
        tools.extend(result.get("tools", []))
        cursor = result.get("nextCursor")
        if not cursor:
            return tools, first


def capture(make_transport) -> dict:
    """Try the modern era; on failure start over with the legacy handshake."""
    ids = iter(range(1, 10_000))
    transport = make_transport()
    try:
        discover = call(transport, ids, "server/discover", None, modern=True)
        tools, page = list_tools(transport, ids, modern=True)
        return {"era": MODERN, "discover": discover, "listResult": page, "tools": tools}
    except RpcError as modern_error:
        transport.close()
        transport = make_transport()
        try:
            init = handshake(transport, ids)
            tools, page = list_tools(transport, ids, modern=False)
            return {"era": init.get("protocolVersion", LEGACY), "discover": init,
                    "listResult": page, "tools": tools}
        except RpcError as legacy_error:
            raise RpcError(f"modern attempt: {modern_error}; legacy attempt: {legacy_error}")
    finally:
        transport.close()


def run_calls(make_transport, calls: list[tuple[str, dict]], modern: bool, max_lines: int) -> str:
    """Call tools in order on one connection and show each result as a model would get it."""
    ids = iter(range(1, 10_000))
    transport = make_transport()
    out: list[str] = []
    try:
        if not modern:
            handshake(transport, ids)
        for name, arguments in calls:
            out.append(f"> {name} {compact(arguments)}")
            try:
                result = call(transport, ids, "tools/call", {"name": name, "arguments": arguments}, modern)
            except RpcError as error:
                out.append(f"  protocol error (the model may never see this): {error}\n")
                continue
            text = "\n".join(
                block.get("text", f"[{block.get('type')} content]") for block in result.get("content", [])
            )
            lines = text.splitlines()
            flags = [f"isError={str(bool(result.get('isError'))).lower()}",
                     f"{len(text)} chars of text in {len(lines)} lines"]
            if "structuredContent" in result:
                flags.append(f"structuredContent {len(compact(result['structuredContent']))} chars")
            if result.get("resultType") == "input_required":
                flags.append("input_required: the tool asks the client for input before it continues")
            out.append(f"  {', '.join(flags)}")
            shown = lines if max_lines <= 0 else lines[:max_lines]
            out.extend(f"  | {line}" for line in shown)
            if len(shown) < len(lines):
                out.append(f"  | ... {len(lines) - len(shown)} more lines not shown (--max-lines 0 prints all)")
            out.append("")
    finally:
        transport.close()
    return "\n".join(out)


# --- measurement ------------------------------------------------------------


def compact(value) -> str:
    return json.dumps(value, separators=(",", ":"), ensure_ascii=False)


def walk_properties(schema, depth: int = 1):
    """Yield (path, property schema, depth, required) for every property, following nesting."""
    if not isinstance(schema, dict):
        return
    required = schema.get("required") or []
    for name, prop in (schema.get("properties") or {}).items():
        yield name, prop, depth, name in required
        target = prop
        if isinstance(prop, dict) and isinstance(prop.get("items"), dict):
            target = prop["items"]
        for path, sub, d, r in walk_properties(target, depth + 1):
            yield f"{name}.{path}", sub, d, r


def nullable(prop) -> bool:
    if not isinstance(prop, dict):
        return False
    kind = prop.get("type")
    if kind == "null" or (isinstance(kind, list) and "null" in kind):
        return True
    return any(isinstance(o, dict) and o.get("type") == "null" for o in prop.get("anyOf") or [])


def name_style(name: str) -> str:
    if re.fullmatch(r"[a-z0-9]+(_[a-z0-9]+)*", name):
        return "snake_case"
    if re.fullmatch(r"[a-z][a-zA-Z0-9]*", name):
        return "camelCase"
    if re.fullmatch(r"[A-Z][a-zA-Z0-9]*", name):
        return "PascalCase"
    if re.fullmatch(r"[a-z0-9]+(-[a-z0-9]+)*", name):
        return "kebab-case"
    return "mixed"


def measure(surface: dict) -> str:
    tools = surface["tools"]
    discover = surface.get("discover") or {}
    page = surface.get("listResult") or {}
    info = discover.get("_meta", {}).get("io.modelcontextprotocol/serverInfo") or discover.get("serverInfo") or {}
    instructions = discover.get("instructions") or ""
    out: list[str] = []
    notes: list[str] = []

    if discover:
        server_name = info.get("name", "?")
        out.append(f"server        {server_name} {info.get('version', '')}".rstrip())
        out.append(f"protocol      {surface.get('era', '?')}")
        out.append(f"instructions  {len(instructions)} chars"
                   + (" (the text is in the -o file, under discover.instructions)" if instructions else " (none)"))
        if "ttlMs" in page or "cacheScope" in page:
            out.append(f"list caching  ttlMs={page.get('ttlMs')} cacheScope={page.get('cacheScope')}")
        changed = (discover.get("capabilities") or {}).get("tools", {}).get("listChanged")
        if changed is not None:
            out.append(f"listChanged   {str(changed).lower()}")
        out.append("")
        if len(server_name) > 24:
            notes.append(f"the server name is {len(server_name)} characters long")

    header = f"{'tool':<34}{'desc':>6}{'schema':>8}{'params':>8}{'undescribed':>13}{'depth':>7}  annotations"
    out.append(header)
    out.append("-" * len(header))
    for tool in tools:
        schema = tool.get("inputSchema") or {}
        props = list(walk_properties(schema))
        undescribed = [p for p, s, _, _ in props if not (isinstance(s, dict) and s.get("description"))]
        forced = [p for p, s, _, r in props if r and nullable(s)]
        depth = max((d for _, _, d, _ in props), default=0)
        hints = tool.get("annotations") or {}
        shown = ",".join(
            f"{k.replace('Hint', '')}={str(v).lower()}"
            for k, v in hints.items() if k.endswith("Hint")
        ) or "none"
        description = tool.get("description") or ""
        out.append(
            f"{tool['name']:<34}{len(description):>6}{len(compact(schema)):>8}"
            f"{len(props):>8}{len(undescribed):>13}{depth:>7}  {shown}"
            + ("  [outputSchema]" if tool.get("outputSchema") else "")
        )
        if not description:
            notes.append(f"{tool['name']}: no tool description")
        if undescribed:
            notes.append(f"{tool['name']}: no description on {', '.join(undescribed)}")
        if depth > 1:
            notes.append(f"{tool['name']}: nested arguments, {depth} levels deep")
        if forced:
            notes.append(f"{tool['name']}: required although null is allowed: {', '.join(forced)}")
        others = [t["name"] for t in tools if t["name"] != tool["name"]]
        mentioned = [n for n in others if re.search(rf"(?<![\w-]){re.escape(n)}(?![\w-])", description)]
        if mentioned:
            notes.append(f"{tool['name']}: description refers to {', '.join(mentioned)}")

    styles: dict[str, list[str]] = {}
    for tool in tools:
        styles.setdefault(name_style(tool["name"]), []).append(tool["name"])
    if len(styles) > 1:
        notes.append("mixed name styles: " + "; ".join(f"{k}: {', '.join(v)}" for k, v in styles.items()))

    total = len(compact(tools))
    out.append("")
    out.append(f"{len(tools)} tools, {total} characters as compact JSON, roughly {total // 4} tokens.")
    out.append("The token figure divides characters by four. Treat it as an index for comparing")
    out.append("versions of one surface; JSON tokenizes more densely than prose, and the real")
    out.append("number depends on the model. Use the target model's token counter for absolutes.")
    if notes:
        out.append("")
        out.append("Observations (facts to check against the rubric, not verdicts):")
        out.extend(f"  - {n}" for n in notes)
    return "\n".join(out)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("-o", "--output", help="write the raw surface as JSON to this file")
    parser.add_argument("--timeout", type=float, default=20)
    parser.add_argument("--call", action="append", default=[], metavar="NAME=JSON",
                        help="call a tool, e.g. --call 'get_ticket={\"ticketId\":\"tkt_7k2m\"}'")
    parser.add_argument("--max-lines", type=int, default=40, help="lines of each call result to print (0 for all)")
    parser.add_argument("--stderr", help="stdio only: write the server's log to this file")
    sub = parser.add_subparsers(dest="transport", required=True)
    stdio = sub.add_parser("stdio")
    stdio.add_argument("command", nargs=argparse.REMAINDER, help="-- <command> [args...]")
    http = sub.add_parser("http")
    http.add_argument("url")
    http.add_argument("--header", action="append", default=[], help="'Name: value', repeatable")
    saved = sub.add_parser("file")
    saved.add_argument("path", help="a file written with -o, or a JSON array of tools")
    args = parser.parse_args()

    if args.transport == "file":
        if args.output or args.call or args.stderr:
            parser.error("file mode only measures: -o, --call and --stderr need stdio or http")
        try:
            with open(args.path, encoding="utf-8") as handle:
                loaded = json.load(handle)
        except (OSError, json.JSONDecodeError) as error:
            print(f"cannot read {args.path}: {error}", file=sys.stderr)
            return 1
        print(measure(loaded if isinstance(loaded, dict) else {"tools": loaded}))
        return 0

    calls: list[tuple[str, dict]] = []
    for spec in args.call:
        name, _, raw = spec.partition("=")
        try:
            arguments = json.loads(raw) if raw else {}
        except json.JSONDecodeError as error:
            parser.error(f"--call {name}: the arguments are not valid JSON ({error})")
        if not isinstance(arguments, dict):
            parser.error(f"--call {name}: the arguments must be a JSON object")
        calls.append((name, arguments))

    if args.transport == "stdio":
        command = args.command[1:] if args.command[:1] == ["--"] else args.command
        if not command:
            parser.error("stdio needs a command: tool_surface.py stdio -- <command> [args...]")
        make = lambda: Stdio(command, args.timeout, args.stderr)
        quiet = lambda: Stdio(command, args.timeout)
    else:
        make = quiet = lambda: Http(args.url, args.header, args.timeout)

    try:
        # With --call the capture only finds out which revision to speak, so keep it out of the log.
        surface = capture(quiet if calls else make)
    except (RpcError, OSError) as error:
        print(f"could not capture the tool surface: {error}", file=sys.stderr)
        return 1

    if args.output:
        with open(args.output, "w", encoding="utf-8") as handle:
            json.dump(surface, handle, indent=2, ensure_ascii=False)
            handle.write("\n")
    if not calls:
        print(measure(surface))
        if args.output:
            print(f"\nraw surface written to {args.output}")
        return 0

    try:
        print(run_calls(make, calls, surface["era"] == MODERN, args.max_lines))
    except (RpcError, OSError) as error:
        print(f"the calls stopped: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
