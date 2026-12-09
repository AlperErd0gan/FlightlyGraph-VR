"""Feed Lambda (behind a function URL): where every flight is at this moment.

Reads built/<day>.json (written by the build Lambda; ?day=YYYY-MM-DD, default built/latest.json) and answers a GET with the
x-feed-token header in the shape Assets/Scripts/LiveFlights.cs reads. Nothing runs between
requests: the replay clock comes from the current time.
?t=SECONDS plays that second of the day instead of the clock (Unity then owns the clock: rewind, pause,
speed). ?days lists the built days: {"days": ["2025-08-29", ...]}.
A ?day that is not built, in a month that has built days, is built on demand: the feed claims it with
a marker (built/<day>.state.json, written only if absent), starts the build Lambda without waiting and
answers {"time": null, "positions": [], "state": "building"}; Unity asks again every few seconds.
?track=FLIGHT_ID answers with that flight's path up to now instead (asked when an aircraft is selected). With SPEED 1 the replayed time of day
is the current UTC time of day; SPEED 60 plays a minute of traffic per second.
"""
import datetime
import hmac
import json
import os
import re
import time

import stream_replay as sr

DAY = re.compile(r"\d{4}-\d{2}-\d{2}")
DAYS_KEPT = 3           # built days held in memory
CHECK_SECONDS = 60      # how often a warm function looks for a newer build
# All Unity reads (LiveFlights; origin / destination for StreamGraph); nothing else leaves AWS.
FIELDS = ("flight_id", "origin", "destination", "lat", "lon", "fl", "hdg")
_s3 = None
_cache = {}             # day (or "latest") -> {"etag", "data", "checked"}
MAX_ID = 64
STALE_SECONDS = 300         # a build running longer than this has died
RETRY_FAILED_SECONDS = 600  # a failed day is not tried again sooner
_lam = None
_months = {"at": 0.0, "value": set()}


def s3():
    global _s3
    if _s3 is None:
        import boto3
        _s3 = boto3.client("s3")
    return _s3


def lam():
    global _lam
    if _lam is None:
        import boto3
        _lam = boto3.client("lambda")
    return _lam


def missing(e):
    return getattr(e, "response", {}).get("Error", {}).get("Code") in ("404", "NoSuchKey", "NotFound")


def read_marker(day):
    try:
        return json.loads(s3().get_object(Bucket=os.environ["BUCKET"], Key=f"built/{day}.state.json")["Body"].read())
    except Exception as e:
        if not missing(e):
            raise
        return None


def available_months(now):
    """Months that have a built day: the months with raw data (the feed never looks under raw/)."""
    if _months["value"] and now - _months["at"] < CHECK_SECONDS:
        return _months["value"]
    _months.update(at=now, value={d[:7] for d in built_days()})
    return _months["value"]


def request_build(day, now):
    """Starts the build of `day` unless one is under way or failed lately; returns the state to report."""
    if day[:7] not in available_months(now):
        return "unavailable"
    marker = read_marker(day)
    if marker:
        age = now - marker.get("at", 0)
        if marker.get("state") == "building" and age < STALE_SECONDS:
            return "building"
        if marker.get("state") == "failed" and age < RETRY_FAILED_SECONDS:
            return "failed"
    args = {"Bucket": os.environ["BUCKET"], "Key": f"built/{day}.state.json",
            "Body": json.dumps({"state": "building", "at": int(now)}).encode()}
    if marker is None:
        args["IfNoneMatch"] = "*"       # two requests at once: only one gets to start the build
    try:
        s3().put_object(**args)
    except Exception as e:
        if getattr(e, "response", {}).get("Error", {}).get("Code") in ("PreconditionFailed", "ConditionalRequestConflict"):
            return "building"
        raise
    lam().invoke(FunctionName=os.environ["BUILD_FUNCTION"], InvocationType="Event",
                 Payload=json.dumps({"month": day[:7], "day": day}).encode())
    return "building"


def flights(now, day="latest"):
    """The built file of `day` (kept between requests), or None when it has not been built."""
    entry = _cache.setdefault(day, {"etag": None, "data": None, "checked": 0.0})
    if entry["data"] is not None and now - entry["checked"] < CHECK_SECONDS:
        return entry["data"]
    bucket = os.environ["BUCKET"]
    key = f"built/{day}.json"
    try:
        etag = s3().head_object(Bucket=bucket, Key=key)["ETag"]
        if etag != entry["etag"]:
            data = json.loads(s3().get_object(Bucket=bucket, Key=key)["Body"].read())
            data["flights"] = [f for f in data["flights"] if len(f.get("t", [])) >= 2]
            data["byId"] = {str(f["id"]): f for f in data["flights"]}
            entry.update(etag=etag, data=data)
    except Exception as e:
        if not missing(e):
            raise
        entry.update(etag=None, data=None)
    entry["checked"] = now
    while len(_cache) > DAYS_KEPT:                  # the oldest asked day goes
        del _cache[next(iter(_cache))]
    return entry["data"]


def built_days():
    """The days that have been built (built/YYYY-MM-DD.json), oldest first."""
    days, token = [], None
    while True:
        args = {"Bucket": os.environ["BUCKET"], "Prefix": "built/"}
        if token:
            args["ContinuationToken"] = token
        page = s3().list_objects_v2(**args)
        for item in page.get("Contents", []):
            name = item["Key"][len("built/"):-len(".json")]
            if item["Key"].endswith(".json") and DAY.fullmatch(name):
                days.append(name)
        token = page.get("NextContinuationToken")
        if not token:
            return sorted(days)


def replay_time(data, now, speed, at=None):
    length = min(86400, data["durationSec"])
    return int(at if at is not None else now * speed) % length


def snapshot(data, now, speed, at=None):
    t = replay_time(data, now, speed, at)
    events = sr.events_at(data["flights"], data["startEpoch"], t)
    return {"time": sr.iso(data["startEpoch"] + t), "positions": [{k: e[k] for k in FIELDS} for e in events]}


def handler(event, context):
    sent = (event.get("headers") or {}).get("x-feed-token", "")
    if not hmac.compare_digest(sent.encode(), os.environ["TOKEN"].encode()):
        return {"statusCode": 403, "body": "forbidden"}
    now = time.time()
    query = event.get("queryStringParameters") or {}
    if "days" in query:
        return {"statusCode": 200, "headers": {"Content-Type": "application/json", "Cache-Control": "no-store"},
                "body": json.dumps({"days": built_days()}, separators=(",", ":"))}
    day = query.get("day", "latest")
    if day != "latest":
        try:
            if not DAY.fullmatch(day):
                raise ValueError
            datetime.date.fromisoformat(day)
        except ValueError:
            return {"statusCode": 400, "body": "day must be YYYY-MM-DD"}
    at = query.get("t")
    if at is not None:
        try:
            at = int(at)
        except ValueError:
            return {"statusCode": 400, "body": "t must be whole seconds"}
        if not 0 <= at < 10 * 86400:
            return {"statusCode": 400, "body": "t out of range"}
    data = flights(now, day)
    speed = float(os.environ.get("SPEED", "1"))
    wanted = query.get("track")
    state = request_build(day, now) if data is None and day != "latest" and wanted is None else None
    if wanted is None:
        reply = snapshot(data, now, speed, at) if data else {"time": None, "positions": []}
        if state:
            reply["state"] = state
    elif data:
        wanted = wanted[:MAX_ID]
        reply = sr.track_reply(data["byId"].get(wanted), wanted, data["startEpoch"], replay_time(data, now, speed, at))
    else:
        reply = {"time": None, "flight_id": wanted[:MAX_ID], "lat": [], "lon": [], "fl": []}
    return {"statusCode": 200, "headers": {"Content-Type": "application/json", "Cache-Control": "no-store"},
            "body": json.dumps(reply, separators=(",", ":"))}
