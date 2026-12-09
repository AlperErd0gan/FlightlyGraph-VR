# CLAUDE.md

FlightlyVR: Unity 6 VR app (Meta Quest, via Link or APK) for exploring airport networks.
The repo holds a Python data pipeline and the Unity C# scripts. It is **not** a full Unity
project: there is no ProjectSettings/ and no scene here.

## Hard rules

- **EUROCONTROL data is research-licensed.** Never commit raw or derived 1data
  (`Flights_*.csv*`, `*_ectrl.json`, `*_ectrl*.zip`, `data/processed/eurocontrol/` ...;
  see `.gitignore`). Check `git status` before every commit.
- **Secrets never go in git**: the Wit.ai token and the Gemini API key (`gemini_key.txt`
  lives in `Application.persistentDataPath`, or `GEMINI_API_KEY`). Never ask the user to
  send a key.
- `GeminiLiveAssistant` stays off for `*_ectrl` scenes unless the user ticks
  `allowLicensedData`. Do not change that default.
- Commit / push only when asked. Branch first for larger features (PRs into `main`).
  Small fixes go on the shared branch `general-fixes`.
- Keep `docs/CONTROLS.md` and `Assets/Scripts/UI/ControlsHelp.cs` in sync.
- Track work in `TASKS.md` (backlog items B1, B2, ...; `[x]` when done).

## Where things run

| Copy | Path | Notes |
|---|---|---|
| Repo (this) | `~/Documents/VR-Data-Exploration` | git, edit here |
| Mac Unity project | `~/Documents/FlighlyVR` | not git; copy changed scripts there to compile-check |
| Windows test PC | `C:\Users\admin\Desktop\FlighlyVR\FlighlyVR` | where the headset is tested; files are sent over (single files or zips of `Assets/Scripts` / `Assets/Scripts/UI`) |

The Mac Unity copy uses smaller node / edge defaults (`GraphLoader.nodeBaseSize 0.01f`,
`edgeWidth 0.004f`): keep them when copying `GraphLoader.cs` there.

## Commands

```sh
# Python pipeline (venv: .venv; requirements.txt)
.venv/bin/pytest tests/
python scripts/build_graph.py            # OpenFlights -> data/processed/nodes.json, edges.json
python scripts/build_graph_ectrl.py      # EUROCONTROL (licensed, local only)
python scripts/build_ectrl_extras.py
python scripts/layout_3d.py              # nodes_3d*.json (force-directed shell)
python scripts/build_geomap.py           # geomap.json + geomap_dark.png for the map view
python scripts/build_globe.py            # globe_dark.png + globe_labels.json: world texture and country names for the dome
python scripts/build_flight_sim.py       # flights_ectrl.json: live flights, busiest day of --month + 6 h of the next morning
                                         # (real tracks from Flight_Points_Actual_* under data/raw/eurocontrol/)
scripts/sync_streaming_assets.sh [UNITY_PROJECT_DIR]   # copy outputs into StreamingAssets

# C# compile check on the Mac (after copying scripts to ~/Documents/FlighlyVR/Assets/Scripts)
/Applications/Unity/Hub/Editor/6000.3.24f1-arm64/Unity.app/Contents/MacOS/Unity \
  -batchmode -nographics -quit -projectPath ~/Documents/FlighlyVR -logFile <log>
grep "error CS" <log>
```

There are no C# tests; the headset test on Windows is the real check. Say so when a
change is only compiled, not tested.

## Stack

Unity 6000.3.24f1, URP, OpenXR, XR Interaction Toolkit 3.6.1, new Input System,
Newtonsoft JSON, Meta Voice SDK (Wit.ai; used by reflection so the scripts compile
without it), Gemini Live API over a raw `ClientWebSocket`.

## Architecture (Assets/Scripts)

- `GraphLoader` loads `nodes*.json` / `edges*.json` / `meta_ectrl.json` from
  StreamingAssets (UnityWebRequest), builds nodes and one edge mesh, timeline periods,
  filters. Layouts plug in via `IGraphLayout` (`Home`, `FillEdge`, `NodeScale`,
  `EdgeWidthScale`); edges stay `minEdgeHeight` above the real floor (largest teleport
  area collider, `FloorY`).
- `GeoMapView` (+ `GeoMapProjection`): map layout of Europe; `maxNodeDiameter` caps node
  size on the map. Map ↔ 3D and flat ↔ dome move the airports on springs (`springSmoothTime`,
  reversible mid-way).
- `DataDashboard`: the menu; at runtime it adds `TimelinePanel`, `CityClusters`,
  `GraphRecenter`, `GeoMapView`, `FlightPanel` when the scene has none.
- Live flights: `FlightPanel` (panel; dashboard, P, voice) drives `FlightSimulator`
  (GPU-instanced aircraft from `flights_ectrl.json`; real positions on the map via
  `GeoMapView`, route arcs in 3D; paths rebuilt on `GeoMapView.ModeChanged` / `Moved`;
  coloured by flight phase; a tap on an aircraft — `GraphSelector.RayClicked`, offered
  before the routes — selects it: `GraphInfoPanel.ShowFlight` card, path line, airports lit).
- Live stream (B41, B46, B47): `LiveFlights` polls the cloud feed (`aws/`, `live_feed.txt`) or `scripts/stream_replay.py` and
  draws the aircraft; `ReplayClock` + `UI/ReplayControls` pick the day and time (`?day=`, `?t=`), `StreamGraph` builds the graph
  from the feed. Night look: `NightLook`, `AircraftTrails`. ExpoHall runtime scripts (`HallBoard`, `HallSound`, `HallDecor`)
  add themselves only in a scene with an `ExpoHall` object; its model and editor scripts are not in this repo.
- Real connections (B7): while live flights are shown, `ConnectionFinder.Connect` (route
  gesture, voice) searches that day's passenger flights with `ConnectionSearch`
  (≤ 3 flights, 45 min – 6 h at each change, optional same airline): card via
  `GraphInfoPanel.ShowConnection`, flights marked by `FlightSimulator.ShowItinerary`.
  `ConnectionSearch.EarliestArrivals` (via `ConnectionFinder.ReachByTime`) drives the graph
  search's "By time" (earliest arrival at every airport, coloured by time band).
- Selection / info: `GraphSelector`, `GraphInfoPanel`, `ConnectionFinder`,
  `GraphViewMode`, `HubLabels`, `GraphInsights`.
- Immersion study: `StudyCondition` (Immersive / Desktop: `-desktop` launch argument or the
  component's field; participant texts pick their wording with `StudyCondition.Text`),
  `DesktopMode` (Desktop: stops XR, keeps the rig's camera, Menu / Home buttons),
  `DesktopLook` (look around from inside the graph, W A S D / scroll, double-click to go).
  `UIKit.PointerOverUI` keeps mouse clicks on panels away from the graph.
- XR: `XRGraphInput`, `HandTeleport`, `GraphRecenter` (teleports the user to the graph,
  `matchEyeHeight`), `FlyCamera` (Editor).
- Voice: `VoiceAssistant` (Wit, push-to-talk on left Y / N key, regex commands, easter
  eggs, public `RunCommand` / `FindAirport` / `ShowCaption`), `NodeNarrator`,
  `GuidedTour`, `GeminiLiveAssistant` (realtime voice, tools call
  `VoiceAssistant.RunCommand`; `commandsOnly`, `englishOnly`). `MicTest` is a debug tool.
- UI: `UI/UIKit` (shared look; buttons click and pulse on press, act on release), `UIIcon`,
  `UISounds`, `ControllerHaptics` (controller pulses the rig's `SimpleHapticFeedback` does not
  cover), `PanelTransition` (panels grow / fade in from their source and leave the same way),
  `Comfort` (Reduce motion), `ControlsHelp`, `UIChart`.

## Docs

- `docs/unity_setup_notes.md`: scene setup per feature (incl. Gemini key setup).
- `docs/CONTROLS.md`: every control per panel.
- `TASKS.md`: task list.

## Style

C# matches the existing files: Inspector fields with short `[Tooltip]`s, components
that add their own helpers at runtime instead of requiring scene changes, Console logs
prefixed with the class name (`GraphLoader: ...`). Answer in English (the user may still
write in Turkish).
