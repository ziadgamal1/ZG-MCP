"""Z7T3. Run only in a disposable, idle ZGTEST project with Full permission.
Use --list for case names. Never retry an interrupted run until the model is inspected.
"""
import argparse
import base64
import json
import math
import os
from pathlib import Path
import queue
import re
import struct
import subprocess
import sys
import threading
import time
import uuid
import zlib


class Skip(Exception):
    pass


class Stop(Exception):
    """No further RPC, including cleanup."""


def check(condition, reason):
    if not condition:
        raise AssertionError(reason)


class RPC:
    def __init__(self, command, timeout):
        self.proc = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        self.timeout = timeout
        self.serial = 0
        self.stopped = False

    def close(self):
        if self.proc.poll() is None:
            self.proc.kill()
        self.proc.wait()
        self.proc.stdin.close()
        self.proc.stdout.close()

    def request(self, method, params, limit=None, notify=False):
        if self.stopped:
            raise Stop("RPC stopped")
        self.serial += 1
        msg = dict(jsonrpc="2.0", method=method, params=params)
        if not notify:
            msg["id"] = self.serial
        mailbox = queue.Queue()

        def exchange():
            try:
                self.proc.stdin.write(json.dumps(msg).encode() + b"\n")
                self.proc.stdin.flush()
                if notify:
                    mailbox.put({})
                    return
                for line in self.proc.stdout:
                    reply = json.loads(line)
                    if "id" not in reply and "method" in reply:
                        continue
                    check(reply.get("id") == msg["id"], "unexpected response id")
                    mailbox.put(reply)
                    return
                raise EOFError("shim closed stdout")
            except Exception as exc:
                mailbox.put(exc)

        threading.Thread(target=exchange, daemon=True).start()
        duration = min(self.timeout, limit or self.timeout)
        label = params.get("name", method)
        try:
            reply = mailbox.get(timeout=duration)
        except queue.Empty:
            self.stopped = True
            raise Stop(f"{label} timed out after {duration:g}s, inspect Revit for a dialog")
        if isinstance(reply, Exception):
            self.stopped = True
            raise Stop(f"{label}: {reply}")
        if not notify:
            check("result" in reply, f"{label}: {reply.get('error')}")
            return reply["result"]


def payload_of(result):
    body = result.get("structuredContent")
    if body is None:
        body = json.loads(result["content"][0]["text"])
    return body


def unpack(result):
    body = payload_of(result)
    if body.get("code") in ("REVIT_BUSY", "CANCELLED", "TIMEOUT", "REVIT_TIMEOUT") or re.search(
            r"timed out|did not respond within", body.get("message", ""), re.I):
        raise Stop(str(body))
    check(type(body.get("ok")) is bool and result.get("isError", False) is (not body["ok"]),
          "inconsistent MCP result")
    if body["ok"]:
        check(isinstance(body.get("data"), dict) and not body["data"].get("truncated"),
              "missing or truncated result data")
    else:
        check(all(isinstance(body.get(k), str) and body[k].strip() for k in ("code", "message", "fix")),
              f"incomplete error: {body}")
    return body


def success(body):
    check(body["ok"], str(body))
    return body["data"]


class Client:
    def __init__(self, rpc, title):
        self.rpc = rpc
        self.title = title
        self.identity = None
        rpc.request("initialize", dict(protocolVersion="2025-06-18", capabilities={},
                                       clientInfo=dict(name="Z7T3", version="1")))
        rpc.request("notifications/initialized", {}, notify=True)
        self.schemas = {}
        params = {}
        while True:
            page = rpc.request("tools/list", params)
            self.schemas.update((t["name"], t["inputSchema"]) for t in page["tools"])
            if not page.get("nextCursor"):
                break
            params = {"cursor": page["nextCursor"]}
        self.status()

    def props(self, tool):
        if tool not in self.schemas:
            raise Skip(f"{tool} absent from tools/list")
        return self.schemas[tool].get("properties", {})

    def need(self, tool, *keys):
        missing = set(keys) - self.props(tool).keys()
        if missing:
            raise Skip(f"{tool} lacks {sorted(missing)}")

    def invoke(self, tool, args, limit=None):
        result = self.rpc.request("tools/call", dict(name=tool, arguments=args), limit)
        payload = payload_of(result)
        if payload.get("code") != "STILL_RUNNING":
            return unpack(result), result.get("content", [])
        # Never enqueue a status check, retry, or clean up while the outcome is unknown.
        op = None
        try:
            op = payload["data"]["operationId"]
            check(isinstance(op, str) and op.strip() and result.get("isError") is True
                  and payload.get("ok") is False and "do not retry" in payload["fix"].lower(),
                  f"invalid STILL_RUNNING: {payload}")
            deadline = time.monotonic() + self.rpc.timeout
            while time.monotonic() < deadline:
                poll = self.rpc.request("tools/call", dict(name="get_operation", arguments=dict(operationId=op)),
                                        min(5, max(.01, deadline-time.monotonic())))
                data = success(unpack(poll))
                check(data["operationId"] == op, f"wrong operation: {data}")
                if data["status"] == "done":
                    final = data["result"]
                    check(final.get("code") != "STILL_RUNNING", "nonterminal result")
                    return unpack(dict(structuredContent=final, isError=not final["ok"])), poll.get("content", [])
                check(data["status"] == "running", str(data))
                time.sleep(.25)
            raise Stop("poll deadline reached")
        except Exception as exc:
            self.rpc.stopped = True
            raise Stop(f"{tool} operation {op}: {exc}, do not retry") from exc

    def status(self, limit=None):
        try:
            s = success(self.invoke("revit_status", {}, limit)[0])
            title = self.title
            check(title and "ZGTEST" in title and s["activeDocument"] == title,
                  f"unsafe active title {s.get('activeDocument')!r}, expected {title!r} containing ZGTEST")
            docs = s["documents"]
            matches = [d for d in docs if title.casefold() in (
                d["title"].casefold(), (d.get("path") or "").replace("\\", "/").split("/")[-1].casefold())]
            check(s.get("documentCount", len(docs)) == len(docs) and len(matches) == 1
                  and matches[0]["title"] == title and matches[0].get("isActive") is True
                  and sum(d.get("isActive") is True for d in docs) == 1,
                  "ambiguous/inactive document or incomplete revit_status")
            check(s.get("permissionProfile") == "Full", "Full permission required for cleanup")
            identity = (s.get("pid"), s.get("startedUtc"), matches[0].get("path"))
            check(self.identity in (None, identity), "session or target changed")
            self.identity = identity
            return s
        except Exception as exc:
            self.rpc.stopped = True
            raise Stop(f"safety check: {exc}") from exc

    def raw(self, tool, limit=None, probe=(), **args):
        self.need(tool, "document", *(args.keys() - set(probe)))
        args["document"] = self.title
        missing = set(self.schemas[tool].get("required", [])) - args.keys()
        if "ids" in probe:
            missing.discard("elementIds")
        if missing:
            raise Skip(f"{tool} requires {sorted(missing)}")
        self.status()
        try:
            body, blocks = self.invoke(tool, args, limit)
            if body.get("code") in ("COMMIT_PENDING", "TRANSACTION_FAILED"):
                raise Stop(f"{tool} transaction unresolved, inspect the model before proceeding: {body}")
            return body, blocks
        except Stop:
            self.rpc.stopped = True
            raise

    def call(self, tool, **args):
        return success(self.raw(tool, **args)[0])


def decode_png(blob):
    """Return dimensions and unfiltered pixels for non-interlaced 8-bit PNGs."""
    check(blob[:8] == b"\x89PNG\r\n\x1a\n", "bad PNG signature")
    pos = 8
    compressed = bytearray()
    palette = b""
    while True:
        n, tag = struct.unpack_from(">I4s", blob, pos)
        chunk = blob[pos+8:pos+8+n]
        pos += 12 + n
        check(zlib.crc32(tag + chunk) == struct.unpack_from(">I", blob, pos-4)[0], "bad PNG CRC")
        if tag == b"IHDR":
            w, h, depth, kind, comp, filt, interlace = struct.unpack(">IIBBBBB", chunk)
            check(0 < w <= 4096 and 0 < h <= 4096 and depth == 8 and not (comp or filt or interlace),
                  "unsupported PNG header")
            channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[kind]
        elif tag == b"IDAT":
            compressed.extend(chunk)
        elif tag == b"PLTE":
            palette = chunk
        elif tag == b"IEND":
            break
    stride = w * channels
    raw = zlib.decompress(compressed)
    check(len(raw) == h * (stride + 1) and pos == len(blob), "PNG length mismatch")
    prev = bytearray(stride)
    pixels = bytearray()
    for start in range(0, len(raw), stride + 1):
        mode = raw[start]
        check(mode <= 4, "bad PNG filter")
        row = bytearray(raw[start+1:start+1+stride])
        if mode:
            for i in range(stride):
                a = row[i-channels] if i >= channels else 0
                b = prev[i]
                c = prev[i-channels] if i >= channels else 0
                if mode == 4:
                    p = a + b - c
                    delta = min((a, b, c), key=lambda v: abs(p-v))
                else:
                    delta = (0, a, b, (a+b)//2)[mode]
                row[i] = (row[i] + delta) & 255
        if kind == 3:
            for index in row:
                check(3*index+3 <= len(palette), "invalid palette index")
                pixels.extend(palette[3*index:3*index+3])
        else:
            pixels.extend(row)
        prev = row
    return w, h, bytes(pixels)


def compare_png(full, region, width):
    for w, h, pixels in (full, region):
        check(w == width and h > 1, f"unexpected image size {w}x{h}")
        step = len(pixels) // (w*h)
        check(pixels != pixels[:step] * (w*h), "blank capture")
    check(full != region, "region has identical decoded pixels to full view")


CASES = {}


def case(name, *tools):
    def add(fn):
        CASES[name] = (fn, tools)
        return fn
    return add


class Fixture:
    def __init__(self, client, index):
        self.c = client
        self.x = 500000 + index * 30000
        self.z = 0
        self.name = "ZGTEST_" + uuid.uuid4().hex[:10]
        self.owned = set()
        self.recover = set()
        self.restore = None
        self.baseline = None
        self.checks = []

    def point(self, x=0, y=0, z=0):
        return [self.x+x, 500000+y, self.z+z]

    def nearby(self):
        d = self.c.call("find_elements", bboxMinMm=self.lo, bboxMaxMm=self.hi)
        check(len(d["items"]) == d["total"], "incomplete test-area inventory")
        return {e["id"] for e in d["items"]}

    def category_ids(self, category):
        ids = set()
        args = dict(category=category)
        while True:
            page = self.c.call("find_elements", **args)
            ids.update(e["id"] for e in page["items"])
            if not page.get("nextCursor"):
                check(len(ids) == page["total"], f"incomplete {category} inventory")
                return ids
            check(page["items"] and args.get("cursor") != page["nextCursor"], "stalled inventory")
            args["cursor"] = page["nextCursor"]

    def unchanged(self, tool, args, *, preview=False, code=None, watch=(), categories=()):
        # Circuits and view-specific annotations can lack a model bounding box.
        def snapshot():
            return (self.nearby(), [self.category_ids(c) for c in categories],
                    [self.get(i) for i in watch])

        before = snapshot()
        body, _ = self.c.raw(tool, **args, dry_run=preview)
        after = snapshot()
        check(before == after, f"{tool} changed area, category inventory or watched elements: {body}")
        if preview:
            data = success(body)
            check(data.get("dryRun") is True, f"unmarked preview: {body}")
            for eid in data.get("ids", []):
                if eid not in watch:
                    check(not self.exists(eid), f"{tool} left preview id {eid}")
            return data
        check(not body["ok"] and (code is None or body["code"] == code)
              and body["code"] not in ("REVIT_BUSY", "CANCELLED", "TOOL_ERROR", "TRANSACTION_FAILED"),
              f"unexpected {tool} outcome: {body}")
        return body

    def setup(self, tools):
        for spec in ("delete_elements document elementIds dry_run", "get_element document id",
                     "find_elements document bboxMinMm bboxMaxMm", *tools):
            self.c.need(*spec.split())
        levels = self.c.call("model_summary")["levels"]
        if not levels:
            raise Skip("requires a project level")
        self.level = min(levels, key=lambda l: abs(l["elevationMm"]))
        self.z = self.level["elevationMm"]
        self.lo, self.hi = self.point(-3000, -3000, -5000), self.point(18000, 12000, 12000)
        self.baseline = self.nearby()
        if self.baseline:
            raise Skip(f"occupied test area near {self.point()}")

    def get(self, eid):
        e = self.c.call("get_element", id=eid)
        check(e["id"] == eid, f"wrong element returned for {eid}")
        # Revit enumerates connectors in no fixed order, even between two plain reads.
        for conn in e.get("mepConnectors") or []:
            conn.get("connectedElementIds", []).sort()
        (e.get("mepConnectors") or []).sort(key=lambda conn: conn["id"])
        return e

    def exists(self, eid):
        body, _ = self.c.raw("get_element", id=eid)
        if body["ok"]:
            check(body["data"]["id"] == eid, "unexpected id")
            return True
        check(body["code"] == "NOT_FOUND", str(body))
        return False

    def track(self, data):
        for key in ("ids", "segmentIds", "fittingIds", "tagIds", "planViewIds", "newIds",
                    "id", "stairId", "stairsId", "teeId", "circuitId", "fittingId", "newPipeId"):
            values = data.get(key)
            if values is not None:
                for eid in values if isinstance(values, list) else [values]:
                    check(type(eid) is int and eid > 0 and eid != self.level["id"], "invalid creation id")
                    self.owned.add(eid)
        return data

    def make(self, tool, **args):
        if tool == "create_pipes":
            self.recover.update(("Pipes", "Pipe Fittings"))
        elif tool == "create_ducts":
            self.recover.update(("Ducts", "Duct Fittings"))
        return self.track(self.c.call(tool, **args))

    def wall(self, closed=False):
        pts = [self.point(), self.point(6000)]
        if closed:
            pts += [self.point(6000, 4000), self.point(0, 4000)]
        d = self.make("create_walls", levelId=self.level["id"], pointsMm=pts, closed=closed)
        check(len(d["ids"]) == (4 if closed else 1), "wrong wall count")
        eid = d["ids"][0]
        check(eid in self.nearby() and self.get(eid)["category"] == "Walls", "missing test wall")
        return eid

    def plan(self):
        view = self.make("create_view", kind="floor_plan", level=self.level["name"], name=self.name)["id"]
        check(self.get(view)["name"] == self.name, "plan not created")
        return view

    def activate(self, view):
        if self.restore is None:
            self.restore = self.c.status()["activeView"]["id"]
        self.c.call("open_view", id=view)
        for _ in range(25):
            if self.c.status()["activeView"]["id"] == view:
                return
            time.sleep(.15)
        raise AssertionError(f"view {view} never became active")

    def cleanup(self):
        if self.restore is not None and self.c.status()["activeView"]["id"] != self.restore:
            self.activate(self.restore)
        if self.baseline == set() and self.recover:
            # A failed route can leave segments without returning their IDs.
            # Only recover geometry wholly inside the previously empty test area.
            for eid in self.nearby() - self.owned:
                e = self.get(eid)
                box = e.get("bboxMm")
                if e["category"] in self.recover and box:
                    if all(self.lo[i] < box["min"][i] <= box["max"][i] < self.hi[i] for i in range(3)):
                        self.owned.add(eid)
        live = [i for i in sorted(self.owned) if self.exists(i)]
        if live:
            self.c.call("delete_elements", elementIds=live, dry_run=False)
            remaining = [i for i in live if self.exists(i)]
            check(not remaining, f"cleanup failed for {remaining}")
        if self.baseline == set():
            leftover = self.nearby()
            check(not leftover, f"unreported elements remain near {self.point()}: {leftover}")


def neighbors(element):
    return {i for c in element["mepConnectors"] if c["isConnected"] for i in c["connectedElementIds"]}


def connector(element, point):
    found = [c for c in element["mepConnectors"] if math.dist(c["originMm"], point) < 1]
    check(len(found) == 1, f"missing connector at {point}")
    return found[0]["id"]


def pipe(f, *pts, **kwargs):
    return f.make("create_pipes", pointsMm=list(pts), diameterMm=100, **kwargs)["segmentIds"]


@case("01_modal", "create_pipes pointsMm diameterMm dry_run")
def modal(f):
    # Aim for overlapping takeoffs. A synchronous fitting rejection is inconclusive.
    f.recover.update(("Pipes", "Pipe Fittings"))
    pts = [f.point(), f.point(3000), f.point(3000, 10), f.point(6000, 10)]
    results = []
    for preview in (True, False):
        body, _ = f.c.raw("create_pipes", pointsMm=pts, diameterMm=100, dry_run=preview)
        f.c.status(5)
        if body["ok"] and not preview:
            f.track(body["data"])
        left = f.nearby()
        check(not left, f"dry_run={preview} left elements {left}")
        results.append(body)
    if all(b.get("code") in ("NO_FITTING", "INVALID_GEOMETRY") for b in results):
        raise Skip(f"fixture rejected before commit: {results}")
    check(all(not b["ok"] and b["code"] == "REVIT_FAILURE" and "nothing was changed" in b["fix"].lower()
              for b in results), f"commit failure not demonstrated: {results}")


@case("02_open", "open_view id", "create_view", "create_walls", "find_elements inActiveView")
def open_view(f):
    wall = f.wall()
    view = f.plan()
    f.activate(view)
    items = f.c.call("find_elements", inActiveView=True, bboxMinMm=f.point(-500, -500, -500),
                     bboxMaxMm=f.point(7000, 500, 3500))["items"]
    check(wall in {e["id"] for e in items}, "test wall missing from active plan")


@case("03_duct", "create_ducts pointsMm size")
def duct(f):
    d = f.make("create_ducts", pointsMm=[f.point(), f.point(4000), f.point(4000, 4000)], size="300x200")
    check(d.get("ductType") and d.get("typeChosenAutomatically") is True, "missing automatic duct type")
    a, b = d["segmentIds"]
    elbow, = d["fittingIds"]
    check({a, b, elbow} <= f.nearby() and {a, b} <= neighbors(f.get(elbow))
          and all(elbow in neighbors(f.get(i)) for i in (a, b)), "missing connected duct elbow")


def check_route(f, body, args):
    d = f.track(success(body))
    errors, disconnected = [], []
    for label, side, index in (("start", "from", 0), ("end", "to", -1)):
        eid = args[side+"Id"]
        stub = next(c for c in f.get(eid)["mepConnectors"] if c["id"] == args[side+"Connector"])
        leg = f.get(d["segmentIds"][index])
        tip = min(leg["mepConnectors"], key=lambda c: math.dist(c["originMm"], stub["originMm"]))
        adjacent = set(stub["connectedElementIds"])
        peers = set(tip["connectedElementIds"])
        direct = leg["id"] in adjacent and eid in peers
        via = any({eid, leg["id"]} <= neighbors(f.get(i)) for i in adjacent & peers & set(d["fittingIds"]))
        connected = stub["isConnected"] and tip["isConnected"] and (direct or via)
        gap = 0 if via else math.dist(stub["originMm"], tip["originMm"])
        if not connected:
            disconnected.append(f"{label} gap {gap:.2f} mm")
            if not any(label in w.lower() and "connect" in w.lower() for w in body.get("warnings", [])):
                errors.append(f"missing {label} warning")
        reported = d.get(label+"GapMm")
        if (d.get(label+"Connected") is not connected or type(reported) not in (int, float)
                or not (reported >= 0 and abs(reported-gap) <= .03)):
            errors.append(f"{label} expected connected={connected}, gap={gap:.2f}, "
                          f"got {d.get(label+'Connected')}, {reported}")
    for suffix, issues in (("honesty", errors), ("connection", disconnected)):
        f.checks.append(dict(case=suffix, result="FAIL" if issues else "PASS", detail=", ".join(issues)))
    return d


def route(f, duct=False, override=False, offset=0, imperial=False, invalid=False):
    a, b = f.point(2000), f.point(8000, offset)
    creation = "create_ducts" if duct else "create_pipes"
    key = "ductType" if duct else "pipeType"
    size = "304.8x254" if duct else "100"
    stubs = [f.make(creation, pointsMm=pts, size=size) for pts in ([f.point(), a], [b, f.point(10000, offset)])]
    left, right = [d["segmentIds"][0] for d in stubs]
    source, target = f.get(left), f.get(right)
    before = f.nearby()  # Revit adds a Center Line element to each pipe.
    args = dict(fromId=left, toId=right, fromConnector=connector(source, a),
                toConnector=connector(target, b))
    if override:
        body, _ = f.c.raw("route_between", **args, **{key: f.name})
        if body["ok"]:
            f.track(body["data"])
        check(not body["ok"] and body["code"] == "TYPE_NOT_FOUND" and f.nearby() == before,
              f"unknown {key} ignored or partially committed: {body}")
        args[key] = stubs[0][key]
    if imperial:
        args["size"] = '12"x10"'
    if invalid:
        args["size"] = "invalid-size"
        body, _ = f.c.raw("route_between", dry_run=True, **args)
        check(f.nearby() == before, "route preview created elements")
        check(not body["ok"] and "size" in str(body).lower(), "preview accepted invalid size")
        return
    body, _ = f.c.raw("route_between", **args)
    d = check_route(f, body, args)
    mid, = d["segmentIds"]
    segment = f.get(mid)
    check(mid in f.nearby() and segment["location"]["lengthMm"] > 5900, "short or missing route")
    check(d.get(key) == stubs[0][key] and d.get("typeChosenAutomatically") is False
          and segment["typeId"] == source["typeId"],
          "wrong inherited or explicit route type")
    if imperial:
        check(len(segment["mepConnectors"]) == 2, "cannot verify imperial size")
        for c in segment["mepConnectors"]:
            sizes = [float(v) for v in re.findall(r"\d+(?:\.\d+)?", c["sizeMm"].replace(",", "."))]
            check(len(sizes) == 2 and math.dist(sizes, [304.8, 254]) < .3, f"wrong inch conversion {sizes}")


@case("04_snap", "route_between fromConnector toConnector", "create_pipes")
def snap(f):
    route(f, offset=2)


@case("04_duct_type", "route_between ductType", "create_ducts")
def duct_type(f):
    route(f, duct=True, override=True)


@case("04_pipe_type", "route_between pipeType", "create_pipes")
def pipe_type(f):
    route(f, override=True)


@case("04_inches", "route_between size", "create_ducts")
def inches(f):
    route(f, duct=True, imperial=True)


def room_tag(f, tool):
    # Keep category-wide tagging isolated from existing rooms.
    level = f.make("create_levels", levels=[dict(name=f.name, elevationMm=f.z+6000)],
                   createPlanViews=True)["levels"][0]
    view = level["planViewId"]
    check(view and f.exists(view), "missing private floor plan")
    f.level = level
    f.z = level["elevationMm"]
    f.wall(True)
    room, = f.make("create_rooms", levelId=f.level["id"], rooms=[
        dict(pointMm=f.point(3000, 2000), name=f.name)])["ids"]
    check(f.get(room)["category"] == "Rooms", "room missing")
    tags_before = f.category_ids("OST_RoomTags")
    if tool == "tag_elements":
        args = dict(category="Rooms")
    else:
        args = dict(roomIds=[room])
        # A view cannot tag itself. Exercise the all-failed path with an existing id.
        failure = f.unchanged("tag_elements", dict(viewId=view, elementIds=[view]), code="TAG_FAILED",
                              categories=["OST_RoomTags"], watch=[room])
        check(str(view) in str(failure) or "reason" in str(failure).lower() or "view" in failure["message"].lower(),
              f"missing tag failure reasons: {failure}")
        opts = dict(categories=["OST_RoomTags"], watch=[room])
        preview = f.unchanged(tool, dict(viewId=view, **args), preview=True, **opts)
        check(len(preview.get("tagIds", preview.get("ids", []))) == 1, "empty room tag preview")
        f.unchanged(tool, dict(viewId=view, roomIds=[room], tagType=f.name), **opts)
    d = f.make(tool, viewId=view, **args)
    tags = d.get("tagIds", d.get("ids", []))
    check(len(tags) == 1 and f.get(tags[0])["category"] == "Room Tags", f"room tag missing: {d}")
    if tool == "create_room_tags":
        again = f.c.call(tool, viewName=f.get(view)["name"], retag=False)
        check(again.get("tagIds", again.get("ids")) == [] and
              f.category_ids("OST_RoomTags") == tags_before | set(tags), "duplicate room tag")
    return tags[0]


@case("05_rooms", "tag_elements category viewId", "create_rooms", "create_levels createPlanViews", "create_walls")
def rooms(f):
    room_tag(f, "tag_elements")


@case("purge_preview", "purge_unused_family_types category familyName dry_run", "tag_elements category viewId",
      "create_rooms", "create_levels createPlanViews", "create_walls")
def purge_preview(f):
    tag = room_tag(f, "tag_elements")
    e = f.get(tag)
    check(e["family"] and e["typeId"], "missing room tag family information")
    body, _ = f.c.raw("purge_unused_family_types", category=e["category"], familyName=e["family"], dry_run=True)
    check(f.get(tag)["typeId"] == e["typeId"] and f.exists(e["typeId"]), "purge preview changed model")
    if not body["ok"]:
        check(body["code"] == "IN_USE" and str(tag) in json.dumps(body), f"missing protected tag id: {body}")
        return
    preview = success(body)
    check(preview.get("dryRun") is True and preview["purgedCount"] == len(preview["types"])
          and e["typeId"] not in {t["id"] for t in preview["types"]} and tag not in preview["ids"],
          "purge includes a live room tag or its type")


@case("06_capture", "view_capture viewId widthPx regionMinMm regionMaxMm", "create_view", "create_walls")
def capture(f):
    wall = f.wall(True)
    view = f.plan()

    full = capture_png(f, view)
    region = capture_png(f, view, regionMinMm=f.point(-500, -500, -100), regionMaxMm=f.point(3500, 2000, 3500))
    compare_png(full, region, 640)
    check(full == capture_png(f, view) and f.exists(wall), "temporary crop persisted")


def capture_png(f, view, **kwargs):
    body, content = f.c.raw("view_capture", viewId=view, widthPx=640, **kwargs)
    data = success(body)
    block, = [b for b in content if b["type"] == "image" and b["mimeType"] == "image/png"]
    blob = base64.b64decode(block["data"], validate=True)
    check(len(blob) == data["imageBytes"] and data["viewId"] == view, "wrong PNG metadata")
    return decode_png(blob)


def active_crop(f, view):
    check(f.c.status()["activeView"]["id"] == view, "active view changed")
    resource = f.c.rpc.request("resources/read", {"uri": "revit://view/active"})
    data = success(json.loads(resource["contents"][0]["text"]))
    check(data["id"] == view, "wrong crop resource")
    return data["cropActive"], data["cropBoxMm"]


def scope_value(view):
    return next((p["value"] for p in view["instanceParameters"] if p["name"] == "Scope Box"), None)


@case("07_scope", "crop_view viewId bboxMinMm bboxMaxMm paddingMm detachScopeBox",
      "view_capture viewId widthPx regionMinMm regionMaxMm", "set_parameters", "open_view", "create_view", "create_walls")
def scope(f):
    boxes = f.c.call("find_elements", category="OST_VolumeOfInterest")["items"]
    if not boxes:
        raise Skip("requires a scope box in the project")
    box = boxes[0]["id"]
    f.wall()
    view = f.plan()
    f.c.call("set_parameters", updates=[dict(id=view, name="VIEWER_VOLUME_OF_INTEREST_CROP", value=box)])
    check(str(box) in str(scope_value(f.get(view))), "scope box assignment not confirmed")
    f.activate(view)
    before = active_crop(f, view)
    lo, hi = f.point(-500, -500, -100), f.point(7500, 4500, 3500)
    args = dict(viewId=view, bboxMinMm=lo, bboxMaxMm=hi, paddingMm=0)
    original = scope_value(f.get(view))
    body, _ = f.c.raw("crop_view", **args)
    check(not body["ok"] and body["code"] == "SCOPE_BOX_CONTROLS_CROP"
          and f.get(box)["name"] in body["message"] and active_crop(f, view) == before
          and scope_value(f.get(view)) == original, f"unclear refusal or partial crop: {body}")
    region = dict(regionMinMm=lo, regionMaxMm=f.point(3500, 2000, 3500))
    scoped = capture_png(f, view, **region)
    check(active_crop(f, view) == before and scope_value(f.get(view)) == original,
          "region capture changed scope or crop")
    f.c.call("crop_view", **args, detachScopeBox=True)
    active, bounds = active_crop(f, view)
    value = scope_value(f.get(view))
    check(active and value in (None, "", "-1", "None") and
          all(math.dist(bounds[k][:2], pt[:2]) <= 5 for k, pt in (("min", lo), ("max", hi))),
          f"scope still controls crop or wrong bounds: {value}, {bounds}")
    compare_png(capture_png(f, view), scoped, 640)
    check(scoped == capture_png(f, view, **region), "scope changed the requested region")


def symbol(f, category):
    args = dict(category=category, inPlace=False)
    while True:
        d = f.c.call("list_loaded_families", **args)
        for fam in d["families"]:
            if fam["category"] == category and fam["placementType"] == "OneLevelBased" and fam["types"]:
                return fam["types"][0]["id"]
        if not d.get("nextCursor"):
            raise Skip(f"requires loaded OneLevelBased {category} family")
        args["cursor"] = d["nextCursor"]


@case("08_plumbing", "place_mep_equipment typeId pointMm", "list_loaded_families")
def plumbing(f):
    tid = symbol(f, "Plumbing Equipment")
    eid = f.make("place_mep_equipment", typeId=tid, pointMm=f.point(), levelId=f.level["id"])["id"]
    e = f.get(eid)
    check(e["category"] == "Plumbing Equipment" and e["typeId"] == tid and eid in f.nearby(),
          "wrong plumbing equipment or position")


@case("09_stairs", "create_stairs baseLevelId topLevelId widthMm startMm direction landing turn dry_run", "create_levels")
def stairs(f):
    stair_run(f, False)


@case("09_landing", "create_stairs baseLevelId topLevelId widthMm startMm direction landing turn dry_run", "create_levels")
def landing(f):
    stair_run(f, True)


def stair_run(f, landing):
    top = f.make("create_levels", levels=[dict(name=f.name, elevationMm=f.z+3000)])["levels"][0]
    args = dict(baseLevelId=f.level["id"], topLevelId=top["id"], startMm=f.point(), widthMm=1200,
                direction=0 if landing else [1, 0, 0], landing=landing)
    if landing:
        args["turn"] = "left"
    opts = dict(categories=["OST_Stairs", "OST_StairsRailing"])
    f.unchanged("create_stairs", dict(args, topLevelId=f.level["id"]), **opts)
    preview = f.unchanged("create_stairs", args, preview=True, **opts)
    created = f.make("create_stairs", **args)
    for d in (preview, created):
        check(len(d["runIds"]) == 1 + landing and len(d["landingIds"]) == int(landing)
              and d["stairsId"] in d["ids"], f"wrong stair parts: {d}")
        check(d["treadMm"] > 0 and d["risers"] > 1 and abs(d["risers"]*d["riserMm"]-3000) < 5,
              f"invalid stair dimensions: {d}")
    check(created["railingIds"], f"no railings: {created}")  # Revit adds them after the scope commits.
    e = f.get(created["stairsId"])
    check(e["category"] == "Stairs" and e["bboxMm"]["max"][2] >= f.z+2900
          and e["bboxMm"]["min"][2] <= f.z+200, "no stair spanning both levels")
    for key in ("runIds", "landingIds", "railingIds"):
        check(all(f.exists(i) for i in created[key]), f"missing {key}")


@case("10_tee", "create_pipes", "tee_into headerId branchPointMm branchId dry_run")
def tee(f):
    tee_run(f, False)


@case("10_duct_tee", "create_ducts", "tee_into headerId branchPointMm branchId dry_run")
def duct_tee(f):
    tee_run(f, True)


def tee_run(f, duct):
    tool, size = ("create_ducts", "300x200") if duct else ("create_pipes", "100")
    # The template's "Default" pipe type has no tee in its routing preferences.
    kind = {} if duct else dict(pipeType="Pipe Types: Standard")

    def segment(a, b):
        eid, = f.make(tool, pointsMm=[a, b], size=size, **kind)["segmentIds"]
        return eid

    header = segment(f.point(), f.point(8000))
    branch = f.point(4000, 4000)
    watch = [header]
    for x in (1, 7999):
        err = f.unchanged("tee_into", dict(headerId=header, branchPointMm=f.point(x, 4000)), watch=watch)
        check(re.search(r"[0-9].*mm", str(err), re.I), f"no free length near end: {err}")
    parallel = segment(f.point(2000, -1500), f.point(6000, -1500))
    err = f.unchanged("tee_into", dict(headerId=header, branchId=parallel), watch=[header, parallel])
    check(re.search("angle|90|perpendicular|parallel|orthogonal", str(err), re.I), f"unclear angle error: {err}")
    args = dict(headerId=header)
    if duct:
        args["branchPointMm"] = branch
    else:
        args["branchId"] = segment(branch, f.point(4000))
        watch.append(args["branchId"])
    preview = f.unchanged("tee_into", args, preview=True, watch=watch)
    d = f.make("tee_into", **args)
    for result in (preview, d):
        check(result["teeId"] in result["ids"] and len(set(result["headerIds"])) in ((1, 2) if duct else (2,))
              and result["branchId"] == args.get("branchId", result["branchId"]), f"wrong tee result: {result}")
    headers = set(d["headerIds"])
    fitting = f.get(d["teeId"])
    runs = headers | {d["branchId"]}
    check(header in headers and len(runs) == len(headers)+1 and runs <= neighbors(fitting)
          and fitting["category"] == ("Duct Fittings" if duct else "Pipe Fittings")
          and all(d["teeId"] in neighbors(f.get(i)) for i in runs), f"missing tee/tap connections: {d}")
    # One mm inside the left header at the fitting, including unsplit takeoffs.
    left = min(headers, key=lambda i: f.get(i)["bboxMm"]["min"][0])
    loc = f.get(left)["location"]
    x = min(f.x+4000, max(loc["startMm"][0], loc["endMm"][0])) - f.x - 1
    err = f.unchanged("tee_into", dict(headerId=left, branchPointMm=f.point(x, -1000)),
                      watch=sorted(runs | {d["teeId"]}))
    check(re.search(r"[0-9].*mm", str(err), re.I), f"no free length near fitting: {err}")


@case("11_ids", "delete_elements elementIds", "create_walls")
def alias(f):
    wall = f.wall()
    f.c.call("delete_elements", probe=("ids",), ids=[wall], dry_run=False)
    check(not f.exists(wall) and not f.nearby(), "ids alias did not delete wall")


@case("11_room_tags", "create_room_tags viewId viewName roomIds tagType retag dry_run",
      "tag_elements viewId elementIds dry_run", "create_rooms", "create_levels createPlanViews", "create_walls")
def room_tags(f):
    room_tag(f, "create_room_tags")


@case("11_room_tag_type", "create_room_tags viewId roomIds tagType retag", "create_rooms", "create_levels createPlanViews",
      "create_walls", "list_loaded_families")
def room_tag_type(f):
    fams = f.c.call("list_loaded_families", category="Room Tags")["families"]
    names = [(fam["name"], t["name"], t["id"]) for fam in fams for t in fam["types"]]
    if len(names) < 2:
        raise Skip("requires two room tag types")
    room_tag(f, "create_room_tags")
    view = f.c.call("get_element", id=f.level["planViewId"])["id"]
    room, = [e["id"] for e in f.c.call("find_elements", category="Rooms", bboxMinMm=f.point(-500, -500, -500),
                                       bboxMaxMm=f.point(7000, 5000, 5000))["items"]]
    family, name, tid = names[-1]
    tag, = f.make("create_room_tags", viewId=view, roomIds=[room], tagType=f"{family}: {name}", retag=True)["tagIds"]
    check(f.get(tag)["typeId"] == tid, "requested room tag type not used")


@case("10_no_tee", "create_pipes pipeType", "tee_into headerId branchPointMm")
def no_tee(f):
    header, = f.make("create_pipes", pointsMm=[f.point(), f.point(8000)], size="100",
                     pipeType="Pipe Types: Default")["segmentIds"]
    body, _ = f.c.raw("tee_into", headerId=header, branchPointMm=f.point(4000, 3000))
    if body["ok"]:
        f.track(body["data"])
        raise Skip("this template's Default pipe type has a tee")
    check(body["code"] == "NO_FITTING" and "Routing Preferences" in body["fix"] and "Standard" in body["fix"], str(body))


@case("timestamp_text", "create_walls", "set_parameters updates")
def timestamp_text(f):
    wall = f.wall()
    text = "2026-12-26T12:00:00Z"
    f.c.call("set_parameters", updates=[dict(id=wall, name="ALL_MODEL_INSTANCE_COMMENTS", value=text)])
    check(any(p["value"] == text for p in f.get(wall)["instanceParameters"]), "date-like text refused or altered")


@case("11_circuit", "assign_circuit elementIds panelId systemType dry_run", "create_walls", "place_fixtures", "list_loaded_families")
def circuit(f):
    tid = symbol(f, "Electrical Fixtures")
    eid = f.make("place_fixtures", typeId=tid, levelId=f.level["id"], pointMm=f.point(2000, 3000))["id"]
    opts = dict(watch=[eid], categories=["OST_ElectricalCircuit"])
    args = dict(elementIds=[eid], systemType="Power")
    before = f.category_ids("OST_ElectricalCircuit")
    wall = f.wall()
    failure = f.unchanged("assign_circuit", dict(elementIds=[eid, wall]),
                          watch=[eid, wall], categories=opts["categories"])
    check(str(wall) in str(failure), f"unidentified invalid circuit member: {failure}")
    preview = f.unchanged("assign_circuit", args, preview=True, **opts)
    # An existing non-panel id must fail even if circuit creation has already run.
    f.unchanged("assign_circuit", dict(args, panelId=f.level["id"]), **opts)
    d = f.make("assign_circuit", **args)
    for result in (preview, d):
        check(result["circuitId"] in result["ids"] and "circuitNumber" in result and "panel" in result,
              f"incomplete circuit: {result}")
    cid = d["circuitId"]
    check(f.category_ids("OST_ElectricalCircuit") == before | {cid} and f.exists(cid)
          and eid in f.nearby(), "missing or extra circuit")
    # Unpanelled circuits need not have an assigned circuit number.
    failure = f.unchanged("assign_circuit", args, watch=[eid, cid], categories=opts["categories"])
    check(str(eid) in str(failure), f"missing already-circuited fixture id: {failure}")


@case("dry_run", "create_walls dry_run")
def dry_run(f):
    body = f.c.call("create_walls", levelId=f.level["id"], pointsMm=[f.point(), f.point(6000)], dry_run=True)
    left = f.nearby()
    f.owned.update(left.intersection(body.get("ids", [])))
    check(body.get("dryRun") is True and len(body["ids"]) == 1 and not left, "preview leaked or did no work")
    wall = f.wall()
    f.c.call("delete_elements", elementIds=[wall])
    check(f.exists(wall) and wall in f.nearby(), "default delete preview removed wall")


@case("misspelled_argument", "create_walls")
def misspelled(f):
    wall = f.wall()
    body, _ = f.c.raw("delete_elements", elementIds=[wall], dry_run=True,
                      probe=("dry_rnu",), dry_rnu=True)
    check(f.exists(wall) and not body["ok"] and body["code"] == "INVALID_PARAMS"
          and "dry_rnu" in body["message"] and "dry_run" in str(body), str(body))


@case("partial_parameters", "create_walls", "set_parameters updates")
def partial(f):
    wall = f.wall()
    updates = [dict(id=wall, name=k, value=f.name) for k in ("ALL_MODEL_INSTANCE_COMMENTS", f.name)]
    body, _ = f.c.raw("set_parameters", updates=updates)
    values = f.get(wall)["instanceParameters"]
    check(not any(p["value"] == f.name for p in values), "valid edit committed beside invalid edit")
    check(not body["ok"] and f.name in str(body) and "nothing" in body["fix"].lower(),
          f"missing per-parameter error or rollback guidance: {body}")


@case("allow_partial", "create_walls", "set_parameters updates allowPartial")
def allow_partial(f):
    wall = f.wall()
    updates = [dict(id=wall, name=k, value=f.name) for k in ("ALL_MODEL_INSTANCE_COMMENTS", f.name)]
    data = f.c.call("set_parameters", updates=updates, allowPartial=True)
    check(data["updatedCount"] == data["errorCount"] == 1 and f.name in str(data["errors"])
          and any(p["value"] == f.name for p in f.get(wall)["instanceParameters"]), str(data))


@case("branch", "create_pipes", "size_and_slope slopePercent")
def branch(f):
    center = f.point(4000)
    ids = [pipe(f, center, tip)[0] for tip in (f.point(), f.point(8000), f.point(4000, 4000))]
    before = [f.get(i)["location"] for i in ids]
    body, _ = f.c.raw("size_and_slope", elementIds=ids, slopePercent=1)
    check(before == [f.get(i)["location"] for i in ids] and not body["ok"]
          and body["code"] == "AMBIGUOUS_RUN", str(body))


@case("slope", "create_pipes", "size_and_slope slopePercent")
def slope(f):
    a, = pipe(f, f.point(), f.point(4000))
    b, = pipe(f, f.point(0, 3000, 1000), f.point(4000, 3000, 1000))
    f.c.call("size_and_slope", elementIds=[a, b], slopePercent=1)
    for i, z in ((a, f.z), (b, f.z+1000)):
        loc = f.get(i)["location"]
        check(abs(loc["startMm"][2]-z) < 1 and abs(loc["endMm"][2]-z-40) < 1,
              f"independent start displaced or wrong 1% slope: {loc}")


@case("route_preview", "route_between size dry_run", "create_pipes")
def route_preview(f):
    route(f, invalid=True)


@case("route_endpoints", "route_between", "create_pipes")
def endpoints(f):
    route(f)


@case("route_rollback", "route_between fromConnector toConnector", "create_pipes")
def route_rollback(f):
    # Each stub has one connector that points away from the intended route.
    a, b = f.point(), f.point(8000)
    inner_a, inner_b = f.point(2000), f.point(6000)
    left, = pipe(f, a, inner_a)
    right, = pipe(f, inner_b, b)
    source, target = f.get(left), f.get(right)
    for start, end in ((a, b), (a, inner_b), (inner_a, b)):
        args = dict(fromId=left, toId=right, fromConnector=connector(source, start),
                    toConnector=connector(target, end))
        f.unchanged("route_between", args, code="INVALID_GEOMETRY", watch=[left, right])


@case("id_range", "create_walls")
def id_range(f):
    wall = f.wall()
    body, _ = f.c.raw("delete_elements", elementIds=[wall, 2**63], dry_run=True)
    check(f.exists(wall) and not body["ok"] and (body["code"] == "INVALID_ID" or
                                                 body["code"] == "INVALID_PARAMS" and "64-bit range" in body["message"]),
          f"invalid id dropped or preview committed: {body}")


@case("slope_on_duct", "create_ducts", "size_and_slope slopePercent")
def no_op(f):
    eid, = f.make("create_ducts", size="300x200", pointsMm=[f.point(), f.point(4000)])["segmentIds"]
    before = f.get(eid)["location"]
    body, _ = f.c.raw("size_and_slope", elementIds=[eid], slopePercent=2)
    check(f.get(eid)["location"] == before and not body["ok"] and body["code"] == "INVALID_ELEMENT",
          f"duct-only slope changed geometry or returned wrong error: {body}")


@case("notification", "create_walls", "set_parameters updates document")
def notification(f):
    wall = f.wall()
    f.c.status()
    args = dict(document=f.c.title, updates=[dict(id=wall, name="ALL_MODEL_INSTANCE_COMMENTS", value=f.name)])
    f.c.rpc.request("tools/call", dict(name="set_parameters", arguments=args), notify=True)
    check(all(p["value"] != f.name for p in f.get(wall)["instanceParameters"]),
          "id-less tools/call silently edited the wall")


def run_case(client, name, rows):
    fn, tools = CASES[name]
    f = Fixture(client, list(CASES).index(name))
    result, detail = "PASS", ""
    try:
        f.setup(tools)
        fn(f)
    except Skip as exc:
        result, detail = "SKIP", str(exc)
    except Stop as exc:
        client.rpc.stopped = True
        result, detail = "FAIL", str(exc)
    except Exception as exc:
        result, detail = "FAIL", f"{type(exc).__name__}: {exc}"
    if not client.rpc.stopped:
        try:
            f.cleanup()
        except Exception as exc:
            result, detail = "FAIL", f"{detail} cleanup failed: {exc}"
            client.rpc.stopped = True
    if client.rpc.stopped and f.baseline == set():
        detail += f" | inspect ids {sorted(f.owned)} at {f.point()}"
    rows.append(dict(case=name, result=result, detail=detail))
    for row in f.checks:
        rows.append(dict(row, case=name+"_"+row["case"]))


def fake_png(crop, mode=0):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag+data))

    header = struct.pack(">IIBBBBB", 3, 2, 8, 0, 0, 0, 0)
    # Grayscale rows [1,2,4], [1,2,4] or [1,2,5]. Hand-coded filter residuals.
    rows = [(1, 2, 4), (1, 1, 2), (0, 0, 0), (1, 1, 1), (0, 0, 0)]
    a, b, c = rows[mode]
    raw = bytes([0, 1, 2, 4, mode, a, b, c+int(crop)])
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")


def fake_server(scenario):
    title = "sample" if scenario == "unmarked" else "ZGTEST sample"
    wall = False
    writes = 0
    polls = 0
    schemas = {
        "revit_status": "", "model_summary": "", "find_elements": "bboxMinMm bboxMaxMm",
        "get_element": "id", "create_walls": "pointsMm levelId closed dry_run",
        "delete_elements": "elementIds dry_run", "create_pipes": "diameterMm pointsMm dry_run",
        "get_operation": "operationId",
        "view_capture": "viewId widthPx regionMinMm regionMaxMm",
    }
    if scenario == "missing":
        schemas["delete_elements"] = "dry_run"
    for line in sys.stdin.buffer:
        msg = json.loads(line)
        if "id" not in msg:
            continue
        method, params = msg["method"], msg["params"]
        if method == "initialize":
            result = {"protocolVersion": "2025-06-18"}
        elif method == "tools/list":
            result = {"tools": [dict(name=n, inputSchema=dict(properties=dict.fromkeys(
                ["document"]+keys.split(), {}))) for n, keys in schemas.items()]}
        else:
            name, args = params["name"], params["arguments"]
            body = None
            content = []
            if name == "get_operation":
                check(args == {"operationId": "abc"} and writes == 1, "wrong poll or repeated write")
                polls += 1
                data = dict(operationId="abc", status="running" if polls == 1 else "done")
                if scenario == "lost":
                    data["status"] = "not_found"
                elif polls == 2:
                    data["result"] = dict(ok=True, data=dict(ids=[2]), summary="created", warnings=[])
            elif name == "revit_status":
                doc = dict(title=title, isActive=scenario != "inactive")
                data = dict(activeDocument="Other" if scenario == "wrong" or (scenario == "switch" and writes)
                            else title, documents=[doc, doc] if scenario == "duplicate" else [doc],
                            permissionProfile="Model" if scenario == "permission" else "Full", writes=writes)
            elif name == "model_summary":
                data = {"levels": [dict(id=1, elevationMm=0)]}
            elif name == "find_elements":
                data = dict(items=[dict(id=2)] if wall else [], total=int(wall))
            elif name == "get_element":
                data = dict(id=2, category="Walls")
                if scenario == "modal_leak":
                    data.update(category="Pipes", bboxMm=dict(min=[500000, 499950, -50],
                                                              max=[503000, 500050, 50]))
                if not wall:
                    body = dict(ok=False, code="NOT_FOUND", message="gone", fix="verify id")
            elif name == "view_capture":
                png = fake_png("regionMinMm" in args, args["viewId"])
                data = dict(imageBytes=len(png))
                content.append(dict(type="image", mimeType="image/png", data=base64.b64encode(png).decode()))
            else:
                writes += 1
                check(args["document"] == title, "missing pinned document")
                if scenario == "hang":
                    time.sleep(10)
                if scenario == "busy":
                    body = dict(ok=False, code="REVIT_BUSY", message="busy", fix="inspect")
                if name == "create_walls":
                    wall = not args.get("dry_run") or scenario == "leak"
                    data = dict(ids=[2], dryRun=args.get("dry_run", False))
                elif name == "delete_elements":
                    if not args.get("dry_run", True) and not (scenario == "lie" and "ids" in args):
                        wall = False
                    data = {}
                elif name == "create_pipes":
                    if scenario == "modal_leak":
                        wall = True
                    body = dict(ok=False, code="REVIT_FAILURE", message="opposite direction",
                                fix="Nothing was changed. Lengthen the leg.")
                else:
                    raise ValueError(name)
                if scenario in ("late", "lost") and name == "create_walls":
                    body = dict(ok=False, code="STILL_RUNNING", message="still running",
                                fix="Do NOT retry", data=dict(operationId="abc"))
            if body is None:
                body = dict(ok=True, data=data, summary="fake", warnings=[])
            content.insert(0, dict(type="text", text=json.dumps(body)))
            result = dict(content=content, isError=not body["ok"])
            if scenario != "text":
                result["structuredContent"] = body
        print(json.dumps(dict(jsonrpc="2.0", id=msg["id"], result=result)), flush=True)


def test_route_reports():
    def port(x, other=None):
        return dict(id=1, originMm=[x, 0, 0], isConnected=other is not None,
                    connectedElementIds=[] if other is None else [other])

    f = Fixture(None, 0)
    f.level = {"id": 1}
    ports = {2: [port(0, 3)], 3: [port(0, 2), port(100)], 4: [port(102)]}
    f.get = lambda i: dict(id=i, mepConnectors=ports[i])
    args = dict(fromId=2, toId=4, fromConnector=1, toConnector=1)
    for claimed, gap, expected in [(False, 2, "PASS"), (True, 0, "FAIL"), (False, 0, "FAIL")]:
        data = dict(segmentIds=[3], fittingIds=[], startConnected=True, startGapMm=0,
                    endConnected=claimed, endGapMm=gap)
        f.checks.clear()
        check_route(f, dict(ok=True, data=data, warnings=["Route end endpoint was not connected"]), args)
        check({r["case"]: r["result"] for r in f.checks} == {"honesty": expected, "connection": "FAIL"},
              str(f.checks))


def test_rollback_checks():
    class FakeWrite:
        changed = False

        def raw(self, tool, dry_run):
            self.changed = True
            if dry_run:
                return dict(ok=True, data=dict(dryRun=True, ids=[42])), []
            return dict(ok=False, code="TAG_FAILED"), []

    for preview in (False, True):
        for leak in ("none", "area", "category", "geometry", "id"):
            if leak == "id" and not preview:
                continue
            client = FakeWrite()
            f = Fixture(client, 0)
            f.nearby = lambda: {1, 2, 3} if client.changed and leak == "area" else {1, 2}
            f.category_ids = lambda category: {42} if client.changed and leak == "category" else set()
            f.get = lambda eid: dict(id=eid, moved=client.changed and leak == "geometry")
            f.exists = lambda eid: eid == 42 and leak == "id"
            try:
                f.unchanged("test", {}, preview=preview, watch=[1], categories=["tags"],
                            code="TAG_FAILED")
            except AssertionError:
                if leak == "none":
                    raise
            else:
                check(leak == "none", f"missed {leak} leak, preview={preview}")


def self_test():
    rows = []
    try:
        test_rollback_checks()
        rows.append(dict(case="self_rollback", result="PASS", detail=""))
    except Exception as exc:
        rows.append(dict(case="self_rollback", result="FAIL", detail=repr(exc)))
    try:
        test_route_reports()
        rows.append(dict(case="self_route", result="PASS", detail=""))
    except Exception as exc:
        rows.append(dict(case="self_route", result="FAIL", detail=repr(exc)))
    for scenario, case_name, expected in [
        ("inactive", "11_ids", "blocked"), ("wrong", "11_ids", "blocked"),
        ("duplicate", "11_ids", "blocked"), ("permission", "11_ids", "blocked"),
        ("unmarked", "11_ids", "blocked"), ("switch", "11_ids", "FAIL"),
        ("missing", "11_ids", "SKIP"), ("lie", "11_ids", "FAIL"),
        ("leak", "dry_run", "FAIL"), ("text", "dry_run", "PASS"),
        ("ok", "11_ids", "PASS"), ("modal", "01_modal", "PASS"),
        ("modal_leak", "01_modal", "FAIL"),
        ("late", "11_ids", "PASS"), ("lost", "11_ids", "FAIL"),
        ("busy", "11_ids", "FAIL"), ("hang", "11_ids", "FAIL"), ("png", "", "PASS")
    ]:
        rpc = RPC([sys.executable, "-B", __file__, "--fake-server", scenario], 5)
        result, detail = "PASS", ""
        try:
            try:
                client = Client(rpc, "sample" if scenario == "unmarked" else "ZGTEST sample")
            except Stop as exc:
                check(expected == "blocked" and rpc.serial == 4 and "safety check" in str(exc), str(exc))
            else:
                check(expected != "blocked", "unsafe session accepted")
                if scenario == "png":
                    def image(mode, crop):
                        args = dict(viewId=mode, widthPx=3)
                        if crop:
                            args.update(regionMinMm=[0]*3, regionMaxMm=[1]*3)
                        body, blocks = client.raw("view_capture", **args)
                        success(body)
                        return decode_png(base64.b64decode(blocks[1]["data"]))
                    full = image(0, False)
                    for mode in range(5):
                        check(image(mode, False) == full, f"filter {mode}")
                        compare_png(full, image(mode, True), 3)
                    for other, width in ((full, 3), (image(1, True), 4)):
                        try:
                            compare_png(full, other, width)
                        except AssertionError:
                            continue
                        raise AssertionError("bad PNG comparison accepted")
                else:
                    if scenario == "hang":
                        rpc.timeout = .4
                    outcomes = []
                    run_case(client, case_name, outcomes)
                    row = outcomes[0]
                    check(row["result"] == expected and row["case"] == case_name, str(row))
                    check(rpc.stopped == (scenario in ("busy", "hang", "switch", "lost")), str(row))
                    if scenario == "late":
                        check(client.status()["writes"] == 2, "unexpected retry")
                    if scenario in ("lie", "leak", "modal_leak"):
                        check(not client.call("find_elements")["items"], "failure cleanup left a wall")
                    if scenario == "missing":
                        check(client.status()["writes"] == 0, "wrote before SKIP")
                    if scenario == "hang":
                        check("timed out" in row["detail"], str(row))
        except Exception as exc:
            result, detail = "FAIL", repr(exc)
        finally:
            rpc.close()
        rows.append(dict(case="self_"+scenario, result=result, detail=detail))
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--list", action="store_true")
    parser.add_argument("--only", help="comma-separated case names")
    parser.add_argument("--expect-title")
    parser.add_argument("--shim", type=Path, default=Path(os.environ.get("LOCALAPPDATA", "")) /
                        "ZG-MCP" / "bin" / "zg-mcp.exe")
    parser.add_argument("--timeout", type=float, default=90)
    parser.add_argument("--json", type=Path)
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--fake-server", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.fake_server:
        fake_server(args.fake_server)
        return 0
    names = list(CASES) if args.only is None else [n.strip() for n in args.only.split(",")]
    if set(names) - CASES.keys():
        parser.error(f"unknown cases {sorted(set(names)-CASES.keys())}, use --list")
    if args.list:
        for name in names:
            print(name, *CASES[name][1], sep="  ")
        return 0
    if args.self_test:
        rows = self_test()
    else:
        if not args.expect_title or "ZGTEST" not in args.expect_title:
            parser.error("live runs require --expect-title containing ZGTEST")
        if not math.isfinite(args.timeout) or args.timeout <= 0:
            parser.error("--timeout must be positive and finite")
        rows = []
        rpc = None
        try:
            rpc = RPC([str(args.shim.resolve())], args.timeout)
            client = Client(rpc, args.expect_title)
            for name in names:
                print(f"Running {name}", flush=True)
                run_case(client, name, rows)
                if rpc.stopped:
                    break
        except Exception as exc:
            rows.append(dict(case="preflight", result="FAIL", detail=str(exc)))
        finally:
            if rpc:
                rpc.close()
    print(f"{'CASE':<24} RESULT  DETAIL")
    for row in rows:
        print("{case:<24} {result:<7} {detail}".format(**row))
    print("  ".join(f"{k} {sum(r['result'] == k for r in rows)}" for k in ("PASS", "FAIL", "SKIP")))
    if args.json:
        args.json.write_text(json.dumps(rows, indent=2)+"\n", encoding="utf-8")
    return int(any(r["result"] == "FAIL" for r in rows))


if __name__ == "__main__":
    sys.exit(main())
