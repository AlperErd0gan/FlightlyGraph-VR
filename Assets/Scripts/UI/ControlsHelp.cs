/// <summary>
/// Every control of the app in one table: shown on the dashboard's Controls page and in
/// the guided tour. Keep it in sync with docs/CONTROLS.md (which has the long version).
/// Rows with only an action are section titles. The last column is the mouse and keyboard:
/// the Editor, and the Desktop condition of the immersion study (StudyCondition), where the
/// Controls pages show only that column ("-" rows have no desktop counterpart and are left out).
/// </summary>
public static class ControlsHelp
{
    public struct Row
    {
        public string action;
        public string controller;
        public string hands;
        public string editor;
        public bool IsSection => controller == null;
        /// <summary>Shown in the Desktop condition's tables (sections always; rows with a mouse / keyboard way).</summary>
        public bool OnDesktop => IsSection || (editor != null && editor != "-");
    }

    /// <summary>Column title of the mouse / keyboard column in the Desktop condition.</summary>
    public const string DesktopColumn = "Mouse / keyboard";

    /// <summary>Set by DataDashboard: the live stream's row is listed only when the stream is switched on.</summary>
    public static bool ShowLiveStream;

    private const string LiveStreamRow = "Live stream (replay feed, on the map)";
    private const string StreamGraphRow = "Stream graph (empty, then built from the feed)";
    private const string ReplayRow = "Live stream: day / time (replay)";

    public static Row[] Rows => ShowLiveStream ? AllRows
        : System.Array.FindAll(AllRows, row => row.action != LiveStreamRow && row.action != StreamGraphRow && row.action != ReplayRow);

    private static readonly Row[] AllRows =
    {
        Section("Graph"),
        R("Select airport / route", "point + trigger", "point + pinch", "click"),
        R("Airport name", "point at it (no trigger)", "point at it", "hover the mouse"),
        R("Look around", "turn your head", "same", "right mouse + drag, or arrow keys"),
        R("Route to a 2nd airport", "hold trigger on it", "hold pinch on it", "Shift + click"),
        R("  ...or", "point at it, press A / X", "-", "-"),
        R("Clear the selection", "trigger on empty space", "pinch on empty space", "Esc"),
        R("Move / teleport", "hold trigger on floor, release", "hold pinch on floor", "W A S D, scroll; Q / E down / up"),
        R("Go to an airport", "teleport next to it", "same", "double-click it"),
        Section("Views"),
        R("Dashboard", "left menu button / wrist Menu", "wrist Menu", "Menu (lower left) or F1"),
        R("Top routes / regional", "L3 (left stick click)", "left palm up + pinch", "V"),
        R("Timeline", "Timeline (dashboard)", "same", "T"),
        R("City groups on / off", "Clusters page", "same", "C"),
        R("Map / 3D view", "B (or dashboard: Map view)", "dashboard: Map view", "M"),
        R("Map: flat / dome", "Dome button (on the map)", "same", "G"),
        R("Live flights", "dashboard: Live flights", "same", "P, [ / ] speed"),
        R(LiveStreamRow, "dashboard: Live stream", "same", "L"),
        R(StreamGraphRow, "dashboard: Live stream", "same", "J"),
        R(ReplayRow, "dashboard: Live stream", "same", "dashboard: Live stream"),
        R("Night look (colours, glow, trails)", "dashboard: Controls", "same", "click: Controls button"),
        R("Hall sound: louder / quieter / off", "dashboard: Controls", "same", "click: Controls buttons"),
        R("Go to graph centre", "R3 (right stick click)", "Controls page button", "H"),
        R("Start screen (Home)", "Home on left wrist (turn it to you)", "same", "Home (lower left) or Home key"),
        Section("Panels"),
        R("Press a button / row", "point + trigger", "point + pinch / poke", "click"),
        R("Move the dashboard", "hold trigger on an empty spot, move", "pinch an empty spot, move", "drag an empty spot"),
        R("Change the month", "drag slider, Prev / Next", "same", "drag / click"),
        R("Open / close a city", "trigger on city / its label", "pinch on it", "click"),
        R("Close the info card", "X on the card", "same", "X / Esc"),
        R("Graph search (BFS / DFS / by time)", "bar under an airport's card", "same", "click"),
        R("Aircraft details (flights, stream)", "point + trigger on it", "point + pinch", "click"),
        R("Real connection (live flights)", "route to a 2nd airport", "same", "Shift + click"),
        R("Reduce motion (comfort)", "Controls page button", "same", "click"),
    };

    /// <summary>Voice assistant: hold Y (N in the Editor), say it, release. Shown on the Controls page's Voice tab.</summary>
    public static readonly (string say, string does)[] Voice =
    {
        ("\"help\"", "lists what you can say"),
        ("\"show Istanbul\" · \"find FRA\" · \"London\"", "selects the airport, turns you to it"),
        ("\"route from London to Ankara\"", "fewest stops; real flights with Live flights"),
        ("\"describe\" · \"what is this\"", "tells about the selection"),
        ("\"clear\" · \"close\"", "clears the selection"),
        ("\"regional view\" · \"top routes\"", "view mode"),
        ("\"map view\" · \"3D view\"", "map of Europe / 3D layout"),
        ("\"filter cargo\" · \"filter Turkey\" · \"reset filters\"", "filters"),
        ("\"play\" · \"show April 2020\" · \"all months\"", "timeline"),
        ("\"open dashboard\" · \"open insights\"", "dashboard and its pages"),
        ("\"group cities\" · \"ungroup cities\"", "city groups"),
        ("\"live flights\" · \"faster\" · \"stop the flights\"", "flight simulation"),
        ("\"go to the centre\"", "same as R3"),
        ("\"start tour\" · \"next\" · \"stop tour\"", "guided tour"),
        ("\"stop\" · \"quiet\"", "stops speech and the timeline"),
    };

    private static Row Section(string title) => new Row { action = title };

    private static Row R(string action, string controller, string hands, string editor) =>
        new Row { action = action, controller = controller, hands = hands, editor = editor };
}
