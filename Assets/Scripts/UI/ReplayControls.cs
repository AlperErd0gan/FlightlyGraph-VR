using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// The replay controls of the live stream, drawn on the dashboard's Live stream page (DataDashboard). A card says which day
/// and time is shown and what the replay is doing, in plain words. Under it: previous / next day and "Pick a day" (which
/// swaps the controls for year, month and day buttons), then the time slider, play / pause, speed, jumps and a way back
/// to the feed's own clock (the default). Built again with the page; the dashboard calls Tick a few times a second.
/// Works with rays, hands and the mouse (UIKit buttons and a Unity UI slider).
/// </summary>
public class ReplayControls
{
    private const string RecordedMonth = "2021-02-"; // the only month with recorded routes (all its days): the others use great-circle routes
    private const float JumpHour = 3600f;
    private const float JumpMinutes = 600f;
    private const float Row = 48f; // height of a button row: big enough to hit with a ray
    private static readonly string[] MonthNames = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
    private static readonly string[] SpeedWords = { "1 second", "10 seconds", "1 minute", "5 minutes" }; // what one second of watching covers
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Color OnText = new Color(0.03f, 0.08f, 0.13f, 1f);

    private readonly LiveFlights live;
    private readonly Transform root;
    private readonly float width;
    private RectTransform pickerGroup;
    private RectTransform playerGroup;
    private Button pickButton;
    private TextMeshProUGUI dateText;
    private TextMeshProUGUI timeText;
    private TextMeshProUGUI stateText;
    private TextMeshProUGUI noteText;
    private UIIcon playIcon;
    private readonly Button[] speedButtons = new Button[4];
    private Button clockButton;
    private Slider slider;
    private bool dragging;
    private bool picking;
    private bool pickerDirty = true;
    private string shownDay;
    private int viewYear;
    private int viewMonth;

    /// <summary>Builds the controls into `parent`, from `top` down.</summary>
    public ReplayControls(LiveFlights live, Transform parent, float width, float top)
    {
        this.live = live;
        this.root = parent;
        this.width = width;
        Build(top);
        Tick();
    }

    // ---- Keeping in step ------------------------------------------------------

    public void Tick()
    {
        if (live == null || !live.ReplaySupported) return;
        string day = live.CurrentDay;
        if (day != shownDay)
        {
            shownDay = day;
            if (ReplayClock.TryYearMonth(day, out int y, out int m))
            {
                viewYear = y;
                viewMonth = m;
            }
            else if (viewYear == 0) SetViewToLastDay();
            pickerDirty = true;
        }
        pickerGroup.gameObject.SetActive(picking);
        playerGroup.gameObject.SetActive(!picking);
        UIKit.SetButtonLabel(pickButton, picking ? "Back to the replay" : "Pick a day");
        if (picking && pickerDirty)
        {
            pickerDirty = false;
            BuildPicker();
        }

        int second = dragging ? Mathf.RoundToInt(slider.value) : Mathf.RoundToInt(live.ReplaySeconds);
        dateText.text = DayName(day);
        timeText.text = ReplayClock.Clock(second) + " UTC";
        stateText.text = StateLine();
        noteText.text = day != null && !day.StartsWith(RecordedMonth, StringComparison.Ordinal)
            ? "On this day the routes are estimated as straight lines between airports. The times are real."
            : "";
        playIcon.SetShape(live.Paused ? UIIcon.Shape.Play : UIIcon.Shape.Pause);
        for (int i = 0; i < speedButtons.Length; i++) SetOn(speedButtons[i], live.UnityClock && live.SpeedIndex == i);
        clockButton.gameObject.SetActive(live.UnityClock);
        if (!dragging) slider.SetValueWithoutNotify(Mathf.Clamp(live.ReplaySeconds, 0f, ReplayClock.DaySeconds - 1f));
    }

    private static string DayName(string day)
    {
        return day != null && DateTime.TryParseExact(day, "yyyy-MM-dd", Inv, DateTimeStyles.None, out DateTime d)
            ? d.ToString("dddd d MMMM yyyy", Inv)
            : "Waiting for data";
    }

    // One plain sentence: what the replay is doing now.
    private string StateLine()
    {
        if (live.Preparing) return "Preparing " + live.CurrentDay + ", about 30 s. It starts by itself.";
        if (live.EmptyDay) return "The feed has no data for this day. Pick another one.";
        if (!live.UnityClock) return "Following the feed's own clock. Move the slider or press a button to take over.";
        if (live.Paused) return "Paused. Press play to continue.";
        return "Playing: every second you watch is " + SpeedWords[Mathf.Clamp(live.SpeedIndex, 0, SpeedWords.Length - 1)] + " of the day.";
    }

    private void SetViewToLastDay()
    {
        IReadOnlyList<string> days = live.Days;
        if (days != null && days.Count > 0) ReplayClock.TryYearMonth(days[days.Count - 1], out viewYear, out viewMonth);
    }

    // Highlighted (accent, dark text) or plain.
    private static void SetOn(Button button, bool on)
    {
        UIKit.SetButtonColor(button, UIKit.StyleColor(on ? UIKit.ButtonStyle.Primary : UIKit.ButtonStyle.Secondary));
        TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
        if (label != null) label.color = on ? OnText : UIKit.TextColor;
    }

    // ---- Picker: years, months, days ----------------------------------------

    // The built days of a month (month 0: of the whole year): they start at once. The months that have one are the months
    // with data, and the feed builds any other day of them on request.
    private List<string> DaysOf(int year, int month)
    {
        var result = new List<string>();
        foreach (string day in live.Days)
        {
            if (ReplayClock.TryYearMonth(day, out int y, out int m) && y == year && (month == 0 || m == month)) result.Add(day);
        }
        return result;
    }

    private void BuildPicker()
    {
        foreach (Transform child in pickerGroup) UnityEngine.Object.Destroy(child.gameObject);

        var years = new List<int>();
        foreach (string day in live.Days)
        {
            if (ReplayClock.TryYearMonth(day, out int y, out _) && !years.Contains(y)) years.Add(y);
        }
        float yearWidth = Mathf.Min(120f, (width - 8f * (years.Count - 1)) / Mathf.Max(1, years.Count));
        for (int i = 0; i < years.Count; i++)
        {
            int year = years[i];
            Button b = UIKit.Button(pickerGroup, year.ToString(Inv), () => PickYear(year), i * (yearWidth + 8f), 0f, yearWidth, Row,
                                    UIKit.ButtonStyle.Secondary, UIKit.BodySize);
            SetOn(b, year == viewYear);
        }

        // Months without data are off; every calendar day of the others can be chosen.
        float monthWidth = (width - 11f * 6f) / 12f;
        for (int m = 1; m <= 12; m++)
        {
            int month = m;
            bool hasData = DaysOf(viewYear, month).Count > 0;
            Button b = UIKit.Button(pickerGroup, MonthNames[m - 1], () => PickMonth(month), (m - 1) * (monthWidth + 6f), 56f, monthWidth, Row,
                                    UIKit.ButtonStyle.Secondary, UIKit.SmallSize);
            b.interactable = hasData;
            SetOn(b, hasData && month == viewMonth);
        }

        const int perRow = 12;
        float dayWidth = (width - (perRow - 1) * 6f) / perRow;
        string current = live.CurrentDay;
        int count = viewMonth >= 1 && viewMonth <= 12 && viewYear > 0 ? DateTime.DaysInMonth(viewYear, viewMonth) : 0;
        for (int number = 1; number <= count; number++)
        {
            string day = viewYear.ToString("0000", Inv) + "-" + viewMonth.ToString("00", Inv) + "-" + number.ToString("00", Inv);
            int i = number - 1;
            Button b = UIKit.Button(pickerGroup, number.ToString(Inv), () => PickDay(day), (i % perRow) * (dayWidth + 6f),
                                    112f + (i / perRow) * 52f, dayWidth, 46f, UIKit.ButtonStyle.Secondary, UIKit.BodySize);
            bool selected = day == current;
            if (selected || live.IsBuilt(day)) SetOn(b, selected);
            else
            {
                // Built on request: fainter, so that the days that start at once stand out.
                UIKit.SetButtonColor(b, new Color(1f, 1f, 1f, 0.04f));
                TextMeshProUGUI label = b.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null) label.color = UIKit.MutedTextColor;
            }
        }
        UIKit.Text(pickerGroup, "Faint days are prepared when you pick them (about 30 s). The others start at once.", 16f,
                   UIKit.MutedTextColor, 0f, 272f, width, 22f);
        UIKit.Text(pickerGroup, "Routes are great-circle approximations on every day except February 2021, which has recorded routes. The times are real.", 16f,
                   UIKit.MutedTextColor, 0f, 296f, width, 22f);
    }
    private void PickDay(string day)
    {
        live.SetDay(day);
        picking = false; // back to the replay, on the day just chosen
        Tick();
    }

    private void PickYear(int year)
    {
        viewYear = year;
        // The same month if it is built that year, else the first one that is.
        if (DaysOf(year, viewMonth).Count == 0)
        {
            List<string> days = DaysOf(year, 0);
            if (days.Count > 0) ReplayClock.TryYearMonth(days[0], out _, out viewMonth);
        }
        pickerDirty = true;
        Tick();
    }

    private void PickMonth(int month)
    {
        viewMonth = month; // every day of it can be chosen
        pickerDirty = true;
        Tick();
    }
    // ---- Build ---------------------------------------------------------------

    private void Build(float top)
    {
        // What is shown: day, time, and a sentence about what the replay does.
        UIKit.Card(root, 0f, top, width, 96f, UIKit.SurfaceColor);
        dateText = UIKit.Text(root, "", 28f, UIKit.TextColor, 20f, top + 8f, width - 240f, 40f);
        dateText.fontStyle = FontStyles.Bold;
        dateText.textWrappingMode = TextWrappingModes.NoWrap;
        timeText = UIKit.Text(root, "", 40f, UIKit.AccentColor, width - 240f, top + 4f, 220f, 52f, TextAlignmentOptions.Right);
        timeText.fontStyle = FontStyles.Bold;
        timeText.textWrappingMode = TextWrappingModes.NoWrap;
        stateText = UIKit.Text(root, "", 17f, UIKit.MutedTextColor, 20f, top + 54f, width - 40f, 36f);

        // Which day.
        float y = top + 108f;
        float side = 190f;
        UIKit.Button(root, "Previous day", () => live.StepDay(-1), 0f, y, side, Row, UIKit.ButtonStyle.Secondary, UIKit.SmallSize,
                     UIIcon.Shape.Previous);
        pickButton = UIKit.Button(root, "Pick a day", () => { picking = !picking; pickerDirty = true; Tick(); }, side + 8f, y,
                                  width - 2f * side - 16f, Row, UIKit.ButtonStyle.Secondary, UIKit.BodySize, UIIcon.Shape.Timeline);
        UIKit.Button(root, "Next day", () => live.StepDay(+1), width - side, y, side, Row, UIKit.ButtonStyle.Secondary, UIKit.SmallSize,
                     UIIcon.Shape.Next);

        y += Row + 14f;
        pickerGroup = UIKit.NewRect("Replay Picker", root);
        UIKit.Place(pickerGroup, 0f, y, width, 340f);
        playerGroup = UIKit.NewRect("Replay Player", root);
        UIKit.Place(playerGroup, 0f, y, width, 340f);
        BuildPlayer();
    }

    // Time slider, play / pause, speed, jumps.
    private void BuildPlayer()
    {
        Transform p = playerGroup;
        UIKit.Text(p, "Drag the slider to a time of day, then let go.", 16f, UIKit.MutedTextColor, 0f, 0f, width, 20f);
        BuildSlider(p, 10f, 26f, width - 20f, 44f);
        for (int hour = 0; hour <= 24; hour += 6)
        {
            float tx = 10f + (width - 20f) * hour / 24f;
            UIKit.Text(p, ReplayClock.Clock(hour * 3600), 16f, UIKit.MutedTextColor, tx - 40f, 74f, 80f, 22f, TextAlignmentOptions.Top);
        }

        float y = 108f;
        Button play = UIKit.Button(p, "", () => live.SetPaused(!live.Paused), 0f, y, 64f, 56f, UIKit.ButtonStyle.Primary, 28f,
                                   UIIcon.Shape.Play);
        playIcon = play.GetComponentInChildren<UIIcon>();
        UIKit.Text(p, "Speed", 16f, UIKit.MutedTextColor, 80f, y + 16f, 60f, 22f);
        for (int i = 0; i < speedButtons.Length; i++)
        {
            int index = i;
            speedButtons[i] = UIKit.Button(p, ReplayClock.Speeds[i] + "x", () => live.SetSpeed(index), 140f + i * 98f, y, 90f, 56f,
                                           UIKit.ButtonStyle.Secondary, UIKit.BodySize);
        }
        // Only while Unity runs the clock: the way back to the feed's own.
        clockButton = UIKit.Button(p, "Feed's own clock", () => live.SetUnityClock(false), width - 236f, y, 236f, 56f,
                                   UIKit.ButtonStyle.Ghost, UIKit.SmallSize);

        y += 72f;
        float x = 0f;
        x = Jump(p, "1 hour back", -JumpHour, x, y, 150f);
        x = Jump(p, "10 min back", -JumpMinutes, x, y, 150f);
        x = Jump(p, "1 hour on", +JumpHour, x, y, 150f);
        UIKit.Button(p, "Start of day", live.RestartDay, x, y, 150f, Row, UIKit.ButtonStyle.Secondary, UIKit.SmallSize);

        noteText = UIKit.Text(p, "", 16f, UIKit.MutedTextColor, 0f, y + Row + 12f, width, 44f);
    }

    private float Jump(Transform parent, string label, float seconds, float x, float y, float w)
    {
        UIKit.Button(parent, label, () => live.Jump(seconds), x, y, w, Row, UIKit.ButtonStyle.Secondary, UIKit.SmallSize);
        return x + w + 8f;
    }

    // As the timeline's: transparent hit area, only the handle drawn. Dragging only moves the shown time; the jump is made on
    // release, so that one drag is one jump and not hundreds of requests.
    private void BuildSlider(Transform parent, float x, float y, float w, float h)
    {
        Image track = UIKit.Card(parent, x - 10f, y, w + 20f, h, UIKit.SurfaceColor);
        track.name = "Slider Background";
        RectTransform rect = UIKit.NewRect("Replay Slider", parent);
        UIKit.Place(rect, x, y, w, h);
        Image hitArea = rect.gameObject.AddComponent<Image>();
        hitArea.color = new Color(1f, 1f, 1f, 0f);
        slider = rect.gameObject.AddComponent<Slider>();
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0f;
        slider.maxValue = ReplayClock.DaySeconds - 1f;
        slider.wholeNumbers = false;
        slider.transition = Selectable.Transition.None;
        Navigation nav = slider.navigation;
        nav.mode = Navigation.Mode.None;
        slider.navigation = nav;

        RectTransform handleArea = UIKit.NewRect("Handle Area", rect);
        UIKit.Stretch(handleArea);
        RectTransform handle = UIKit.NewRect("Handle", handleArea);
        handle.anchorMin = new Vector2(0f, 0f);
        handle.anchorMax = new Vector2(0f, 1f);
        handle.sizeDelta = new Vector2(26f, 0f);
        Image bar = UIKit.Box(handle, "Bar", new Color(1f, 1f, 1f, 0.55f), 0f);
        bar.rectTransform.anchorMin = new Vector2(0.5f, 0f);
        bar.rectTransform.anchorMax = new Vector2(0.5f, 1f);
        bar.rectTransform.sizeDelta = new Vector2(3f, 0f);
        Image knob = UIKit.Box(handle, "Knob", UIKit.HighlightColor, 13f);
        knob.rectTransform.anchorMin = knob.rectTransform.anchorMax = new Vector2(0.5f, 1f);
        knob.rectTransform.sizeDelta = new Vector2(26f, 26f);
        slider.handleRect = handle;
        slider.targetGraphic = knob;

        slider.onValueChanged.AddListener(value => dragging = true); // only the user changes it (the clock uses SetValueWithoutNotify)
        var trigger = rect.gameObject.AddComponent<EventTrigger>();
        var release = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
        release.callback.AddListener(_ =>
        {
            if (!dragging) return;
            dragging = false;
            live.Seek(slider.value);
        });
        trigger.triggers.Add(release);
    }
}
