from typing import Annotated

from mcp.server import MCPServer
from pydantic import Field

server = MCPServer(name="echo-server", version="0.1.0")


@server.tool()
def echo(
    message: Annotated[str, Field(description="The message to echo back")],
    uppercase: Annotated[bool, Field(description="Whether to uppercase the message")] = False,
) -> str:
    """A tool that echoes back the input message"""
    if not message:
        return "No message provided"
    result = message.upper() if uppercase else message
    return f"Echo: {result}"


if __name__ == "__main__":
    server.run()
