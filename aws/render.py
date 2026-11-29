#!/usr/bin/env python3
"""Writes template.yaml with lambda_stream.py in place of the @CODE@ lines."""
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
MARK = "          # @CODE@\n"


def render():
    code = (HERE / "lambda_stream.py").read_text()
    if len(code) > 4096:
        raise SystemExit(f"lambda_stream.py is {len(code)} characters; inline code allows 4096")
    template = (HERE / "template.yaml").read_text()
    block = "".join(f"          {line}\n" if line else "\n" for line in code.splitlines())
    return template.replace(MARK, block)


if __name__ == "__main__":
    Path(sys.argv[1]).write_text(render())
