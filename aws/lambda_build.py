"""Build Lambda (no public address; run with aws/deploy.sh build).

Downloads the month's raw EUROCONTROL files from s3://BUCKET/raw/, runs the repository's
scripts/build_flight_sim.py on them and writes s3://BUCKET/built/flights_ectrl.json.
"""
import calendar
import os
import tempfile
from pathlib import Path

_s3 = None
OUT = "built/flights_ectrl.json"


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


def handler(event, context):
    import build_flight_sim     # imports pandas

    bucket = os.environ["BUCKET"]
    month = event.get("month") or os.environ["MONTH"]
    day = event.get("day") or "busiest"
    with tempfile.TemporaryDirectory() as tmp:
        args = ["--month", month, "--day", day]
        for option, name in raw_names(month).items():
            path = Path(tmp) / name
            s3().download_file(bucket, f"raw/{name}", str(path))
            args += [option, str(path)]
        out = Path(tmp) / "flights_ectrl.json"
        if build_flight_sim.main(args + ["--out", str(out)]) != 0:
            raise RuntimeError("build_flight_sim failed; see the log")
        s3().upload_file(str(out), bucket, OUT)
        size = out.stat().st_size
    return {"built": OUT, "month": month, "day": day, "bytes": size}
