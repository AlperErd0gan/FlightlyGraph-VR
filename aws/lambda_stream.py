"""Lambda code of the live stream (deployed inline by deploy.sh; keep it under 4096 characters).

consumer: Kinesis -> DynamoDB. A record holds newline-separated events of one tick; its
partition key is "run.tick.chunk.chunks" (scripts/stream_replay.py). The table keeps the
last SLOTS ticks. api: the newest complete tick, in the shape of stream_replay.py --serve.
"""
import base64
import hmac
import json
import os
import time

SLOTS = 8           # ticks kept
KEEP_SECONDS = 120  # a stopped stream disappears after this
_table = None


def table():
    global _table
    if _table is None:
        import boto3
        _table = boto3.resource("dynamodb").Table(os.environ["TABLE"])
    return _table


def consumer(event, context):
    for record in event["Records"]:
        kinesis = record["kinesis"]
        run, tick, chunk, chunks = (int(x) for x in kinesis["partitionKey"].split("."))
        seq = run * 1000000 + tick
        try:
            table().put_item(
                Item={"id": f"{tick % SLOTS}.{chunk}", "seq": seq, "chunks": chunks,
                      "expires": int(time.time()) + KEEP_SECONDS,
                      "data": base64.b64decode(kinesis["data"]).decode()},
                ConditionExpression="attribute_not_exists(id) OR seq <= :s",
                ExpressionAttributeValues={":s": seq})
        except Exception as e:  # an older tick arriving late is dropped
            code = getattr(e, "response", {}).get("Error", {}).get("Code")
            if code != "ConditionalCheckFailedException":
                raise


def latest(items, now):
    ticks = {}
    for item in items:
        if int(item["expires"]) > now:
            ticks.setdefault(int(item["seq"]), []).append(item)
    for seq in sorted(ticks, reverse=True):
        found = ticks[seq]
        if len(found) == int(found[0]["chunks"]):
            positions = [json.loads(line) for item in found for line in item["data"].splitlines() if line]
            return {"time": positions[0]["event_time"] if positions else None, "positions": positions}
    return {"time": None, "positions": []}


def api(event, context):
    sent = (event.get("headers") or {}).get("x-feed-token", "")
    if not hmac.compare_digest(sent.encode(), os.environ["TOKEN"].encode()):
        return {"statusCode": 403, "body": "forbidden"}
    items, more = [], {}
    while True:
        page = table().scan(**more)
        items += page["Items"]
        if "LastEvaluatedKey" not in page:
            break
        more = {"ExclusiveStartKey": page["LastEvaluatedKey"]}
    return {"statusCode": 200, "headers": {"Content-Type": "application/json", "Cache-Control": "no-store"},
            "body": json.dumps(latest(items, time.time()), separators=(",", ":"))}
