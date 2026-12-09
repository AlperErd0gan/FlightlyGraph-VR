# On-demand flight replay on AWS (TASKS B41)

Run on AWS on 2026-12-01 with February 2021 (stack made in the console): build and feed work, and
Unity on Windows reads the feed. `deploy.sh` itself has only been run against a stand-in `aws` command.

```text
raw files -> S3 raw/ -> build Lambda (scripts/build_flight_sim.py) -> S3 built/<day>.json + built/latest.json
                                                                            |
Unity (L) -- GET + token --> function URL -> feed Lambda -> positions at this moment
```

The build runs once, when you start it. The feed does work only when Unity asks: it computes where
every flight is now on the replay clock. With `SPEED=1` the replayed time of day is the current
**UTC** time of day; `SPEED=60` plays one minute of traffic per second.

When an aircraft is selected, Unity asks once for its path: the same address and token with
`?track=<flight_id>`. The reply is `{"time", "flight_id", "lat": [], "lon": [], "fl": []}`, from
take-off up to now (the last point is the current position); empty lists when the flight is not in
the air. The normal reply is unchanged.

## Any day, built on demand

`?days` lists the days that are built. Ask for another day (`?day=2024-03-05`) in a month that has a built
day, and the feed starts the build for it and answers `{"time": null, "positions": [], "state": "building"}`;
ask again every few seconds (about 30 s later the day plays). `state` can also be `failed` (tried again after
10 minutes) or `unavailable` (month without data, or a date that does not exist: HTTP 400). A marker file
`built/<day>.state.json` is written first, only if absent, so many requests start one build. Such builds never
change `built/latest.json`: only `aws/deploy.sh build` does. The feed never reads `raw/`; the months it
accepts are the months that already have a built day. A build costs a fraction of a cent; a built day
(about 13 MB) stays in the bucket until `purge`.

To build every day at once instead (about 2,070 days, roughly 35 minutes, about $2 once, about 0.4 USD a month of
storage): `python3 aws/backfill.py backfill.log` (login first). It skips days that exist and can be stopped and run again.

## Licence

The inputs and the built file are EUROCONTROL data (research licence). Upload only if EUROCONTROL
allows it for raw files and served positions, and keep their written answer. Anyone with
`aws/live_feed.txt` can read the flights while the stack exists: copy it privately, never show the
address or token, and remove everything after use.

## Set up (Mac)

1. AWS account with MFA and a budget alert (Free plan: access stops when the credits run out).
2. ```sh
   brew install awscli uv                    # `aws login` needs 2.32.0 or later
   aws login --profile flightly              # choose your project
   ```
3. `aws/deploy.sh up` (region: the profile's, or `AWS_REGION=...`). Creates the private bucket and
   the two functions. No flight data is sent.
4. `aws/deploy.sh upload --allow-licensed-upload`: sends the two raw files of `MONTH` (2021-02,
   from `new_data/`) and `data/processed/nodes_ectrl.json`, `edges_ectrl.json` (graph files, built
   locally).
5. `aws/deploy.sh build` (busiest day of the month, or `build 2021-02-12`).
6. Copy `aws/live_feed.txt` (address and token, gitignored) to Unity's `persistentDataPath`. Press
   L once and the Console shows the folder (`LiveFlights: feed ... (cloud file: ...)`).
7. Unity: check **Live Stream** is ticked on `DataDashboard` (default), Play, dashboard → Controls → **Live stream** (or L).
8. Afterwards: `aws/deploy.sh down` (functions and address), then `aws/deploy.sh purge` (bucket and
   data).

Other months: put their `Flights_*` file in `new_data/` (or set `RAW_DIR`; one folder level below
it is searched, so an unpacked `flights/<year>/` works) and run `MONTH=2025-08 aws/deploy.sh upload
--allow-licensed-upload` and `MONTH=2025-08 aws/deploy.sh build`. Each build adds `built/<day>.json` and
becomes `built/latest.json`, which the feed plays; `?day=YYYY-MM-DD` asks for another built day. Without
that month's `Flight_Points_Actual_*` file the paths are great circles (real times, approximate route; no
detours around closed airspace). Measured on the Mac for August 2025 without points: 28,548 flights,
build 20 s and 0.7 GB, built file 13.6 MB; the feed holds it in 0.14 GB, answers in about 12 ms, and a
reply with about 3,000 aircraft is 315 KB.

## Cost

Unity asks about once a second only while L is on. With February 2021 a reply is 20 to 50 KB, so
roughly 0.2 GB and 3,600 requests per hour. The bucket holds about 120 MB until `purge`.

## Check when something is missing

| Symptom | Look at |
|---|---|
| `deploy.sh up` fails | CloudFormation console → stack `flightly-live` → Events |
| Stack is in `ROLLBACK_COMPLETE` | A failed first creation cannot be updated: `aws/deploy.sh down`, then `up` again |
| `AccessDenied` or a memory limit | The Free plan or the project forbids it: the stack Events name the action |
| `build` fails | CloudWatch log of the build function (missing upload, wrong `MONTH`, out of memory) |
| Console: `no feed ... 403` | `live_feed.txt` is old: copy it again |
| No aircraft, no error | Not built yet (`deploy.sh build`), or the map view is not open |

Without AWS: `python scripts/stream_replay.py --serve 8765` gives Unity the same kind of feed from
`data/processed/flights_ectrl.json` on the same computer.
