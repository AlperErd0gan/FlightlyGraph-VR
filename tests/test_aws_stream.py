"""The cloud path without AWS: raw files -> build handler -> flights file -> feed handler."""
import io
import json
import shutil
import sys
import zipfile
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
for folder in ("scripts", "aws", "tests"):
    sys.path.insert(0, str(ROOT / folder))
import lambda_build  # noqa: E402
import lambda_feed  # noqa: E402
import package  # noqa: E402
import stream_replay as sr  # noqa: E402
from test_flight_sim import FLIGHT_HEADER, POINT_HEADER, flight, write_csv_gz  # noqa: E402  (invented flights)


class Missing(Exception):
    response = {"Error": {"Code": "404"}}


class Denied(Exception):
    response = {"Error": {"Code": "403"}}


class Precondition(Exception):
    response = {"Error": {"Code": "PreconditionFailed"}}


class FakeLambda:
    def __init__(self):
        self.calls = []

    def invoke(self, FunctionName, InvocationType, Payload):
        self.calls.append((FunctionName, InvocationType, json.loads(Payload)))


class FakeS3:
    def __init__(self):
        self.objects = {}
        self.gets = 0
        self.error = Missing

    def download_file(self, bucket, key, path):
        Path(path).write_bytes(self.objects[key])

    def upload_file(self, path, bucket, key):
        self.objects[key] = Path(path).read_bytes()

    def head_object(self, Bucket, Key):
        if Key not in self.objects:
            raise self.error()
        return {"ETag": str(hash(self.objects[Key]))}

    def put_object(self, Bucket, Key, Body, IfNoneMatch=None):
        if IfNoneMatch == "*" and Key in self.objects:
            raise Precondition()
        self.objects[Key] = Body

    def list_objects_v2(self, Bucket, Prefix, ContinuationToken=None):
        return {"Contents": [{"Key": k} for k in sorted(self.objects) if k.startswith(Prefix)]}

    def get_object(self, Bucket, Key):
        if Key not in self.objects:
            raise self.error()
        self.gets += 1
        return {"Body": io.BytesIO(self.objects[Key])}


@pytest.fixture
def cloud(monkeypatch):
    fake = FakeS3()
    monkeypatch.setattr(lambda_build, "_s3", fake)
    monkeypatch.setattr(lambda_feed, "_s3", fake)
    monkeypatch.setattr(lambda_feed, "_cache", {})
    monkeypatch.setattr(lambda_feed, "_months", {"at": 0.0, "value": set()})
    monkeypatch.setattr(lambda_feed, "_lam", FakeLambda())
    monkeypatch.setenv("BUILD_FUNCTION", "builder")
    monkeypatch.setenv("BUCKET", "lake")
    monkeypatch.setenv("MONTH", "2025-08")
    monkeypatch.setenv("TOKEN", "secret")
    monkeypatch.setenv("SPEED", "1")
    return fake


def put_raw(cloud, tmp_path):
    names = lambda_build.raw_names("2025-08")
    assert names["--flights"] == "Flights_20250801_20250831.csv.gz"
    write_csv_gz(tmp_path / names["--flights"], FLIGHT_HEADER, [flight("1", "AAAA", "BBBB", "06:30", "08:00")])
    write_csv_gz(tmp_path / names["--points"], POINT_HEADER, [
        ["1", "0", "01-08-2025 06:30:00", "100", "40.0", "20.0"],
        ["1", "1", "01-08-2025 08:00:00", "100", "40.0", "30.0"]])
    (tmp_path / names["--nodes"]).write_text(json.dumps([{"id": "AAAA"}, {"id": "BBBB"}]))
    (tmp_path / names["--edges"]).write_text(json.dumps([{"source": "AAAA", "target": "BBBB"}]))
    for name in names.values():
        cloud.objects[f"raw/{name}"] = (tmp_path / name).read_bytes()


def ask(now, monkeypatch, token="secret", track=None, day=None, t=None):
    monkeypatch.setattr(lambda_feed.time, "time", lambda: now)
    event = {"headers": {"x-feed-token": token}}
    query = {k: v for k, v in (("track", track), ("day", day), ("t", t)) if v is not None}
    if query:
        event["queryStringParameters"] = query
    return lambda_feed.handler(event, None)


SEVEN = 7 * 3600                # 07:00 UTC of any day: seconds since 1970 modulo a day
NOW = 20000 * 86400 + SEVEN


def test_build_then_feed(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    assert json.loads(ask(NOW - 100, monkeypatch)["body"]) == {"time": None, "positions": []}   # not built yet
    result = lambda_build.handler({}, None)
    assert result["built"] == "built/2025-08-01.json" and result["realTracks"] is True
    assert lambda_build.LATEST not in cloud.objects                          # only a "latest" build sets the default
    result = lambda_build.handler({"latest": True}, None)
    assert cloud.objects[lambda_build.LATEST] == cloud.objects[result["built"]]

    body = json.loads(ask(NOW, monkeypatch)["body"])
    assert body["time"] == "2025-08-01T07:00:00"                    # the current time of day, on the built day
    data = json.loads(cloud.objects[lambda_build.LATEST])
    expected = sr.events_at(data["flights"], data["startEpoch"], SEVEN)
    assert body["positions"] == [{k: e[k] for k in lambda_feed.FIELDS} for e in expected]
    assert set(body["positions"][0]) == {"flight_id", "origin", "destination", "lat", "lon", "fl", "hdg"}


def test_feed_keeps_the_file_and_sees_a_new_build(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)
    ask(NOW, monkeypatch)
    ask(NOW + 1, monkeypatch)
    assert cloud.gets == 1
    newer = json.loads(cloud.objects[lambda_build.LATEST])
    newer["flights"] = []
    cloud.objects[lambda_build.LATEST] = json.dumps(newer).encode()
    assert json.loads(ask(NOW + 2, monkeypatch)["body"])["positions"]          # still the cached one
    assert json.loads(ask(NOW + 100, monkeypatch)["body"])["positions"] == []


def test_track_is_the_path_up_to_now(cloud, tmp_path, monkeypatch):
    assert json.loads(ask(NOW, monkeypatch, track="1")["body"])["lat"] == []      # not built yet
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)
    positions = json.loads(ask(NOW + 100, monkeypatch)["body"])["positions"]
    now_at = positions[0]
    body = json.loads(ask(NOW + 100, monkeypatch, track=now_at["flight_id"])["body"])
    assert set(body) == {"time", "flight_id", "lat", "lon", "fl"}
    assert (body["lat"][-1], body["lon"][-1], body["fl"][-1]) == (now_at["lat"], now_at["lon"], now_at["fl"])
    assert len(body["lat"]) == len(body["lon"]) == len(body["fl"]) >= 2
    assert max(body["lon"]) == now_at["lon"]                    # flying east: nothing of what is still to come
    for when, wanted in ((NOW - 3 * 3600, "1"), (NOW, "no-such-flight")):
        reply = ask(when, monkeypatch, track=wanted)
        assert reply["statusCode"] == 200 and json.loads(reply["body"])["lat"] == []
    assert ask(NOW, monkeypatch, token="wrong", track="1")["statusCode"] == 403


def test_a_named_day_reports_done_or_failed(cloud, tmp_path):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"day": "2025-08-01"}, None)
    assert json.loads(cloud.objects["built/2025-08-01.state.json"])["state"] == "done"
    assert lambda_build.LATEST not in cloud.objects
    with pytest.raises(Exception):
        lambda_build.handler({"day": "2025-09-05"}, None)                    # no raw file for September
    marker = json.loads(cloud.objects["built/2025-09-05.state.json"])
    assert marker["state"] == "failed" and marker["error"]


def test_build_without_points_uses_great_circles(cloud, tmp_path):
    put_raw(cloud, tmp_path)
    del cloud.objects["raw/" + lambda_build.raw_names("2025-08")["--points"]]
    result = lambda_build.handler({"latest": True}, None)
    assert result["realTracks"] is False
    assert json.loads(cloud.objects[result["built"]])["pathSources"]["greatCircle"] == 1


def test_feed_plays_the_day_it_is_asked_for(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)
    other = json.loads(cloud.objects[lambda_build.LATEST])
    other["flights"] = []
    cloud.objects["built/2030-01-02.json"] = json.dumps(other).encode()
    assert json.loads(ask(NOW, monkeypatch, day="2025-08-01")["body"])["positions"]
    assert json.loads(ask(NOW, monkeypatch, day="2030-01-02")["body"])["positions"] == []
    assert json.loads(ask(NOW, monkeypatch, day="2031-01-01")["body"]) == {"time": None, "positions": [], "state": "unavailable"}
    for bad in ("../raw/x", "2025-08", "latest.json", "2025-08-01/../x"):
        assert ask(NOW, monkeypatch, day=bad)["statusCode"] == 400
    assert ask(NOW, monkeypatch, token="wrong", day="2025-08-01")["statusCode"] == 403


def test_feed_lists_the_built_days(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    assert json.loads(ask(NOW, monkeypatch, day=None)["body"]) == {"time": None, "positions": []}
    lambda_build.handler({"latest": True}, None)
    cloud.objects["built/not-a-day.json"] = b"x"
    cloud.objects["built/2020-03-04.json"] = b"x"
    monkeypatch.setattr(lambda_feed.time, "time", lambda: NOW)
    reply = lambda_feed.handler({"headers": {"x-feed-token": "secret"}, "queryStringParameters": {"days": ""}}, None)
    assert json.loads(reply["body"]) == {"days": ["2020-03-04", "2025-08-01"]}
    assert lambda_feed.handler({"headers": {}, "queryStringParameters": {"days": ""}}, None)["statusCode"] == 403


def test_unity_can_set_the_replay_time(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)
    early = json.loads(ask(NOW, monkeypatch, t="0")["body"])
    assert early["time"] == "2025-08-01T00:00:00" and early["positions"] == []          # nothing flies at 00:00 here
    seven = json.loads(ask(NOW + 5000, monkeypatch, t=str(SEVEN))["body"])
    assert seven["time"] == "2025-08-01T07:00:00" and seven["positions"]                # the clock is ignored
    flight_id = seven["positions"][0]["flight_id"]
    track = json.loads(ask(NOW + 5000, monkeypatch, t=str(SEVEN), track=flight_id)["body"])
    assert track["time"] == "2025-08-01T07:00:00" and track["lat"]
    for bad in ("x", "-1", "99999999", "1.5"):
        assert ask(NOW, monkeypatch, t=bad)["statusCode"] == 400
    assert json.loads(ask(NOW, monkeypatch, t=str(86400 + SEVEN))["body"])["time"] == "2025-08-01T07:00:00"   # wraps


def ask_day(day, now, monkeypatch, **extra):
    monkeypatch.setattr(lambda_feed.time, "time", lambda: now)
    query = {"day": day, **extra}
    reply = lambda_feed.handler({"headers": {"x-feed-token": "secret"}, "queryStringParameters": query}, None)
    return reply, json.loads(reply["body"]) if reply["statusCode"] == 200 else None


def test_an_unbuilt_day_is_built_on_demand_once(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)                              # 2025-08-01 exists: August is available
    fake = lambda_feed._lam
    reply, body = ask_day("2025-08-15", NOW, monkeypatch)
    assert body == {"time": None, "positions": [], "state": "building"}
    ask_day("2025-08-15", NOW + 1, monkeypatch)
    ask_day("2025-08-15", NOW + 2, monkeypatch)
    assert fake.calls == [("builder", "Event", {"month": "2025-08", "day": "2025-08-15"})]     # one build only
    assert lambda_build.LATEST in cloud.objects
    before = cloud.objects[lambda_build.LATEST]
    # the build dies: after the stale time the next request starts it again
    ask_day("2025-08-15", NOW + lambda_feed.STALE_SECONDS + 10, monkeypatch)
    assert len(fake.calls) == 2
    # a failed day waits before it is tried again
    cloud.objects["built/2025-08-20.state.json"] = json.dumps({"state": "failed", "at": NOW}).encode()
    assert ask_day("2025-08-20", NOW + 5, monkeypatch)[1]["state"] == "failed"
    assert len(fake.calls) == 2
    assert ask_day("2025-08-20", NOW + lambda_feed.RETRY_FAILED_SECONDS + 5, monkeypatch)[1]["state"] == "building"
    assert len(fake.calls) == 3
    assert cloud.objects[lambda_build.LATEST] == before                         # the default day is untouched


def test_on_demand_refuses_what_it_cannot_build(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)
    fake = lambda_feed._lam
    assert ask_day("2019-01-05", NOW, monkeypatch)[1]["state"] == "unavailable"      # a month with no built day
    assert ask_day("2025-09-05", NOW, monkeypatch)[1]["state"] == "unavailable"
    for bad in ("2025-13-45", "2025-02-30", "20250815", "2025-8-15"):
        assert ask_day(bad, NOW, monkeypatch)[0]["statusCode"] == 400
    assert fake.calls == []
    assert "built/2025-09-05.state.json" not in cloud.objects
    # a path request never starts a build
    ask_day("2025-08-16", NOW, monkeypatch, track="1")
    assert fake.calls == []


def test_feed_keeps_only_a_few_days(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({"latest": True}, None)
    for n in range(1, 6):
        cloud.objects[f"built/2030-01-0{n}.json"] = cloud.objects[lambda_build.LATEST]
        ask(NOW, monkeypatch, day=f"2030-01-0{n}")
    assert len(lambda_feed._cache) == lambda_feed.DAYS_KEPT


def test_speed_moves_the_replay_clock():
    data = {"flights": [], "startEpoch": 0, "durationSec": 108000}
    assert lambda_feed.snapshot(data, 86400 * 3 + 90, 1)["time"] == "1970-01-01T00:01:30"
    assert lambda_feed.snapshot(data, 90, 60)["time"] == "1970-01-01T01:30:00"


def test_feed_needs_the_token_and_does_not_hide_errors(cloud, monkeypatch):
    assert ask(NOW, monkeypatch, token="wrong")["statusCode"] == 403
    assert lambda_feed.handler({}, None)["statusCode"] == 403
    cloud.error = Denied
    with pytest.raises(Denied):
        ask(NOW, monkeypatch)


def test_failed_build_is_an_error(cloud, tmp_path, monkeypatch):
    import build_flight_sim
    put_raw(cloud, tmp_path)
    monkeypatch.setattr(build_flight_sim, "main", lambda args: 1)
    with pytest.raises(RuntimeError):
        lambda_build.handler({"latest": True}, None)
    assert lambda_build.LATEST not in cloud.objects and not any(k.startswith("built/") for k in cloud.objects)


def test_feed_package_holds_the_code_and_nothing_else(tmp_path):
    out = tmp_path / "out"
    out.mkdir()
    first = package.make(out, package.FEED_FILES, "feed")
    with zipfile.ZipFile(first) as z:
        assert sorted(z.namelist()) == ["lambda_feed.py", "stream_replay.py"]
    shutil.rmtree(out)
    out.mkdir()
    assert package.make(out, package.FEED_FILES, "feed").name == first.name   # same code, same name
