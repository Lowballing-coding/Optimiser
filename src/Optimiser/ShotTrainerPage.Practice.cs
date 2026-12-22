using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Optimiser;

// The Practice tab: drills BakkesMod runs in the game (TKO's aerial control, training packs, custom maps), one at a time
// or as a session that moves on by itself.
public partial class ShotTrainerPage
{
    const string OwnPacksSetting = "TrainingPacks", MinutesSetting = "PracticeMinutes", TkoSetting = "TkoDifficulty";
    readonly DispatcherTimer practice = new() { Interval = TimeSpan.FromSeconds(5) };
    List<PracticeStep> plan = [];
    int step = -1;           // the session's step, or -1 without one
    Drill? drilling;          // the drill in the game now
    DateTime since;          // when it started
    CancellationTokenSource? starting;
    (string Title, string Note) practiceTitle = ("Practice", "Drills in the game, through BakkesMod."); // the top of the page on this tab
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };

    int Minutes => int.TryParse(Settings.GetText(MinutesSetting), out var m) ? m : 30;
    static string[] Goals => Settings.GetList(Drills.GoalsSetting) is { Length: > 0 } picked ? picked : Drills.FirstGoals;
    int TkoLevel => int.TryParse(Settings.GetText(TkoSetting), out var d) ? Math.Clamp(d, 0, 3) : 1;

    void SetUpPractice()
    {
        practice.Tick += (_, _) => OnPracticeTick();
        clock.Tick += (_, _) => ShowClock();
        Coach.Changed += () => Dispatcher.InvokeAsync(() => { if (IsVisible && !sample) { ShowPractice(); ShowCoach(); } });
        foreach (var minutes in new[] { 15, 30, 45, 60 })
            MinutesPicker.Children.Add(Pick("Minutes", $"{minutes} min", minutes, () => { Settings.SetText(MinutesSetting, $"{minutes}"); ShowPractice(); }));
        foreach (var skill in Drills.Skills.Where(s => Drills.Packs.Any(p => p.Skill == s)))
        {
            var chip = new System.Windows.Controls.Primitives.ToggleButton { Style = (Style)FindResource("Chip"), Content = skill, Tag = skill };
            chip.Click += (_, _) =>
            {
                if (sample) return;
                Settings.SetList(Drills.GoalsSetting, [.. GoalList.Children.Cast<System.Windows.Controls.Primitives.ToggleButton>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag)]);
                ShowPractice();
            };
            GoalList.Children.Add(chip);
        }
        for (var i = 0; i < Bakkes.TkoLevels.Length; i++)
        {
            var level = i;
            TkoPicker.Children.Add(Pick("Tko", Bakkes.TkoLevels[i], i, () => { Settings.SetText(TkoSetting, $"{level}"); ShowPractice(); }));
        }
        foreach (var skill in Drills.Skills.Where(s => Drills.Packs.Any(p => p.Skill == s)).Prepend("All"))
            SkillPicker.Children.Add(Pick("Skill", skill, skill, () => ShowPacks()));
        ((RadioButton)SkillPicker.Children[0]).IsChecked = true;
    }

    // Click, not Checked, so showing the saved choice doesn't save it again.
    RadioButton Pick(string group, string text, object tag, Action picked)
    {
        var pick = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = group, Content = text, Tag = tag };
        pick.Click += (_, _) => { if (!sample) picked(); };
        return pick;
    }

    void ShowPractice() => ShowPractice(Bakkes.Installed, Bakkes.HasPlugin("TKOAirRollPractice"), Bakkes.TkoRuns(),
        Bakkes.Maps(Training.EpicInstall()?["dir"]?.ToString(), Path.GetDirectoryName(Training.ShiftExe)!),
        Coach.WeakSkill(Coach.Matches(), Goals), Drills.WeakSkill(Training.PerShot(Training.Attempts(), Training.Shots)),
        Drills.Week(Settings.GetList(Drills.LogSetting), DateTime.Today), (int)Training.Number(Training.Load(), "player_level", 2));

    void ShowPractice(bool installed, bool tko, List<TkoRun> runs, List<Drill> maps, string? weakOnline, string? weakBot, Dictionary<string, int> week, int level)
    {
        foreach (RadioButton pick in MinutesPicker.Children) pick.IsChecked = (int)pick.Tag == Minutes;
        foreach (RadioButton pick in TkoPicker.Children) pick.IsChecked = (int)pick.Tag == TkoLevel;
        foreach (System.Windows.Controls.Primitives.ToggleButton chip in GoalList.Children) chip.IsChecked = Goals.Contains((string)chip.Tag);
        MinutesPicker.IsEnabled = GoalList.IsEnabled = step < 0;
        var weak = weakOnline ?? weakBot; // real matches say more than the bot does
        if (step < 0) plan = Drills.Plan(Minutes, level, tko ? Bakkes.Tko(TkoLevel) : null, Goals, weak, week, DateTime.Today);
        var first = weak != null && Goals.Contains(weak);
        practiceTitle = (first ? $"Work on {weak!.ToLowerInvariant()} first" : "Practice", $"Drills in the game, made for {Training.Levels[Math.Clamp(level, 1, 4)]}, starting with "
            + (!first ? "the goals you've practised least this week." : weakOnline != null ? "where you're furthest behind in your online matches." : "what you miss most against the bot."));
        if (PracticeTabButton.IsChecked == true) (TabTitle.Text, TabNote.Text) = practiceTitle;
        WeekText.Text = week.Count == 0 ? "Nothing practised here in the last 7 days."
            : $"{week.Values.Sum()} min in the last 7 days: " + string.Join(", ", week.OrderByDescending(w => w.Value).Select(w => $"{w.Key.ToLowerInvariant()} {w.Value}")) + ".";
        ShowPlan();

        if (!installed && drilling == null) Say("BakkesMod isn't installed. Get it from bakkesmod.com to use this tab.", "Warn");
        TkoPanel.Visibility = tko ? Visibility.Visible : Visibility.Collapsed;
        var here = runs.Where(r => r.Difficulty == Bakkes.TkoLevels[TkoLevel]).ToList();
        TkoNote.Text = here.Count == 0 ? $"No runs on {Bakkes.TkoLevels[TkoLevel]} yet."
            : $"Last run on {Bakkes.TkoLevels[TkoLevel]}: {here[^1].Accuracy:0}% accuracy, best combo {here[^1].BestCombo}. Your best: {here.Max(r => r.Accuracy):0}%."
              + (TkoLevel < 3 && here.Count >= 3 && here.TakeLast(3).Average(r => r.Accuracy) >= 80 ? $" Over 80% three times running: try {Bakkes.TkoLevels[TkoLevel + 1]}." : "");
        ShowPacks(level);

        MapList.Children.Clear();
        foreach (var map in maps) MapList.Children.Add(Card(map, level));
        NoMaps.Visibility = maps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // The drill that's on, or the plan's first one, with the plan down the side.
    void ShowPlan()
    {
        var now = drilling ?? plan.ElementAtOrDefault(Math.Max(step, 0))?.Drill;
        DrillTitle.Text = now == null ? "Pick a goal to get a plan" : drilling == null && step < 0 ? $"First up: {now.Name}" : now.Name;
        DrillAbout.Text = now?.About ?? "";
        Pitch.Skill = now?.Skill ?? "";
        ShowClock();

        PlanTitle.Text = $"Today's plan, {plan.Sum(p => p.Minutes)} minutes";
        PlanList.Children.Clear();
        for (var i = 0; i < plan.Count; i++)
        {
            var (drill, minutes) = plan[i];
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            var time = new TextBlock { Text = $"{minutes} min", Style = (Style)FindResource("MutedText"), Margin = new Thickness(12, 3, 0, 0) };
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(time);
            var mark = new TextBlock { Text = i < step ? "\uE73E" : $"{i + 1}", FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (i < step) mark.FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons");
            mark.Foreground = Paint(i == step ? "Ink" : i < step ? "Good" : "Muted");
            row.Children.Add(new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top,
                BorderBrush = Paint(i == step ? "Accent" : i < step ? "Good" : "Edge"), Background = i == step ? Paint("Accent") : null, Child = mark,
            });
            var text = new StackPanel { Margin = new Thickness(0, 3, 0, 0) };
            text.Children.Add(new TextBlock { Text = drill.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = i < step ? "Done" : drill.Skill, Style = (Style)FindResource("MutedText"), FontSize = 13, Margin = new Thickness(0, 2, 0, 0) });
            row.Children.Add(text);
            PlanList.Children.Add(row);
        }
        SessionButton.Content = step < 0 ? "Start session" : "Stop session";
        SkipButton.Visibility = step < 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // Time left in a session's drill, time so far in one started by itself, or how long the first one will be.
    void ShowClock()
    {
        if (sample) return;
        var gone = drilling == null ? TimeSpan.Zero : DateTime.Now - since;
        var left = plan.ElementAtOrDefault(Math.Max(step, 0)) is { } now && (step >= 0 || drilling == null) ? TimeSpan.FromMinutes(now.Minutes) - gone : gone;
        Clock.Text = FpsChart.Time((int)Math.Max(0, left.TotalSeconds));
    }

    void ShowPacks(int? at = null)
    {
        var level = at ?? (int)Training.Number(Training.Load(), "player_level", 2);
        var skill = SkillPicker.Children.Cast<RadioButton>().FirstOrDefault(p => p.IsChecked == true)?.Tag as string ?? "All";
        PackList.Children.Clear();
        foreach (var pack in OwnPacks().Concat(Drills.Packs).Where(p => skill == "All" || p.Skill == skill || p.Skill == OwnSkill))
            PackList.Children.Add(Card(pack, level));
    }

    // Two cards to a row, however wide the page is.
    void OnCardRoom(object sender, SizeChangedEventArgs e) => ((WrapPanel)sender).ItemWidth = Math.Floor(e.NewSize.Width / 2);

    const string OwnSkill = "Your packs";

    // Kept as "code|name".
    IEnumerable<Drill> OwnPacks() => sample ? [] : Settings.GetList(OwnPacksSetting).Select(p => p.Split('|', 2)).Where(p => p.Length == 2 && Drills.Code(p[0]) != null)
        .Select(p => new Drill(p[1], OwnSkill, 0, "", "load_training " + Drills.Code(p[0])));

    Button Card(Drill drill, int level)
    {
        var body = new StackPanel();
        var top = new DockPanel();
        FrameworkElement? corner = drill.Level > 0 ? new Border { Style = (Style)FindResource("Badge"), Child = new TextBlock { Text = Training.Levels[drill.Level] } } : null;
        if (drill.Skill == OwnSkill)
        {
            var remove = new Button { Style = (Style)FindResource("SecondaryButton"), FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons"), Content = "\uE74D", MinWidth = 36, ToolTip = "Remove" };
            AutomationProperties.SetName(remove, $"Remove {drill.Name}");
            remove.Click += (_, e) =>
            {
                e.Handled = true; // not a click on the card
                Settings.SetList(OwnPacksSetting, [.. Settings.GetList(OwnPacksSetting).Where(p => p != $"{drill.Code}|{drill.Name}")]);
                ShowPacks();
            };
            corner = remove;
        }
        if (corner != null)
        {
            DockPanel.SetDock(corner, Dock.Right);
            top.Children.Add(corner);
        }
        top.Children.Add(new TextBlock { Text = drill.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(top);
        if (drill.About != "")
            body.Children.Add(new TextBlock { Text = drill.About, Style = (Style)FindResource("MutedText"), FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0) });
        if (drill.Code != null)
            body.Children.Add(new TextBlock { Text = drill.By == "" ? drill.Code : $"{drill.By}, {drill.Code}", Style = (Style)FindResource("MutedText"), FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0) });
        var card = new Button { Style = (Style)FindResource("ShotCard"), Width = double.NaN, Content = body };
        if (drill.Level == level && level > 0) card.BorderBrush = Paint("Accent");
        AutomationProperties.SetName(card, $"Play {drill.Name}");
        card.Click += async (_, _) =>
        {
            if (sample) return;
            EndSession();
            await Play(drill);
        };
        return card;
    }

    void Say(string text, string colour) => (PracticeState.Text, PracticeDot.Fill) = (text, Paint(colour));

    async Task Play(Drill drill)
    {
        Finish();
        starting?.Cancel(); // the last one pressed wins
        var mine = starting = new CancellationTokenSource();
        string? problem;
        try { problem = await Bakkes.Play(drill.Commands, text => Say(text, "Warn"), mine.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = $"Couldn't set up BakkesMod: {e.Message}"; }
        if (mine != starting) return;
        if (problem != null)
        {
            EndSession();
            Say(problem, "Warn");
            return;
        }
        (drilling, since) = (drill, DateTime.Now);
        practice.Start();
        clock.Start();
        ShowPlan();
        OnPracticeTick();
    }

    // Counts the drill's time towards the week, up to an hour in case the game was left open.
    void Finish()
    {
        practice.Stop();
        clock.Stop();
        if (drilling == null) return;
        var minutes = (int)Math.Round(Math.Min(60, (DateTime.Now - since).TotalMinutes));
        Settings.SetList(Drills.LogSetting, Drills.Logged(Settings.GetList(Drills.LogSetting), DateTime.Today, drilling.Skill, minutes));
        drilling = null;
    }

    void EndSession()
    {
        starting?.Cancel();
        Finish();
        step = -1;
        ShowPractice();
    }

    async Task NextStep()
    {
        Finish();
        if (++step >= plan.Count)
        {
            EndSession();
            Say("Session done. Nice work.", "Good");
            return;
        }
        ShowPlan();
        await Play(plan[step].Drill);
    }

    async void OnPracticeTick()
    {
        if (drilling == null) return;
        if (!Bakkes.GameOpen)
        {
            EndSession();
            Say("Rocket League closed. Your practice time is saved.", "Muted");
            return;
        }
        var gone = DateTime.Now - since;
        if (step < 0) { Say($"{drilling.Name} is on.", "Good"); return; }
        var left = TimeSpan.FromMinutes(plan[step].Minutes) - gone;
        if (left <= TimeSpan.Zero) await NextStep();
        else Say($"{drilling.Name}: {Math.Ceiling(left.TotalMinutes)} min left"
            + (step + 1 < plan.Count ? $", then {plan[step + 1].Drill.Name}." : ", then you're done."), "Good");
    }

    async void OnSession(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        if (step < 0) { await NextStep(); return; }
        EndSession();
        Say("Session stopped. The game stays open.", "Muted");
    }

    async void OnSkip(object sender, RoutedEventArgs e)
    {
        if (!sample && step >= 0) await NextStep();
    }

    async void OnTko(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        EndSession();
        await Play(Bakkes.Tko(TkoLevel));
    }

    void OnAddPack(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        if (Drills.Code(PackCode.Text) is not { } code) { PackNote.Text = "A code is 16 letters and numbers, like A503-264C-A7EB-D282."; return; }
        var name = PackName.Text.Trim() is { Length: > 0 } typed ? typed : code;
        Settings.SetList(OwnPacksSetting, [.. Settings.GetList(OwnPacksSetting).Where(p => !p.StartsWith(code + "|", StringComparison.Ordinal)), $"{code}|{name}"]);
        PackCode.Text = PackName.Text = "";
        PackNote.Text = $"Added {name}.";
        ShowPacks();
    }

    void ShowCoach() => ShowCoach(Coach.Matches());

    void ShowCoach(List<Played> matches)
    {
        (NoMatches.Visibility, CoachView.Visibility) = matches.Count == 0 ? (Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Visible);
        NoMatches.Text = "No matches yet. Play online as usual with Optimiser running, and each match you finish is added here. It listens to Rocket League's own Stats API, which works with anti-cheat on."
            + (sample || Coach.SwitchedOn ? "" : $"\n\nThe Stats API is off at the moment. To switch it on, close the game, set PacketSendRate=10 in {Coach.SettingsFile} and open the game again.");
        var recent = matches.TakeLast(Coach.Recent).ToList();
        var won = recent.Count(m => m.Won);
        CoachTitle.Text = recent.Count == 1 ? "Your last match" : $"Your last {recent.Count} matches";
        RecordText.Text = $"{won} won, {recent.Count - won} lost";
        var rows = Coach.Compare(recent, Goals);
        Advice.Text = recent.Count < Coach.Enough ? $"{Coach.Enough - recent.Count} more to go before there's enough to say what to work on."
            : rows.FirstOrDefault(r => r.Weakest) is { } weak ? $"Work on {weak.Skill.ToLowerInvariant()} first: of your goals, it's where you're furthest behind the players you meet."
            : "You're level with or ahead of the players you meet on all your goals. Pick a new one on the Practice tab, or go up a level.";
        CoachRows.ItemsSource = rows;
        MatchList.ItemsSource = matches.TakeLast(10).Reverse().ToList();
    }

    void OnPractise(object sender, RoutedEventArgs e) => PracticeTabButton.IsChecked = true;

    // The Coach tab with made-up matches.
    public void ShowCoachSample()
    {
        sample = true;
        CoachTabButton.IsChecked = true;
        var at = new DateTime(2026, 12, 20, 19, 0, 0);
        ShowCoach([.. Enumerable.Range(0, 14).Select(i => new Played(at.AddMinutes(i * 8), 2, i % 5 < 3, i % 5 < 3 ? 3 : 1, 2,
            new(i % 3, 2 + i % 3, 1 + i % 2, 1 + i % 3, i % 4 == 0 ? 1 : 0), new(4, 9, 5, 7, 3)))]);
    }

    // For the CI snapshot, which has no game: the second step of a session.
    public void ShowPracticeSample()
    {
        sample = true;
        PracticeTabButton.IsChecked = true;
        plan = Drills.Plan(30, 2, Bakkes.Tko(1), Drills.FirstGoals, "Pop-ups", new Dictionary<string, int> { ["Shooting"] = 20 }, new DateTime(2026, 12, 22));
        step = 1;
        ShowPractice(true, true, [new(DateTime.Today, "Medium", 47.8, 7), new(DateTime.Today, "Medium", 61, 11)],
            [.. new[] { "LethIceRings", "LethNeonHeightsRings", "DaciaSpringElectricChallenge" }.Select(m => new Drill(Bakkes.MapName(m), "Custom maps", 0, ""))],
            "Pop-ups", null, new() { ["Shooting"] = 20, ["Car control"] = 15, ["Aerials"] = 10 }, 2);
        Clock.Text = "6:42";
        Say($"{plan[1].Drill.Name}: 7 min left, then {plan[2].Drill.Name}.", "Good");
    }
}
