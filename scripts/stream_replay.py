#!/usr/bin/env python3
"""Replay flights as a simulated live stream of position events (TASKS B41).

Input: data/processed/flights_ectrl.json (build_flight_sim.py; EUROCONTROL, licensed)
or --synthetic flights made from the public OpenFlights graph (nodes.json, edges.json).

Every --step simulated seconds each flight under way emits one event (positions are
interpolated between the path points), one JSON object:
  flight_id, origin, destination, operator, aircraft_type, event_time (UTC),
  lat, lon, fl (flight level), hdg (degrees from true north)

Sinks (any combination):
  --out FILE|-     JSON lines
  --serve PORT     http://127.0.0.1:PORT/positions: latest position of every flight
                   under way (read by Assets/Scripts/LiveFlights.cs; the local stand-in
                   for Lambda + DynamoDB + API)
  --kinesis NAME   Amazon Kinesis data stream (needs boto3 and aws/deploy.sh up;
                   NOT TESTED against AWS)

Examples:
  python scripts/stream_replay.py --synthetic 1500 --serve 8765
  python scripts/stream_replay.py --start 08:00 --serve 8765
  python scripts/stream_replay.py --synthetic 5 --duration 5 --out -

Licence: events made from flights_ectrl.json are derived EUROCONTROL data. They are
only served on this computer, not sent to Kinesis without --allow-licensed-upload, and a file inside the repository must be named
*_ectrl.jsonl (gitignored).
"""
import argparse
import json
import math
import os
import random
import sys
import threading
import time
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROCESSED = ROOT / "data" / "processed"
LOOPBACK = ("127.0.0.1", "localhost")
EVENTS_PER_RECORD = 20          # Firehose bills small records as 5 KB
RECORDS_PER_PUT = 500           # PutRecords limit


# ------------------------------------------------------------------ flights

def load_flights(path):
    """(startEpoch, flights) from a flights_ectrl.json file."""
    data = json.loads(Path(path).read_text())
    flights = [f for f in data["flights"] if len(f.get("t", [])) >= 2]
    return data["startEpoch"], flights


def _unit(lat, lon):
    p, l = math.radians(lat), math.radians(lon)
    return (math.cos(p) * math.cos(l), math.cos(p) * math.sin(l), math.sin(p))


def _latlon(v):
    x, y, z = v
    return math.degrees(math.atan2(z, math.hypot(x, y))), math.degrees(math.atan2(y, x))


def bearing(lat1, lon1, lat2, lon2):
    """Initial great-circle course, degrees from true north."""
    p1, p2, dl = math.radians(lat1), math.radians(lat2), math.radians(lon2 - lon1)
    y = math.sin(dl) * math.cos(p2)
    x = math.cos(p1) * math.sin(p2) - math.sin(p1) * math.cos(p2) * math.cos(dl)
    return round(math.degrees(math.atan2(y, x))) % 360


def synthetic_flights(count, nodes, edges, hours=6.0, seed=1, points=24):
    """Invented flights along the graph's routes: great circle, about 750 km/h."""
    rng = random.Random(seed)
    where = {n["id"]: (n["lat"], n["lon"]) for n in nodes}
    routes = [e for e in edges if e["source"] in where and e["target"] in where
              and where[e["source"]] != where[e["target"]]]
    if not routes:
        raise ValueError("no usable routes in the graph")
    weights = [max(e.get("weight", 1), 1) for e in routes]
    flights = []
    for i, edge in enumerate(rng.choices(routes, weights=weights, k=count)):
        a, b = edge["source"], edge["target"]
        if rng.random() < 0.5:
            a, b = b, a
        va, vb = _unit(*where[a]), _unit(*where[b])
        omega = math.acos(max(-1.0, min(1.0, sum(p * q for p, q in zip(va, vb)))))
        if omega < 1e-6 or omega > math.pi - 1e-3:
            continue
        duration = int(omega * 6371.0 / 750.0 * 3600) + 1200
        dep = rng.randrange(-duration // 2, int(hours * 3600))
        cruise = rng.choice((310, 330, 350, 370, 390)) if duration > 3000 else 220
        track = []
        for k in range(points + 1):
            u = k / points
            s0, s1 = math.sin((1 - u) * omega), math.sin(u * omega)
            track.append(_latlon([(s0 * p + s1 * q) / math.sin(omega) for p, q in zip(va, vb)]))
        flights.append({
            "id": f"SIM{i:05d}", "from": a, "to": b, "op": "SIM", "type": "A320",
            "t": [dep + round(duration * k / points) for k in range(points + 1)],
            "lat": [round(p[0], 4) for p in track],
            "lon": [round(p[1], 4) for p in track],
            "fl": [round(cruise * min(1.0, 5 * k / points, 5 * (points - k) / points)) for k in range(points + 1)],
            "hdg": [bearing(*track[min(k, points - 1)], *track[min(k, points - 1) + 1]) for k in range(points + 1)],
        })
    return flights


# ------------------------------------------------------------------ replay

def iso(epoch):
    return datetime.fromtimestamp(epoch, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S")


def state_at(flight, t):
    """(lat, lon, fl, hdg) at `t` seconds, or None when the flight is not in the air."""
    times = flight["t"]
    if t < times[0] or t > times[-1]:
        return None
    lo, hi = 0, len(times) - 1
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if times[mid] <= t:
            lo = mid
        else:
            hi = mid
    fl = flight["fl"]
    if fl[lo] <= 0 and fl[hi] <= 0 and any(v > 0 for v in fl):
        return None             # taxiing
    span = times[hi] - times[lo]
    u = (t - times[lo]) / span if span > 0 else 1.0
    lat = flight["lat"][lo] + (flight["lat"][hi] - flight["lat"][lo]) * u
    dlon = (flight["lon"][hi] - flight["lon"][lo] + 180) % 360 - 180   # short way over the date line
    lon = (flight["lon"][lo] + dlon * u + 180) % 360 - 180
    return round(lat, 4), round(lon, 4), round(fl[lo] + (fl[hi] - fl[lo]) * u), flight["hdg"][lo]


def events_at(flights, start_epoch, t):
    stamp = iso(start_epoch + t)
    events = []
    for f in flights:
        state = state_at(f, t)
        if state is None:
            continue
        lat, lon, fl, hdg = state
        events.append({"flight_id": str(f["id"]), "origin": f.get("from"), "destination": f.get("to"),
                       "operator": f.get("op"), "aircraft_type": f.get("type"), "event_time": stamp,
                       "lat": lat, "lon": lon, "fl": fl, "hdg": hdg})
    return events


def kinesis_records(events, run, tick, size=EVENTS_PER_RECORD):
    """Newline-separated events of one tick, several per record. The partition key
    "run.tick.chunk.chunks" lets the consumer (aws/lambda_stream.py) tell when a tick is complete."""
    chunks = (len(events) + size - 1) // size
    for n in range(chunks):
        chunk = events[n * size:(n + 1) * size]
        yield {"Data": "".join(json.dumps(e, separators=(",", ":")) + "\n" for e in chunk).encode(),
               "PartitionKey": f"{run}.{tick}.{n}.{chunks}"}


# ------------------------------------------------------------------ sinks

class Snapshot:
    """The latest positions as bytes, replaced as a whole on every tick."""

    def __init__(self):
        self.body = b'{"time":null,"positions":[]}'

    def update(self, stamp, step, speed, events):
        self.body = json.dumps({"time": stamp, "step": step, "speed": speed, "positions": events},
                               separators=(",", ":")).encode()


def make_server(host, port, snapshot):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path.split("?")[0] != "/positions":
                self.send_error(404)
                return
            body = snapshot.body
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):   # no request log, no records in logs
            pass

    return ThreadingHTTPServer((host, port), Handler)


def output_allowed(path, licensed):
    """A licensed file inside the repository must have a gitignored name."""
    if not licensed or path == "-":
        return True
    target = Path(path).resolve()
    return ROOT not in target.parents or target.name.endswith("_ectrl.jsonl")


def parse_start(text):
    hours, minutes = text.split(":")
    return int(hours) * 3600 + int(minutes) * 60


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--input", type=Path, default=PROCESSED / "flights_ectrl.json")
    p.add_argument("--synthetic", type=int, default=0, metavar="N", help="N invented flights instead of --input")
    p.add_argument("--nodes", type=Path, default=PROCESSED / "nodes.json", help="graph for --synthetic")
    p.add_argument("--edges", type=Path, default=PROCESSED / "edges.json", help="graph for --synthetic")
    p.add_argument("--start", default="08:00", help="time of day to start the replay at, HH:MM from the window start")
    p.add_argument("--speed", type=float, default=60.0, help="simulated seconds per real second; 0 = no waiting")
    p.add_argument("--step", type=int, default=30, help="simulated seconds between two reports of a flight")
    p.add_argument("--duration", type=float, default=600.0, help="stop after this many real seconds")
    p.add_argument("--out", help="JSON lines file, or - for the screen")
    p.add_argument("--serve", type=int, metavar="PORT")
    p.add_argument("--host", default="127.0.0.1", help="for --serve; other addresses only with --synthetic")
    p.add_argument("--kinesis", metavar="STREAM")
    p.add_argument("--allow-licensed-upload", action="store_true",
                   help="send EUROCONTROL-derived events to AWS (only with EUROCONTROL's permission)")
    args = p.parse_args(argv)

    if not (args.out or args.serve or args.kinesis):
        p.error("choose at least one of --out, --serve, --kinesis")
    if args.step <= 0 or args.duration <= 0 or args.speed < 0:
        p.error("--step and --duration must be positive, --speed not negative")
    licensed = args.synthetic <= 0
    if args.serve and licensed and args.host not in LOOPBACK:
        p.error("licensed data is only served on this computer (127.0.0.1)")
    if args.kinesis and licensed and not args.allow_licensed_upload:
        p.error("licensed data is not uploaded: use --synthetic, or --allow-licensed-upload "
                "once EUROCONTROL has agreed")
    if args.out and not output_allowed(args.out, licensed):
        p.error("licensed events inside the repository need a name ending in _ectrl.jsonl")

    offset = parse_start(args.start)
    if licensed:
        start_epoch, flights = load_flights(args.input)
    else:
        start_epoch = int(datetime(2030, 1, 1, tzinfo=timezone.utc).timestamp())
        flights = synthetic_flights(args.synthetic, json.loads(args.nodes.read_text()),
                                    json.loads(args.edges.read_text()), hours=offset / 3600 + 6)
    end = max(f["t"][-1] for f in flights)
    print(f"{len(flights)} flights, from {iso(start_epoch + offset)} UTC, speed {args.speed:g}x", file=sys.stderr)

    snapshot = Snapshot()
    server = client = out = None
    if args.serve:
        server = make_server(args.host, args.serve, snapshot)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        print(f"serving http://{args.host}:{args.serve}/positions", file=sys.stderr)
    if args.kinesis:
        import boto3            # only needed for this sink: pip install boto3
        client = boto3.client("kinesis", region_name=os.environ.get("AWS_REGION"))
    if args.out:
        out = sys.stdout if args.out == "-" else open(args.out, "w", encoding="utf-8")

    run = int(time.time())       # a restarted replay is newer than the one before
    began = time.monotonic()
    tick = 0
    sent = 0
    try:
        while time.monotonic() - began < args.duration:
            t = offset + tick * args.step
            if t > end:
                break
            events = events_at(flights, start_epoch, t)
            sent += len(events)
            snapshot.update(iso(start_epoch + t), args.step, args.speed, events)
            if out:
                out.writelines(json.dumps(e, separators=(",", ":")) + "\n" for e in events)
            if client:
                records = list(kinesis_records(events, run, tick))
                for i in range(0, len(records), RECORDS_PER_PUT):
                    reply = client.put_records(StreamName=args.kinesis, Records=records[i:i + RECORDS_PER_PUT])
                    if reply.get("FailedRecordCount"):
                        print(f"Kinesis refused {reply['FailedRecordCount']} records", file=sys.stderr)
            tick += 1
            if args.speed > 0:
                time.sleep(max(0.0, began + tick * args.step / args.speed - time.monotonic()))
    except KeyboardInterrupt:
        pass
    finally:
        if server:
            server.shutdown()
        if out and out is not sys.stdout:
            out.close()
    print(f"stopped after {tick} ticks, {sent} events", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
