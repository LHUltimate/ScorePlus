using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;
using Scoreboard.Desktop;

namespace UiSmoke;

/// <summary>
/// The b1.3 pass through the real windows: Halftime on the control panel, capitalized flags, the
/// Transition Manager opened from the Transition Builder, the moved layout card buttons, the
/// 40 ms timecode tick, the logic Shake on the canvas and the designed Mark In scrubber.
/// </summary>
internal static class B13Smoke
{
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    static void Fail(string message) => throw new Exception("FAIL: " + message);

    static void Show(Window window)
    {
        window.WindowState = WindowState.Normal;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.Topmost = false;
        window.Opacity = 0;
        App.ShowQuiet(window);
    }

    static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static T Field<T>(object instance, string name) =>
        (T)(typeof(TransitionManagerWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? typeof(TransitionManagerWindow).GetField(name, BindingFlags.Instance | BindingFlags.Public)
            ?? typeof(ScorebugCanvasView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? typeof(VideoTransitionWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? typeof(ScorebugEditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new Exception($"FAIL: no field {name} on {instance.GetType().Name}")).GetValue(instance)!;

    static IEnumerable<T> Descendants<T>(object node) where T : DependencyObject
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(node);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current)) continue;
            if (current is T match && !ReferenceEquals(current, node)) yield return match;
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var count = VisualTreeHelper.GetChildrenCount(current as DependencyObject);
                for (var index = 0; index < count; index++)
                    queue.Enqueue(VisualTreeHelper.GetChild((DependencyObject)current, index));
            }
            if (current is DependencyObject dependency)
                foreach (var child in LogicalTreeHelper.GetChildren(dependency))
                    if (child is not null) queue.Enqueue(child);
        }
    }

    static IEnumerable<DependencyObject> SelfAndAncestors(DependencyObject node)
    {
        DependencyObject? current = node;
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        while (current is not null && seen.Add(current))
        {
            yield return current;
            DependencyObject? parent = null;
            try { parent = VisualTreeHelper.GetParent(current); } catch { }
            parent ??= LogicalTreeHelper.GetParent(current);
            current = parent;
        }
    }

    public static void Run()
    {
        var catalogPath = Path.Combine(Path.GetTempPath(), $"smoke-b13-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = new ScorebugCatalog(catalogPath);
            var engine = new GameEngine();
            engine.NewGame("football");

            // ---------- control panel: Halftime, capitalized flags ----------
            var panel = new ControlPanelView(engine, new PanelHost());
            var panelHost = new TestWindow { Width = 900, Height = 700, Content = panel };
            Show(panelHost);
            panelHost.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            var halftime = panel.FindName("ClockShowsHalftimeButton") as RadioButton;
            if (halftime is null)
                Fail("the control panel has no Halftime clock option");
            if ((halftime.Content as string) != "Halftime")
                Fail($"the Halftime option reads '{halftime.Content}'");
            halftime.IsChecked = true;
            Pump(TimeSpan.FromMilliseconds(80));
            if (engine.State.ClockMessage != GameClockMessage.Halftime || engine.State.GameClockText != "Halftime")
                Fail($"choosing Halftime left the clock at {engine.State.ClockMessage} ('{engine.State.GameClockText}')");
            var gameClock = panel.FindName("ClockShowsGameButton") as RadioButton;
            if (gameClock is null || gameClock.IsChecked == true)
                Fail("choosing Halftime also left Game Clock selected");
            gameClock.IsChecked = true;
            Pump(TimeSpan.FromMilliseconds(80));
            if (engine.State.ClockMessage != GameClockMessage.Clock)
                Fail("choosing Game Clock after Halftime did not restore the clock");
            var penalties = ((ComboBox)panel.FindName("PenaltyTypeBox")!).Items.Cast<object>().Select(item => item?.ToString() ?? "").ToArray();
            if (penalties.Length == 0 || penalties.Any(name => GameEngine.TitleCasePenalty(name) != name))
                Fail("a flag offered on the control panel is not capitalized (" + string.Join(", ", penalties) + ")");
            if (!penalties.Contains("Pass Interference") || !penalties.Contains("No-Ball") && !penalties.Contains("Offside"))
                Fail("the control panel's flag list is missing lowercase entries it should carry");
            var flagToggle = (ToggleButton)panel.FindName("PenaltyActiveToggle")!;
            if ((flagToggle.Content as string) != "No Flag")
                Fail($"the flag toggle starts as '{flagToggle.Content}'");
            var flagBox = (ComboBox)panel.FindName("PenaltyTypeBox")!;
            var passIndex = Array.IndexOf(penalties, "Pass Interference");
            flagBox.SelectedIndex = passIndex;
            flagToggle.IsChecked = true;
            Pump(TimeSpan.FromMilliseconds(100));
            if ((flagToggle.Content as string) != "Flag Down")
                Fail($"raising a flag shows '{flagToggle.Content}'");
            if (engine.State.PenaltyType != "Pass Interference")
                Fail($"the raised flag is '{engine.State.PenaltyType}'");
            if (((TextBlock)panel.FindName("PenaltyHint")!).Text.IndexOf("Pass Interference", StringComparison.Ordinal) < 0)
                Fail("the flag hint does not name the raised flag in capitals");
            flagToggle.IsChecked = false;
            Pump(TimeSpan.FromMilliseconds(80));
            if ((flagToggle.Content as string) != "No Flag")
                Fail($"lowering a flag shows '{flagToggle.Content}'");
            var addButton = Descendants<Button>(panel).FirstOrDefault(button => (button.Content as string) == "＋ Add");
            if (addButton is null)
                Fail("the control panel has no Add button for a custom value");
            var dialogSeen = false;
            var overrunWasEnabled = false;
            var dialogWatcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            dialogWatcher.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == "Add custom value");
                if (dialog is null) return;
                dialogWatcher.Stop();
                dialogSeen = true;
                var custom = Descendants<TextBox>(dialog).FirstOrDefault(box => box.Text != "0:00");
                var clockBox = Descendants<CheckBox>(dialog).FirstOrDefault(box => (box.Content as string) == "Run this value as a clock");
                var overrunBox = Descendants<CheckBox>(dialog).FirstOrDefault(box => (box.Content as string) == "Keep counting past 0:00 (overrun)");
                var confirm = Descendants<Button>(dialog).FirstOrDefault(button => (button.Content as string) == "Add value");
                if (custom is null || clockBox is null || overrunBox is null || confirm is null) return;
                custom.Text = "Smoke Overrun";
                clockBox.IsChecked = true;
                overrunWasEnabled = overrunBox.IsEnabled;
                overrunBox.IsChecked = true;
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            dialogWatcher.Start();
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialogWatcher.Stop();
            Pump(TimeSpan.FromMilliseconds(120));
            if (!dialogSeen || !overrunWasEnabled)
                Fail("the Add custom value dialog did not offer the overrun option for a count-down clock");
            var customStat = engine.State.Stats.FirstOrDefault(stat => stat.Name == "Smoke Overrun");
            if (customStat is null || !customStat.ClockOverrun || !customStat.IsClock)
                Fail("the Add custom value dialog did not create an overrun count-down timer");
            // The same dialog can count down to a real-world time instead of a fixed length.
            var targetDialogSeen = false;
            var targetWasEnabled = false;
            var targetWatcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            targetWatcher.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == "Add custom value");
                if (dialog is null) return;
                targetWatcher.Stop();
                targetDialogSeen = true;
                var custom = Descendants<TextBox>(dialog).FirstOrDefault(box => box.Tag is null && box.Text != "0:00");
                var clockBox = Descendants<CheckBox>(dialog).FirstOrDefault(box => (box.Content as string) == "Run this value as a clock");
                var targetBox = Descendants<CheckBox>(dialog).FirstOrDefault(box => (box.Content as string) == "Count down to a real-world time");
                var targetTime = Descendants<TextBox>(dialog).FirstOrDefault(box => (box.Tag as string) == "ClockTarget");
                var confirm = Descendants<Button>(dialog).FirstOrDefault(button => (button.Content as string) == "Add value");
                if (custom is null || clockBox is null || targetBox is null || targetTime is null || confirm is null) return;
                custom.Text = "Smoke Target";
                clockBox.IsChecked = true;
                targetWasEnabled = targetBox.IsEnabled;
                targetBox.IsChecked = true;
                targetTime.Text = "4:30 pm";
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            targetWatcher.Start();
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            targetWatcher.Stop();
            Pump(TimeSpan.FromMilliseconds(120));
            var targetStat = engine.State.Stats.FirstOrDefault(stat => stat.Name == "Smoke Target");
            if (!targetDialogSeen || !targetWasEnabled || targetStat is null || !targetStat.HasClockTarget
                || targetStat.ClockTargetSeconds != 16 * 3600 + 30 * 60)
                Fail("the Add custom value dialog did not create a 4:30 PM target timer");
            panelHost.Close();
            Console.WriteLine("PASS: the control panel offers Halftime, capitalized flags, No Flag / Flag Down and an overrun custom timer");

            // ---------- Transition Builder opens the Transition Manager, which saves an A → B pair ----------
            catalog.AddLayout("Second layout");
            var firstLayout = catalog.ActiveDisplay.Layouts[0];
            var secondLayout = catalog.ActiveDisplay.Layouts[1];
            var probeTransition = new MotionClip
            {
                Name = "Probe transition", Kind = MotionKind.Transition, TimelineLayoutId = catalog.Layout.Id
            };
            var builder = new MotionMakerWindow(MotionKind.Transition, catalog, engine, "Dark", probeTransition);
            Show(builder);
            builder.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var managerButton = Descendants<Button>(builder).FirstOrDefault(button => (button.Content as string) == "Transition Manager");
            if (managerButton is null)
                Fail("the Transition Builder has no Transition Manager button");
            TransitionManagerWindow? openedManager = null;
            var watcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            watcher.Tick += (_, _) =>
            {
                var manager = Application.Current.Windows.OfType<TransitionManagerWindow>().FirstOrDefault();
                if (manager is null) return;
                openedManager = manager;
                manager.Close();
            };
            watcher.Start();
            managerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            watcher.Stop();
            Pump(TimeSpan.FromMilliseconds(120));
            if (openedManager is null)
                Fail("the Transition Manager button did not open the Transition Manager");
            if (openedManager.Title != "ScorePlus — Transition Manager")
                Fail($"the manager window is titled '{openedManager.Title}'");
            builder.Close();

            var managerWindow = new TransitionManagerWindow(catalog, engine, "Dark");
            Show(managerWindow);
            managerWindow.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var from = Field<ComboBox>(managerWindow, "_pairFrom");
            var to = Field<ComboBox>(managerWindow, "_pairTo");
            var choice = Field<ComboBox>(managerWindow, "_pairTransition");
            var seconds = Field<TextBox>(managerWindow, "_pairSeconds");
            if (from.Items.Count < 2 || to.Items.Count < 2)
                Fail($"the manager lists {from.Items.Count} layout(s) to pick from, not both layouts");
            from.SelectedItem = from.Items.Cast<object>().First(item => item.ToString()!.Contains(firstLayout.Name, StringComparison.Ordinal));
            to.SelectedItem = to.Items.Cast<object>().First(item => item.ToString()!.Contains(secondLayout.Name, StringComparison.Ordinal));
            choice.SelectedIndex = 1; // Fade
            seconds.Text = "1.5";
            typeof(TransitionManagerWindow).GetMethod("SavePair_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(managerWindow, [null!, new RoutedEventArgs()]);
            Pump(TimeSpan.FromMilliseconds(80));
            var saved = catalog.FindLayoutTransition(firstLayout.Id, secondLayout.Id);
            if (saved is null || saved.Transition != LayoutTransition.Fade || Math.Abs(saved.Seconds - 1.5) > 0.001)
                Fail("the manager's Create layout transition button did not save the A → B pair");
            var pairRows = Field<StackPanel>(managerWindow, "_pairRows");
            if (!Descendants<TextBlock>(pairRows).Any(block => block.Text.Contains('→')))
                Fail("the saved layout pair is not shown as A → B in the manager");
            var managerButtons = Descendants<Button>(managerWindow).Select(button => button.Content as string).ToArray();
            if (!managerButtons.Contains("Create state transition") || !managerButtons.Contains("New video transition…"))
                Fail("the manager does not offer state transitions and video transitions");
            managerWindow.Close();
            Console.WriteLine("PASS: the Transition Builder opens the Transition Manager, which lists A → B layout, state and video transitions");

            // ---------- the Mark In scrubber carries the designed style ----------
            var videoWindow = (VideoTransitionWindow)Activator.CreateInstance(typeof(VideoTransitionWindow),
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [catalog, null, null], null)!;
            Show(videoWindow);
            videoWindow.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            var markIn = Field<Slider>(videoWindow, "_markIn");
            if (markIn.Style is null || markIn.Template is null
                || !markIn.Style.Setters.OfType<Setter>().Any(setter => setter.Property == Control.TemplateProperty))
                Fail("the Mark In scrubber still uses the default slider look");
            if (!Descendants<Thumb>(markIn).Any())
                Fail("the designed Mark In scrubber has no handle");
            videoWindow.Close();
            Console.WriteLine("PASS: the Mark In scrubber is drawn with the designed rail, fill and handle");

            // ---------- Display Studio: Conditionals and Layout Settings live on the layout card ----------
            var studioCatalog = new ScorebugCatalog(Path.Combine(Path.GetTempPath(), $"smoke-b13-studio-{Guid.NewGuid():N}.json"));
            var studio = new ScorebugEditorWindow(studioCatalog, engine, null, "Dark");
            Show(studio);
            studio.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(180));
            var conditionals = studio.FindName("ConditionalsButton") as Button;
            var layoutStrip = studio.FindName("LayoutStrip") as StackPanel;
            if (conditionals is null || layoutStrip is null)
                Fail("Display Studio is missing its Conditionals button or layout strip");
            var settingsButtons = Descendants<Button>(studio).Where(button => (button.Content as string) == "Layout Settings").ToArray();
            if (settingsButtons.Length == 0)
                Fail("Display Studio has no Layout Settings button");
            var studioButtons = Descendants<Button>(studio).Select(button => button.Content as string ?? "").ToArray();
            if (!studioButtons.Contains("Clear Link") || !studioButtons.Contains("▲ To Front") || !studioButtons.Contains("▼ To Back"))
                Fail("Display Studio does not capitalize Clear Link, To Front and To Back");
            var timecodeInput = studio.FindName("TimecodeFormatInput") as ComboBox;
            var timecodeLabels = timecodeInput?.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray() ?? [];
            if (!timecodeLabels.SequenceEqual(["HH:MM:SS", "HH:MM", "HH:MM:SS:MS"]))
                Fail("the timecode dropdown does not read HH:MM:SS, HH:MM and HH:MM:SS:MS (" + string.Join(", ", timecodeLabels) + ")");
            // Both buttons must sit in the same card as the layout strip: their common ancestor with
            // the strip is also an ancestor of the Conditionals button.
            var onLayoutCard = settingsButtons.Any(button =>
            {
                var shared = SelfAndAncestors(layoutStrip).FirstOrDefault(ancestor => SelfAndAncestors(button).Contains(ancestor));
                return shared is not null && shared is not Window && SelfAndAncestors(conditionals).Contains(shared);
            });
            if (!onLayoutCard)
                Fail("Layout Conditionals and Layout Settings are not both on the layout card that holds the layout strip");
            var timecodeBlock = new ScorebugElement { Name = "Timecode", Content = "{{TIMECODE}}", X = 100, Y = 100, Width = 420, Height = 70, FontSize = 40 };
            studioCatalog.Update(layout => layout.Elements.Add(timecodeBlock));
            var timecodeView = new ScorebugCanvasView(studioCatalog, engine, stateProvider: () => engine.State, layoutProvider: () => studioCatalog.Layout);
            var timecodeWindow = new TestWindow { Width = 640, Height = 360, Content = timecodeView };
            Show(timecodeWindow);
            timecodeWindow.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(200));
            var wallClock = Field<DispatcherTimer>(timecodeView, "_wallClock");
            if (Math.Abs(wallClock.Interval.TotalMilliseconds - 40) > 0.5)
                Fail($"the timecode view ticks every {wallClock.Interval.TotalMilliseconds:0} ms instead of 40 ms");
            var full = ScoreboardTemplates.Bind("{{TIMECODE}}", engine.State);
            var shortSeconds = ScoreboardTemplates.Bind("{{TIMECODE}}", engine.State, timecodeFormat: "Seconds");
            var shortMinutes = ScoreboardTemplates.Bind("{{TIMECODE}}", engine.State, timecodeFormat: "Minutes");
            if (full.Length != 11 || full.Count(ch => ch == ':') != 3
                || shortSeconds.Length != 8 || shortSeconds.Count(ch => ch == ':') != 2
                || shortMinutes.Length != 5 || shortMinutes.Count(ch => ch == ':') != 1)
                Fail($"the timecode is not XX:XX:XX:XX / XX:XX:XX / XX:XX ('{full}', '{shortSeconds}', '{shortMinutes}')");
            // A score row carries its own time, so +3 can be a quick pop while +6 takes longer.
            var scoreClip = MotionClip.ScoreAnimationPreset("Pop");
            studioCatalog.Update(layout => layout.ScoreAnimations.Add(new ScoreAnimationRule { Amount = 3, Clip = scoreClip, Seconds = 1.25 }));
            typeof(ScorebugEditorWindow).GetMethod("SyncScoreAnimations", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(studio, null);
            Pump(TimeSpan.FromMilliseconds(100));
            var scoreRows = studio.FindName("ScoreAnimationRows") as StackPanel;
            var timeBox = scoreRows is null ? null : Descendants<TextBox>(scoreRows)
                .FirstOrDefault(box => box.Tag is int amount && amount == 3 && box.Text == "1.25");
            if (timeBox is null)
                Fail("the +3 score animation row has no time box showing 1.25");
            timeBox.Text = "2.5";
            typeof(ScorebugEditorWindow).GetMethod("CommitScoreAnimationTime", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(studio, [timeBox, 3]);
            Pump(TimeSpan.FromMilliseconds(80));
            var timedRule = studioCatalog.Layout.ScoreAnimations.FirstOrDefault(rule => rule.Amount == 3);
            if (timedRule?.Seconds is not { } timedSeconds || Math.Abs(timedSeconds - 2.5) > 0.001)
                Fail($"the score animation time box did not save 2.5 seconds (got {timedRule?.Seconds?.ToString() ?? "null"})");
            timecodeWindow.Close();
            studio.Close();
            Console.WriteLine("PASS: Layout Conditionals and Layout Settings sit on the layout card, the timecode dropdown reads HH:MM:SS / HH:MM / HH:MM:SS:MS, and the clock ticks at 40 ms");

            // ---------- logic Shake runs while matched and stops when cleared ----------
            var shakeCatalog = new ScorebugCatalog(Path.Combine(Path.GetTempPath(), $"smoke-b13-shake-{Guid.NewGuid():N}.json"));
            var shaker = new ScorebugElement
            {
                Name = "Shaker", Content = "SHAKE", X = 120, Y = 120, Width = 260, Height = 80, FontSize = 40,
                Logic =
                [
                    new ElementLogicRule
                    {
                        Label = "Period 3 shake",
                        Enter = ElementLogicAction.Shake,
                        Exit = ElementLogicAction.None,
                        Conditions = [new AutomationCondition { Field = AutomationField.Period, Operator = AutomationOperator.GreaterOrEqual, Value = 3 }]
                    }
                ]
            };
            shakeCatalog.Update(layout => layout.Elements.Add(shaker));
            engine.SetPeriod(1);
            var shakeView = new ScorebugCanvasView(shakeCatalog, engine, stateProvider: () => engine.State, layoutProvider: () => shakeCatalog.Layout);
            var shakeWindow = new TestWindow { Width = 640, Height = 360, Content = shakeView };
            Show(shakeWindow);
            shakeWindow.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var shaking = (IDictionary)(typeof(ScorebugCanvasView).GetField("_logicShakeOriginal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shakeView)!);
            if (shaking.Count != 0)
                Fail("the element shook before its condition matched");
            engine.SetPeriod(3);
            shakeView.Refresh();
            Pump(TimeSpan.FromMilliseconds(80));
            if (shaking.Count != 1)
                Fail("the element did not start shaking while its condition matched");
            engine.SetPeriod(1);
            shakeView.Refresh();
            Pump(TimeSpan.FromMilliseconds(80));
            if (shaking.Count != 0)
                Fail("the element kept shaking after its condition cleared");
            shakeWindow.Close();
            Console.WriteLine("PASS: element logic Shake shakes while its condition matches and stops when it clears");

            // A 4K display opens its audience window at 4K and pushes 4K to a provider.
            var fourKCatalog = new ScorebugCatalog(Path.Combine(Path.GetTempPath(), $"smoke-b13-4k-{Guid.NewGuid():N}.json"));
            fourKCatalog.ActiveDisplay.Broadcast.Standard = "2160p60";
            fourKCatalog.Update(layout => { layout.Width = 3840; layout.Height = 2160; });
            var fourKOutput = new OutputWindow(engine, fourKCatalog);
            Show(fourKOutput);
            fourKOutput.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(220));
            var fourKDpi = VisualTreeHelper.GetDpi(fourKOutput);
            var (fourKPixelsW, fourKPixelsH) = BroadcastStandards.FrameSize(fourKCatalog.ActiveDisplay.Broadcast, fourKCatalog.PublishedCompositeOf(fourKCatalog.ActiveDisplay.Id));
            var fourKWork = SystemParameters.WorkArea;
            var fourKScale = Math.Min(1, Math.Min(fourKWork.Width / (fourKPixelsW / fourKDpi.DpiScaleX), fourKWork.Height / (fourKPixelsH / fourKDpi.DpiScaleY)));
            var expectedFourKW = Math.Max(fourKOutput.MinWidth, Math.Round(fourKPixelsW / fourKDpi.DpiScaleX * fourKScale));
            var expectedFourKH = Math.Max(fourKOutput.MinHeight, Math.Round(fourKPixelsH / fourKDpi.DpiScaleY * fourKScale));
            if (Math.Abs(fourKOutput.Width - expectedFourKW) > 2 || Math.Abs(fourKOutput.Height - expectedFourKH) > 2)
                Fail($"the 4K audience window opened at {fourKOutput.Width:0}×{fourKOutput.Height:0}, not {expectedFourKW:0}×{expectedFourKH:0}");
            var fourKView = (ScorebugCanvasView)typeof(OutputWindow).GetField("_scorebugView", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fourKOutput)!;
            var fourKStage = (Grid)typeof(ScorebugCanvasView).GetField("_stage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fourKView)!;
            if (fourKStage.Width != 3840 || fourKStage.Height != 2160)
                Fail($"the 4K audience canvas is {fourKStage.Width}×{fourKStage.Height}, not 3840×2160");
            fourKOutput.Close();
            var buildArguments = typeof(StreamPushService).GetMethod("BuildArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
            var fourKArgs = (string)buildArguments.Invoke(null, ["http://127.0.0.1:1/stream", "", "rtmp://example/live/key", 3840, 2160])!;
            var hdArgs = (string)buildArguments.Invoke(null, ["http://127.0.0.1:1/stream", "", "rtmp://example/live/key", 1920, 1080])!;
            if (!fourKArgs.Contains("min(3840,iw)", StringComparison.Ordinal) || !fourKArgs.Contains("-b:v 24M", StringComparison.Ordinal)
                || !hdArgs.Contains("min(1920,iw)", StringComparison.Ordinal) || !hdArgs.Contains("-b:v 6M", StringComparison.Ordinal))
                Fail("the provider push does not scale and bitrate a 4K picture separately from 1080p");
            Console.WriteLine("PASS: a 4K display opens a 4K audience window and pushes 4K with a 24 Mbps encoder");
            if (File.Exists(catalogPath)) File.Delete(catalogPath);
        }
        finally
        {
            try { if (File.Exists(catalogPath)) File.Delete(catalogPath); } catch { }
        }
    }

    sealed class PanelHost : IControlPanelHost
    {
        public void PublishOutput() { }
        public bool LiveScoreClock { get; set; }
        public bool HasStagedChanges => false;
        public void OpenNewPanel() { }
        public string LayoutLabel => "1 · Probe layout";
        public void ShiftLayout(int delta) { }
    }
}
