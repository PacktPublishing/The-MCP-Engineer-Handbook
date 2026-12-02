import sys
from typing import Annotated

from mcp.server import MCPServer
from pydantic import Field

server = MCPServer(name="echo-http-server", version="0.1.0")


@server.tool()
def echo(
    message: Annotated[str, Field(description="The message to echo back")],
    uppercase: Annotated[bool, Field(description="Whether to uppercase the message")] = False,
) -> str:
    """A tool that echoes back the input message"""
    # Log the call so a reader can verify the tool was invoked (§1.8).
    print(f'echo tool called: message="{message}", uppercase={uppercase}', file=sys.stderr)
    if not message:
        return "No message provided"
    result = message.upper() if uppercase else message
    return f"Echo: {result}"


if __name__ == "__main__":
    # Serves the MCP endpoint at http://localhost:5000/mcp: the Python SDK's
    # default path is /mcp, where the C# and TypeScript samples serve the root.
    # Bound to loopback only; on a loopback host the SDK also turns on its
    # Host and Origin checks (DNS rebinding protection).
    server.run(transport="streamable-http", host="127.0.0.1", port=5000)
