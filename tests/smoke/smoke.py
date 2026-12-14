"""ZG MCP end-to-end stdio smoke test using the official Python `mcp` client.

Usage:
  python tests/smoke/smoke.py                  # No-Revit mode (default): asserts shim exits 2 before initialize
  python tests/smoke/smoke.py --live           # Live Revit mode: lists tools and calls revit_status
  python tests/smoke/smoke.py --shim PATH      # Override path to zg-mcp.exe
"""

from __future__ import annotations

import argparse
import asyncio
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


def resolve_default_shim() -> Path:
    repo_root = Path(__file__).resolve().parents[2]
    candidates = [
        repo_root / "src" / "ZG.Mcp.Shim" / "bin" / "Release" / "net8.0" / "zg-mcp.exe",
        repo_root / "src" / "ZG.Mcp.Shim" / "bin" / "Debug" / "net8.0" / "zg-mcp.exe",
        Path(os.environ.get("LOCALAPPDATA", "")) / "ZG-MCP" / "bin" / "zg-mcp.exe",
    ]
    for path in candidates:
        if path.is_file():
            return path
    return candidates[0]


async def test_no_revit(shim_path: Path) -> None:
    if not shim_path.is_file():
        raise SystemExit(f"FAIL: zg-mcp.exe not found at {shim_path}. Build src/ZG.Mcp.Shim first.")

    with tempfile.TemporaryDirectory(prefix="zg-mcp-empty-sessions-") as empty_dir:
        # 1. Direct process check: exact exit code 2, expected stderr, empty stdout.
        env = os.environ.copy()
        env["ZG_MCP_SESSIONS_DIR"] = empty_dir
        proc = subprocess.run(
            [str(shim_path)],
            input='{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}\n',
            capture_output=True,
            text=True,
            encoding="utf-8",
            env=env,
            timeout=15,
        )
        assert proc.returncode == 2, f"Expected exit code 2, got {proc.returncode}. stderr={proc.stderr!r}"
        assert proc.stdout == "", f"Expected empty stdout before initialize, got {proc.stdout!r}"
        assert "ZG MCP: Revit is not running" in proc.stderr, f"Unexpected stderr: {proc.stderr!r}"
        print(f"OK [direct]: exit=2, stderr={proc.stderr.strip()}")

        # 2. MCP Python client check: handshake MUST fail because shim exits before answering initialize.
        params = StdioServerParameters(
            command=str(shim_path),
            args=["--sessions-dir", empty_dir],
            env=env,
        )
        handshake_failed = False
        try:
            async with stdio_client(params) as (read, write):
                async with ClientSession(read, write) as session:
                    await asyncio.wait_for(session.initialize(), timeout=10)
        except Exception as exc:
            handshake_failed = True
            print(f"OK [mcp stdio client]: handshake rejected as expected ({type(exc).__name__})")

        assert handshake_failed, "FAIL: MCP client completed initialize even though no Revit is running!"

    print("PASS: no-Revit smoke test succeeded.")


async def test_live_revit(shim_path: Path, extra_args: list[str]) -> None:
    if not shim_path.is_file():
        raise SystemExit(f"FAIL: zg-mcp.exe not found at {shim_path}.")

    params = StdioServerParameters(command=str(shim_path), args=extra_args)
    async with stdio_client(params) as (read, write):
        async with ClientSession(read, write) as session:
            init = await asyncio.wait_for(session.initialize(), timeout=15)
            server_info = getattr(init, "server_info", None) or getattr(init, "serverInfo", None)
            proto_ver = getattr(init, "protocol_version", None) or getattr(init, "protocolVersion", None)
            print(f"Connected to {server_info.name} {server_info.version} (protocol {proto_ver})")

            tools_resp = await session.list_tools()
            names = [t.name for t in tools_resp.tools]
            print(f"Tools ({len(names)}): {', '.join(names)}")
            for expected in ("revit_status", "model_summary", "find_elements", "get_element"):
                assert expected in names, f"Missing expected tool: {expected}"

            status = await session.call_tool("revit_status", {})
            is_err = getattr(status, "is_error", getattr(status, "isError", False))
            assert not is_err, f"revit_status returned error: {status}"
            text = status.content[0].text
            parsed = json.loads(text)
            assert parsed.get("ok") is True, f"Unexpected revit_status payload: {parsed}"
            print("revit_status:", json.dumps(parsed, indent=2))

    print("PASS: live Revit smoke test succeeded.")


def main() -> int:
    parser = argparse.ArgumentParser(description="ZG MCP stdio smoke test.")
    parser.add_argument("--live", action="store_true", help="Connect to a live Revit session instead of testing no-Revit exit.")
    parser.add_argument("--shim", type=Path, default=None, help="Path to zg-mcp.exe.")
    parser.add_argument("--revit", type=str, default=None, help="Optional --revit version passed to zg-mcp.exe in --live mode.")
    parser.add_argument("--pid", type=str, default=None, help="Optional --pid passed to zg-mcp.exe in --live mode.")
    args = parser.parse_args()

    shim_path = args.shim or resolve_default_shim()
    if args.live:
        extra: list[str] = []
        if args.revit:
            extra.extend(["--revit", args.revit])
        if args.pid:
            extra.extend(["--pid", args.pid])
        asyncio.run(test_live_revit(shim_path, extra))
    else:
        asyncio.run(test_no_revit(shim_path))
    return 0


if __name__ == "__main__":
    sys.exit(main())
