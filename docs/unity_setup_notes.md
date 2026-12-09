# Unity setup notes (manual steps — no Unity was available when this was written)

## 1. Add Newtonsoft JSON

`GraphLoader.cs` uses `Newtonsoft.Json.JsonConvert`. In Unity:

Window → Package Manager → "+" → **Add package by name…** →
`com.unity.nuget.newtonsoft-json` (leave version blank; Unity resolves it).

Without this package `Assets/Scripts/GraphLoader.cs` will not compile
(`The type or namespace name 'Newtonsoft' could not be found`).

## 2. Sync graph data into StreamingAssets

The loader reads `nodes.json` / `edges.json` from
`Application.streamingAssetsPath` via `UnityWebRequest` (works in Editor and
on Android/Quest, where plain `File.ReadAllText` does not).

After running `python scripts/build_graph.py`, copy the outputs:

```sh
scripts/sync_streaming_assets.sh            # from repo root
```

which does, in effect:

```sh
mkdir -p Assets/StreamingAssets
cp data/processed/nodes.json data/processed/edges.json Assets/StreamingAssets/
```

Re-run whenever the pipeline output changes. `Assets/StreamingAssets/` is
intentionally not created by this repo until a Unity project exists there.

## 3. Scene wiring

1. Empty GameObject → add `GraphLoader` component.
2. Inspector: optionally assign `nodePrefab` (else a sphere primitive is
   created per node), assign `edgeMaterial` (any unlit/line material;
   `Sprites/Default` works), leave `positionScale` = 1, filenames default to
   `nodes.json` / `edges.json`.
3. Press Play. Console should log `GraphLoader: loaded N nodes, M edges`.

Controller vibration (`ControllerHaptics`, in code) goes through each
controller's `HapticImpulsePlayer`, which the XRI Starter Assets rig
(XR Origin (XR Rig)) already has. That rig's Near-Far interactors also carry
`SimpleHapticFeedback`, which pulses on hover (0.25 for 0.1 s) and select
(0.5 for 0.1 s) of XR interactables, so the airports vibrate without our code;
our code adds the pulses it does not cover (UI buttons, aircraft, routes, a
found connection) and fills in the airport select pulse only when the rig has
none. Hand tracking has no vibration. Error messages of the route gestures use
`VoiceAssistant.ShowCaption`: without a `VoiceAssistant` in the scene they only
reach the Console.

## 4. Not yet wired

`GraphLoader.SetEdgeWeightThreshold(float)` exists but has no UI (future task).

## 5. Timeline, dashboard and city groups

No scene change is needed: `DataDashboard` adds `TimelinePanel` and
`CityClusters` to its own object when the scene has none. The time axis comes
from `GraphLoader.metaFileName` (default `meta_ectrl.json`, next to the nodes /
edges files in StreamingAssets); without it the timeline is unavailable and
everything else works as before.

| What | Controller | Editor |
|---|---|---|
| Dashboard (menu) | left menu button | F1 |
| Timeline (time slider) | dashboard: Timeline / "Play over time" | T |
| View mode (top routes / regional) | left thumbstick click (L3) | V |
| City groups on / off | dashboard: Clusters page | C |
| Open / close one city | select the city node / its label | click |

- **Timeline**: play / pause, step, speed (1 / 2 / 4 months per second),
  "All months". Airport sizes, visible routes, the dashboard lists and the info
  panel follow the month; the selection stays. Closing returns to all months.
- **View mode**: one button toggles both ways. `GraphViewMode.toggleBinding`
  sets it (e.g. `<XRController>{RightHand}/{Primary2DAxisClick}` for R3);
  B / Y are no longer used for it.
- **City groups** (TASKS X5): airports of one city (IATA multi-airport cities:
  London, Paris, Istanbul, Milan, Moscow, ...; `CityClusters.metros`) collapse
  into one node with a ring and a "London · 6" label; their routes start there.
  Selecting it opens the city (airports fly back), selecting its label closes
  it; selecting a hidden airport (e.g. from the dashboard) opens its city.

## 6. Info card, guided tour and controls

Also no scene change. The info card (`GraphInfoPanel`) and the tour caption
(`GuidedTour`) use the dashboard's look (`UIKit`). Inspector fields renamed, so
old scene values no longer apply: `GraphInfoPanel.cardWidth` (was
`panelWidth`), `valueUnit` / `weightUnit` (were `valueLabel` / `weightLabel`,
now "Flights"), `GuidedTour.captionCentreHeight` (was `captionHeight`).

- **Info card**: opens to the lower right of your view (`viewSideOffset`),
  shows the airport / route / connection as tiles and lines, follows the
  timeline's month, and has a close X.
- **Tour**: 8 steps with a title, a progress bar, Next and Stop; step 7 opens
  the dashboard's Controls page.
- **Re-centre** (TASKS B3, `GraphRecenter`, added by the dashboard like the
  timeline): R3 / H / Controls page teleports you to the graph's centre and
  turns you to its front; the graph stays put. `matchEyeHeight` (on by
  default) also sets your eyes to the centre's height for seated use and moves
  the teleport floors along, so the virtual floor stays at the real one; off =
  horizontal teleport only.
- **Controls**: every button per panel / situation is in
  [CONTROLS.md](CONTROLS.md); the in-app table (dashboard → Controls) comes from
  `Assets/Scripts/UI/ControlsHelp.cs`. Keep the two in sync.

## 7. Map view (geographic layout)

No scene change: the dashboard adds `GeoMapView` like the timeline. It needs
`geomap.json` and `geomap_dark.png` in StreamingAssets: they are committed under `data/processed`
(public domain map data) and copied by `scripts/sync_streaming_assets.sh`.
Without them the map view is unavailable and nothing else changes (Console:
"GeoMapView: 'geomap.json' not found").

Switching (map ↔ 3D, flat ↔ dome) moves the airports on critically damped springs:
`springSmoothTime` (0.3 s, they settle in about 1.2 s) replaced the old fixed
`transitionSeconds`; a value saved in a scene under the old name is ignored.
Pressing again mid-way turns them around; the dome switch takes a reversal too.

Panels (dashboard, Live flights, timeline, info card) add a `PanelTransition`
to their canvas at runtime: they grow from 96% and fade in from where they were
called, and leave the same way (`smoothTime` 0.06 s, `startScale`,
`maxSourceOffset` 8 cm). Their children are moved under a "Body" rect on first
use. `Comfort.ReduceMotion` (dashboard → Controls → Reduce motion) is kept in
PlayerPrefs (`FlightlyVR.ReduceMotion`).

- Rebuild the map (only if the airports change): `python scripts/build_geomap.py`
  (downloads Natural Earth once).
- `GeoMapView` fields to tune in the headset: `distance` (1.8 m), `height`
  (-0.35 m below the graph centre), `tilt` (30°: 0 = upright wall, 90 = table),
  `mapRadius` (1 m), `curvatureRadius` (3.5 m; > 0 globe-like, < 0 curves
  around you, 0 flat), `nodeScale`, `edgeWidthScale`, `arcHeight`,
  `toggleBinding` (B), `floorClearance` (0.1 m: the map is raised so its lowest
  part stays this far above the floor; the Console logs how much).
- Map names: `countryNameScale` (0.8), `outsideNameSize` (0.22), `onePerCity`
  (only the busiest airport of a city beyond the map is named) and
  `hideOverlappingNames` (a name that would overlap one already placed is left
  out; the Console says how many).
- Builds: the map uses runtime materials (`Universal Render Pipeline/Unlit`
  found by name). In the Editor over Link that is fine; for an EXE / APK assign
  an Unlit material to `GeoMapView.mapMaterial` so the shader is included.
- `HubLabels.layoutLabelScale` (0.35) shrinks the airport codes on the map.
Map size (2026-11-02): `mapRadius` 1.3 m (was 1.0), `tilt` 20° (was 30°: more
upright, facing the viewer), airports on the map `maxNodeDiameter` 0.04 m (was 0.03)
and `nodeScale` 0.6 (was 0.45). Its lowest part stays `floorClearance` above the
floor, so a bigger / more upright map is raised (the Console logs "map raised X m").
These are script defaults: a `GeoMapView` already in the scene keeps its Inspector
values. Radius and tilt are read at start; the airport sizes change live in Play mode.

## 8. Real-time voice with Gemini (TASKS B5, branch b5-realtime-voice)

`GeminiLiveAssistant` talks to the Gemini Live API over one WebSocket, straight
from Unity: hold Y (N in the Editor), talk, release; the answer is spoken in a
Gemini voice and can be interrupted with Y. Tools let the model run
`VoiceAssistant` commands and read figures from the loaded graph. While it is
connected, VoiceAssistant (Wit) only runs its commands and the Wit narrator
stops describing selections; without a connection both work as before.

1. API key from aistudio.google.com → Get API key. Put only the key in
   `gemini_key.txt` in `Application.persistentDataPath` (Windows:
   `%USERPROFILE%\AppData\LocalLow\<Company Name>\<Product Name>`; the exact
   path is logged on Play), or set `GEMINI_API_KEY`. Never inside the project.
2. Add `GeminiLiveAssistant` to the `VoiceInput` object (next to
   `VoiceAssistant`). Defaults: model `gemini-3.8-live`, voice Charon, helmet
   effect on. Change Voice in Play mode to compare (it reconnects).
3. EUROCONTROL scenes (`*_ectrl` files) stay on the Wit commands unless
   `allowLicensedData` is ticked — only when the data licence allows sending
   figures to Google.
4. Quest APK (standalone, TASKS B38 phase 1; not yet tested on a Quest):
   - Player Settings → Android → Internet Access = Require (the socket is a
     `ClientWebSocket`, Unity may not add INTERNET by itself). The microphone
     permission (RECORD_AUDIO) is asked at runtime.
   - The key: `GEMINI_API_KEY` does not exist on Android, only the key file does.
     Build and run once, read the exact path from the Unity log
     (`adb logcat -s Unity | findstr "API key file"`), then
     `adb push gemini_key.txt /sdcard/Android/data/<package>/files/` (the folder
     of that path). Never inside the APK or the project. Use a key with a
     spending cap: a key on the device can be read off it.
   - First run: accept the microphone dialog; Gemini opens the microphone only
     after the permission is granted (during the intro), and again after the
     headset was off. Denied: allow it in the headset's app permissions.
   - Wit and Gemini share the microphone: in `AlwaysListening` mode Wit stops
     listening while Gemini is connected. Check in a Development build that
     nothing is stripped (`System.Net.WebSockets`); add a `link.xml` only then.

The key is in memory while the app runs: fine for development and demos; a
shared build needs ephemeral tokens from a small server.

## 9. Live flights (flight simulation)

No scene change: the dashboard adds `FlightPanel`, which adds a
`FlightSimulator`. It needs `flights_ectrl.json` in StreamingAssets
(`python scripts/build_flight_sim.py`, then the sync script; EUROCONTROL-derived,
so it is shared outside git like the graph files). Without it the Live flights
button is disabled (Console: a warning, not an error).

- The aircraft are a low-poly 3D airliner built at runtime (or `aircraftMesh`),
  drawn instanced. With `litAircraft` (on) they use **URP / Simple Lit** so the
  scene's light shows their shape; an Unlit `aircraftMaterial` is replaced by it.
  For a build, assign a **Simple Lit** material with **Enable GPU Instancing** to
  `FlightSimulator.aircraftMaterial` so the shader is included (in the Editor over
  Link the shader is found by name).
- Tune: `mapAircraftSize` (3.8 cm), `aircraftSize` (3D, 11 cm), `mapCruiseHeight`
  (FL400 = 4 cm above the map), `speedSteps`, `FlightPanel.routeDimming` (0: route arcs hidden while live flights show; raise it to see them dimmed).
- Real connections (TASKS B7, `ConnectionFinder` + `ConnectionSearch`): while the
  Live flights panel is open, the route gesture shows actual flights of that
  day. Fields on `ConnectionFinder`: `minConnectionMinutes` (45),
  `maxWaitHours` (6), `maxFlights` (3), `sameAirlineOnly` (also a checkbox on
  the card). Needs `seg` (market segment) in `flights_ectrl.json`: rebuild it
  with the current `build_flight_sim.py` (an older file works, but cargo and
  business flights are then used too). `FlightSimulator.itineraryPathScale`
  (1.6) thickens the connection's path lines.
- Flight phase colours: `colorByPhase`, `climbColor`, `descendColor` (cruising =
  `aircraftColor`), `levelChangeFtPerMin` (300). Selected aircraft: `pickAngle`
  (2.5°; a near aircraft is hit anywhere on its visible size), `selectedColor`, `selectedScale`, `pathWidth` (4 mm), optional `pathMaterial`
  (vertex colours; Sprites/Default is created otherwise — assign one for builds).
- The route mesh renders before the other transparent objects (it used to be
  drawn over the dashboard and the info card).

## 9b. Panels that never overlap (TASKS B34)

- `TimelinePanel` / `FlightPanel`: while the dashboard is open they dock just under it
  (`dockGap` 0.02 m, same angle; `UIKit.DockBelow`). They also glide back when the eyes
  moved up or down more than `followHeight` (0.15 m), e.g. after R3 / entering the dome
  raised them (before, only a 50° head turn made them follow).
- `DomeToggle`: hidden while the dashboard is open; docked above the left end of the open
  timeline / Live flights bar (`dockGap` 0.015 m); else its head offset as before. Shown
  also mid-way through flat ↔ dome, so the switch can be turned around.
- Execution order: dashboard (0) → bars (100) → Dome button (110), so each docks to
  this frame's position. No scene change needed.
- After the dashboard closes, a docked bar glides back to its usual spot. The Dome button
  jumps (`snapDistance` 0.5 m) instead of streaking across the room after a teleport or
  when entering the dome (which recentres you).
- Why: in angle from the eyes the Dome button (−20…−24°, 15–25° left) sat on the left end
  of the bars (−19…−32°, ±27°) and on the dashboard's bottom-left corner (−21…+12°, ±25°),
  and the bars covered ~2.5° of the dashboard's bottom row.

## 9c. Desktop condition of the immersion study (TASKS B36)

The same scene runs in either condition; nothing is duplicated.

- **Choose it:** a build started with `-desktop` (or `-immersive`), else a
  `StudyCondition` component anywhere in the scene (Inspector: `condition`), else
  Immersive. The Console logs `StudyCondition: Desktop (launch argument)` or similar.
  Participants never choose.
- **What happens** (`DesktopMode`, added at scene load): XR is stopped if "Initialize
  XR on Startup" started it (XR Plug-in Management, called by reflection); the XR
  rig's own camera is kept (same rendering settings) with its head tracking off and
  the rig's controllers, hands and locomotion switched off; the eyes start 1.6 m above
  the rig, facing its forward; `DesktopLook` drives the camera; `GraphSelector` gets
  mouse input; `XRGraphInput`, `HandTeleport` and `FlyCamera` are switched off; Menu
  and Home buttons appear in the lower left corner. Panels, voice (N), map, timeline,
  live flights, tour and the room's walls (`MovementBounds`) work unchanged.
- **Fields:** `DesktopMode.fieldOfView` (60°), `eyeHeight` (1.6 m); `DesktopLook`
  speeds, `flyStopDistance` (1 m), eye height between 0.3 m and 2.9 m above the floor.
- **Run it** in the Editor with the headset unplugged (or Link off) and the Game view
  at the monitor's resolution; for a build, a Windows build of the same scene started
  with `-desktop`.

## 10. Performance monitor (debug tool, TASKS B22)

No scene change: `PerfMonitor` adds itself when the scene has a `GraphLoader`.
**F3** turns it on / off (off at start; `showOnStart` to change). While on:

- A small text near the top right of the view: average FPS and frame time of the
  last second, the worst frame, frames over the headset's budget (its refresh rate,
  else `targetFps` 72), and what was going on (3D / map, timeline, flights, Gemini).
  Red when more than 10 % of the frames were over budget.
- One CSV row per second in `Application.persistentDataPath`
  (`perf_<date>_<time>.csv`; the path is logged when it starts): `time_s, scene,
  fps_avg, frame_ms_avg, frame_ms_worst, frames, over_budget, budget_fps, view,
  timeline_playing, flights_playing, gemini_speaking`. Numbers use a dot as the
  decimal separator on every PC.

Over Link the numbers are the PC's frame times, not the Quest's own. For "runs at
N FPS on Quest 3" in a paper, measure in a standalone APK build (or with OVR Metrics
Tool). The headset has no F3, so for an APK add the `PerfMonitor` component to any
object in the scene and tick **Show On Start** before building (it then does not add a
second one).

## 11. Study log (TASKS B21)

`StudyLogger` adds itself when the scene has a `GraphLoader`; no scene setup. Every run (exe, APK and Editor Play; untick `logInEditor` to skip the Editor) starts a new session. One CSV per session in
`Application.persistentDataPath`: `study_<participant>_<condition>_<date>_<time>.csv` (path in the
Console; on a Quest: `adb pull /sdcard/Android/data/<package>/files/`).

- Participant code: launch argument `-participant P03`, or the component's `participant` field.
  Codes only, no names.
- Columns: `time_s,event,detail,view,period,x,y,z,yaw`.
- Events: `session_start/end`, `task_start/task_end` (experimenter keys **F5** / **F6**, numbered),
  `select_airport/route/path/flight`, `select_clear`, `connection_request`, `view` (3d / map),
  `dome`, `view_mode`, `period`, `filter`, `layout`, `timeline_play/pause`, `flights_play/pause`,
  `tour_start/end`, `comfort`, `button` (controller button pressed), `talk_start/end` (push-to-talk),
  `gemini_speaks/silent`, `head` (position + yaw, twice a second, only when it moved), `app_pause/resume`.
- Not logged: audio, spoken text, names. Voice commands show only as talk / Gemini events.

## 12. Selection pulse (TASKS B16)

`SelectionPulse` adds itself when the scene has a `GraphSelector`. Selecting an airport: a soft halo
breathes around it (0.5 Hz) and its routes light up nearest first within ~1 s. Reduce motion: still
halo, routes at once. Tunables on the component (`haloScale`, `haloAlpha`, `waveSeconds`, ...).

## 13. Route flow (TASKS B14)

Small light dots move along the routes (`FlightlyVR/EdgeRibbon`, `GraphLoader`, section "Route flow"). No scene
setup. The edge mesh got a second vertex channel (metres along the route, strength each way); the shader
brightens the ribbon in a moving comet pattern, so there is no extra geometry and no per-frame CPU work.

- `routeFlow` on `GraphLoader`: `HighlightedRoutes` (default: only the routes a selection lights up, drawn wider
  than at rest), `AllRoutes` (every visible route, busy), `Off`.
- Strength: log of the route's weight (0.15 .. 1) sets the speed (`flowSpeed`, quietest / busiest) and the
  spacing (`flowSpacing`, busiest / quietest). Direction: `forward` / `backward` of the route when the data has
  them, else dots both ways.
- Off with Reduce motion. Dimmed together with the routes while live flights are shown.
- The edge material must use the updated `EdgeRibbon.shader`; **magenta edges mean it failed to compile**
  (see the Console). `_FlowAmount` 0 draws exactly the old ribbon.

## 14. Start screen: background video and sound (TASKS B40)

Both live in `StartAmbience`, which `StartPanel` adds at runtime; no scene setup. To change its settings, add a
`StartAmbience` component to the same GameObject as `StartPanel`; that one is used.

- **Aircraft** (`showAircraft`, off): the flying aircraft and trails around the user.
- **Sound once** (`introSoundLoop`, off): plays once per opening of the start screen, last 3 s fade out.
- **Video shape** (`keepVideoShape`, on): the clip plays at its own resolution and the screen / window takes its shape.
- **Film screen** (`videoOnScreen`, on): the video plays on a screen, not in the sky. Order: `videoScreen`, else an
  active object named `VideoScreen` (a **Quad**; it keeps its own material outside the start screen), else a screen made
  `screenDistance` 21 m in front of the user, `screenWidth` 12 m, centre `screenCenterHeight` 6.5 m above the floor,
  removed when the start screen closes. For a build add `Universal Render Pipeline/Unlit` (and `FlightlyVR/SkyVideo`
  if the sky window is used) to Always Included Shaders. `hideScreenWhenIdle` (on): a scene screen is hidden while
  no video plays on it.
- **Hall TVs** (`ExpoScreens`, add it to a scene object): one looping video (`clip`, else the `video` file in StreamingAssets) on every object whose
  name starts with `ExpoTV_` (or the renderers in `screens`); paused during the start screen and with Reduce motion.

- **Sound** (`introSound`, `introSoundVolume` 0.18): `Assets/Resources/IntroPad.wav` (24 s, stereo, 44.1 kHz;
  replace it with any looping clip of the same name to change the sound; if the file is missing a quiet 8 s A-minor
  pad is generated at start), fading in with the start screen and out when the user starts. The Wit welcome is spoken over it,
  so keep it low. It is in the head (not at a place).
- **Video** (`useBackgroundVideo`): put `intro_background.mp4` into `Assets/StreamingAssets/`. With `videoOnScreen`
  off the clip is shown as a window in the skybox (`Assets/Shaders/SkyVideo.shader`, 120 x 68 degrees in front of the user, black
  outside) while the start screen is up. Without the file nothing changes. How to make the clip (tool, prompts,
  checklist): `docs/intro_video_prompt.md`. Needs `dimScene` on.
- Test on Windows: sound level against the welcome voice, picture orientation, brightness against the aircraft.
  Quest: see the notes in `docs/intro_video_prompt.md` (StreamingAssets video on Android, frame time).

## 15. Play area dome (TASKS B43)

`MovementBounds` adds itself; no scene setup, keep the rectangular floor. A grid dome stands on the floor's edges:
round at the top, square with corners at the floor. It keeps the viewer and the graph's centre inside. Faint while
playing, brighter on the side you come near; far from the sides it is hidden during the start screen and in the
geographic Dome view. Settings: `domeHeight`, `gridSpacing`, `rings`, `roomAlpha`, `showRoom`.

Round floor (`detectRoundFloor`, e.g. the ExpoHall): limits become a circle `roundInset` (0.6 m) inside the edge, the
dome is at most `roundDomeMaxHeight` (11 m) high and shows only near the side.

The rig is put back on the floor when it is more than `maxRiseAboveFloor` (6.5 m, so the ExpoHall's 5 m mezzanine is allowed) above it or 0.5 m below it.

ExpoHall posters (`BoothStation`): the Windows-only editor steps **Tools > ExpoHall > Build Details** / **Update
Posters** add one to each poster totem. Settings: `target`, `title`, `standPoint`, `radius`, `dwellSeconds`.
`BoothStation.Enabled = false` turns all of them off; the game never sets it, so they also open during study tasks.
**Update Poster Shots** puts in-game pictures on the posters; they show the loaded flight data, so
`Assets/ExpoHall/Screenshots` must never go into git. The hall model and its editor scripts are not in this repo.

## 16. Live stream (TASKS B41)

On by default: **Live Stream** on `DataDashboard` (or start a build with `-stream`). A scene already saved with it unticked keeps that value.
`LiveFlights` is then added at runtime; no other scene setup and no Player
Settings change (it uses `HttpClient`, not `UnityWebRequest`).

1. On the PC that runs Unity: `python scripts/stream_replay.py --synthetic 1500 --serve 8765`
   (standard library only; needs `data/processed/nodes.json` and `edges.json`). Without
   `--synthetic` it replays `data/processed/flights_ectrl.json`. It stops after
   `--duration` seconds (default 600).
2. With the flag on: Play, open the map view, press L. The Console says `LiveFlights: receiving N flights`.

Cloud feed (`aws/README.md`, not tested): put `live_feed.txt` (two lines: https address, token) in
`Application.persistentDataPath`; it replaces `feedUrl`. The Console shows the folder when L is pressed.

Stream graph (`StreamGraph`, added with the same switch; J or dashboard → Controls): the
graph starts empty and is built from the flights the feed reports. Only airports and routes
of the loaded graph can appear; load the `*_ectrl` files for the recorded or cloud feed.

The local `feedUrl` is `127.0.0.1`, so a standalone Quest APK cannot reach it. Licensed data is
only served to the same computer. Not tested in the headset.

## Windows snapshot of 2026-12-09 (B47)

- **Whisper (optional)**: `WhisperInput.cs` needs the package `com.whisper.unity` (git URL
  `https://github.com/Macoron/whisper.unity.git?path=/Packages/com.whisper.unity#1.4.0`, MIT) in the project's
  `Packages/manifest.json`, or the project does not compile. The model `ggml-tiny.en.bin` (74 MB) goes in
  `Assets/StreamingAssets/Whisper/`; it is not in git (download it from the whisper.cpp model repository).
  `VoiceAssistant.useWhisper` is off by default: then Wit / Gemini behave as before.
- **ExpoHall runtime scripts** (`HallBoard`, `HallSound`, `HallDecor`) add themselves when the scene has an object called
  `ExpoHall`; they do nothing in other scenes. The hall model, its editor scripts (`Assets/Editor/ExpoHall*`) and the
  screenshots stay out of this repo.
- **Night look** (`NightLook`) adds itself with the `GraphLoader`; only the Controls button switches it on.
- **Replay controls** need a feed that answers `?days`, `?day=`, `?t=` and `?track=` (see `aws/README.md`); with an older
  feed the day buttons stay hidden and the stream plays as before.
