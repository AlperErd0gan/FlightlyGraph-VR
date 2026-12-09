"""Build Lambda (no public address; run with aws/deploy.sh build).

Downloads the month's raw EUROCONTROL files from s3://BUCKET/raw/, runs the repository's
scripts/build_flight_sim.py on them and writes s3://BUCKET/built/<day>.json (day = YYYY-MM-DD)
and a second copy, built/latest.json, which the feed plays when Unity does not ask for a day.
Without the month's Flight_Points_Actual file in raw/, the paths are great circles with the real
times (build_flight_sim.py --no-points). Event: {"month": "2025-08", "day": "busiest" | "2025-08-29",
"latest": true}. Only an event with "latest" replaces built/latest.json: a day the feed asks for on
demand must not become everyone's default. A build of a named day reports in built/<day>.state.json
(done / failed), which the feed reads.
"""
import calendar
import json
import os
import tempfile
import time
from pathlib import Path

_s3 = None
LATEST = "built/latest.json"


def s3():
    global _s3
    if _s3 is None:
        import boto3
        _s3 = boto3.client("s3")
    return _s3


def raw_names(month):
    """The four input files of `month` (YYYY-MM)."""
    year, number = (int(x) for x in month.split("-"))
    span = f"{year}{number:02d}01_{year}{number:02d}{calendar.monthrange(year, number)[1]}"
    return {"--flights": f"Flights_{span}.csv.gz", "--points": f"Flight_Points_Actual_{span}.csv.gz",
            "--nodes": "nodes_ectrl.json", "--edges": "edges_ectrl.json"}


def exists(bucket, key):
    try:
        s3().head_object(Bucket=bucket, Key=key)
        return True
    except Exception as e:
        if getattr(e, "response", {}).get("Error", {}).get("Code") not in ("404", "NoSuchKey", "NotFound"):
            raise
        return False


def mark(bucket, day, state, error=None):
    body = {"state": state, "at": int(time.time())}
    if error:
        body["error"] = error[:200]
    s3().put_object(Bucket=bucket, Key=f"built/{day}.state.json", Body=json.dumps(body).encode())


def handler(event, context):
    day = event.get("day") or "busiest"
    bucket = os.environ["BUCKET"]
    try:
        result = build(event, bucket, day)
    except Exception as e:
        if day != "busiest":
            mark(bucket, day, "failed", f"{type(e).__name__}: {e}")
        raise
    if day != "busiest":
        mark(bucket, day, "done")
    return result


def build(event, bucket, day):
    import build_flight_sim     # imports pandas

    month = event.get("month") or (day[:7] if day != "busiest" else os.environ["MONTH"])
    with tempfile.TemporaryDirectory() as tmp:
        args = ["--month", month, "--day", day]
        for option, name in raw_names(month).items():
            if option == "--points" and not exists(bucket, f"raw/{name}"):
                args.append("--no-points")      # great-circle paths, real times
                continue
            path = Path(tmp) / name
            s3().download_file(bucket, f"raw/{name}", str(path))
            args += [option, str(path)]
        out = Path(tmp) / "flights_ectrl.json"
        if build_flight_sim.main(args + ["--out", str(out)]) != 0:
            raise RuntimeError("build_flight_sim failed; see the log")
        built_day = json.loads(out.read_text())["day"]
        key = f"built/{built_day}.json"
        s3().upload_file(str(out), bucket, key)
        if event.get("latest"):
            s3().upload_file(str(out), bucket, LATEST)
        size = out.stat().st_size
    return {"built": key, "latest": bool(event.get("latest")), "month": month, "day": built_day, "bytes": size,
            "realTracks": "--no-points" not in args}
