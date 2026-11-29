# FlightlyVR: mini-project version

An immersive environment to explore airport networks as 3D graphs, made with Unity 6 for
Meta Quest 3 / 3S (through Link) and, for comparison, for monitor, mouse and keyboard.

This branch (`mini-project-data-exploration`) is a reduced version of the project on `main`,
for the "Data Exploration" mini project. Do not merge it into `main`.

## Project steps

| Step | What the application has |
|---|---|
| 1. Import and 3D representation | OpenFlights and EUROCONTROL graph pipelines (Python), 3D layout, map of Europe, globe, timeline, city groups |
| 2. Immersive interaction | Teleport, controller and hand selection, route search, graph search (BFS / DFS), dashboard, filters, guided tour, voice commands (Wit.ai) |
| 3. Evaluation | Headset mode and keyboard mode with the same content, study log with task times, frame-rate monitor |

Not in this version: the realtime Gemini assistant, live flights, real flight connections and the
"By time" search.

## Start here

- Set up a scene: [docs/mini_project_scene_setup.md](docs/mini_project_scene_setup.md)
- Controls: [docs/CONTROLS.md](docs/CONTROLS.md)
- Data sources and licences: [data/README.md](data/README.md)

The repository holds the data pipeline and the Unity scripts, not a full Unity project.
The EUROCONTROL data is licensed for research and is not in the repository.

The globe and the timeline need the EUROCONTROL data set; the public OpenFlights data set has neither.
