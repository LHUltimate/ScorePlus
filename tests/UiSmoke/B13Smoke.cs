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

    static string RunMacro(MacroRunner runner, SavedMacro macro) =>
        runner.RunAsync(macro).GetAwaiter().GetResult();

    static T Field<T>(object instance, string name) =>
        (T)(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? typeof(TransitionManagerWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? typeof(AnimationManagerWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? typeof(ScorebugCanvasView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? typeof(VideoTransitionWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? typeof(ScorebugEditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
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

            var videoAnimTarget = new ScorebugElement
            {
                Name = "Score panel", Content = "{{HOME_SCORE}}", X = 40, Y = 40, Width = 220, Height = 90, FontSize = 48
            };
            catalog.Update(layout => layout.Elements.Add(videoAnimTarget));
            var objectVideoAnimation = catalog.SaveVideoAnimation(new VideoTransition
            {
                Name = "Panel fly", Path = @"C:\clips\panel-fly.mp4", Attachment = VideoAttachmentKind.Object,
                TargetLayoutId = catalog.Layout.Id, TargetElementId = videoAnimTarget.Id
            });
            var tagVideoAnimation = catalog.SaveVideoAnimation(new VideoTransition
            {
                Name = "Tag fly", Path = @"C:\clips\tag-fly.mp4", Attachment = VideoAttachmentKind.Tag, Tag = "LowerThird"
            });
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
            if (!managerButtons.Contains("Create state transition") || !managerButtons.Contains("New video transition…") || !managerButtons.Contains("New video animation…"))
                Fail("the manager does not offer state transitions, video transitions and video animations");
            var videoChoices = choice.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
            if (!videoChoices.Any(label => label.Contains("Video animation · Panel fly · Object ·", StringComparison.Ordinal))
                || !videoChoices.Any(label => label.Contains("Video animation · Tag fly · Tag · LowerThird", StringComparison.Ordinal)))
                Fail("the Transition Manager choices do not show video animations with their object or tag attachment (" + string.Join(" | ", videoChoices) + ")");
            // A pair saved with a video animation carries its attachment target into the take.
            choice.SelectedItem = choice.Items.Cast<object>().First(item => (item.ToString() ?? "").Contains("Video animation · Panel fly", StringComparison.Ordinal));
            seconds.Text = "0.5";
            typeof(TransitionManagerWindow).GetMethod("SavePair_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(managerWindow, [null!, new RoutedEventArgs()]);
            Pump(TimeSpan.FromMilliseconds(80));
            var attachedPair = catalog.FindLayoutTransition(firstLayout.Id, secondLayout.Id);
            if (attachedPair is null || attachedPair.VideoAttachment != VideoAttachmentKind.Object
                || attachedPair.VideoTargetLayoutId != catalog.Layout.Id || attachedPair.VideoTargetElementId != videoAnimTarget.Id
                || !attachedPair.VideoPath.EndsWith("panel-fly.mp4", StringComparison.OrdinalIgnoreCase))
                Fail("a Transition Manager pair using a video animation did not keep its object attachment");
            managerWindow.Close();
            Console.WriteLine("PASS: the Transition Builder opens the Transition Manager, which lists A → B layout, state and video transitions");

            // ---------- Animation Maker opens the Animation Manager, which saves value and score animations ----------
            var animationMakerProbe = new MotionMakerWindow(MotionKind.Animation, catalog, engine, "Dark");
            Show(animationMakerProbe);
            animationMakerProbe.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var animationManagerButton = Descendants<Button>(animationMakerProbe)
                .FirstOrDefault(button => (button.Content as string) == "Animation Manager");
            if (animationManagerButton is null)
                Fail("the Animation Maker has no Animation Manager button");
            AnimationManagerWindow? openedAnimationManager = null;
            var animationWatcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            animationWatcher.Tick += (_, _) =>
            {
                var manager = Application.Current.Windows.OfType<AnimationManagerWindow>().FirstOrDefault();
                if (manager is null) return;
                openedAnimationManager = manager;
                manager.Close();
            };
            animationWatcher.Start();
            animationManagerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            animationWatcher.Stop();
            Pump(TimeSpan.FromMilliseconds(120));
            if (openedAnimationManager is null || openedAnimationManager.Title != "ScorePlus — Animation Manager")
                Fail("the Animation Maker's Animation Manager button did not open the Animation Manager");
            animationMakerProbe.Close();

            var animationManager = new AnimationManagerWindow(catalog, engine, "Dark");
            Show(animationManager);
            animationManager.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var templatePicker = Field<ComboBox>(animationManager, "_templatePicker");
            var templateNames = templatePicker.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
            if (!templateNames.Contains("Shrink wheel") || !templateNames.Contains("Spin") || !templateNames.Contains("Spin flip"))
                Fail("the Animation Manager templates do not include Shrink wheel, Spin and Spin flip");
            var managerLayout = Field<ComboBox>(animationManager, "_scoreLayout");
            var managerAmount = Field<TextBox>(animationManager, "_scoreAmount");
            var managerAnimation = Field<ComboBox>(animationManager, "_scoreAnimation");
            var managerSeconds = Field<TextBox>(animationManager, "_scoreSeconds");
            var layoutBeforeSave = catalog.Layout;
            managerLayout.SelectedItem = managerLayout.Items.Cast<object>()
                .First(item => (item.ToString() ?? "").Contains(layoutBeforeSave.Name, StringComparison.Ordinal));
            managerAmount.Text = "+3";
            managerAnimation.SelectedItem = managerAnimation.Items.Cast<object>()
                .First(item => (item.ToString() ?? "").Contains("Spin flip", StringComparison.Ordinal));
            managerSeconds.Text = "1.25";
            typeof(AnimationManagerWindow).GetMethod("SaveScore_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(animationManager, [null!, new RoutedEventArgs()]);
            Pump(TimeSpan.FromMilliseconds(100));
            var savedScoreRule = layoutBeforeSave.ScoreAnimations.FirstOrDefault(rule => rule.Amount == 3);
            if (savedScoreRule is null || savedScoreRule.Clip?.Name != "Spin flip" || savedScoreRule.Seconds is not { } scoreSeconds
                || Math.Abs(scoreSeconds - 1.25) > 0.001)
                Fail("the Animation Manager did not save +3 as a Spin flip score animation with 1.25 seconds");
            var scoreManagerRows = Field<StackPanel>(animationManager, "_scoreRows");
            if (!Descendants<TextBlock>(scoreManagerRows).Any(block => block.Text.Contains("+3"))
                || !Descendants<TextBlock>(scoreManagerRows).Any(block => block.Text.Contains("Spin flip")))
                Fail("the saved score animation is not listed in the Animation Manager");
            var customValueAnimation = MotionClip.AnimationPreset("Spin flip").Copy("Smoke spin flip value");
            customValueAnimation.UseOnValueChange = true;
            catalog.SaveAnimation(customValueAnimation);
            Pump(TimeSpan.FromMilliseconds(120));
            var libraryRows = Field<StackPanel>(animationManager, "_libraryRows");
            if (!Descendants<TextBlock>(libraryRows).Any(block => block.Text.Contains("Smoke spin flip value")))
                Fail("a saved animation does not appear in the Animation Manager library");
            var managerAnimations = managerAnimation.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
            if (!managerAnimations.Contains("Saved · Smoke spin flip value"))
                Fail("a saved animation does not appear in the Animation Manager score animation picker");
            var animationManagerButtons = Descendants<Button>(animationManager).Select(button => button.Content as string).ToArray();
            if (!animationManagerButtons.Contains("New video animation…"))
                Fail("the Animation Manager has no New video animation button");
            var animationVideoRows = Field<StackPanel>(animationManager, "_videoRows");
            var animationVideoText = string.Join(" | ", Descendants<TextBlock>(animationVideoRows).Select(block => block.Text));
            if (!animationVideoText.Contains("Panel fly", StringComparison.Ordinal)
                || !animationVideoText.Contains("Object ·", StringComparison.Ordinal)
                || !animationVideoText.Contains("Score panel", StringComparison.Ordinal)
                || !animationVideoText.Contains("Tag fly", StringComparison.Ordinal)
                || !animationVideoText.Contains("Tag · LowerThird", StringComparison.Ordinal))
                Fail("the Animation Manager video animation list does not show the clips and their object or tag attachment (" + animationVideoText + ")");
            animationManager.Close();
            Console.WriteLine("PASS: the Animation Maker opens the Animation Manager, which saves score and value animations and lists saved clips");

            // ---------- the Mark In scrubber carries the designed style ----------
            var videoWindow = (VideoTransitionWindow)Activator.CreateInstance(typeof(VideoTransitionWindow),
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [catalog, null, null, false], null)!;
            Show(videoWindow);
            videoWindow.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            var markIn = Field<Slider>(videoWindow, "_markIn");
            if (markIn.Style is null || markIn.Template is null
                || !markIn.Style.Setters.OfType<Setter>().Any(setter => setter.Property == Control.TemplateProperty))
                Fail("the Mark In scrubber still uses the default slider look");
            if (!Descendants<Thumb>(markIn).Any())
                Fail("the designed Mark In scrubber has no handle");
            var attachPicker = Field<ComboBox>(videoWindow, "_attachment");
            if (attachPicker.Items.Count != 3
                || !attachPicker.Items.Cast<object>().Any(item => item.GetType().GetProperty("Label")?.GetValue(item) as string == "Whole frame")
                || !attachPicker.Items.Cast<object>().Any(item => item.GetType().GetProperty("Label")?.GetValue(item) as string == "Specific object")
                || !attachPicker.Items.Cast<object>().Any(item => item.GetType().GetProperty("Label")?.GetValue(item) as string == "Tag"))
                Fail("the video transition editor does not offer Whole frame, Specific object and Tag attachments");
            attachPicker.SelectedIndex = 1;
            Pump(TimeSpan.FromMilliseconds(80));
            var objectTargetPanel = Field<StackPanel>(videoWindow, "_objectTargetPanel");
            if (objectTargetPanel.Visibility != Visibility.Visible)
                Fail("choosing Specific object did not show the layout and object pickers");
            videoWindow.Close();
            var animationVideoWindow = (VideoTransitionWindow)Activator.CreateInstance(typeof(VideoTransitionWindow),
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [catalog, null, null, true], null)!;
            Show(animationVideoWindow);
            animationVideoWindow.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            if (animationVideoWindow.Title != "ScorePlus — New video animation")
                Fail($"the video animation editor is titled '{animationVideoWindow.Title}'");
            var animationAttachPicker = Field<ComboBox>(animationVideoWindow, "_attachment");
            if (animationAttachPicker.Items.Count != 3)
                Fail("the video animation editor does not offer the attachment choices");
            animationVideoWindow.Close();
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
            var scoreChoiceMethod = typeof(ScorebugEditorWindow).GetMethod("ScoreAnimationChoices", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var studioScoreLabels = ((IEnumerable)scoreChoiceMethod.Invoke(studio, null)!).Cast<object>()
                .Select(item => item.ToString() ?? "").ToArray();
            if (!studioScoreLabels.Contains("Score · Spin flip") || !studioScoreLabels.Contains("Score · Shrink wheel"))
                Fail("Layout Settings score animation choices do not include Spin flip and Shrink wheel (" + string.Join(", ", studioScoreLabels) + ")");
            var studioValueAnimation = MotionClip.AnimationPreset("Spin flip").Copy("Smoke value picker");
            studioValueAnimation.UseOnValueChange = true;
            studioCatalog.SaveAnimation(studioValueAnimation);
            Pump(TimeSpan.FromMilliseconds(140));
            var valueChangePicker = studio.FindName("TransitionInput") as ComboBox;
            if (valueChangePicker is null || !valueChangePicker.Items.Cast<object>()
                    .Any(item => (item.ToString() ?? "") == "Animation · Smoke value picker"))
                Fail("the Behaviour · Value change picker does not offer saved animations from the Animation Maker");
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
            var recordElement = new ScorebugElement
            {
                Name = "Season record", Content = "{{HOME_RECORD}}", X = 60, Y = 60, Width = 420, Height = 70, FontSize = 36
            };
            studioCatalog.Update(layout => layout.Elements.Add(recordElement));
            Pump(TimeSpan.FromMilliseconds(180));
            var layersList = (ListBox)studio.FindName("Layers")!;
            var recordRow = layersList.Items.Cast<object>().First(item =>
                (item.GetType().GetProperty("Element")?.GetValue(item) as ScorebugElement)?.Id == recordElement.Id);
            layersList.SelectedItem = recordRow;
            Pump(TimeSpan.FromMilliseconds(120));
            var recordDivision = (ComboBox)studio.FindName("RecordDivisionInput")!;
            var recordDivisionLabels = recordDivision.Items.Cast<object>()
                .Select(item => item is ComboBoxItem box ? box.Content?.ToString() ?? "" : item?.ToString() ?? "").ToArray();
            if (recordDivisionLabels.Length != 2 || recordDivisionLabels[0] != "None"
                || !recordDivisionLabels[1].StartsWith("Parentheses", StringComparison.Ordinal) || recordDivision.SelectedIndex != 0)
                Fail("the record division dropdown does not default to None with a Parentheses choice (" + string.Join(", ", recordDivisionLabels) + ")");
            recordDivision.SelectedIndex = 1;
            Pump(TimeSpan.FromMilliseconds(120));
            var savedRecordElement = studioCatalog.Layout.Elements.First(item => item.Id == recordElement.Id);
            if (!savedRecordElement.RecordIncludesDivision)
                Fail("choosing Parentheses on a record item did not save on that single element");
            // Moving or editing the item must not clear its own division-record choice.
            var recordX = studio.FindName("XInput") as TextBox;
            recordX!.Text = "140";
            typeof(ScorebugEditorWindow).GetMethod("SaveProperties", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(studio, null);
            typeof(ScorebugEditorWindow).GetMethod("LoadProperties", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(studio, null);
            Pump(TimeSpan.FromMilliseconds(100));
            savedRecordElement = studioCatalog.Layout.Elements.First(item => item.Id == recordElement.Id);
            if (!savedRecordElement.RecordIncludesDivision || recordDivision.SelectedIndex != 1)
                Fail("moving a record item cleared its division-record parentheses choice");
            // The division-record tokens have the same None / Parentheses option on their own item.
            var divisionTokenElement = new ScorebugElement
            {
                Name = "Division record", Content = "{{AWAY_DIVISION_RECORD}}", X = 60, Y = 180, Width = 320, Height = 70, FontSize = 32
            };
            studioCatalog.Update(layout => layout.Elements.Add(divisionTokenElement));
            Pump(TimeSpan.FromMilliseconds(180));
            var divisionRow = layersList.Items.Cast<object>().First(item =>
                (item.GetType().GetProperty("Element")?.GetValue(item) as ScorebugElement)?.Id == divisionTokenElement.Id);
            layersList.SelectedItem = divisionRow;
            Pump(TimeSpan.FromMilliseconds(120));
            var teamRecordSection = (StackPanel)studio.FindName("TeamRecordSection")!;
            if (teamRecordSection.Visibility != Visibility.Visible)
                Fail("the division-record token did not offer the division-record parentheses option");
            recordDivision.SelectedIndex = 1;
            Pump(TimeSpan.FromMilliseconds(120));
            var savedDivisionToken = studioCatalog.Layout.Elements.First(item => item.Id == divisionTokenElement.Id);
            if (!savedDivisionToken.RecordIncludesDivision)
                Fail("choosing Parentheses on a division-record item did not save");
            timecodeWindow.Close();
            studio.Close();
            Console.WriteLine("PASS: Layout Conditionals and Layout Settings sit on the layout card, score choices include Spin flip, Value change offers saved animations, the timecode dropdown reads HH:MM:SS / HH:MM / HH:MM:SS:MS, the clock ticks at 40 ms, and a record item keeps its division-record choice");

            // ---------- quick bars follow the theme and launcher buttons avoid the pale hover ----------
            var quickCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-b13-quick-{Guid.NewGuid():N}.json");
            try
            {
                var quickCatalog = new ScorebugCatalog(quickCatalogPath);
                var quickLayouts = new QuickLayoutBar(quickCatalog, engine, "Dark");
                var lightChrome = ThemeManager.ChromeColors("Light");
                quickLayouts.ApplyTheme("Light");
                if (quickLayouts.Background is not SolidColorBrush quickBrush || quickBrush.Color != lightChrome.Panel)
                    Fail($"the Quick Layouts box did not take the light theme panel color (got {quickLayouts.Background})");
            }
            finally { try { if (File.Exists(quickCatalogPath)) File.Delete(quickCatalogPath); } catch { } }
            var launcher = new LauncherWindow();
            Show(launcher);
            launcher.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            foreach (var buttonName in new[] { "LoadAutosaveButton", "ClearAutosavesButton" })
            {
                var button = launcher.FindName(buttonName) as Button;
                var template = button?.Template;
                if (button is null || template is null
                    || !template.Triggers.OfType<Trigger>().Any(trigger => trigger.Property == UIElement.IsMouseOverProperty))
                    Fail($"the launcher's {buttonName} still uses the stock hover template");
            }
            launcher.Close();
            Console.WriteLine("PASS: Quick Layouts follows the theme palette and the launcher Load/Delete all buttons use the non-blue hover template");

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

            // ---------- macro layout guards and data-layer steps ----------
            var macroGuardPath = Path.Combine(Path.GetTempPath(), $"smoke-b13-macro-{Guid.NewGuid():N}.json");
            try
            {
                var guardCatalog = new ScorebugCatalog(macroGuardPath);
                var guardEngine = new GameEngine();
                guardEngine.NewGame("football");
                var first = guardCatalog.Layout;
                var playFirst = new ScorebugElement { Name = "Play clock first", Content = "{{PLAY_CLOCK}}", X = 20, Y = 20, Width = 200, Height = 80 };
                var gameFirst = new ScorebugElement { Name = "Game clock first", Content = "{{GAME_CLOCK}}", X = 20, Y = 120, Width = 200, Height = 80 };
                guardCatalog.Update(layout => { layout.Elements.Add(playFirst); layout.Elements.Add(gameFirst); });
                var secondIndex = guardCatalog.AddLayout("Macro second", copyActive: true);
                var second = guardCatalog.Displays[0].Layouts[secondIndex];
                var playSecond = second.Elements.First(element => element.Name == "Play clock first");
                var gameSecond = second.Elements.First(element => element.Name == "Game clock first");
                if (!guardCatalog.AddLayoutState(first.Id, "Macro look", out var lookState) || lookState.Length == 0)
                    Fail("the macro guard test layout could not save a state");
                var guardRunner = new MacroRunner(guardEngine, new MediaSession(new UserPreferences()), catalog: guardCatalog, publishOutput: () => { });

                guardCatalog.PublishLayout(guardCatalog.Displays[0].Id, secondIndex);
                var guardedState = new SavedMacro
                {
                    Label = "Guarded state",
                    Actions =
                    [
                        new MacroAction
                        {
                            Kind = MacroActionKind.LayoutState, DisplayId = guardCatalog.Displays[0].Id,
                            LayoutId = first.Id, Path = lookState, Label = "Macro look", OnlyIfLayoutId = first.Id
                        }
                    ]
                };
                var skippedState = RunMacro(guardRunner, guardedState);
                if (!skippedState.Contains("skipped", StringComparison.Ordinal) || string.Equals(first.ActiveStateId, lookState, StringComparison.OrdinalIgnoreCase))
                    Fail("a layout-state macro step ran while its guarded layout was not on air (" + skippedState + ")");
                guardCatalog.PublishLayout(guardCatalog.Displays[0].Id, 0);
                var ranState = RunMacro(guardRunner, guardedState);
                if (ranState.Contains("skipped", StringComparison.Ordinal) || !string.Equals(first.ActiveStateId, lookState, StringComparison.OrdinalIgnoreCase))
                    Fail("a guarded layout-state macro step did not switch the state when its layout was on air (" + ranState + ")");

                var guardedLayer = new SavedMacro
                {
                    Label = "Guarded layer",
                    Actions =
                    [
                        new MacroAction
                        {
                            Kind = MacroActionKind.LayoutLayer, DisplayId = guardCatalog.Displays[0].Id,
                            LayoutId = second.Id, Path = playSecond.Id, Label = "Play clock second",
                            Home = false, OnlyIfLayoutId = second.Id
                        }
                    ]
                };
                RunMacro(guardRunner, guardedLayer);
                if (!playSecond.Visible)
                    Fail("a guarded layer macro step hid a layer while its guarded layout was not on air");
                guardCatalog.PublishLayout(guardCatalog.Displays[0].Id, secondIndex);
                RunMacro(guardRunner, guardedLayer);
                if (playSecond.Visible)
                    Fail("a guarded layer macro step did not hide its layer when the guarded layout was on air");

                guardCatalog.SetElementVisible(first.Id, playFirst.Id, true);
                guardCatalog.SetElementVisible(second.Id, playSecond.Id, true);
                guardCatalog.SetElementVisible(first.Id, gameFirst.Id, true);
                guardCatalog.SetElementVisible(second.Id, gameSecond.Id, true);
                var hidePlayClock = new SavedMacro
                {
                    Label = "Hide play clock",
                    Actions =
                    [
                        new MacroAction { Kind = MacroActionKind.LayoutData, Path = "{{PLAY_CLOCK}}", Label = "Play clock", Home = false }
                    ]
                };
                var dataResult = RunMacro(guardRunner, hidePlayClock);
                if (dataResult.Contains("skipped", StringComparison.Ordinal) || playFirst.Visible || playSecond.Visible
                    || !gameFirst.Visible || !gameSecond.Visible)
                    Fail("the data-layer macro step did not turn off every play clock layer while leaving other data on (" + dataResult + ")");
                Console.WriteLine("PASS: macro layout steps honor their on-air layout guard and can turn off all layers showing one data field");
            }
            finally { try { if (File.Exists(macroGuardPath)) File.Delete(macroGuardPath); } catch { } }

            // ---------- Live Switch conditional previews and grouped layer takes ----------
            var previewRulePath = Path.Combine(Path.GetTempPath(), $"smoke-b13-preview-{Guid.NewGuid():N}.json");
            try
            {
                var previewCatalog = new ScorebugCatalog(previewRulePath);
                var previewEngine = new GameEngine();
                previewEngine.NewGame("football");
                previewEngine.SetPlayClock(8);
                var conditionalItem = new ScorebugElement
                {
                    Name = "Conditional play clock", Content = "{{PLAY_CLOCK}}",
                    X = 180, Y = 180, Width = 240, Height = 90, Foreground = "#FFEEEEEE"
                };
                previewCatalog.Update(layout => layout.Elements.Add(conditionalItem));
                var previewLayout = previewCatalog.Layout;
                var previewTarget = previewLayout.Elements.First(element => element.Name == "Conditional play clock");
                var previewRule = new AutomationRule
                {
                    Name = "Play clock warning", LayoutId = previewLayout.Id
                };
                previewRule.Conditions.Add(new AutomationCondition
                {
                    Field = AutomationField.PlayClock, Operator = AutomationOperator.LessOrEqual, Value = 5
                });
                previewRule.Actions.Add(new AutomationAction
                {
                    Kind = AutomationActionKind.SetTextColor, LayoutId = previewLayout.Id,
                    ElementId = previewTarget.Id, Value = "#FFFF3B30"
                });
                previewCatalog.UpdateAutomations(previewCatalog.ActiveDisplay.Id, [previewRule]);
                using var previewRuntime = new AutomationRuntime(previewCatalog, previewEngine);
                var conditionalSwitch = new LiveSwitchWindow(previewCatalog, previewEngine, "Dark", null, null, null, previewRuntime);
                Show(conditionalSwitch);
                conditionalSwitch.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(180));
                var programView = Field<ScorebugCanvasView>(conditionalSwitch, "_programView");
                var previewView = Field<ScorebugCanvasView>(conditionalSwitch, "_previewView");
                if (programView.Layout.Elements.First(element => element.Id == previewTarget.Id).Foreground == "#FFFF3B30"
                    || previewView.Layout.Elements.First(element => element.Id == previewTarget.Id).Foreground == "#FFFF3B30")
                    Fail("a play clock conditional applied in Live Switch before the clock reached its threshold");
                previewEngine.SetPlayClock(3);
                Pump(TimeSpan.FromMilliseconds(220));
                if (programView.Layout.Elements.First(element => element.Id == previewTarget.Id).Foreground != "#FFFF3B30"
                    || previewView.Layout.Elements.First(element => element.Id == previewTarget.Id).Foreground != "#FFFF3B30")
                    Fail("Live Switch program preview and preview monitor do not show an active layout conditional");
                var conditionalThumbs = Field<Dictionary<string, ImageSource>>(conditionalSwitch, "_thumbnails");
                if (!conditionalThumbs.Keys.Any(key => key.Contains("#FFFF3B30", StringComparison.OrdinalIgnoreCase)))
                    Fail("Live Switch multiview thumbnails do not show an active layout conditional");

                // Two layers in one group leave together on the chosen part motion with one publish,
                // and the program monitor starts that transition instead of snapping after a delay.
                var existingTeam = previewCatalog.Layout.Elements.First(element => element.Name == "Home team");
                previewCatalog.Update(layout =>
                {
                    foreach (var element in layout.Elements.Where(element =>
                                 element.Id == previewTarget.Id || element.Id == existingTeam.Id))
                        element.GroupId = "preview-group";
                    layout.GroupNames["preview-group"] = "Preview group";
                });
                if (!previewCatalog.SetPartMotion(previewCatalog.Layout.Id, true, LayoutTransition.SlideLeft, 0.4, null))
                    Fail("the conditional layout could not save its Slide left part motion");
                conditionalSwitch.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(180));
                var groupPanel = (WrapPanel)conditionalSwitch.FindName("GroupPanel")!;
                var previewGroupChip = groupPanel.Children.OfType<Button>()
                    .FirstOrDefault(button => (button.Content as string) == "Preview group");
                if (previewGroupChip is null)
                    Fail("the grouped conditional layers did not appear as one Live Switch group chip");
                previewGroupChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(160));
                var serialBeforeGroup = previewCatalog.Layout.PublishSerial;
                var groupTake = Descendants<Button>(conditionalSwitch)
                    .FirstOrDefault(button => (button.Content as string) == "TAKE");
                if (groupTake is null)
                    Fail("Live Switch lost its TAKE button after staging a group layer");
                groupTake.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var swapOverlay = Field<FrameworkElement?>(programView, "_swapOverlay");
                if (previewCatalog.Layout.PublishSerial != serialBeforeGroup + 1
                    || previewCatalog.Layout.PublishedMotion is not { Transition: LayoutTransition.SlideLeft })
                    Fail("a two-layer group take did not publish once through its selected part motion");
                if (swapOverlay is not Canvas { RenderTransform: TranslateTransform })
                    Fail("the program monitor did not start the selected Slide left transition for the layer take");
                Pump(TimeSpan.FromMilliseconds(220));
                if (previewCatalog.Layout.Elements.First(element => element.Id == previewTarget.Id).Visible
                    || previewCatalog.Layout.Elements.First(element => element.Id == existingTeam.Id).Visible)
                    Fail("the grouped layer take did not turn off every member");
                conditionalSwitch.Close();
                Console.WriteLine("PASS: Live Switch previews and thumbnails follow layout conditionals, and a grouped layer take publishes once on its selected motion");
            }
            finally { try { if (File.Exists(previewRulePath)) File.Delete(previewRulePath); } catch { } }

            // ---------- conditional quarter style and linked additive resize ----------
            var styleRulePath = Path.Combine(Path.GetTempPath(), $"smoke-b13-style-{Guid.NewGuid():N}.json");
            try
            {
                var styleCatalog = new ScorebugCatalog(styleRulePath);
                var styleEngine = new GameEngine();
                styleEngine.NewGame("football");
                styleEngine.SetPeriod(4);
                var quarterElement = new ScorebugElement
                {
                    Name = "Quarter label", Content = "{{PERIOD}}", X = 100, Y = 100, Width = 200, Height = 80, PeriodFormat = "Short"
                };
                var scoreElement = new ScorebugElement
                {
                    Name = "Score label", Content = "{{HOME_SCORE}}", X = 100, Y = 200, Width = 200, Height = 80
                };
                styleCatalog.Update(layout => { layout.Elements.Add(quarterElement); layout.Elements.Add(scoreElement); });
                var styleLayout = styleCatalog.Layout;
                var quarterTarget = styleLayout.Elements.First(element => element.Name == "Quarter label");
                var scoreTarget = styleLayout.Elements.First(element => element.Name == "Score label");
                var styleRule = new AutomationRule { Name = "Overtime style", LayoutId = styleLayout.Id };
                styleRule.Conditions.Add(new AutomationCondition
                {
                    Field = AutomationField.Period, Operator = AutomationOperator.GreaterOrEqual, Value = 5
                });
                styleRule.Actions.Add(new AutomationAction
                {
                    Kind = AutomationActionKind.SetQuarterStyle, LayoutId = styleLayout.Id,
                    ElementId = quarterTarget.Id, Value = "Full"
                });
                styleRule.Actions.Add(new AutomationAction
                {
                    Kind = AutomationActionKind.Resize, LayoutId = styleLayout.Id,
                    ElementId = scoreTarget.Id, Number = -5, Number2 = -5, Linked = true
                });
                styleCatalog.UpdateAutomations(styleCatalog.ActiveDisplay.Id, [styleRule]);
                using (var styleRuntime = new AutomationRuntime(styleCatalog, styleEngine))
                {
                    var before = styleRuntime.Effective(styleCatalog.ActiveDisplay.Id, styleLayout);
                    if (before.Elements.First(element => element.Id == scoreTarget.Id).Width != 200
                        || before.Elements.First(element => element.Id == quarterTarget.Id).PeriodFormat != "Short")
                        Fail("a quarter-style or resize conditional applied before its condition matched");
                    styleEngine.SetPeriod(5);
                    var after = styleRuntime.Effective(styleCatalog.ActiveDisplay.Id, styleLayout);
                    var patchedQuarter = after.Elements.First(element => element.Id == quarterTarget.Id);
                    var patchedScore = after.Elements.First(element => element.Id == scoreTarget.Id);
                    if (patchedQuarter.PeriodFormat != "Full")
                        Fail($"the quarter-style conditional did not switch the element to Full ({patchedQuarter.PeriodFormat})");
                    if (Math.Abs(patchedScore.Height - 75) > 0.001 || Math.Abs(patchedScore.Width - 187.5) > 0.001)
                        Fail($"the linked resize did not subtract 5 from both sides in proportion ({patchedScore.Width:0.##}×{patchedScore.Height:0.##})");
                    var upper = ScoreboardTemplates.Bind(patchedQuarter.Content, styleEngine.State, patchedQuarter.PeriodFormat, periodLowercase: false);
                    var lower = ScoreboardTemplates.Bind(patchedQuarter.Content, styleEngine.State, patchedQuarter.PeriodFormat, periodLowercase: true);
                    if (upper != "OVERTIME" || lower != "Overtime")
                        Fail($"the Full quarter style in overtime printed {upper} and {lower}, not OVERTIME and Overtime");
                    if (styleLayout.Elements.First(element => element.Id == quarterTarget.Id).PeriodFormat != "Short"
                        || styleLayout.Elements.First(element => element.Id == scoreTarget.Id).Width != 200)
                        Fail("a conditional changed the saved layout instead of only the live preview copy");
                    styleEngine.SetPeriod(4);
                    var restored = styleRuntime.Effective(styleCatalog.ActiveDisplay.Id, styleLayout);
                    if (restored.Elements.First(element => element.Id == scoreTarget.Id).Width != 200
                        || restored.Elements.First(element => element.Id == quarterTarget.Id).PeriodFormat != "Short")
                        Fail("the element did not return to its own size and quarter style after the condition cleared");
                }
                Console.WriteLine("PASS: conditionals can switch an element to the Overtime quarter style and resize it additively with linked proportions");
            }
            finally { try { if (File.Exists(styleRulePath)) File.Delete(styleRulePath); } catch { } }

            // ---------- preview sharing ignores layer edits and layer takes ----------
            var selectionPath = Path.Combine(Path.GetTempPath(), $"smoke-b13-selection-{Guid.NewGuid():N}.json");
            try
            {
                var selectionCatalog = new ScorebugCatalog(selectionPath);
                var selection = new ProgramSelection(selectionCatalog);
                var selectionChanges = 0;
                selection.Changed += () => selectionChanges++;
                var selectionLayout = selectionCatalog.Layout;
                selectionCatalog.SetElementVisible(selectionLayout.Id, selectionLayout.Elements[0].Id, false);
                if (selectionChanges != 0)
                    Fail("a layer edit raised a program selection change for every preview surface");
                selectionCatalog.PublishPartChange(selectionLayout.Id, true, edit => edit.Elements[0].Visible = true);
                if (selectionChanges != 0)
                    Fail("a layer take raised a program selection change and refreshed every preview surface");
                selectionCatalog.UpdateLayout(selectionLayout.Id, edit => edit.Name = "Renamed layout");
                if (selectionChanges != 1)
                    Fail("renaming the previewed layout did not raise one program selection change (" + selectionChanges + ")");
                selection.Dispose();
                Console.WriteLine("PASS: layer edits and layer takes leave program preview selection alone while a layout rename still updates the labels");
            }
            finally { try { if (File.Exists(selectionPath)) File.Delete(selectionPath); } catch { } }

            // ---------- score motions follow the side that scored ----------
            var scoreSidePath = Path.Combine(Path.GetTempPath(), $"smoke-b13-score-side-{Guid.NewGuid():N}.json");
            try
            {
                var scoreSideCatalog = new ScorebugCatalog(scoreSidePath);
                var scoreSideEngine = new GameEngine();
                scoreSideEngine.NewGame("basketball");
                ScorebugElement? homeScore = null, awayScore = null;
                scoreSideCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Width = 1920;
                    layout.Height = 1080;
                    homeScore = new ScorebugElement
                    {
                        Name = "Home score", Content = "{{HOME_SCORE}}", X = 120, Y = 120,
                        Width = 300, Height = 160, FontSize = 80, GroupId = "whole-scorebug"
                    };
                    awayScore = new ScorebugElement
                    {
                        Name = "Away score", Content = "{{AWAY_SCORE}}", X = 1320, Y = 120,
                        Width = 300, Height = 160, FontSize = 80, GroupId = "whole-scorebug"
                    };
                    layout.Elements.Add(homeScore);
                    layout.Elements.Add(awayScore);
                    layout.GroupNames["whole-scorebug"] = "Whole scorebug";
                });
                // The +3 motion was aimed at the away score and both scores share a group.
                // Pressing +3 on away moves away only; pressing +3 on home plays no motion.
                scoreSideCatalog.ApplyScoreAnimationToLayout(3, MotionClip.ScoreAnimationPreset("Slide left"));
                scoreSideCatalog.ApplyScoreAnimationToLayout(6, MotionClip.ScoreAnimationPreset("Pop"));
                scoreSideCatalog.Update(layout =>
                {
                    layout.SetScoreAnimationTarget(3, awayScore!.Id);
                    layout.SetScoreAnimationTarget(6, homeScore!.Id);
                    layout.SetScoreAnimationSeconds(6, 1.2);
                });
                var scoreSideView = new ScorebugCanvasView(scoreSideCatalog, scoreSideEngine,
                    stateProvider: () => scoreSideEngine.State, layoutProvider: () => scoreSideCatalog.Layout);
                var scoreSideWindow = new TestWindow
                {
                    Width = 960, Height = 540, Content = scoreSideView, WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false, Left = -20000, Top = -20000
                };
                Show(scoreSideWindow);
                scoreSideWindow.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(200));
                var scoreVisuals = Field<Dictionary<string, (FrameworkElement Host, FrameworkElement Content)>>(scoreSideView, "_visuals");
                var homeHost = scoreVisuals[homeScore!.Id].Host;
                var awayHost = scoreVisuals[awayScore!.Id].Host;
                static double HostTravel(FrameworkElement host) => host.RenderTransform switch
                {
                    TransformGroup group => group.Children.OfType<TranslateTransform>()
                        .Select(translate => Math.Abs(translate.X) + Math.Abs(translate.Y)).DefaultIfEmpty(0).Max(),
                    TranslateTransform translate => Math.Abs(translate.X) + Math.Abs(translate.Y),
                    _ => 0
                };
                static double HostScale(FrameworkElement host) => host.RenderTransform switch
                {
                    TransformGroup group => group.Children.OfType<ScaleTransform>()
                        .Select(scale => scale.ScaleX).DefaultIfEmpty(1).Max(),
                    ScaleTransform scale => scale.ScaleX,
                    _ => 1
                };
                scoreSideEngine.Score(false, 3);
                var homeTravel = 0d;
                var awayTravel = 0d;
                for (var step = 0; step < 20; step++)
                {
                    Pump(TimeSpan.FromMilliseconds(25));
                    homeTravel = Math.Max(homeTravel, HostTravel(homeHost));
                    awayTravel = Math.Max(awayTravel, HostTravel(awayHost));
                }
                if (scoreSideView.LastScoreMotionName != "Slide left")
                    Fail("a +3 away score did not play its rule ('" + scoreSideView.LastScoreMotionName + "')");
                if (awayTravel < 10)
                    Fail($"a +3 away score did not move the away score layer (largest shift {awayTravel:0.0})");
                if (homeTravel > 0.5)
                    Fail($"a +3 away score also re-rendered the home score layer (largest shift {homeTravel:0.0})");
                if (!Descendants<TextBlock>(scoreSideView).Any(text => text.Text == "3"))
                    Fail("a +3 away score did not print the new away value");
                Pump(TimeSpan.FromMilliseconds(900));
                // A home press must not borrow the away score's rule: home and away both stay still.
                scoreSideEngine.Score(true, 3);
                homeTravel = 0;
                awayTravel = 0;
                for (var step = 0; step < 20; step++)
                {
                    Pump(TimeSpan.FromMilliseconds(25));
                    homeTravel = Math.Max(homeTravel, HostTravel(homeHost));
                    awayTravel = Math.Max(awayTravel, HostTravel(awayHost));
                }
                var skipped = Field<HashSet<string>>(scoreSideView, "_scoreAnimatedIds");
                if (homeTravel > 0.5 || awayTravel > 0.5 || skipped.Count != 0)
                    Fail($"a +3 home score borrowed the rule assigned to the away score (home {homeTravel:0.0}, away {awayTravel:0.0})");
                if (Descendants<TextBlock>(scoreSideView).Count(text => text.Text == "3") < 2)
                    Fail("a +3 home score did not print the new home value while the away rule stayed still");
                Pump(TimeSpan.FromMilliseconds(200));
                // The +6 row asks for 1.2 seconds on a 0.4-second Pop clip. Every key must stretch
                // to that time and the motion must keep its full length, so at 0.6 seconds it is
                // still in its overshoot instead of stopping at the authored length.
                scoreSideEngine.Score(true, 6);
                Pump(TimeSpan.FromMilliseconds(600));
                var popScale = HostScale(homeHost);
                var popAnimated = Field<HashSet<string>>(scoreSideView, "_scoreAnimatedIds");
                if (scoreSideView.LastScoreMotionName != "Pop")
                    Fail("a +6 score did not play its Pop rule ('" + scoreSideView.LastScoreMotionName + "')");
                if (popScale < 1.01 || popScale > 1.09)
                    Fail($"the +6 score row's 1.2-second timing stopped scaling at the authored length (scale {popScale:0.00} at 0.6s)");
                if (!popAnimated.Contains(homeScore.Id))
                    Fail("the +6 score row's 1.2-second motion ended before its configured time");
                Pump(TimeSpan.FromMilliseconds(800));
                if (popAnimated.Count != 0)
                    Fail("the +6 score row's 1.2-second motion did not finish on time");
                scoreSideWindow.Close();
                Console.WriteLine("PASS: a score motion aimed at the away score moves that side only, does not move home for a home press, and keeps its configured seconds");
            }
            finally { try { if (File.Exists(scoreSidePath)) File.Delete(scoreSidePath); } catch { } }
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
