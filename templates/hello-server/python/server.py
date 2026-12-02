from typing import Annotated

from mcp.server import MCPServer
from pydantic import Field

server = MCPServer(name="hello-server", version="0.1.0")


@server.tool()
def say_hello(name: Annotated[str, Field(description="Name to greet.")]) -> str:
    """Greets the caller by name."""
    return f"Hello, {name}! This server runs on the 2026-07-28 MCP revision."


if __name__ == "__main__":
    server.run()
