import json
import sys
import threading
import urllib.request
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "scripts"))
import stream_replay as sr  # noqa: E402

FLIGHT = {"id": "T1", "from": "A", "to": "B", "op": "XXX", "type": "A320",
          "t": [0, 100, 200], "lat": [0.0, 10.0, 20.0], "lon": [170.0, -170.0, -160.0],
          "fl": [0, 300, 0], "hdg": [90, 80, 80]}
NODES = [{"id": "1", "lat": 41.0, "lon": 29.0}, {"id": "2", "lat": 51.5, "lon": -0.5}]
EDGES = [{"source": "1", "target": "2", "weight": 3}]


def test_state_is_interpolated_and_crosses_the_date_line():
    lat, lon, fl, hdg = sr.state_at(FLIGHT, 50)
    assert (lat, fl, hdg) == (5.0, 150, 90)
    assert abs(abs(lon) - 180.0) < 1e-6
    assert sr.state_at(FLIGHT, -1) is None
    assert sr.state_at(FLIGHT, 201) is None


def test_events_have_the_documented_fields():
    event, = sr.events_at([FLIGHT], 0, 100)
    assert set(event) == {"flight_id", "origin", "destination", "operator", "aircraft_type",
                          "event_time", "lat", "lon", "fl", "hdg"}
    assert event["event_time"] == "1970-01-01T00:01:40"


def test_synthetic_flights_join_their_airports():
    flights = sr.synthetic_flights(20, NODES, EDGES)
    assert len(flights) == 20
    for f in flights:
        n = len(f["t"])
        assert all(len(f[k]) == n for k in ("lat", "lon", "fl", "hdg"))
        assert f["t"] == sorted(f["t"])
        assert {round(f["lat"][0], 1), round(f["lat"][-1], 1)} == {41.0, 51.5}
        assert f["fl"][0] == f["fl"][-1] == 0


def test_licensed_output_needs_an_ignored_name(tmp_path):
    assert not sr.output_allowed(str(sr.ROOT / "events.jsonl"), True)
    assert sr.output_allowed(str(sr.ROOT / "events_ectrl.jsonl"), True)
    assert sr.output_allowed(str(tmp_path / "events.jsonl"), True)
    assert sr.output_allowed(str(sr.ROOT / "events.jsonl"), False)


def test_server_returns_the_latest_snapshot():
    snapshot = sr.Snapshot()
    server = sr.make_server("127.0.0.1", 0, snapshot)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        snapshot.update("2030-01-01T00:00:00", 30, 60, sr.events_at([FLIGHT], 0, 100))
        url = f"http://127.0.0.1:{server.server_address[1]}/positions"
        with urllib.request.urlopen(url, timeout=5) as reply:
            body = json.load(reply)
        assert body["positions"][0]["flight_id"] == "T1"
    finally:
        server.shutdown()
        server.server_close()


def test_server_answers_a_track_request():
    flight = {"id": "A 1", "t": [0, 60, 120], "lat": [40.0, 41.0, 42.0], "lon": [20.0, 21.0, 22.0],
              "fl": [100, 200, 300], "hdg": [30, 30, 30]}
    snapshot = sr.Snapshot()
    snapshot.replay = ({"A 1": flight}, 0, 90)
    server = sr.make_server("127.0.0.1", 0, snapshot)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        url = f"http://127.0.0.1:{server.server_address[1]}/positions?track=A%201"
        with urllib.request.urlopen(url) as response:
            body = json.loads(response.read())
    finally:
        server.shutdown()
        server.server_close()
    assert body["flight_id"] == "A 1"
    assert body["lat"] == [40.0, 41.0, 41.5] and body["fl"] == [100, 200, 250]
