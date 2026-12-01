"""Feed Lambda (behind a function URL): where every flight is at this moment.

Reads built/flights_ectrl.json (written by the build Lambda) and answers a GET with the
x-feed-token header in the shape Assets/Scripts/LiveFlights.cs reads. Nothing runs between
requests: the replay clock comes from the current time.
?track=FLIGHT_ID answers with that flight's path up to now instead (asked when an aircraft is selected). With SPEED 1 the replayed time of day
is the current UTC time of day; SPEED 60 plays a minute of traffic per second.
"""
import hmac
import json
import os
import time

import stream_replay as sr

KEY = "built/flights_ectrl.json"
CHECK_SECONDS = 60      # how often a warm function looks for a newer build
# All Unity reads (LiveFlights; origin / destination for StreamGraph); nothing else leaves AWS.
FIELDS = ("flight_id", "origin", "destination", "lat", "lon", "fl", "hdg")
_s3 = None
_cache = {"etag": None, "data": None, "checked": 0.0}
MAX_ID = 64


def s3():
    global _s3
    if _s3 is None:
        import boto3
        _s3 = boto3.client("s3")
    return _s3


def flights(now):
    """The built file (kept between requests), or None when it has not been built."""
    if _cache["data"] is not None and now - _cache["checked"] < CHECK_SECONDS:
        return _cache["data"]
    bucket = os.environ["BUCKET"]
    try:
        etag = s3().head_object(Bucket=bucket, Key=KEY)["ETag"]
        if etag != _cache["etag"]:
            data = json.loads(s3().get_object(Bucket=bucket, Key=KEY)["Body"].read())
            data["flights"] = [f for f in data["flights"] if len(f.get("t", [])) >= 2]
            data["byId"] = {str(f["id"]): f for f in data["flights"]}
            _cache.update(etag=etag, data=data)
    except Exception as e:
        if getattr(e, "response", {}).get("Error", {}).get("Code") not in ("404", "NoSuchKey"):
            raise
        _cache.update(etag=None, data=None)
    _cache["checked"] = now
    return _cache["data"]


def replay_time(data, now, speed):
    return int(now * speed) % min(86400, data["durationSec"])


def snapshot(data, now, speed):
    t = replay_time(data, now, speed)
    events = sr.events_at(data["flights"], data["startEpoch"], t)
    return {"time": sr.iso(data["startEpoch"] + t), "positions": [{k: e[k] for k in FIELDS} for e in events]}


def handler(event, context):
    sent = (event.get("headers") or {}).get("x-feed-token", "")
    if not hmac.compare_digest(sent.encode(), os.environ["TOKEN"].encode()):
        return {"statusCode": 403, "body": "forbidden"}
    now = time.time()
    data = flights(now)
    speed = float(os.environ.get("SPEED", "1"))
    wanted = (event.get("queryStringParameters") or {}).get("track")
    if wanted is None:
        reply = snapshot(data, now, speed) if data else {"time": None, "positions": []}
    elif data:
        wanted = wanted[:MAX_ID]
        reply = sr.track_reply(data["byId"].get(wanted), wanted, data["startEpoch"], replay_time(data, now, speed))
    else:
        reply = {"time": None, "flight_id": wanted[:MAX_ID], "lat": [], "lon": [], "fl": []}
    return {"statusCode": 200, "headers": {"Content-Type": "application/json", "Cache-Control": "no-store"},
            "body": json.dumps(reply, separators=(",", ":"))}
