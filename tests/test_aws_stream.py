"""The cloud path without AWS: producer records -> consumer -> table -> api."""
import base64
import json
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "scripts"))
sys.path.insert(0, str(ROOT / "aws"))
import lambda_stream  # noqa: E402
import render  # noqa: E402
import stream_replay as sr  # noqa: E402


class Refused(Exception):
    response = {"Error": {"Code": "ConditionalCheckFailedException"}}


class FakeTable:
    def __init__(self):
        self.items = {}

    def put_item(self, Item, ConditionExpression, ExpressionAttributeValues):
        old = self.items.get(Item["id"])
        if old and old["seq"] > ExpressionAttributeValues[":s"]:
            raise Refused()
        self.items[Item["id"]] = Item

    def scan(self, ExclusiveStartKey=0):    # two pages
        items = list(self.items.values())
        page = {"Items": items[ExclusiveStartKey:ExclusiveStartKey + 2]}
        if ExclusiveStartKey + 2 < len(items):
            page["LastEvaluatedKey"] = ExclusiveStartKey + 2
        return page


@pytest.fixture
def table(monkeypatch):
    fake = FakeTable()
    monkeypatch.setattr(lambda_stream, "_table", fake)
    monkeypatch.setenv("TOKEN", "secret")
    return fake


def records(run, tick, count=45):
    events = [{"flight_id": f"S{i}", "event_time": f"2030-01-01T00:00:{tick:02d}", "lat": 1, "lon": 2,
               "fl": 300, "hdg": 90} for i in range(count)]
    return [{"kinesis": {"partitionKey": r["PartitionKey"], "data": base64.b64encode(r["Data"]).decode()}}
            for r in sr.kinesis_records(events, run, tick)]


def ask(token="secret"):
    return lambda_stream.api({"headers": {"x-feed-token": token}}, None)


def test_api_returns_the_newest_complete_tick(table):
    lambda_stream.consumer({"Records": records(1, 1)}, None)
    lambda_stream.consumer({"Records": records(1, 2)[:2]}, None)     # not complete yet
    body = json.loads(ask()["body"])
    assert (body["time"], len(body["positions"])) == ("2030-01-01T00:00:01", 45)
    lambda_stream.consumer({"Records": records(1, 2)[2:]}, None)
    assert json.loads(ask()["body"])["time"] == "2030-01-01T00:00:02"


def test_late_records_do_not_replace_newer_ones(table):
    lambda_stream.consumer({"Records": records(1, 9)}, None)         # slot 1
    lambda_stream.consumer({"Records": records(1, 1)}, None)         # same slot, older
    assert json.loads(ask()["body"])["time"] == "2030-01-01T00:00:09"
    lambda_stream.consumer({"Records": records(2, 0, count=5)}, None)  # replay restarted
    assert len(json.loads(ask()["body"])["positions"]) == 5


def test_api_needs_the_token(table):
    assert ask("wrong")["statusCode"] == 403
    assert lambda_stream.api({}, None)["statusCode"] == 403
    assert json.loads(ask()["body"]) == {"time": None, "positions": []}


def test_template_contains_the_code_once_per_function():
    text = render.render()
    assert "@CODE@\n" not in text.split("Resources:")[1]
    assert text.count("def consumer(event, context):") == 2
