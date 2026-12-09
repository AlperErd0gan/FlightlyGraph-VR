#!/usr/bin/env python3
"""Builds every day of Jan 2020 - Aug 2025 that is not built yet, 16 at a time, through the build Lambda.

    aws login --profile flightly
    python3 aws/backfill.py backfill.log        # progress goes to the log file; safe to run again

Skips days already in built/. A day that fails is tried twice and then listed in the log; 8 failures in a row
stop the run (login expired?). Needs the stack from aws/deploy.sh and the 68 raw Flights files in raw/.
About 55 days a minute (roughly 35 minutes for everything), and about $2 once.
"""
import datetime, json, os, subprocess, sys, tempfile, threading, time
from concurrent.futures import ThreadPoolExecutor

LOG = sys.argv[1]
B = os.environ.get("BUCKET", "flightly-lake-2938138ags")
ENV = {**os.environ, "AWS_PROFILE": "flightly", "AWS_REGION": "eu-north-1", "AWS_MAX_ATTEMPTS": "1"}
lock = threading.Lock()
stats = {"ok": 0, "failed": 0, "consecutive": 0, "skipped": 0}
stop = threading.Event()

def log(text):
    with lock:
        with open(LOG, "a") as f:
            f.write(f"{time.strftime('%H:%M:%S')} {text}\n")

def aws(*args, timeout=120):
    return subprocess.run(["aws", *args], env=ENV, capture_output=True, text=True, timeout=timeout)

fn = aws("cloudformation", "list-stack-resources", "--stack-name", "flightly-live", "--query",
         "StackResourceSummaries[?LogicalResourceId=='Build'].PhysicalResourceId", "--output", "text").stdout.strip()
built = {line.split()[-1][:-5] for line in aws("s3", "ls", f"s3://{B}/built/").stdout.splitlines()
         if line.split() and line.split()[-1].endswith(".json") and len(line.split()[-1]) == 15}
days, d = [], datetime.date(2020, 1, 1)
while d <= datetime.date(2025, 8, 31):
    if d.isoformat() not in built:
        days.append(d.isoformat())
    d += datetime.timedelta(days=1)
log(f"to build: {len(days)} (already built: {len(built)})")

def build(day):
    if stop.is_set():
        return
    for attempt in (1, 2):
        out = tempfile.NamedTemporaryFile(delete=False)
        out.close()
        try:
            r = aws("lambda", "invoke", "--function-name", fn, "--cli-read-timeout", "400", "--cli-binary-format",
                    "raw-in-base64-out", "--payload", json.dumps({"month": day[:7], "day": day}),
                    "--query", "FunctionError", "--output", "text", out.name, timeout=420)
            ok = r.returncode == 0 and r.stdout.strip() == "None"
            detail = (r.stderr.strip()[:150] if r.returncode else open(out.name).read()[:150]).replace("\n", " ")
        except subprocess.TimeoutExpired:
            ok, detail = False, "timeout"
        finally:
            os.unlink(out.name)
        if ok:
            with lock:
                stats["ok"] += 1
                stats["consecutive"] = 0
                n = stats["ok"] + stats["failed"]
            if n % 25 == 0:
                log(f"progress {n}/{len(days)} ok={stats['ok']} failed={stats['failed']}")
            return
        time.sleep(3)
    with lock:
        stats["failed"] += 1
        stats["consecutive"] += 1
        if stats["consecutive"] >= 8:
            stop.set()
    log(f"FAILED {day}: {detail}")

with ThreadPoolExecutor(16) as pool:
    list(pool.map(build, days))
log(f"== done ok={stats['ok']} failed={stats['failed']} stopped={stop.is_set()}")
