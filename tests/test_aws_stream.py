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

    def get_object(self, Bucket, Key):
        self.gets += 1
        return {"Body": io.BytesIO(self.objects[Key])}


@pytest.fixture
def cloud(monkeypatch):
    fake = FakeS3()
    monkeypatch.setattr(lambda_build, "_s3", fake)
    monkeypatch.setattr(lambda_feed, "_s3", fake)
    monkeypatch.setattr(lambda_feed, "_cache", {"etag": None, "data": None, "checked": 0.0})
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


def ask(now, monkeypatch, token="secret", track=None):
    monkeypatch.setattr(lambda_feed.time, "time", lambda: now)
    event = {"headers": {"x-feed-token": token}}
    if track is not None:
        event["queryStringParameters"] = {"track": track}
    return lambda_feed.handler(event, None)


SEVEN = 7 * 3600                # 07:00 UTC of any day: seconds since 1970 modulo a day
NOW = 20000 * 86400 + SEVEN


def test_build_then_feed(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    assert json.loads(ask(NOW - 100, monkeypatch)["body"]) == {"time": None, "positions": []}   # not built yet
    result = lambda_build.handler({}, None)
    assert result["built"] == lambda_build.OUT

    body = json.loads(ask(NOW, monkeypatch)["body"])
    assert body["time"] == "2025-08-01T07:00:00"                    # the current time of day, on the built day
    data = json.loads(cloud.objects[lambda_build.OUT])
    expected = sr.events_at(data["flights"], data["startEpoch"], SEVEN)
    assert body["positions"] == [{k: e[k] for k in lambda_feed.FIELDS} for e in expected]
    assert set(body["positions"][0]) == {"flight_id", "origin", "destination", "lat", "lon", "fl", "hdg"}


def test_feed_keeps_the_file_and_sees_a_new_build(cloud, tmp_path, monkeypatch):
    put_raw(cloud, tmp_path)
    lambda_build.handler({}, None)
    ask(NOW, monkeypatch)
    ask(NOW + 1, monkeypatch)
    assert cloud.gets == 1
    newer = json.loads(cloud.objects[lambda_build.OUT])
    newer["flights"] = []
    cloud.objects[lambda_build.OUT] = json.dumps(newer).encode()
    assert json.loads(ask(NOW + 2, monkeypatch)["body"])["positions"]          # still the cached one
    assert json.loads(ask(NOW + 100, monkeypatch)["body"])["positions"] == []


def test_track_is_the_path_up_to_now(cloud, tmp_path, monkeypatch):
    assert json.loads(ask(NOW, monkeypatch, track="1")["body"])["lat"] == []      # not built yet
    put_raw(cloud, tmp_path)
    lambda_build.handler({}, None)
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
        lambda_build.handler({}, None)
    assert lambda_build.OUT not in cloud.objects


def test_feed_package_holds_the_code_and_nothing_else(tmp_path):
    out = tmp_path / "out"
    out.mkdir()
    first = package.make(out, package.FEED_FILES, "feed")
    with zipfile.ZipFile(first) as z:
        assert sorted(z.namelist()) == ["lambda_feed.py", "stream_replay.py"]
    shutil.rmtree(out)
    out.mkdir()
    assert package.make(out, package.FEED_FILES, "feed").name == first.name   # same code, same name
