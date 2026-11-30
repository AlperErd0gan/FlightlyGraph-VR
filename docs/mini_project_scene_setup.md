# Set up a new scene for the mini project

Branch: `mini-project-data-exploration`. This document follows the writing rules of ASD-STE100
Simplified Technical English.

## 1. Purpose

This document tells you how to make a new Unity scene for the mini project.
The scene shows airports and routes as a 3D graph.
You can use the scene in two modes:

| Mode | Hardware | Name in the code |
|---|---|---|
| Headset | Meta Quest 3 or 3S, connected to a Windows PC with Link | `Immersive` |
| Keyboard | Monitor, mouse and keyboard | `Desktop` |

The two modes use the same scene, the same data and the same functions.

## 2. Necessary items

- Unity 6 (6000.3.24f1 or newer).
- A 3D project with the Universal Render Pipeline (URP).
- For headset mode: a Windows PC, the Meta Quest Link software and a Link connection.
- For voice: the Meta Voice SDK and your own Wit.ai account.
- Python 3, only if you must make the data files again.

## 3. Install the packages

1. Open **Window > Package Manager**.
2. Install these packages:
   - `com.unity.nuget.newtonsoft-json`
   - XR Interaction Toolkit 3.6.1
   - XR Hands
   - OpenXR Plugin
   - Input System
3. Open the XR Interaction Toolkit package.
4. Import the samples **Starter Assets** and **Hands Interaction Demo**.
5. Import the TextMeshPro Essential Resources. Unity shows this option when it is necessary.
6. For voice, install the Meta Voice SDK.

## 4. Set the project settings

1. Open **Edit > Project Settings > Player**.
2. Set **Active Input Handling** to **Input System Package** or **Both**.
3. Open **XR Plug-in Management**.
4. In the Windows tab, select **OpenXR**.
5. In the OpenXR settings, add the interaction profile for the Meta Quest controllers.

## 5. Copy the files

1. Copy the folder `Assets/Scripts` from the branch into your project.
2. Copy the folder `Assets/Shaders`.
3. Copy the folder `Assets/Resources`.
4. Wait until Unity compiles the scripts.
5. Make sure that the Console shows no red errors.

**Note:** Yellow warnings with the text `obsolete` do not stop the application.

## 6. Add the data files

Make the folder `Assets/StreamingAssets`. Then select one data set.

| | Data set A: OpenFlights (public) | Data set B: EUROCONTROL (licensed) |
|---|---|---|
| Node file | `nodes_3d.json` | `nodes_3d_ectrl.json` |
| Edge file | `edges.json` | `edges_ectrl.json` |
| Time file | none | `meta_ectrl.json` |
| Timeline | **not available** | available |
| Globe (Dome) | **not available** | available |
| Flat map | available | available |

1. Copy the files of your data set from `data/processed` into `Assets/StreamingAssets`.
2. For the maps, also copy these files:
   - `geomap.json`
   - `geomap_dark.png`
   - `globe_dark.png`
   - `globe_labels.json`
3. To use the intro video, copy your video into the same folder. Its name must be `intro_background.mp4`.

**CAUTION: The EUROCONTROL licence permits research use only. Do not put the `*_ectrl` files
in git. Do not send them to other persons without permission.**

**Note:** The globe and the timeline operate only with data set B. The program finds the globe
condition from the text `ectrl` in the node file name.

## 7. Make the scene

1. Select **File > New Scene**.
2. Select a scene with a camera and a directional light.
3. Delete the object **Main Camera**.
4. Save the scene with the name `MiniProject`.

### 7.1 Add the floor

1. Select **GameObject > 3D Object > Plane**.
2. Set the name to `Floor`.
3. Set **Position** to `0, 0, 0`.
4. Set **Scale** to `2, 1, 2`.
5. Add the component **Teleportation Area**.

### 7.2 Add the XR rig

1. Find the prefab **XR Origin Hands (XR Rig)** in the Hands Interaction Demo samples.
2. Drag the prefab into the scene.
3. Set **Position** to `0, 0, 0`.
4. If you do not use hands, use **XR Origin (XR Rig)** from the Starter Assets.

### 7.3 Make the edge material

1. Select **Assets > Create > Material**.
2. Set the name to `EdgeRibbon`.
3. Set the shader to **FlightlyVR/EdgeRibbon**.

### 7.4 Add the graph object

1. Select **GameObject > Create Empty**.
2. Set the name to `Graph`.
3. Set **Position** to `0, 1.5, 0`.
4. Add these components:

| Component | Function |
|---|---|
| `GraphLoader` | Loads the data and draws the airports and routes |
| `XRGraphInput` | Selection with the controllers and hands |
| `GraphSelector` | Highlights the selected item |
| `GraphInfoPanel` | Shows the information card |
| `HubLabels` | Shows airport codes |
| `ConnectionFinder` | Finds a route between two airports |
| `DataDashboard` | Menu, timeline, city groups and map |
| `GraphViewMode` | Top routes view and regional view |
| `GuidedTour` | Guided tour |
| `HandTeleport` | Teleport without a thumbstick |

### 7.5 Set the values of `GraphLoader`

| Field | Value |
|---|---|
| Nodes File Name | `nodes_3d.json` (data set B: `nodes_3d_ectrl.json`) |
| Edges File Name | `edges.json` (data set B: `edges_ectrl.json`) |
| Meta File Name | empty (data set B: `meta_ectrl.json`) |
| Edge Material | `EdgeRibbon` |
| Position Scale | `1` |
| Edge Shape | `Around Center` |
| Max Visible Edges | `0` |
| Edge Width | `0.005` |
| Color By Community | selected |

Keep the default values of all other fields.

**Note:** With `Max Visible Edges` at `0`, routes show only after you select an airport.

### 7.6 Components that you must not add

These items add themselves when you press Play. Do not add them.

- Start screen, intro sound (plays once) and intro video
- Graph intro, selection pulse and route dots
- Globe button, graph search and airport name on hover
- Play area dome, keyboard mode
- Study log and performance monitor

## 8. Add voice (optional)

The application operates without voice. To add voice, do these steps.

1. Make an empty object with the name `VoiceInput`.
2. Add the component `VoiceAssistant`.
3. Set up a Wit configuration in the Meta Voice SDK. Use your own Wit.ai token.
4. Add the component **AppVoiceExperience** to `VoiceInput`.
5. Add a **TTS Speaker** with its TTS service from the Meta Voice SDK.
6. Add the component `NodeNarrator` to the object `Graph`.

For the SDK menu names, refer to the Meta Voice SDK documentation.

**CAUTION: Do not put the Wit token in git.**

## 9. Run the application in headset mode

1. Connect the headset to the PC.
2. Start Link in the headset.
3. In Unity, press **Play**.
4. Put on the headset.
5. On the start screen, point at **Start exploring** and pull the trigger.

## 10. Run the application in keyboard mode

Use one of these two methods.

**In the Unity Editor**

1. Make an empty object with the name `Study`.
2. Add the component `StudyCondition`.
3. Set **Condition** to `Desktop`.
4. Press **Play**.

**In a Windows build**

1. Start the `.exe` file with the argument `-desktop`.
2. For headset mode, start the file with the argument `-immersive`.

**Note:** For a build, add the shaders to the build. Assign an Unlit material to
`GeoMapView > Map Material`. Add the shader `FlightlyVR/SkyVideo` to
**Project Settings > Graphics > Always Included Shaders**.

## 11. Controls

| Task | Headset | Keyboard mode |
|---|---|---|
| Look around | Move your head | Hold the right mouse button and move, or use the arrow keys |
| Move | Teleport | `W A S D`, `Q E`, scroll wheel |
| Go to an airport | Teleport | Double-click the airport |
| Select | Trigger or pinch | Click |
| Find a route | Select, point at a second airport, press `A` or `X` | `Shift` + click |
| Menu | Left menu button | `F1` or the **Menu** button |
| Map / 3D | `B` | `M` |
| Flat map / globe | **Dome** button | `G` |
| Timeline | Dashboard | `T` |
| Top routes / regional | Left stick click | `V` |
| Go to the graph centre | Right stick click | `H` |
| Speak (voice) | Hold `Y` | Hold `N` |

The full list is in `docs/CONTROLS.md`.

## 12. Compare headset mode and keyboard mode

This section is for the evaluation (step 3 of the project subject).

### 12.1 Before a session

1. Give each participant a code, for example `P01`. Do not record names.
2. Write the tasks. Use the same tasks in the two modes.
3. Change the order of the modes between participants. This decreases the learning effect.
4. Set the participant code in one of these ways:
   - Start the build with `-participant P01`.
   - Add the component `StudyLogger` to the object `Study`. Set the field **Participant**.

### 12.2 During a session

1. Start the application in the first mode.
2. Press `F5` when a task starts.
3. Press `F6` when the participant completes the task.
4. Do steps 2 and 3 for each task.
5. Stop the application.
6. Do the same procedure in the second mode.

### 12.3 Examples of tasks

- Find the airport with the most routes.
- Find a route between two airports. Count the stops.
- Find an airport in a given country.

### 12.4 The results

Each run makes one CSV file. The Console shows its path. On Windows, the folder is:

`C:\Users\<user>\AppData\LocalLow\<company name>\<product name>\`

The file name is `study_<participant>_<mode>_<date>_<time>.csv`.
It contains task times, selections, button presses, view changes and head movement.

To record the frame rate, press `F3`. This makes a second CSV file.

**Note:** With Link, the frame rate is the frame rate of the PC.

## 13. Check the scene

Do these checks before a session.

| Check | Correct result |
|---|---|
| Press Play | The Console shows `GraphLoader: loaded ... nodes` |
| Start screen | You see the start screen and hear a quiet sound |
| Select an airport | The airport pulses and its routes show with moving dots |
| Press `F1` | The dashboard opens |
| Open the map | The map of Europe shows the airports |
| Keyboard mode | The Console shows `StudyCondition: Desktop` |

If the routes have a magenta colour, the edge shader did not compile. Read the Console.
