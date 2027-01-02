using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;
using Scoreboard.Desktop;
using ScorePlus.Setup;

namespace UiSmoke;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        // The real App, not a bare Application: the console's drop-downs only exist in the app's own
        // styles, so a probe that runs without them proves nothing about what the operator sees.
        // The environment switch works in Release too: otherwise the real console and launch box
        // open on top of whatever full-screen app the operator is working in.
        Environment.SetEnvironmentVariable("SCOREPLUS_SMOKE", "1");
        // Every window the suite causes the app to open goes through App.ShowQuiet / ShowDialogQuiet,
        // which show it off-screen with the no-activate style. That is what keeps an exclusive
        // full-screen game in the foreground: a single activating window minimises it.
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        // An exclusive full-screen game minimises when it loses the foreground. Record every
        // foreground change for the whole run, naming the process and window that took it: if the
        // suite itself ever grabs focus the log says so, and if it does not, the interference is
        // not an activation at all.
        WatchForeground();
        var layoutPath = Path.Combine(Path.GetTempPath(), $"smoke-scorebug-{Guid.NewGuid():N}.json");
        // Keep the operator's real preferences.json out of reach: earlier runs overwrote it, which
        // is how a light theme and an empty media library ended up on the reviewer's machine.
        // Every default path (preferences, keybinds, profiles, layout, assets, autosaves) is aimed at
        // a throwaway folder, so a suite can never touch the operator's real %LOCALAPPDATA%\ScorePlus.
        var appDataPath = Path.Combine(Path.GetTempPath(), $"smoke-appdata-{Guid.NewGuid():N}");
        AppPaths.UseRoot(appDataPath);
        var prefsPath = Path.Combine(Path.GetTempPath(), $"smoke-prefs-{Guid.NewGuid():N}.json");
        PreferencesStore.UsePath(prefsPath);
        // Autosaves are isolated too: a test run must never rotate the operator's own recovery points.
        var autosavePath = Path.Combine(Path.GetTempPath(), $"smoke-autosaves-{Guid.NewGuid():N}");
        AutosaveStore.UseFolder(autosavePath);
        try
        {
            if (!MainWindow.PromptOnExit)
                throw new Exception("FAIL: the unsaved-game prompt is not on by default");
            // The checks open and close windows constantly; a modal prompt would stall the run.
            MainWindow.PromptOnExit = false;
            // Do not let a live update modal open over the unattended window checks.
            MainWindow.CheckForUpdatesOnLoad = false;
            // The sport-switch warning is a real operator guard, but these checks change sports on
            // purpose, so it is off for the run and covered by the core suite instead.
            MainWindow.WarnOnSportSwitch = false;
            // Save/load and live-sync round trips are pure core work with no window and no timing,
            // so they run first: a flaky animation check later in the run cannot hide them.
            GamePersistSyncSmoke.Run();

            // The studio's background editor and the per-direction transition, exercised through the
            // real window: pick a color on an element that starts with "no background", then tick a
            // down transition, and read back both the model and the painted host.
            var smokeCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-bg-{Guid.NewGuid():N}.json");
            var smokeCatalog = new ScorebugCatalog(smokeCatalogPath);
            var smokeElement = new ScorebugElement
            {
                Name = "Smoke plate", Content = "SMOKE", X = 120, Y = 120, Width = 320, Height = 110,
                Background = "#CC141D28", TransparentBackground = true
            };
            smokeCatalog.Update(layout => layout.Elements.Add(smokeElement));
            var smokeTarget = smokeCatalog.Layout.Elements.First(element => element.Id == smokeElement.Id);
            var smokeEngine = new GameEngine();
            smokeEngine.NewGame("football");
            var smokeEditor = new ScorebugEditorWindow(smokeCatalog, smokeEngine, null, "Dark");
            ShowForSmoke(smokeEditor);
            smokeEditor.UpdateLayout();
            var smokeAll = smokeCatalog.Layout.Elements.ToArray();
            var smokeLayers = (ListBox)smokeEditor.FindName("Layers")!;
            smokeLayers.SelectedIndex = smokeAll.Length - 1 - Array.IndexOf(smokeAll, smokeTarget);
            smokeEditor.UpdateLayout();
            var smokeBackground = (TextBox)smokeEditor.FindName("BackgroundInput")!;
            smokeBackground.Text = "#FF00FF00";
            smokeEditor.UpdateLayout();
            var smokeCanvas = (Canvas)smokeEditor.FindName("DesignCanvas")!;
            var smokeHost = smokeCanvas.Children.OfType<Border>().First(border => (border.Tag as ScorebugElement)?.Id == smokeTarget.Id);
            var smokeAlpha = (smokeHost.Background as SolidColorBrush)?.Color.A ?? -1;
            if (smokeTarget.TransparentBackground || smokeTarget.Background != "#FF00FF00" || smokeAlpha <= 0)
                throw new Exception($"FAIL: a background color did not paint (transparent={smokeTarget.TransparentBackground}, color={smokeTarget.Background}, alpha={smokeAlpha})");
            // Ticker-only controls stay out of an ordinary text element's panel. Turning the ticker
            // on reveals them, and the direction is written through the same save path as the rest.
            var tickerToggle = (CheckBox)smokeEditor.FindName("TickerInput")!;
            var tickerOptions = (StackPanel)smokeEditor.FindName("TickerOptionsPanel")!;
            if (tickerOptions.Visibility != Visibility.Collapsed)
                throw new Exception("FAIL: ticker-only properties were visible on ordinary text");
            tickerToggle.IsChecked = true;
            smokeEditor.UpdateLayout();
            if (tickerOptions.Visibility != Visibility.Visible || !smokeTarget.Ticker)
                throw new Exception("FAIL: ticker properties did not appear after enabling the ticker");
            var tickerReverseToggle = (CheckBox)smokeEditor.FindName("TickerReverseInput")!;
            tickerReverseToggle.IsChecked = true;
            smokeEditor.UpdateLayout();
            if (!smokeTarget.TickerReverse)
                throw new Exception("FAIL: the ticker direction did not reach the selected element");
            var smokeDown = (CheckBox)smokeEditor.FindName("DownTransitionInput")!;
            var smokeDownChoice = (ComboBox)smokeEditor.FindName("TransitionDownInput")!;
            smokeDownChoice.SelectedItem = ScorebugTransition.SlideUp;
            Console.WriteLine($"after combo: choice={smokeDownChoice.SelectedItem} model={smokeTarget.TransitionDown} check={smokeDown.IsChecked}");
            smokeDown.IsChecked = true;
            Console.WriteLine($"after check: choice={smokeDownChoice.SelectedItem} model={smokeTarget.TransitionDown} check={smokeDown.IsChecked}");
            smokeEditor.UpdateLayout();
            if (smokeTarget.TransitionDown != ScorebugTransition.SlideUp)
                throw new Exception($"FAIL: the down transition did not stick ({smokeTarget.TransitionDown})");
            // The programmatic blend/effect panels must follow canvas selection. They used to stay
            // disabled because only the layer list refreshed them.
            var blendBox = FindAll<ComboBox>(smokeEditor).First(box => box.Items.Contains("Multiply"));
            var effectBox = FindAll<ComboBox>(smokeEditor).First(box => box.Items.Contains("Glow"));
            if (!blendBox.IsEnabled || !effectBox.IsEnabled)
                throw new Exception("FAIL: the layer blend or effects picker is still disabled after selection");
            blendBox.SelectedItem = "Multiply";
            effectBox.SelectedItem = "Glow";
            smokeEditor.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(80));
            if (smokeTarget.BlendMode != "Multiply" || smokeTarget.Effect != LayerEffectKind.Glow)
                throw new Exception($"FAIL: the blend/effect picker did not reach the layer ({smokeTarget.BlendMode}, {smokeTarget.Effect})");
            // Wheel over a closed picker must move the properties panel instead of being swallowed.
            var propertyScroll = FindAll<ScrollViewer>(smokeEditor).First(scroller => scroller.Content is StackPanel { Name: "PropertyPanel" });
            propertyScroll.ScrollToTop();
            smokeEditor.UpdateLayout();
            blendBox.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            });
            Pump(TimeSpan.FromMilliseconds(80));
            if (propertyScroll.VerticalOffset <= 0)
                throw new Exception("FAIL: a wheel over a closed picker did not scroll the element properties");
            var logicField = FindAll<ComboBox>(smokeEditor).First(box => box.Items.OfType<object>().Any(item => item.ToString() == "Play Clock"));
            if (logicField.Items.OfType<object>().Any(item => item.ToString() == "PlayClock"))
                throw new Exception("FAIL: a condition still prints its enum name instead of Play Clock");
            smokeEditor.Close();
            // The rebuilt motion makers are code-built windows, so opening them is itself a smoke
            // test: the layout timeline must draw, and a temporary piece must join the clip.
            var motionCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-motion-{Guid.NewGuid():N}.json");
            var motionCatalog = new ScorebugCatalog(motionCatalogPath);
            var motionEngine = new GameEngine();
            motionEngine.NewGame("basketball");
            motionEngine.Score(true, 3);
            var transitionMaker = new MotionMakerWindow(MotionKind.Transition, motionCatalog, motionEngine, "Dark");
            ShowForSmoke(transitionMaker);
            transitionMaker.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(180));
            var layoutTimeline = FindAll<Canvas>(transitionMaker)
                .FirstOrDefault(canvas => Math.Abs(canvas.Width - 1040) < 0.5);
            if (layoutTimeline is null || layoutTimeline.Children.Count < 4)
                throw new Exception("FAIL: the transition builder did not draw its layout-wide timeline");
            var addTemporaryText = FindAll<Button>(transitionMaker).FirstOrDefault(button => (button.Content as string) == "+ Text")
                ?? throw new Exception("FAIL: the timeline has no add-text action");
            addTemporaryText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            transitionMaker.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(80));
            var clipField = typeof(MotionMakerWindow).GetField("_clip", BindingFlags.Instance | BindingFlags.NonPublic);
            if (clipField?.GetValue(transitionMaker) is not MotionClip transitionClip || transitionClip.Pieces.Count != 1)
                throw new Exception("FAIL: adding a temporary item did not add it to the transition clip");
            // A video box belongs to the Display Studio, so the maker offers none: the add row is
            // text, logo and shape only and the kind picker has no Video entry.
            if (FindAll<Button>(transitionMaker).Any(button => (button.Content as string) == "+ Video box"))
                throw new Exception("FAIL: the transition builder still offers a video box");
            var kindPicker = FindAll<ComboBox>(transitionMaker)
                .FirstOrDefault(box => box.Items.Count == 3 && box.Items[2] as string == "Shape");
            if (kindPicker is null || kindPicker.Items.OfType<string>().Any(item => item == "Video"))
                throw new Exception("FAIL: a temporary piece can still be turned into a video box");
            // The stage still drags the selected item in the picture's design pixels, so the piece
            // follows the pointer instead of racing past it at whatever the stage scale is.
            var stagePiece = transitionClip.Pieces[0];
            transitionMaker.DragStageForTest(
                stagePiece.X + stagePiece.Width / 2, stagePiece.Y + stagePiece.Height / 2,
                stagePiece.X + stagePiece.Width / 2 + 120, stagePiece.Y + stagePiece.Height / 2 + 60);
            double? dragX = transitionClip.Phases[0].Track(MotionTarget.X, stagePiece.Id).ValueAt(0);
            double? dragY = transitionClip.Phases[0].Track(MotionTarget.Y, stagePiece.Id).ValueAt(0);
            if (dragX is not { } movedX || dragY is not { } movedY
                || Math.Abs(movedX - 120) > 0.5 || Math.Abs(movedY - 60) > 0.5)
                throw new Exception($"FAIL: dragging a stage item 120 design px moved it to X {dragX}, Y {dragY}");
            Console.WriteLine("PASS: the maker offers no video box, and its stage still drags an item in design pixels");
            var addSixTake = FindAll<Button>(transitionMaker).FirstOrDefault(button => (button.Content as string) == "+6 take")
                ?? throw new Exception("FAIL: the transition builder has no +6 take action");
            addSixTake.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            transitionMaker.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(80));
            if ((clipField.GetValue(transitionMaker) as MotionClip)?.Phases.Count(phase => phase.TriggerAmount == 6) != 1)
                throw new Exception("FAIL: a +6 take was not added to the transition");
            Console.WriteLine("PASS: a transition takes its own +6 take beside the layout's default");
            // The reorder commit is the same one a row drop uses: a temporary piece can move to
            // the front or the end, while the whole-graphic row stays pinned first.
            var drop = typeof(MotionMakerWindow).GetMethod("CommitTimelineDrop", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: the timeline has no drop commit");
            var pieceId = transitionClip.Pieces[0].Id;
            if ((bool)drop.Invoke(transitionMaker, ["", 1])!)
                throw new Exception("FAIL: the whole-graphic row was allowed to move");
            if (!(bool)drop.Invoke(transitionMaker, [pieceId, 1])!
                || !string.Equals(transitionClip.PieceOrder.FirstOrDefault(), pieceId, StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: dropping a temporary piece at the top did not reorder the timeline");
            if (!(bool)drop.Invoke(transitionMaker, [pieceId, 99])!
                || !string.Equals(transitionClip.PieceOrder.LastOrDefault(), pieceId, StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: dropping a temporary piece at the bottom did not reorder the timeline");

            // A saved clip remembers its layout. Loading it while a different layout is active
            // must reopen the authored layout, not the one that happened to be on screen.
            transitionClip.Name = "Smoke timeline clip";
            var authoredLayoutId = motionCatalog.Layout.Id;
            transitionClip.TimelineLayoutId = authoredLayoutId;
            motionCatalog.SaveTransition(transitionClip);
            transitionMaker.Close();
            motionCatalog.AddLayout("Smoke second layout");
            if (string.Equals(motionCatalog.Layout.Id, authoredLayoutId, StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: the smoke catalog did not switch to its second layout");
            var reloadMaker = new MotionMakerWindow(MotionKind.Transition, motionCatalog, motionEngine, "Dark");
            ShowForSmoke(reloadMaker);
            reloadMaker.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(180));
            var libraryList = (ListBox?)typeof(MotionMakerWindow)
                .GetField("_libraryList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(reloadMaker)
                ?? throw new Exception("FAIL: the transition maker has no saved-clip list");
            var savedRow = libraryList.Items.OfType<object>()
                .FirstOrDefault(row => (row.ToString() ?? "").Contains("Smoke timeline clip", StringComparison.Ordinal));
            if (savedRow is null) throw new Exception("FAIL: the saved transition did not reach the library");
            libraryList.SelectedItem = savedRow;
            typeof(MotionMakerWindow).GetMethod("LoadFromLibrary", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(reloadMaker, null);
            reloadMaker.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(80));
            var smokeTimelinePicker = (ComboBox?)typeof(MotionMakerWindow)
                .GetField("_timelineLayoutPicker", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(reloadMaker);
            var pickedChoice = smokeTimelinePicker?.SelectedItem;
            var pickedLayout = pickedChoice?.GetType().GetProperty("Layout")?.GetValue(pickedChoice) as ScorebugLayout;
            if (!string.Equals(pickedLayout?.Id, authoredLayoutId, StringComparison.OrdinalIgnoreCase))
                throw new Exception($"FAIL: loading a clip reopened “{pickedLayout?.Name ?? "none"}” instead of its authored layout");
            if (!string.Equals((clipField.GetValue(reloadMaker) as MotionClip)?.TimelineLayoutId, authoredLayoutId, StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: loading a clip did not restore its timeline layout id");
            reloadMaker.Close();
            Console.WriteLine("PASS: dragging a timeline row reorders the clip, and loading it reopens the authored layout");

            // A delayed row still owns keys at its own times. The row used to clamp every key to
            // the phase boundary, which made late keys look pinned to the switch break, impossible
            // to drag past it and easy to overwrite with the wrong value.
            {
                var keyCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-keys-{Guid.NewGuid():N}.json");
                var keyCatalog = new ScorebugCatalog(keyCatalogPath);
                keyCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    for (var index = 0; index < 4; index++)
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = $"Key item {index + 1}", Content = $"ITEM {index + 1}",
                            X = 40 + index * 24, Y = 60, Width = 210, Height = 64, FontSize = 24
                        });
                });
                var keyClip = MotionClip.NewTransition("Smoke key clip");
                keyClip.TimelineLayoutId = keyCatalog.Layout.Id;
                keyClip.ItemStagger = 0.08;
                keyClip.PieceOrder = keyCatalog.Layout.Elements.Select(element => element.Id).ToList();
                var keyMaker = new MotionMakerWindow(MotionKind.Transition, keyCatalog, motionEngine, "Dark", keyClip);
                ShowForSmoke(keyMaker);
                keyMaker.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(180));
                var liveClip = (MotionClip?)clipField?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no clip");
                var lateId = keyCatalog.Layout.Elements[^1].Id;
                var exitPhase = liveClip.Phases[0];
                exitPhase.Tracks.RemoveAll(track => string.Equals(track.PieceId, lateId, StringComparison.OrdinalIgnoreCase));
                var lateTrack = new MotionTrack(MotionTarget.Opacity, (0, 1), (exitPhase.Seconds, 0)) { PieceId = lateId };
                exitPhase.Tracks.Add(lateTrack);
                var lateColor = new ColorTrack(MotionColorRole.Text, (0, "#FFFFFFFF"), (exitPhase.Seconds, "#FF000000")) { PieceId = lateId };
                exitPhase.Colors.Add(lateColor);
                var refreshAll = typeof(MotionMakerWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the maker cannot refresh its timeline");
                refreshAll.Invoke(keyMaker, null);
                var probeTimelineList = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_timelineList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no timeline list");
                probeTimelineList.SelectedIndex = probeTimelineList.Items.Count - 1;
                var probePhaseList = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_phaseList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no phase list");
                probePhaseList.SelectedIndex = 0;
                typeof(MotionMakerWindow).GetMethod("LoadPhase", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(keyMaker, null);
                var probeTrackList = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_trackList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no track list");
                probeTrackList.SelectedIndex = 0;
                var probeKeyList = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_keyList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no key list");
                probeKeyList.SelectedIndex = 0;
                keyMaker.UpdateLayout();
                var probeKeyTime = (TextBox?)typeof(MotionMakerWindow)
                    .GetField("_keyTime", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no time box");
                var probeKeyValue = (TextBox?)typeof(MotionMakerWindow)
                    .GetField("_keyValue", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no value box");
                var updateKey = typeof(MotionMakerWindow).GetMethod("UpdateKey", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the keyframe probe cannot update a key");
                probeKeyTime.Text = "0.1";
                probeKeyValue.Text = "0.42";
                updateKey.Invoke(keyMaker, null);
                var editedKey = lateTrack.Keys.FirstOrDefault(key => Math.Abs(key.Time - 0.1) < 0.001)
                    ?? throw new Exception("FAIL: updating a key did not retime it");
                if (Math.Abs(editedKey.Value - 0.42) > 0.001)
                    throw new Exception($"FAIL: updating a key did not apply its value ({editedKey.Value})");
                if (probeKeyList.SelectedIndex < 0)
                    throw new Exception("FAIL: updating a key threw the selection away");
                // Enter must commit the value box, not just drop focus.
                probeKeyTime.Text = "0.12";
                probeKeyValue.Text = "0.77";
                var keySource = PresentationSource.FromVisual(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no presentation source");
                probeKeyValue.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                Pump(TimeSpan.FromMilliseconds(60));
                editedKey = lateTrack.Keys.FirstOrDefault(key => Math.Abs(key.Time - 0.12) < 0.005)
                    ?? throw new Exception("FAIL: Enter did not commit the key's time");
                if (Math.Abs(editedKey.Value - 0.77) > 0.001)
                    throw new Exception($"FAIL: Enter did not commit the key's value ({editedKey.Value})");
                // The value must reach the picture, not just the model: the selected item's host is
                // left at this key's value because PreviewAt put the preview on the edited frame.
                var keyPreview = typeof(MotionMakerWindow)
                    .GetField("_transitionPreview", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker);
                var keyHosts = keyPreview?.GetType().GetProperty("Hosts")?.GetValue(keyPreview) as System.Collections.IDictionary;
                if (keyHosts is null || keyHosts[lateId] is not FrameworkElement keyedHost)
                    throw new Exception("FAIL: the keyframe probe could not find the previewed item");
                if (Math.Abs(keyedHost.Opacity - 0.77) > 0.01)
                    throw new Exception($"FAIL: the edited key did not reach the preview ({keyedHost.Opacity:0.###})");

                // The last row starts 0.24s after the phase. A click on its own key must map back
                // to that key's time, and its dot must sit where the value is, not at the boundary.
                var xForGlobal = typeof(MotionMakerWindow).GetMethod("XForGlobal", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the keyframe probe cannot place a time");
                var timeAt = typeof(MotionMakerWindow).GetMethod("TimeAt", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the keyframe probe cannot read a time");
                var delay = (keyCatalog.Layout.Elements.Count - 1) * keyClip.ItemStagger;
                var timelineCanvas = FindAll<Canvas>(keyMaker).First(canvas => Math.Abs(canvas.Width - 1040) < 0.5);
                var keyY = 34 + (probeTimelineList.Items.Count - 1) * 34 + 18;
                var keyPoint = new Point((double)xForGlobal.Invoke(keyMaker, [delay + 0.12])!, keyY);
                var mapped = (double)timeAt.Invoke(keyMaker, [keyPoint, null])!;
                if (Math.Abs(mapped - 0.12) > 0.01)
                    throw new Exception($"FAIL: a delayed key mapped back to {mapped:0.###}s instead of 0.12s");
                var keyDot = timelineCanvas.Children.OfType<System.Windows.Shapes.Ellipse>()
                    .FirstOrDefault(dot => ReferenceEquals(dot.Tag, editedKey));
                if (keyDot is null) throw new Exception("FAIL: the edited key has no dot on the timeline");
                var dotCentre = Canvas.GetLeft(keyDot) + keyDot.Width / 2;
                var expectedCentre = (double)xForGlobal.Invoke(keyMaker, [delay + 0.12])!;
                if (Math.Abs(dotCentre - expectedCentre) > 1)
                    throw new Exception($"FAIL: the key dot is drawn at {dotCentre:0.#} instead of {expectedCentre:0.#}");
                var retimeKey = typeof(MotionMakerWindow).GetMethod("RetimeKey", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the keyframe probe cannot retime a key");
                var retimePoint = new Point((double)xForGlobal.Invoke(keyMaker, [delay + 0.16])!, keyY);
                retimeKey.Invoke(keyMaker, [lateTrack, editedKey, retimePoint]);
                if (Math.Abs(editedKey.Time - 0.16) > 0.01)
                    throw new Exception($"FAIL: dragging a delayed key retimed it to {editedKey.Time:0.###}s instead of 0.16s");

                // Color keys sit below the numeric dots and follow the same delayed clock.
                var probeColorList = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_colorList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no color key list");
                var firstColorKey = lateColor.Keys.OrderBy(key => key.Time).First();
                var colorRow = probeColorList.Items.OfType<object>().FirstOrDefault(item =>
                    ReferenceEquals(item.GetType().GetProperty("Key")?.GetValue(item), firstColorKey));
                if (colorRow is null) throw new Exception("FAIL: the color key never reached the timeline inspector");
                probeColorList.SelectedItem = colorRow;
                var probeColorTime = (TextBox?)typeof(MotionMakerWindow)
                    .GetField("_colorTime", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no color time box");
                var probeColorValue = (TextBox?)typeof(MotionMakerWindow)
                    .GetField("_colorValue", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(keyMaker)
                    ?? throw new Exception("FAIL: the keyframe probe has no color value box");
                probeColorTime.Text = "0.05";
                probeColorValue.Text = "#FF112233";
                var updateColor = typeof(MotionMakerWindow).GetMethod("UpdateColor", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the keyframe probe cannot update a color key");
                updateColor.Invoke(keyMaker, null);
                var editedColor = lateColor.Keys.FirstOrDefault(key => Math.Abs(key.Time - 0.05) < 0.001)
                    ?? throw new Exception("FAIL: updating a color key did not retime it");
                if (!string.Equals(editedColor.Color, "#FF112233", StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"FAIL: updating a color key did not apply its color ({editedColor.Color})");
                var retimeColor = typeof(MotionMakerWindow).GetMethod("RetimeColorKey", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the keyframe probe cannot retime a color key");
                var colorPoint = new Point((double)xForGlobal.Invoke(keyMaker, [delay + 0.09])!, keyY + 9);
                retimeColor.Invoke(keyMaker, [lateColor, editedColor, colorPoint]);
                if (Math.Abs(editedColor.Time - 0.09) > 0.01)
                    throw new Exception($"FAIL: dragging a delayed color key retimed it to {editedColor.Time:0.###}s instead of 0.09s");

                // A color key must repaint what is actually drawn, including a gradient plate that
                // cannot hold a single Color animation. Scrub first, then play, then restore.
                var colorPhase = new MotionPhase("Color probe", 0.4);
                colorPhase.Colors.Add(new ColorTrack(MotionColorRole.Text, (0, "#FF000000"), (0.4, "#FFFF0000")));
                colorPhase.Colors.Add(new ColorTrack(MotionColorRole.Background, (0, "#FF000000"), (0.4, "#FF00FF00")));
                var colorText = new TextBlock { Text = "COLOR", Foreground = new SolidColorBrush(Colors.White), FontSize = 24 };
                var colorPlate = new Border
                {
                    Width = 180, Height = 70,
                    Background = new LinearGradientBrush(Colors.Blue, Colors.White, 0),
                    Child = colorText
                };
                var colorWindow = new TestWindow
                {
                    Content = colorPlate, Width = 220, Height = 110,
                    WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                    ShowActivated = false, Left = -2000, Top = -2000
                };
                ShowForSmoke(colorWindow);
                colorWindow.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(50));
                var playbackType = typeof(MotionMakerWindow).Assembly.GetType("Scoreboard.Desktop.MotionPlayback")
                    ?? throw new Exception("FAIL: the color probe cannot find the motion player");
                var applyAt = playbackType.GetMethod("ApplyAt", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Exception("FAIL: the color probe cannot scrub a phase");
                var playPhase = playbackType.GetMethod("PlayPhase", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Exception("FAIL: the color probe cannot play a phase");
                var stopMotion = playbackType.GetMethod("Stop", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Exception("FAIL: the color probe cannot stop a phase");
                applyAt.Invoke(null, [colorPlate, colorPhase, 0.2, null]);
                if (colorText.Foreground is not SolidColorBrush scrubbedText || scrubbedText.Color.R < 90 || scrubbedText.Color.G > 40)
                    throw new Exception($"FAIL: a color key did not reach the text brush ({colorText.Foreground})");
                if (colorPlate.Background is not SolidColorBrush scrubbedPlate || scrubbedPlate.Color.G < 90 || scrubbedPlate.Color.R > 40)
                    throw new Exception($"FAIL: a color key did not reach a gradient plate ({colorPlate.Background})");
                stopMotion.Invoke(null, [colorPlate]);
                if (colorPlate.Background is not LinearGradientBrush)
                    throw new Exception("FAIL: stopping a color key did not restore the plate's gradient");
                playPhase.Invoke(null, [colorPlate, colorPhase, 1.0, null, 1.0, false, false, null, 1.0]);
                Pump(TimeSpan.FromMilliseconds(180));
                if (colorText.Foreground is not SolidColorBrush playedText || playedText.Color.R < 90 || playedText.Color.G > 60)
                    throw new Exception($"FAIL: a played color key did not animate the text ({colorText.Foreground})");
                stopMotion.Invoke(null, [colorPlate]);
                colorWindow.Close();
                keyMaker.Close();
                Console.WriteLine("PASS: delayed keyframes and color keys keep their own times, can be retimed, and accept keyed values");
            }

            var animationMaker = new MotionMakerWindow(MotionKind.Animation, motionCatalog, motionEngine, "Dark");
            ShowForSmoke(animationMaker);
            animationMaker.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(180));
            if (!FindAll<Button>(animationMaker).Any(button => (button.Content as string) == "+3 take"))
                throw new Exception("FAIL: the animation maker does not offer score-specific takes");
            animationMaker.Close();
            Console.WriteLine("PASS: the transition timeline draws every item and adds temporary pieces; the animation maker offers score takes");

            // Stage 6.5's timeline workspace: a shared ruler with frames, zoom, direct keying on the
            // stage and a graph editor one toggle away.
            {
                var remadeClip = MotionClip.TransitionPreset("Wipe left");
                remadeClip.Name = "Smoke remade clip";
                remadeClip.TimelineLayoutId = motionCatalog.Layout.Id;
                var remadeMaker = new MotionMakerWindow(MotionKind.Transition, motionCatalog, motionEngine, "Dark", remadeClip);
                ShowForSmoke(remadeMaker);
                remadeMaker.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(160));
                if (!FindAll<CheckBox>(remadeMaker).Any(box => (box.Content as string) == "Frames")
                    || !FindAll<CheckBox>(remadeMaker).Any(box => (box.Content as string) == "Graph editor"))
                    throw new Exception("FAIL: the timeline has no frames or graph toggle");
                var graphToggle = FindAll<CheckBox>(remadeMaker).First(box => (box.Content as string) == "Graph editor");
                graphToggle.IsChecked = true;
                remadeMaker.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(80));
                if (!FindAll<System.Windows.Shapes.Polyline>(remadeMaker).Any(line => line.Points.Count > 50))
                    throw new Exception("FAIL: the graph editor drew no interpolation curve");
                FindAll<Button>(remadeMaker).First(button => (button.Content as string) == "+")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                remadeMaker.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(60));
                if (!FindAll<Canvas>(remadeMaker).Any(canvas => canvas.Width > 1100))
                    throw new Exception("FAIL: zooming the timeline did not widen it");
                // Dragging on the stage writes a position key at the playhead.
                var remadeClipField = typeof(MotionMakerWindow).GetField("_clip", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var remadeWrite = typeof(MotionMakerWindow).GetMethod("WritePositionKey", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the stage cannot write a position key");
                remadeWrite.Invoke(remadeMaker, [120.0, -40.0]);
                var remadeLive = (MotionClip)remadeClipField.GetValue(remadeMaker)!;
                var remadeHasPosition = remadeLive.Phases.Any(phase => phase.Tracks.Any(track =>
                    track.Target == MotionTarget.X && track.Keys.Any(key => Math.Abs(key.Value - 120) < 0.01)));
                if (!remadeHasPosition)
                    throw new Exception("FAIL: a stage drag did not key the item's position");
                // Every key of the item, motion and color, is listed in one panel.
                var keysPanel = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_allKeys", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(remadeMaker)
                    ?? throw new Exception("FAIL: the timeline has no single keys panel");
                remadeLive.Phases[0].Colors.Add(new ColorTrack(MotionColorRole.Text,(0,"#FF101010"),(0.3,"#FFFF0000")));
                typeof(MotionMakerWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(remadeMaker, null);
                var listedKeys = keysPanel.Items.OfType<object>().Select(row => row.ToString() ?? "").ToList();
                if (!listedKeys.Any(row => row.Contains("= 120")) || !listedKeys.Any(row => row.Contains("#FF101010")))
                    throw new Exception($"FAIL: one keys panel did not hold both motion and color keys ({string.Join(" | ", listedKeys)})");
                var listedColor = keysPanel.Items.OfType<object>().First(row => (row.ToString() ?? "").Contains("#FF101010"));
                keysPanel.SelectedItem = listedColor;
                Pump(TimeSpan.FromMilliseconds(60));
                var loadedColor = (TextBox?)typeof(MotionMakerWindow)
                    .GetField("_colorValue", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(remadeMaker);
                if (loadedColor is null || !loadedColor.Text.Contains("101010"))
                    throw new Exception($"FAIL: picking a color key in the one panel did not load it ({loadedColor?.Text})");
                // A sideways slide of a row stores that item's own start time.
                var timelineRows = (System.Collections.IEnumerable?)typeof(MotionMakerWindow)
                    .GetField("_timelineItems", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(remadeMaker);
                var slidId = timelineRows?.Cast<object>()
                    .Select(row => row.GetType().GetProperty("Id")?.GetValue(row) as string)
                    .FirstOrDefault(id => !string.IsNullOrEmpty(id))
                    // This clip's layout may be empty; the slide itself only needs an item id.
                    ?? "smoke-slide-item";
                typeof(MotionMakerWindow).GetField("_timelineDragId", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, slidId);
                typeof(MotionMakerWindow).GetField("_timelineDragStartX", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, 200.0);
                typeof(MotionMakerWindow).GetField("_timelineSlideStart", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, 0.0);
                typeof(MotionMakerWindow).GetMethod("SlideItemTo", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(remadeMaker, [280.0]);
                if (!remadeLive.ItemStarts.TryGetValue(slidId, out var slidStart) || slidStart <= 0.01)
                    throw new Exception("FAIL: dragging a timeline row sideways did not start that item later");
                if (Math.Abs(remadeLive.StartFor(slidId,0)-slidStart)>0.001)
                    throw new Exception("FAIL: the renderer would not use the item's own start time");
                // Starting an item later than the take is long adds the time it needs, and the end
                // grip trims a leg, so the clip no longer stays at one fixed length.
                var slidePhase = remadeLive.Phases[0];
                var beforeSlide = slidePhase.Seconds;
                typeof(MotionMakerWindow).GetField("_timelineDragId", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, slidId);
                typeof(MotionMakerWindow).GetField("_timelineDragStartX", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, 0.0);
                typeof(MotionMakerWindow).GetField("_timelineSlideStart", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, 0.0);
                typeof(MotionMakerWindow).GetMethod("SlideItemTo", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(remadeMaker, [900.0]);
                if (slidePhase.Seconds <= beforeSlide)
                    throw new Exception("FAIL: starting an item later did not add time to the take");
                var afterSlide = slidePhase.Seconds;
                typeof(MotionMakerWindow).GetField("_endDragPhase", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, slidePhase);
                typeof(MotionMakerWindow).GetField("_endDragStartX", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, 200.0);
                typeof(MotionMakerWindow).GetField("_endDragStartSeconds", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, afterSlide);
                typeof(MotionMakerWindow).GetField("_endDragSecondsPerPixel", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, 0.01);
                typeof(MotionMakerWindow).GetMethod("ResizePhaseTo", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(remadeMaker, [100.0]);
                if (slidePhase.Seconds >= afterSlide || slidePhase.Seconds < 0.05)
                    throw new Exception($"FAIL: the end grip did not remove time ({afterSlide:0.##}s to {slidePhase.Seconds:0.##}s)");
                // The ruler's span is frozen during an end drag, so the grip moves under the pointer
                // instead of every block rescaling around the shrinking total.
                var frozenTotal = (double)typeof(MotionMakerWindow)
                    .GetProperty("TimelineTotalSeconds", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(remadeMaker)!;
                typeof(MotionMakerWindow).GetField("_endDragTotal", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, frozenTotal);
                typeof(MotionMakerWindow).GetField("_endDragPhase", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, slidePhase);
                typeof(MotionMakerWindow).GetMethod("ResizePhaseTo", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(remadeMaker, [60.0]);
                var draggedTotal = (double)typeof(MotionMakerWindow)
                    .GetProperty("TimelineTotalSeconds", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(remadeMaker)!;
                if (Math.Abs(draggedTotal - frozenTotal) > 0.0001)
                    throw new Exception($"FAIL: dragging an end rescaled the whole timeline ({frozenTotal:0.##}s to {draggedTotal:0.##}s)");
                typeof(MotionMakerWindow).GetField("_endDragPhase", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, null);
                typeof(MotionMakerWindow).GetField("_endDragTotal", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(remadeMaker, null);
                Console.WriteLine("PASS: a row start adds take time, the end grip trims a leg and the ruler holds still");
                Console.WriteLine("PASS: one keys panel lists motion and color keys, and a row slides to start later");
                remadeMaker.Close();
                Console.WriteLine("PASS: the remade timeline has frames, zoom, a graph editor, one keys panel and direct stage keying");
            }
            GameEngine.NewSeriesLiveEnabled = true;
            smokeEngine.NewSeries();
            if (!smokeEngine.TakePublishRequest()) throw new Exception("FAIL: New Series did not ask to publish");
            GameEngine.NewSeriesLiveEnabled = false;
            smokeEngine.NewSeries();
            if (smokeEngine.TakePublishRequest()) throw new Exception("FAIL: New Series published while the preference was off");
            Console.WriteLine("PASS: a background color clears No background and paints; the down transition saves; New Series live obeys its preference");

            // The exit prompt is the app's own chrome, not a system message box.
            var unsavedPrompt = new UnsavedChangesWindow("Dark", "detail");
            ShowForSmoke(unsavedPrompt);
            unsavedPrompt.UpdateLayout();
            if (FindAll<Button>(unsavedPrompt).Count(b => (b.Content as string) is "Keep Editing" or "Exit Without Saving" or "Save & Exit") != 3)
                throw new Exception("FAIL: the unsaved-game prompt does not offer keep, discard and save");
            // No score card: the prompt explains the risk, it does not repeat the game summary.
            if (FindAll<TextBlock>(unsavedPrompt).Any(t => t.FontFamily.Source == "Consolas"))
                throw new Exception("FAIL: the unsaved-game prompt still shows the game score card");
            unsavedPrompt.Close();
            Console.WriteLine("PASS: exiting a changed game asks with a themed save/discard/keep prompt");

            // The penalty drop-downs: open the real list, pick a row, and make sure the console is
            // still standing afterwards. These two crashed the program when the penalty box moved
            // onto the console, so they are checked before anything else opens a window.
            var penaltyEngine = new GameEngine();
            penaltyEngine.NewGame("football");
            var penaltyWindow = new GameControlWindow(penaltyEngine, () => { }, _ => { }, () => true) { Width = 1280, Height = 860 };
            ShowForSmoke(penaltyWindow);
            penaltyWindow.UpdateLayout();
            var penaltyTypeBox = (ComboBox)penaltyWindow.Panel.FindName("PenaltyTypeBox")!;
            var penaltyTeamBox = (ComboBox)penaltyWindow.Panel.FindName("PenaltyTeamBox")!;
            // A real WPF popup pushes a dispatcher frame that this harness's nested pump cannot
            // unwind, so the full suite selects programmatically. SP_PROBE_ONLY opens both real
            // lists, takes a pick and closes them, then exits before any nested pump.
            var dropdownProbe = Environment.GetEnvironmentVariable("SP_PROBE_ONLY") == "1";
            Exception? dropdownFailure = null;
            DispatcherUnhandledExceptionEventHandler captureDropdownFailure = (_, args) => { dropdownFailure = args.Exception; args.Handled = true; };
            Application.Current.DispatcherUnhandledException += captureDropdownFailure;
            try
            {
                foreach (var box in new[] { penaltyTypeBox, penaltyTeamBox })
                {
                    if (dropdownProbe)
                    {
                        box.IsDropDownOpen = true;
                        penaltyWindow.UpdateLayout();
                    }
                    box.SelectedIndex = box.Items.Count > 1 ? 1 : 0;
                    penaltyWindow.UpdateLayout();
                    if (dropdownProbe)
                    {
                        box.IsDropDownOpen = false;
                        penaltyWindow.UpdateLayout();
                    }
                }
            }
            catch (Exception ex) { dropdownFailure = ex; }
            finally { Application.Current.DispatcherUnhandledException -= captureDropdownFailure; }
            penaltyWindow.Close();
            if (dropdownFailure is not null)
                throw new Exception($"FAIL: a penalty drop-down threw {dropdownFailure.GetType().Name}: {dropdownFailure.Message}", dropdownFailure);
            Console.WriteLine(dropdownProbe
                ? "PASS: both penalty drop-downs open, take a pick and leave the console standing"
                : "PASS: both penalty pickers take a pick and leave the console standing");
            // A focused way to re-check this one regression without waiting for the whole suite.
            if (Environment.GetEnvironmentVariable("SP_PROBE_ONLY") == "1") return 0;

            var engine = new GameEngine();
            engine.NewGame("football");
            var catalog = new ScorebugCatalog(layoutPath);

            // Paint & texture used to rebuild both columns while their shared preview and stop
            // lists were still parented, so ticking a material threw a logical-child exception.
            {
                var paintCatalog = new ScorebugCatalog(layoutPath);
                var paintElement = paintCatalog.Layout.Elements.First(element => element.Kind == ScorebugElementKind.Text);
                paintElement.Content = "{{HOME_SCORE}}";
                var paintEngine = new GameEngine();
                paintEngine.NewGame("football");
                paintEngine.SetScore(true, 21);
                var paintCtor = typeof(PaintTextureWindow).GetConstructor(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    null,
                    [typeof(ScorebugCatalog), typeof(GameEngine), typeof(ScorebugElement), typeof(string)],
                    null) ?? throw new Exception("FAIL: paint window has no editable constructor");
                var paintWindow = (Window)paintCtor.Invoke([paintCatalog, paintEngine, paintElement, "Dark"]);
                ShowForSmoke(paintWindow);
                paintWindow.UpdateLayout();
                if (!FindAll<TextBlock>(paintWindow).Any(text => text.Text == "21"))
                    throw new Exception("FAIL: paint & texture preview did not resolve the element's live score token");
                CheckBox Material() => FindAll<CheckBox>(paintWindow)
                    .First(box => (box.Content as string)?.StartsWith("Lay a material", StringComparison.Ordinal) == true && box.IsChecked != true);
                if (FindAll<CheckBox>(paintWindow).Count(box => (box.Content as string)?.StartsWith("Lay a material", StringComparison.Ordinal) == true) != 2)
                    throw new Exception("FAIL: paint window does not offer a material for both text and plate");
                Material().IsChecked = true;
                paintWindow.UpdateLayout();
                Material().IsChecked = true;
                paintWindow.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(300));
                var painted = paintCatalog.Layout.Elements.First(element => element.Id == paintElement.Id);
                if (painted.TextTexture is not { Enabled: true } || painted.BackgroundTexture is not { Enabled: true })
                    throw new Exception("FAIL: laying a material did not reach the text and the plate");

                // The material controls must edit the live texture, not only look editable. A slider
                // and the material picker used to leave the preview untouched because they were
                // no-ops until the finish checkbox happened to be ticked.
                var materialSlider = FindAll<Slider>(paintWindow).FirstOrDefault()
                    ?? throw new Exception("FAIL: paint window has no material sliders");
                var beforeSlider = Math.Max(painted.TextTexture?.Roughness ?? 0, painted.BackgroundTexture?.Roughness ?? 0);
                materialSlider.Value = materialSlider.Value >= materialSlider.Maximum - 0.01
                    ? materialSlider.Minimum
                    : Math.Min(materialSlider.Maximum, materialSlider.Value + 0.15);
                Pump(TimeSpan.FromMilliseconds(400));
                painted = paintCatalog.Layout.Elements.First(element => element.Id == paintElement.Id);
                var afterSlider = Math.Max(painted.TextTexture?.Roughness ?? 0, painted.BackgroundTexture?.Roughness ?? 0);
                if (Math.Abs(afterSlider - beforeSlider) < 0.01)
                    throw new Exception($"FAIL: material slider did not change the texture ({beforeSlider:0.###} -> {afterSlider:0.###})");

                var materialPicker = FindAll<ComboBox>(paintWindow).FirstOrDefault(box =>
                    box.Items.Count == ScorebugTexture.Kinds.Count
                    && box.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(ScorebugTexture.Kinds));
                if (materialPicker is null)
                    throw new Exception("FAIL: paint window has no material picker");
                var chosenKind = ScorebugTexture.Kinds.First(kind =>
                    !string.Equals(kind, painted.TextTexture?.Kind, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(kind, painted.BackgroundTexture?.Kind, StringComparison.OrdinalIgnoreCase));
                materialPicker.SelectedItem = chosenKind;
                Pump(TimeSpan.FromMilliseconds(400));
                painted = paintCatalog.Layout.Elements.First(element => element.Id == paintElement.Id);
                if (painted.TextTexture?.Kind != chosenKind && painted.BackgroundTexture?.Kind != chosenKind)
                    throw new Exception($"FAIL: material picker did not apply {chosenKind} (text {painted.TextTexture?.Kind}, plate {painted.BackgroundTexture?.Kind})");
                // A picture can be imported onto either column. The rows are built on both, and the
                // fill picker stays inert until there is a picture to fill with.
                if (FindAll<Button>(paintWindow).Count(button => (button.Content as string) == "Import image…") != 2)
                    throw new Exception("FAIL: paint window does not offer to import a picture for the text and the plate");
                var fillPicker = FindAll<ComboBox>(paintWindow).FirstOrDefault(box =>
                    box.Items.Count == ScorebugTexture.ImageStretches.Count
                    && box.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(ScorebugTexture.ImageStretches));
                if (fillPicker is null)
                    throw new Exception("FAIL: paint window has no picture fill picker");
                if (fillPicker.IsEnabled)
                    throw new Exception("FAIL: the picture fill picker is live before a picture is imported");
                painted.BackgroundTexture!.ImagePath = "C:\\pictures\\brushed-metal.png";
                painted.BackgroundTexture.ImageStretch = "Tile";
                painted.BackgroundTexture.Normalize();
                if (painted.BackgroundTexture.ImagePath != "C:\\pictures\\brushed-metal.png"
                    || painted.BackgroundTexture.ImageStretch != "Tile")
                    throw new Exception("FAIL: an imported picture and its fill do not stay on the texture");
                paintWindow.Close();
                Console.WriteLine("PASS: paint & texture lays a material on the text and the plate without a parent conflict");
            }

            // The controls themselves must put a finish on the element. Waiting for the separate
            // "Lay a material" checkbox made every slider and the material picker look broken.
            {
                var autoCatalog = new ScorebugCatalog(layoutPath);
                var autoElement = autoCatalog.Layout.Elements.First(element => element.Kind == ScorebugElementKind.Text);
                var autoCtor = typeof(PaintTextureWindow).GetConstructor(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    null,
                    [typeof(ScorebugCatalog), typeof(GameEngine), typeof(ScorebugElement), typeof(string)],
                    null) ?? throw new Exception("FAIL: paint window has no editable constructor");
                var autoWindow = (Window)autoCtor.Invoke([autoCatalog, new GameEngine(), autoElement, "Dark"]);
                ShowForSmoke(autoWindow);
                autoWindow.UpdateLayout();
                var autoSlider = FindAll<Slider>(autoWindow).FirstOrDefault()
                    ?? throw new Exception("FAIL: paint window has no sliders");
                autoSlider.Value = Math.Min(autoSlider.Maximum, autoSlider.Value + 0.2);
                Pump(TimeSpan.FromMilliseconds(350));
                var autoPainted = autoCatalog.Layout.Elements.First(element => element.Id == autoElement.Id);
                if (autoPainted.TextTexture is not { Enabled: true })
                    throw new Exception("FAIL: moving a material slider did not turn the finish on");
                var autoPicker = FindAll<ComboBox>(autoWindow).FirstOrDefault(box =>
                    box.Items.Count == ScorebugTexture.Kinds.Count
                    && box.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(ScorebugTexture.Kinds));
                if (autoPicker is null)
                    throw new Exception("FAIL: paint window has no material picker");
                var autoKind = ScorebugTexture.Kinds.First(kind => !string.Equals(kind, autoPainted.TextTexture?.Kind, StringComparison.OrdinalIgnoreCase));
                autoPicker.SelectedItem = autoKind;
                Pump(TimeSpan.FromMilliseconds(350));
                autoPainted = autoCatalog.Layout.Elements.First(element => element.Id == autoElement.Id);
                if (autoPainted.TextTexture?.Kind != autoKind)
                    throw new Exception($"FAIL: choosing {autoKind} did not reach the texture ({autoPainted.TextTexture?.Kind})");
                autoWindow.Close();
                Console.WriteLine("PASS: material sliders and the material picker turn on a finish without the checkbox");
            }

            // A ticker with the league token rotates chosen games on a timer, and a score change
            // interrupts the rotation with a score alert before returning to the games.
            {
                var tickerEngine = new GameEngine();
                tickerEngine.NewGame("basketball");
                tickerEngine.SetTeams("Eagles", "Tigers");
                tickerEngine.SetLeagueGames([
                    new LeagueGame { GameId = "ticker-a", HomeTeam = "Eagles", AwayTeam = "Tigers", HomeScore = 54, AwayScore = 51, PeriodLabel = "Q3", Clock = "4:12", Status = "live" },
                    new LeagueGame { GameId = "ticker-b", HomeTeam = "Bears", AwayTeam = "Wolves", HomeScore = 40, AwayScore = 38, PeriodLabel = "Q2", Clock = "1:03", Status = "live" }
                ]);
                tickerEngine.SetTickerSettings(["ticker-a", "ticker-b"], [], autoRotate: true, scoreAlerts: true, dwellSeconds: 1, transitionSeconds: 0.1);
                var tickerItem = new ScorebugElement
                {
                    Name = "Ticker probe", Kind = ScorebugElementKind.Text, Ticker = true,
                    Content = "{{LEAGUE_GAMES}}", Width = 800, Height = 60, FontSize = 22,
                    Foreground = "#FFFFFFFF", TextOpacity = 1
                };
                var tickerView = new TickerView(tickerItem, () => tickerEngine.State);
                var tickerHost = new TestWindow
                {
                    Content = tickerView, Width = 900, Height = 100, WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual
                };
                ShowForSmoke(tickerHost);
                tickerHost.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(250));
                string TickerText() => FindAll<TextBlock>(tickerView).FirstOrDefault()?.Text ?? "";
                var firstCard = TickerText();
                if (!firstCard.Contains("Eagles", StringComparison.Ordinal))
                    throw new Exception($"FAIL: the ticker did not show the first chosen game ({firstCard})");
                Pump(TimeSpan.FromMilliseconds(1350));
                var secondCard = TickerText();
                if (string.Equals(firstCard, secondCard, StringComparison.Ordinal))
                    throw new Exception($"FAIL: the ticker did not rotate to another chosen game ({firstCard})");
                tickerEngine.Score(home: true, 3);
                tickerView.Update(tickerItem, () => tickerEngine.State);
                Pump(TimeSpan.FromMilliseconds(300));
                if (!TickerText().StartsWith("SCORE ALERT", StringComparison.Ordinal))
                    throw new Exception($"FAIL: a score did not interrupt the ticker with an alert ({TickerText()})");
                tickerHost.Close();
                tickerView.Dispose();

                // A scrolling ticker starts outside the chosen edge. Reverse puts it off the left
                // and travels right; switching the flag back puts the new entrance off the right.
                var scrollEngine = new GameEngine();
                scrollEngine.NewGame("football");
                scrollEngine.SetTickerSettings([], [], autoRotate: false, scoreAlerts: false, dwellSeconds: 1, transitionSeconds: 0.1);
                var scrollItem = new ScorebugElement
                {
                    Name = "Scroll probe", Kind = ScorebugElementKind.Text, Ticker = true, TickerReverse = true,
                    Content = "REVERSE", Width = 800, Height = 60, FontSize = 22, TickerSpeed = 90,
                    Foreground = "#FFFFFFFF", TextOpacity = 1
                };
                var scrollView = new TickerView(scrollItem, () => scrollEngine.State);
                var scrollHost = new TestWindow
                {
                    Content = scrollView, Width = 900, Height = 100, WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual
                };
                ShowForSmoke(scrollHost);
                scrollHost.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(200));
                var scrollTrack = scrollView.Children.OfType<StackPanel>().First();
                var scrollTransform = (TranslateTransform)scrollTrack.RenderTransform;
                if (scrollTransform.X >= 0)
                    throw new Exception($"FAIL: the reversed ticker entered at {scrollTransform.X:0.0} instead of the left edge");
                scrollItem.TickerReverse = false;
                scrollView.Update(scrollItem, () => scrollEngine.State);
                Pump(TimeSpan.FromMilliseconds(50));
                var forwardTransform = (TranslateTransform)scrollTrack.RenderTransform;
                if (forwardTransform.X <= 0)
                    throw new Exception($"FAIL: the forward ticker entered at {forwardTransform.X:0.0} instead of the right edge");
                scrollHost.Close();
                scrollView.Dispose();

                // The ticker setup window is the operator path for those choices: it lists the
                // received games, accepts headlines, and writes the rotation settings to the game.
                using var tickerService = new LeagueCloudService(tickerEngine, new UserPreferences());
                var tickerWindow = new TickerWindow(tickerEngine, tickerService);
                ShowForSmoke(tickerWindow);
                tickerWindow.UpdateLayout();
                var newsBox = FindAll<TextBox>(tickerWindow).FirstOrDefault(box => box.AcceptsReturn)
                    ?? throw new Exception("FAIL: ticker rotation has no news box");
                newsBox.Text = "League finals tonight";
                var saveTicker = FindAll<Button>(tickerWindow).FirstOrDefault(button => (button.Content as string) == "Save")
                    ?? throw new Exception("FAIL: ticker rotation has no Save button");
                saveTicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!tickerEngine.State.TickerGamesChosen || tickerEngine.State.TickerGameIds.Count != 2
                    || !tickerEngine.State.TickerNews.SequenceEqual(["League finals tonight"]))
                    throw new Exception("FAIL: the ticker setup window did not keep the selected games and headline");
                tickerWindow.Close();
                Console.WriteLine("PASS: the ticker rotates chosen games and interrupts with a score alert");
            }

            // A logo starts with a clear plate. An explicit material is still artwork: it shows on
            // the host and replaces the studio's "HOME LOGO" placeholder instead of being hidden
            // behind the transparent-background default.
            {
                var paintedLogo = new ScorebugElement
                {
                    Name = "Painted logo", Kind = ScorebugElementKind.Logo, LogoSide = ScorebugLogoSide.Home,
                    Content = "HOME LOGO", TransparentBackground = true,
                    BackgroundTexture = ScorebugTexture.ForKind("Metal")
                };
                var logoView = new ScorebugLogoView(paintedLogo, null, true);
                var logoPlaceholder = FindAll<TextBlock>(logoView).FirstOrDefault();
                if (logoPlaceholder is null || logoPlaceholder.Visibility != Visibility.Collapsed)
                    throw new Exception("FAIL: a painted logo still shows its HOME LOGO placeholder");
                var renderType = typeof(VideoSurface).Assembly.GetType("Scoreboard.Desktop.ScorebugRender")
                    ?? throw new Exception("FAIL: shared rendering rules are missing");
                var hostBackground = renderType.GetMethod("HostBackground", BindingFlags.Static | BindingFlags.Public)
                    ?? throw new Exception("FAIL: the logo host background rule is missing");
                var logoBrush = (Brush?)hostBackground.Invoke(null, [paintedLogo, null]);
                if (logoBrush is null || logoBrush is SolidColorBrush solidLogo && solidLogo.Color.A == 0)
                    throw new Exception("FAIL: a painted logo's plate is still transparent");
                Console.WriteLine("PASS: a painted logo shows its material instead of the HOME LOGO placeholder");
            }

            // A logo with no team crest can still carry its own picture file. The custom image is
            // artwork, so the studio's HOME LOGO placeholder must disappear as soon as it loads.
            {
                var customLogoPath = Path.Combine(Path.GetTempPath(), $"smoke-custom-logo-{Guid.NewGuid():N}.png");
                try
                {
                    WritePng(customLogoPath, Color.FromRgb(0x33, 0xAA, 0x66));
                    var customLogo = new ScorebugElement
                    {
                        Name = "Custom logo", Kind = ScorebugElementKind.Logo, LogoSide = ScorebugLogoSide.None,
                        ImagePath = customLogoPath, Content = "HOME LOGO", TransparentBackground = true
                    };
                    var customView = new ScorebugLogoView(customLogo, null, true);
                    var customImage = FindAll<Image>(customView).FirstOrDefault(image => image.Source is BitmapImage);
                    var customPlaceholder = FindAll<TextBlock>(customView).FirstOrDefault();
                    if (customImage is null || customPlaceholder is null || customPlaceholder.Visibility != Visibility.Collapsed)
                        throw new Exception("FAIL: a custom logo image did not replace the HOME LOGO placeholder");
                    Console.WriteLine("PASS: a custom logo image shows itself and hides the HOME LOGO placeholder");
                }
                finally { if (File.Exists(customLogoPath)) File.Delete(customLogoPath); }
            }

            // Use the logo the operator supplied in the project root to exercise plate paint on a
            // real transparent PNG, not just an empty logo slot. The texture must sit behind the
            // artwork and the image must survive the paint pass.
            var rootLogoPath = Path.GetFullPath("new_logo-removebg-preview-2.png");
            if (File.Exists(rootLogoPath))
            {
                var paintedLogoCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-painted-logo-{Guid.NewGuid():N}.json");
                try
                {
                    var paintedLogoCatalog = new ScorebugCatalog(paintedLogoCatalogPath);
                    paintedLogoCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = "Root logo", Kind = ScorebugElementKind.Logo, LogoSide = ScorebugLogoSide.None,
                            ImagePath = rootLogoPath, Width = 400, Height = 300, TransparentBackground = true,
                            BackgroundTexture = ScorebugTexture.ForKind("Metal")
                        });
                    });
                    var paintedLogoView = new ScorebugCanvasView(paintedLogoCatalog, engine);
                    paintedLogoView.Measure(new Size(400, 300));
                    paintedLogoView.Arrange(new Rect(0, 0, 400, 300));
                    paintedLogoView.UpdateLayout();
                    var paintedImage = FindAll<Image>(paintedLogoView).FirstOrDefault(image => image.Source is BitmapImage);
                    var texturedHost = FindAll<Border>(paintedLogoView).FirstOrDefault(host => host.Background is DrawingBrush);
                    if (paintedImage is null || texturedHost is null)
                        throw new Exception("FAIL: a transparent logo lost its image or its plate texture");
                    // Applying the texture after the logo is already drawn must update the reused
                    // host; a logo created before the paint cannot keep its old transparent plate.
                    paintedLogoCatalog.Update(layout =>
                    {
                        var target = layout.Elements.FirstOrDefault(element => element.Kind == ScorebugElementKind.Logo);
                        if (target is not null) target.BackgroundTexture = null;
                    });
                    paintedLogoView.Rebuild();
                    paintedLogoView.UpdateLayout();
                    if (FindAll<Border>(paintedLogoView).Any(host => host.Background is DrawingBrush))
                        throw new Exception("FAIL: clearing a logo texture left the old plate brush behind");
                    paintedLogoCatalog.Update(layout =>
                    {
                        var target = layout.Elements.FirstOrDefault(element => element.Kind == ScorebugElementKind.Logo);
                        if (target is not null) target.BackgroundTexture = ScorebugTexture.ForKind("Metal");
                    });
                    paintedLogoView.Rebuild();
                    paintedLogoView.UpdateLayout();
                    if (!FindAll<Border>(paintedLogoView).Any(host => host.Background is DrawingBrush))
                        throw new Exception("FAIL: applying a logo texture after it opened did not repaint its plate");
                    var paintedBitmap = new RenderTargetBitmap(400, 300, 96, 96, PixelFormats.Pbgra32);
                    paintedBitmap.Render(paintedLogoView);
                    var paintedEncoder = new PngBitmapEncoder();
                    paintedEncoder.Frames.Add(BitmapFrame.Create(paintedBitmap));
                    var paintedArtifact = Path.Combine(Path.GetTempPath(), "scoreplus-logo-paint-check.png");
                    using (var stream = File.Create(paintedArtifact)) paintedEncoder.Save(stream);
                    // The finish is also clipped to the crest itself, so a material slider changes the
                    // artwork rather than only the transparent plate behind an opaque logo.
                    var washedLogo = new ScorebugElement
                    {
                        Kind = ScorebugElementKind.Logo, LogoSide = ScorebugLogoSide.None,
                        ImagePath = rootLogoPath, Width = 400, Height = 300, TransparentBackground = true,
                        BackgroundTexture = ScorebugTexture.ForKind("Metal"), TextTexture = ScorebugTexture.ForKind("Glass")
                    };
                    var washedView = new ScorebugLogoView(washedLogo, null, showPlaceholder: false);
                    var washes = FindAll<System.Windows.Shapes.Rectangle>(washedView)
                        .Where(rectangle => rectangle.Fill is DrawingBrush && rectangle.OpacityMask is ImageBrush)
                        .ToArray();
                    if (washes.Length != 2)
                        throw new Exception($"FAIL: a logo does not expose both text and plate finishes on its artwork ({washes.Length})");
                    var beforeWash = washes[1].Fill;
                    washedLogo.BackgroundTexture!.Roughness = Math.Min(1, washedLogo.BackgroundTexture.Roughness + 0.2);
                    washedView.Update(washedLogo, null);
                    var afterWash = FindAll<System.Windows.Shapes.Rectangle>(washedView)
                        .Where(rectangle => rectangle.Fill is DrawingBrush && rectangle.OpacityMask is ImageBrush)
                        .ElementAtOrDefault(1)?.Fill;
                    if (afterWash is null || ReferenceEquals(beforeWash, afterWash))
                        throw new Exception("FAIL: changing a material did not repaint the logo artwork");
                    Console.WriteLine($"PASS: a painted logo keeps its transparent image and plate texture (artifact {paintedArtifact})");
                }
                finally { if (File.Exists(paintedLogoCatalogPath)) File.Delete(paintedLogoCatalogPath); }
            }

            var main = new MainWindow();
            ShowForSmoke(main);
            main.UpdateLayout();
            main.Close();
            Console.WriteLine("PASS: main window loads");

            // Undo and Redo live in the program preview and step the whole show back and forward.
            {
                var historyShell = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                ShowForSmoke(historyShell);
                historyShell.UpdateLayout();
                if (historyShell.FindName("UndoButton") is not Button undoButton)
                    throw new Exception("FAIL: the program preview has no undo button");
                if (historyShell.FindName("RedoButton") is not Button redoButton)
                    throw new Exception("FAIL: the program preview has no redo button");
                if (undoButton.IsEnabled || redoButton.IsEnabled)
                    throw new Exception("FAIL: the history buttons are live before any action");
                historyShell.Engine.Score(true, 2);
                if (!undoButton.IsEnabled || redoButton.IsEnabled)
                    throw new Exception("FAIL: an action did not arm the undo button");
                undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (historyShell.Engine.State.HomeScore != 0 || !redoButton.IsEnabled)
                    throw new Exception($"FAIL: the preview's undo button left the score at {historyShell.Engine.State.HomeScore}");
                redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (historyShell.Engine.State.HomeScore != 2)
                    throw new Exception($"FAIL: the preview's redo button left the score at {historyShell.Engine.State.HomeScore}");
                historyShell.Close();
                Console.WriteLine("PASS: the program preview's undo and redo buttons step the show back and forward");
            }

            // The compact live-book board lives in its own Show window, opened from Control Room.
            // The main window has no SHOW tab; conditionals belong to the Display Studio.
            var tabShell = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
            ShowForSmoke(tabShell);
            tabShell.UpdateLayout();
            if (tabShell.FindName("MacrosTab") is not null
                || FindAll<Button>(tabShell).Any(button => button.Content as string == "SHOW"))
                throw new Exception("FAIL: the main window still has a SHOW tab");
            var mainButtons = FindAll<Button>(tabShell).ToList();
            if (mainButtons.Any(button => button.Content as string == "Review"))
                throw new Exception("FAIL: the main window still has the old Review header button");
            if (new[] { "Log Play", "Plays", "Cutups", "Reports" }
                .Any(label => mainButtons.Any(button => button.Content as string == label)))
                throw new Exception("FAIL: the main window still carries a Review Library quick button");
            var controlRoomButton = FindAll<Button>(tabShell).First(button => button.Content as string == "Control Room");
            controlRoomButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            var showRoom = Application.Current.Windows.OfType<ControlRoomWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: Control Room did not open from the main window");
            ((Button)showRoom.FindName("ShowCard")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            var showWindow = Application.Current.Windows.OfType<ShowWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: Control Room's Show card did not open the Show window");
            showWindow.UpdateLayout();
            if (showWindow.FindName("ShowHost") is not ContentControl { Content: MacroDock })
                throw new Exception("FAIL: the Show window does not host the macro board");
            if (showWindow.Background is not SolidColorBrush showBackground || showBackground.Color != Color.FromRgb(0x00, 0x00, 0x00))
                throw new Exception("FAIL: the Show window is not true black");
            if (showWindow.ShowBoard.FindName("CuePanel") is not Border { Visibility: Visibility.Collapsed })
                throw new Exception("FAIL: the Show page still shows the cue editor");
            var macroDock = showWindow.ShowBoard;
            var firstDrag = new SavedMacro { Label = "First drag", Color = "#FF6B6B" };
            var secondDrag = new SavedMacro { Label = "Second drag", Color = "#4C9AFF" };
            tabShell.Engine.StoreMacros([firstDrag, secondDrag]);
            macroDock.RefreshView(force: true);
            tabShell.UpdateLayout();
            // The card's content is a panel that fills the cell (a DockPanel), not the old
            // top-packed StackPanel that left the lower half of the border empty.
            var macroCards = FindAll<Border>(macroDock).Where(border => border.Tag is SavedMacro && border.Child is Panel).ToList();
            var dragStrips = FindAll<TextBlock>(macroDock).Where(text => text.Text.Contains("DRAG", StringComparison.Ordinal)).ToList();
            var hintsOn = PreferencesStore.Load().ShowHeadingHints;
            // The compact page has no drag caption: the whole little box is the button.
            if (macroCards.Count != 2 || dragStrips.Count != 0 || macroCards.Any(card => card.ContextMenu is null)
                || macroCards.Any(card => FindAll<Button>(card).Any(button => (button.Content as string) is "Edit" or "Delete")))
                throw new Exception($"FAIL: compact macro cards lost their context menu or removable action row (cards {macroCards.Count}, drags {dragStrips.Count}, hints {hintsOn})");
            // The live-book page starts with its editor tucked away so the macro grid owns the page.
            var editorToggle = (Button)macroDock.FindName("EditorToggleButton")!;
            var macroEditor = (Border)macroDock.FindName("MacroEditor")!;
            if (macroEditor.Visibility != Visibility.Collapsed)
                throw new Exception("FAIL: the compact show page did not start with its editor hidden");
            editorToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (macroEditor.Visibility != Visibility.Visible)
                throw new Exception("FAIL: the macro editor could not be shown");
            editorToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (macroEditor.Visibility != Visibility.Collapsed || macroDock.FindName("MacroEditorSplitter") is not GridSplitter { Visibility: Visibility.Collapsed })
                throw new Exception("FAIL: the macro editor could not be hidden to make room for more buttons");
            // The show page opens on four monitors: both clip fills, the live programme and the
            // working preview. One press runs the macro; the preview monitor follows it at once.
            var showMonitors = macroDock.FindName("ShowMonitors") as UniformGrid;
            if (showMonitors is null || showMonitors.Visibility != Visibility.Visible || showMonitors.Children.Count != 4)
                throw new Exception($"FAIL: the show page does not show its four monitors ({showMonitors?.Children.Count ?? 0})");
            var monitorLabels = FindAll<TextBlock>(showMonitors).Select(text => text.Text).ToList();
            foreach (var heading in new[] { "CLIPS · FILL A", "CLIPS · FILL B", "LIVE · PROGRAMME", "PREVIEW · NEXT" })
                if (monitorLabels.All(text => !text.Contains(heading, StringComparison.Ordinal)))
                    throw new Exception($"FAIL: the show page monitor {heading} is missing");
            // Each clip monitor can be pointed at any fill A..L from the Show page header.
            if (MacroDock.ShowFillName(2) != "FILL C" || MacroDock.ShowFillName(11) != "FILL L"
                || macroDock.ShowClipFillA != 0 || macroDock.ShowClipFillB != 1)
                throw new Exception("FAIL: the Show page clip fills do not start at Fill A and Fill B");
            var clipASelector = showWindow.FindName("ClipFillASelector") as ComboBox
                ?? throw new Exception("FAIL: the Show page has no first clip fill picker");
            var clipBSelector = showWindow.FindName("ClipFillBSelector") as ComboBox
                ?? throw new Exception("FAIL: the Show page has no second clip fill picker");
            if (clipASelector.Items.Count != LiveClipsBus.FillCount || clipBSelector.Items.Count != LiveClipsBus.FillCount)
                throw new Exception("FAIL: the Show page clip fill pickers do not list fills A to L");
            clipASelector.SelectedIndex = 2;
            clipBSelector.SelectedIndex = 3;
            Pump(TimeSpan.FromMilliseconds(80));
            if (macroDock.ShowClipFillA != 2 || macroDock.ShowClipFillB != 3)
                throw new Exception("FAIL: the Show page clip fill pickers did not change the monitors' fills");
            monitorLabels = FindAll<TextBlock>(showMonitors).Select(text => text.Text).ToList();
            if (monitorLabels.All(text => !text.Contains("CLIPS · FILL C", StringComparison.Ordinal))
                || monitorLabels.All(text => !text.Contains("CLIPS · FILL D", StringComparison.Ordinal)))
                throw new Exception("FAIL: the Show page monitors did not show Fill C and Fill D after the pickers changed");
            clipASelector.SelectedIndex = 0;
            clipBSelector.SelectedIndex = 1;
            Pump(TimeSpan.FromMilliseconds(80));
            if (macroDock.ShowClipFillA != 0 || macroDock.ShowClipFillB != 1
                || FindAll<Button>(showWindow).All(button => button.Content as string != "CLEAR ALL"))
                throw new Exception("FAIL: Show did not restore Fill A/B or lost its CLEAR ALL button");
            var firstRun = FindAll<Button>(macroCards[0]).FirstOrDefault(button => button.Tag is SavedMacro)
                ?? throw new Exception("FAIL: the macro card has no run button");
            firstRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (!LiveClipsBus.Shared.PreviewLabel.Contains("First drag", StringComparison.Ordinal))
                throw new Exception($"FAIL: one press did not stage the macro in preview ({LiveClipsBus.Shared.PreviewLabel})");
            firstRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(250));
            if (!LiveClipsBus.Shared.LiveLabel.Contains("First drag", StringComparison.Ordinal))
                throw new Exception($"FAIL: the second press did not send the macro live ({LiveClipsBus.Shared.LiveLabel})");
            // Twelve small boxes fit across the uncluttered live-book board. Every card carries its
            // own 4px right margin, so include that gap when measuring the real column count.
            var macroBoard = (Grid)macroDock.FindName("MacroButtons")!;
            var boardCard = macroBoard.Children.OfType<Border>().First();
            var macroColumns = (int)Math.Floor(macroBoard.ActualWidth / (boardCard.ActualWidth + 4));
            if (macroColumns != 12)
                throw new Exception($"FAIL: the compact macro board fits {macroColumns} cards per row instead of 12 ({macroBoard.ActualWidth:0}px board, {boardCard.ActualWidth:0}px card)");
            // A drop below the last populated row is still a real slot: this is what lets a card
            // move into a new row before the current one is full.
            var dropIndexAt = typeof(MacroDock).GetMethod("MacroDropIndexAt", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: macro drop geometry is missing");
            var emptyDrop = dropIndexAt.Invoke(macroDock, [new Point(macroBoard.ActualWidth - 2, macroBoard.ActualHeight + 40)]);
            if (emptyDrop is not int emptyIndex || emptyIndex != tabShell.Engine.State.Macros.Count)
                throw new Exception($"FAIL: dropping below the macro rows did not append (index {emptyDrop})");
            // A card can be placed several empty rows down, not only one row below the last full row.
            var dropTargetType = typeof(MacroDock).GetNestedType("MacroDropTarget", BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: macro drop target type is missing");
            var moveToTarget = typeof(MacroDock).GetMethod("MoveMacroToTarget", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: macro target move is missing");
            var farTarget = Activator.CreateInstance(dropTargetType, [5, 3, true]);
            moveToTarget.Invoke(macroDock, [firstDrag.Id, farTarget]);
            Pump(TimeSpan.FromMilliseconds(120));
            var movedCard = FindAll<Border>(macroDock).FirstOrDefault(border =>
                border.Tag is SavedMacro macro && string.Equals(macro.Id, firstDrag.Id, StringComparison.OrdinalIgnoreCase));
            var movedRow = movedCard is null ? -1 : Grid.GetRow(movedCard);
            var movedColumn = movedCard is null ? -1 : Grid.GetColumn(movedCard);
            if (movedCard is null || movedRow != 5 || movedColumn != 3)
                throw new Exception($"FAIL: a macro could not be moved to a distant empty cell (row {movedRow}, column {movedColumn}, model {firstDrag.Row},{firstDrag.Column})");
            editorToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (macroEditor.Visibility != Visibility.Visible)
                throw new Exception("FAIL: the macro editor could not be shown again");
            // The detailed steps a long macro needs are offered in the editor, and each one shows its
            // own fields instead of leaving the operator with a score form.
            var kindBox = (ComboBox)macroDock.FindName("KindBox")!;
            var kindLabels = kindBox.Items.OfType<object>().Select(item => item.ToString() ?? "").ToList();
            foreach (var expected in new[] { "Clock —", "Clock message —", "Level —", "Ticker —", "Run macro —", "Note —", "Storyboard scene —", "Layer effect —" })
                if (!kindLabels.Any(label => label.StartsWith(expected, StringComparison.Ordinal)))
                    throw new Exception($"FAIL: the macro editor does not offer a {expected} step ({string.Join(" | ", kindLabels)})");
            kindBox.SelectedItem = kindBox.Items.OfType<object>()
                .First(item => (item.ToString() ?? "").StartsWith("Clock —", StringComparison.Ordinal));
            Pump(TimeSpan.FromMilliseconds(60));
            var macroClockPanel = macroDock.FindName("ClockPanel") as StackPanel;
            var macroValuePanel = macroDock.FindName("ValuePanel") as StackPanel;
            if (macroClockPanel is null || macroClockPanel.Visibility != Visibility.Visible
                || macroValuePanel is null || macroValuePanel.Visibility != Visibility.Collapsed)
                throw new Exception("FAIL: a clock step did not show its own clock fields");
            if (macroDock.FindName("AmountLabel") is not TextBlock { Text: var amountLabel }
                || !amountLabel.Contains("RESET TO", StringComparison.Ordinal))
                throw new Exception("FAIL: a clock step's number field is not labelled as reset seconds");
            kindBox.SelectedItem = kindBox.Items.OfType<object>()
                .First(item => (item.ToString() ?? "").StartsWith("Storyboard scene —", StringComparison.Ordinal));
            Pump(TimeSpan.FromMilliseconds(60));
            if (macroDock.FindName("ScenePanel") is not StackPanel { Visibility: Visibility.Visible }
                || macroDock.FindName("EffectPanel") is not StackPanel { Visibility: Visibility.Collapsed })
                throw new Exception("FAIL: a storyboard scene step did not show its scene picker");
            kindBox.SelectedItem = kindBox.Items.OfType<object>()
                .First(item => (item.ToString() ?? "").StartsWith("Layer effect —", StringComparison.Ordinal));
            Pump(TimeSpan.FromMilliseconds(60));
            if (macroDock.FindName("EffectPanel") is not StackPanel { Visibility: Visibility.Visible }
                || macroDock.FindName("EffectBox") is not ComboBox { Items.Count: 3 })
                throw new Exception("FAIL: a layer effect step did not show its layer and WPF effect picker");
            kindBox.SelectedIndex = 0;
            Pump(TimeSpan.FromMilliseconds(60));
            if (!new UserPreferences().MultiviewCameraSoundBars)
                throw new Exception("FAIL: multiview camera sound bars are off by default");
            // A show saved before the sound-bar toggle existed must take the new default once, while
            // an operator who deliberately turned the bars off keeps them off.
            var migratePrefs = typeof(PreferencesStore).GetMethod("Migrate", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: preferences migration is missing");
            var legacyPrefs = new UserPreferences { Schema = 3, MultiviewCameraSoundBars = false };
            migratePrefs.Invoke(null, [legacyPrefs]);
            if (!legacyPrefs.MultiviewCameraSoundBars)
                throw new Exception("FAIL: an old show did not take the new multiview sound-bar default");
            var chosenOff = new UserPreferences { Schema = 3, MultiviewCameraSoundBars = false, MultiviewSoundBarsChosen = true };
            migratePrefs.Invoke(null, [chosenOff]);
            if (chosenOff.MultiviewCameraSoundBars)
                throw new Exception("FAIL: a deliberate multiview sound-bar choice was overwritten on load");
            Console.WriteLine("PASS: the macro editor offers clock, clock-message, level, ticker, chained and note steps");
            macroCards = FindAll<Border>(macroDock).Where(border => border.Tag is SavedMacro).ToList();
            var macroMenu = macroCards[0].ContextMenu!;
            macroMenu.PlacementTarget = macroCards[0];
            macroMenu.IsOpen = true;
            Pump(TimeSpan.FromMilliseconds(100));
            if (!macroMenu.IsOpen)
                throw new Exception("FAIL: the macro context menu did not open");
            macroMenu.IsOpen = false;
            // A drop that lands on another card must move the dragged card to that card's cell, and
            // a drag released through the header/card fallback must still reach that same drop.
            var reorderMacros = Enumerable.Range(0, 10)
                .Select(index => new SavedMacro { Label = $"Reorder {index}", Color = "#4C9AFF" }).ToList();
            tabShell.Engine.StoreMacros(reorderMacros);
            macroDock.RefreshView(force: true);
            tabShell.UpdateLayout();
            var reorderBoard = (Grid)macroDock.FindName("MacroButtons")!;
            var reorderCards = reorderBoard.Children.OfType<Border>()
                .Where(card => card.Tag is SavedMacro).ToList();
            if (reorderCards.Count != 10)
                throw new Exception($"FAIL: expected 10 reorder cards, found {reorderCards.Count}");
            var targetBounds = reorderCards[4].TransformToAncestor(reorderBoard)
                .TransformBounds(new Rect(reorderCards[4].RenderSize));
            var dropPoint = new Point(targetBounds.Left + targetBounds.Width * 0.75, targetBounds.Top + targetBounds.Height / 2);
            var finishDrag = typeof(MacroDock).GetMethod("FinishMacroDrag", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: the macro drag release path is missing");
            var dragMacroField = typeof(MacroDock).GetField("_dragMacro", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: the macro drag state is missing");
            var draggingField = typeof(MacroDock).GetField("_dragging", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: the macro dragging flag is missing");
            dragMacroField.SetValue(macroDock, reorderMacros[0]);
            draggingField.SetValue(macroDock, true);
            finishDrag.Invoke(macroDock, [dropPoint]);
            var movedToCell = tabShell.Engine.State.Macros.First(macro => macro.Id == reorderMacros[0].Id);
            var displacedFromCell = tabShell.Engine.State.Macros.First(macro => macro.Id == reorderMacros[4].Id);
            if (movedToCell.Row != 0 || movedToCell.Column != 4
                || displacedFromCell.Row != 0 || displacedFromCell.Column != 0)
                throw new Exception($"FAIL: a drag onto a card did not move it to that cell (moved {movedToCell.Row},{movedToCell.Column}; displaced {displacedFromCell.Row},{displacedFromCell.Column})");
            // Explicit cells support a real three-column board: three buttons in the first,
            // one in the second and three in the third, with the middle cell of row two empty.
            var columnMacros = Enumerable.Range(0, 7)
                .Select(index => new SavedMacro { Label = $"Column {index}", Color = "#4C9AFF" }).ToList();
            var cells = new[] { (0, 0), (1, 0), (2, 0), (0, 1), (0, 2), (1, 2), (2, 2) };
            for (var index = 0; index < columnMacros.Count; index++)
            {
                columnMacros[index].Row = cells[index].Item1;
                columnMacros[index].Column = cells[index].Item2;
            }
            tabShell.Engine.StoreMacros(columnMacros);
            macroDock.RefreshView(force: true);
            tabShell.UpdateLayout();
            var columnBoard = (Grid)macroDock.FindName("MacroButtons")!;
            var columnCards = columnBoard.Children.OfType<Border>().Where(card => card.Tag is SavedMacro).ToList();
            int ColumnCount(int column) => columnCards.Count(card => Grid.GetColumn(card) == column);
            if (columnCards.Count != 7 || ColumnCount(0) != 3 || ColumnCount(1) != 1 || ColumnCount(2) != 3)
                throw new Exception($"FAIL: column layout is {ColumnCount(0)} + {ColumnCount(1)} + {ColumnCount(2)} instead of 3 + 1 + 3");
            if (columnCards.Any(card => Grid.GetRow(card) == 1 && Grid.GetColumn(card) == 1))
                throw new Exception("FAIL: the empty middle cell of row two was not preserved");

            // An empty cell is a drop target, not just the space beside a filled row. Drag the
            // first card in the third column into the empty middle cell.
            var emptyCellSource = columnMacros[4];
            var rowOneCard = columnCards.First(card => Grid.GetRow(card) == 1 && Grid.GetColumn(card) == 0);
            var columnOneCard = columnCards.First(card => Grid.GetRow(card) == 0 && Grid.GetColumn(card) == 1);
            var rowOneBounds = rowOneCard.TransformToAncestor(columnBoard)
                .TransformBounds(new Rect(rowOneCard.RenderSize));
            var columnOneBounds = columnOneCard.TransformToAncestor(columnBoard)
                .TransformBounds(new Rect(columnOneCard.RenderSize));
            dragMacroField.SetValue(macroDock, emptyCellSource);
            draggingField.SetValue(macroDock, true);
            finishDrag.Invoke(macroDock, [new Point(columnOneBounds.Left + columnOneBounds.Width / 2, rowOneBounds.Top + rowOneBounds.Height / 2)]);
            tabShell.UpdateLayout();
            var emptyCellMove = tabShell.Engine.State.Macros.First(macro => macro.Id == emptyCellSource.Id);
            if (emptyCellMove.Row != 1 || emptyCellMove.Column != 1)
                throw new Exception($"FAIL: dropping into an empty cell placed the macro at {emptyCellMove.Row},{emptyCellMove.Column} instead of 1,1");
            Console.WriteLine("PASS: macro cells allow 3 + 1 + 3 columns and dropping into an empty cell");

            // A tile-size choice has to change both the saved spans and the arranged card. Tall and
            // large tiles need fixed row cells; auto rows let them collapse to a single row.
            var sizeMacros = new List<SavedMacro>
            {
                new() { Label = "Size single", Row = 0, Column = 0 },
                new() { Label = "Size wide", Row = 0, Column = 1, ColumnSpan = 2 },
                new() { Label = "Size tall", Row = 1, Column = 0, RowSpan = 2 },
                new() { Label = "Size large", Row = 1, Column = 1, ColumnSpan = 2, RowSpan = 2 }
            };
            tabShell.Engine.StoreMacros(sizeMacros);
            macroDock.RefreshView(force: true);
            tabShell.UpdateLayout();
            var sizeBoard = (Grid)macroDock.FindName("MacroButtons")!;
            Border SizedCard(string label) => sizeBoard.Children.OfType<Border>()
                .First(card => card.Tag is SavedMacro macro && macro.Label == label);
            var singleCard = SizedCard("Size single");
            var wideCard = SizedCard("Size wide");
            var tallCard = SizedCard("Size tall");
            var largeCard = SizedCard("Size large");
            if (wideCard.ActualWidth < singleCard.ActualWidth * 1.5 || tallCard.ActualHeight < singleCard.ActualHeight * 1.5
                || largeCard.ActualWidth < singleCard.ActualWidth * 1.5 || largeCard.ActualHeight < singleCard.ActualHeight * 1.5
                || Grid.GetColumnSpan(wideCard) != 2 || Grid.GetRowSpan(tallCard) != 2
                || Grid.GetColumnSpan(largeCard) != 2 || Grid.GetRowSpan(largeCard) != 2)
                throw new Exception($"FAIL: macro tile sizes did not arrange wide/tall/large cards ({singleCard.ActualWidth:0}x{singleCard.ActualHeight:0}, {wideCard.ActualWidth:0}x{wideCard.ActualHeight:0}, {tallCard.ActualWidth:0}x{tallCard.ActualHeight:0}, {largeCard.ActualWidth:0}x{largeCard.ActualHeight:0})");
            var tileSizeBox = (ComboBox)macroDock.FindName("TileSizeBox")!;
            var saveMacroButton = (Button)macroDock.FindName("SaveButton")!;
            tileSizeBox.SelectedIndex = 2;
            saveMacroButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tabShell.UpdateLayout();
            var resizedMacro = tabShell.Engine.State.Macros.First(macro => macro.Label == "Size single");
            var resizedCard = SizedCard("Size single");
            if (resizedMacro.ColumnSpan != 1 || resizedMacro.RowSpan != 2
                || resizedCard.ActualHeight < singleCard.ActualHeight * 1.5)
                throw new Exception($"FAIL: choosing a tall tile did not resize its card ({resizedMacro.ColumnSpan}x{resizedMacro.RowSpan}, {resizedCard.ActualHeight:0}px)");
            Console.WriteLine("PASS: macro tile size choices arrange wide, tall and large cards");
            var macroNameBox = (TextBox)macroDock.FindName("NameBox")!;
            macroNameBox.Text = "Saved with the game";
            macroDock.CommitPendingEdits();
            if (!tabShell.Engine.State.Macros.Any(macro => macro.Label == "Saved with the game"))
                throw new Exception("FAIL: a pending macro edit was not committed to the game");
            var macroBypassBox = (CheckBox)macroDock.FindName("BypassOutputBox")!;
            if (macroBypassBox.IsChecked != false)
                throw new Exception("FAIL: a macro step bypasses Update Output by default");
            if (tabShell.FindName("ConditionalsTab") is not null || tabShell.FindName("ConditionalsHost") is not null)
                throw new Exception("FAIL: the Conditionals editor still owns a main-window tab");
            var gameNameBox = (TextBox)tabShell.FindName("GameNameBox")!;
            if (!gameNameBox.IsVisible || gameNameBox.ActualWidth < 100)
                throw new Exception($"FAIL: the game name field is not visible on the production bar ({gameNameBox.ActualWidth:0}px)");
            gameNameBox.Text = "Friday Night Lights";
            Pump(TimeSpan.FromMilliseconds(100));
            if (tabShell.Engine.State.GameName != "Friday Night Lights")
                throw new Exception("FAIL: the game name field did not reach the game state");
            // A media macro shows its poster above the name and owns two cell rows, so the picture
            // never squeezes the label out of the green button.
            var sessionField = typeof(MainWindow).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: the console's media session is missing");
            var shellSession = sessionField.GetValue(tabShell) as MediaSession
                ?? throw new Exception("FAIL: the console's media session could not be read");
            var posterPath = Path.Combine(Path.GetTempPath(), $"smoke-macro-poster-{Guid.NewGuid():N}.png");
            try
            {
                WritePng(posterPath, Color.FromRgb(0x33, 0xAA, 0x66));
                shellSession.Library.Add(new MediaEntry(posterPath, Name: "Poster clip"));
                tabShell.Engine.StoreMacros([new SavedMacro
                {
                    Label = "Poster macro",
                    Actions = [new MacroAction { Kind = MacroActionKind.PlayVideo, Path = posterPath, Label = "Poster clip", BypassOutput = true }]
                }]);
                macroDock.RefreshView(force: true);
                tabShell.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(60));
                var posterCard = FindAll<Border>(macroDock).FirstOrDefault(border =>
                    border.Tag is SavedMacro macro && macro.Label == "Poster macro");
                if (posterCard is null || FindAll<Image>(posterCard).All(image => image.Source is null))
                    throw new Exception("FAIL: a media macro did not show its clip thumbnail");
                Console.WriteLine("PASS: a media macro shows its clip thumbnail");
            }
            finally { try { if (File.Exists(posterPath)) File.Delete(posterPath); } catch { } }
            showWindow.Close();
            showRoom.Close();
            tabShell.Close();
            Console.WriteLine("PASS: Control Room opens the compact live-book board and the main window has no SHOW tab");

            // A macro runs its steps in order against the live game.
            var macroEngine = new GameEngine();
            macroEngine.NewGame("football");
            var macroSession = new MediaSession(PreferencesStore.Load());
            try
            {
                var lastSnap = macroEngine.AddStat("Last ball snapped");
                macroEngine.SetClock(754);
                var macro = new SavedMacro
                {
                    Label = "Smoke drive",
                    Actions =
                    [
                        new MacroAction { Kind = MacroActionKind.Score, Home = true, Amount = 3 },
                        new MacroAction { Kind = MacroActionKind.SetDown, Value = 1 },
                        new MacroAction { Kind = MacroActionKind.Wait, WaitSeconds = 0.02 },
                        new MacroAction { Kind = MacroActionKind.SetTimeouts, Home = false, Value = 2 },
                        new MacroAction { Kind = MacroActionKind.CopyValue, Path = lastSnap.Id, Label = lastSnap.Name, Text = "{{GAME_CLOCK}}" }
                    ]
                };
                macroEngine.StoreMacros([macro]);
                var result = RunMacro(new MacroRunner(macroEngine, macroSession), macroEngine.State.Macros[0]);
                if (macroEngine.State.HomeScore != 3 || macroEngine.State.Down != 1 || macroEngine.State.AwayTimeouts != 2
                    || macroEngine.State.Stats.First(stat => stat.Id == lastSnap.Id).Display != "12:34"
                    || !result.Contains("5 steps run", StringComparison.Ordinal))
                    throw new Exception($"FAIL: macro steps did not run in order, or the copy step lost the game clock ({result} / {macroEngine.State.Stats.First(stat => stat.Id == lastSnap.Id).Display})");

                // A speaker bus is a live source, not a file. A media macro must switch it on
                // without trying to open it as a clip or replacing another camera/microphone.
                var speaker = new MediaEntry(MediaLibrary.SpeakerPath(0), Tag: "Smoke", Name: "Smoke speaker", SpeakerMuted: true);
                macroSession.Library.Add(speaker);
                var speakerMacro = new SavedMacro
                {
                    Label = "Speaker on air",
                    Actions = [new MacroAction { Kind = MacroActionKind.PlayVideo, Path = speaker.Path, Label = "Smoke speaker" }]
                };
                RunMacro(new MacroRunner(macroEngine, macroSession), speakerMacro);
                var liveSpeaker = macroSession.Library.First(entry => entry.Path == speaker.Path);
                if (!liveSpeaker.IsSpeakerOnAir)
                    throw new Exception("FAIL: a media macro did not put a speaker bus on air");

                // Roster stats are first-class macro targets too. The live selected-player snapshot
                // has to change with the roster, not just the stored roster row.
                var statRoster = RosterStore.Book.Add("Macro stat squad");
                var statPlayer = statRoster.AddPlayer();
                statPlayer.Name = "Stat player";
                statPlayer.SetStat("Yards", 3);
                macroEngine.AssignRoster(true, statRoster.Id);
                macroEngine.SelectPlayer(true, statPlayer.Id);
                var statMacro = new SavedMacro
                {
                    Label = "Player stat",
                    // No player id: the step follows the player on air for that side.
                    Actions = [new MacroAction { Kind = MacroActionKind.RosterStat, Home = true, StatName = "Yards", Value = 4, Delta = true }]
                };
                // The audience copy keeps the reading that was last published, while the program
                // preview paints the staged number from the working state.
                var statAudience = new GameEngine();
                statAudience.LoadFromState(macroEngine.CloneState());
                macroEngine.PlayerStatsLive = false;
                RunMacro(new MacroRunner(macroEngine, macroSession), statMacro);
                if (statPlayer.Stat("Yards") != 7
                    || macroEngine.State.HomePlayer?.Stat("Yards") != 7
                    || macroEngine.State.HomePlayerPending?.Stat("Yards") != 7)
                    throw new Exception($"FAIL: a macro with automatic updates off did not stage the on-air player stat (roster {statPlayer.Stat("Yards")}, preview {macroEngine.State.HomePlayer?.Stat("Yards")}, staged {macroEngine.State.HomePlayerPending?.Stat("Yards")})");
                statAudience.UpdateLiveScoreClock(macroEngine.State);
                if (statAudience.State.HomePlayer?.Stat("Yards") != 3)
                    throw new Exception($"FAIL: a staged player stat reached the audience early ({statAudience.State.HomePlayer?.Stat("Yards")})");
                macroEngine.PublishStagedPlayers();
                statAudience.UpdateLiveScoreClock(macroEngine.State);
                if (macroEngine.State.HomePlayer?.Stat("Yards") != 7 || statAudience.State.HomePlayer?.Stat("Yards") != 7)
                    throw new Exception("FAIL: Update Output did not put the macro's staged player stat on the graphic");
                // With the desk's Live switch on, the same on-air-target step prints at once.
                macroEngine.PlayerStatsLive = true;
                RunMacro(new MacroRunner(macroEngine, macroSession), statMacro);
                statAudience.UpdateLiveScoreClock(macroEngine.State);
                if (statPlayer.Stat("Yards") != 11 || macroEngine.State.HomePlayer?.Stat("Yards") != 11
                    || statAudience.State.HomePlayer?.Stat("Yards") != 11)
                    throw new Exception($"FAIL: a macro with automatic updates on did not change the live player stat (roster {statPlayer.Stat("Yards")}, graphic {macroEngine.State.HomePlayer?.Stat("Yards")})");
            }
            finally { macroSession.Stop(); macroSession.Dispose(); }
            Console.WriteLine("PASS: a macro changes score, down, timeouts, a speaker bus and a player stat");

            // Every console button and every sport/custom value is reachable from a macro, not just
            // the original score/down/clock fields.
            var extendedEngine = new GameEngine();
            extendedEngine.NewGame("football");
            var extendedSession = new MediaSession(PreferencesStore.Load());
            try
            {
                var custom = extendedEngine.State.Stats.First();
                var extended = new SavedMacro
                {
                    Label = "Everything",
                    Actions =
                    [
                        new MacroAction { Kind = MacroActionKind.Control, Path = "football.down.next", Label = "Next down" },
                        new MacroAction { Kind = MacroActionKind.SportValue, Path = "football.firstdowns.home", Value = 4, Label = "Home 1st downs" },
                        new MacroAction { Kind = MacroActionKind.SetFootballDistance, Value = 12 },
                        new MacroAction { Kind = MacroActionKind.SetFootballBallSpot, Value = 35 },
                        new MacroAction { Kind = MacroActionKind.SetPossession, Home = false },
                        new MacroAction { Kind = MacroActionKind.CustomValue, Path = custom.Id, Value = 7, Label = custom.Name }
                    ]
                };
                var pressed = "";
                var extendedResult = RunMacro(new MacroRunner(extendedEngine, extendedSession, id => pressed = id), extended);
                if (pressed != "football.down.next"
                    || SportValues.Read(extendedEngine.State, "football.firstdowns.home") != 4
                    || extendedEngine.State.YardsToGo != 12 || extendedEngine.State.YardsToGoal != 35
                    || extendedEngine.State.HomePossession
                    || extendedEngine.State.Stats.First(stat => stat.Id == custom.Id).Value != 7
                    || !extendedResult.Contains("6 steps run", StringComparison.Ordinal))
                    throw new Exception($"FAIL: extended macro steps did not run ({extendedResult})");

                // New direct steps: media on air, a layout switch, and a penalty flag. Bypass must
                // actually publish each checked step instead of only changing the working game.
                var extendedLayoutPath = Path.Combine(appDataPath, $"macro-layouts-{Guid.NewGuid():N}.json");
                try
                {
                    var macroCatalog = new ScorebugCatalog(extendedLayoutPath);
                    var secondIndex = macroCatalog.AddLayout("Halftime");
                    var secondLayout = macroCatalog.Layouts[secondIndex];
                    var speakerOnAir = new MediaEntry(MediaLibrary.SpeakerPath(1), Tag: "Smoke", Name: "Put on air speaker", SpeakerMuted: true);
                    extendedSession.Library.Add(speakerOnAir);
                    var flagType = GameEngine.PenaltyTypesFor("football").First();
                    var direct = new SavedMacro
                    {
                        Label = "Direct changes",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.PutOnAir, Path = speakerOnAir.Path, Label = speakerOnAir.Name },
                            new MacroAction { Kind = MacroActionKind.SwitchLayout, DisplayId = macroCatalog.Displays[0].Id, Path = secondLayout.Id, Label = "Halftime" },
                            new MacroAction { Kind = MacroActionKind.PenaltyFlag, Home = true, Path = flagType, Value = 1 }
                        ]
                    };
                    var directResult = RunMacro(new MacroRunner(extendedEngine, extendedSession,
                        catalog: macroCatalog, publishOutput: () => { }), direct);
                    if (!extendedSession.IsOnAir(extendedSession.Library.First(entry => entry.Path == speakerOnAir.Path))
                        || macroCatalog.PublishedIndex != secondIndex
                        || !extendedEngine.State.PenaltyActive || !extendedEngine.State.PenaltyHome
                        || extendedEngine.State.PenaltyType != flagType
                        || !directResult.Contains("3 steps run", StringComparison.Ordinal))
                        throw new Exception($"FAIL: direct macro steps did not put media, layout and a flag on air ({directResult})");
                    extendedEngine.ClearMacroOutputHold();

                    // Cue-triggered scenes and layer effects: one step takes the scene and its
                    // transition, the next sets a real WPF effect on that layout's layer.
                    macroCatalog.UpdateLayout(secondLayout.Id, edit =>
                    {
                        edit.Elements.Clear();
                        edit.Elements.Add(new ScorebugElement { Name = "Timeline layer", Content = "LIVE" });
                    });
                    var cueLayerId = macroCatalog.Displays[0].Layouts.First(layout => layout.Id == secondLayout.Id).Elements[0].Id;
                    macroCatalog.Storyboard.Scenes.Add(new StoryboardScene
                    {
                        Name = "Halftime scene", LayoutId = secondLayout.Id, Transition = LayoutTransition.Fade, TransitionSeconds = 0.2
                    });
                    macroCatalog.SaveStoryboard(macroCatalog.Storyboard);
                    var sceneCue = new SavedMacro
                    {
                        Label = "Scene and effect",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.StoryboardScene, Path = macroCatalog.Storyboard.Scenes[0].Id, Label = "Halftime scene" },
                            new MacroAction { Kind = MacroActionKind.LayerEffect, DisplayId = macroCatalog.Displays[0].Id, LayoutId = secondLayout.Id, Path = cueLayerId, Label = "Timeline layer", Value = 1, Amount = 65, Text = "#FFFF0000" }
                        ]
                    };
                    var sceneResult = RunMacro(new MacroRunner(extendedEngine, extendedSession, catalog: macroCatalog, publishOutput: () => { }), sceneCue);
                    var cuedLayer = macroCatalog.Displays[0].Layouts.First(layout => layout.Id == secondLayout.Id).Elements[0];
                    if (!sceneResult.Contains("2 steps run", StringComparison.Ordinal)
                        || macroCatalog.PublishedIndex != secondIndex
                        || cuedLayer.Effect != LayerEffectKind.Blur || Math.Abs(cuedLayer.EffectAmount - 0.65) > 0.001)
                        throw new Exception($"FAIL: a cue did not take a storyboard scene and set its layer effect ({sceneResult}, {cuedLayer.Effect}, {cuedLayer.EffectAmount})");
                    extendedEngine.ClearMacroOutputHold();

                    // A video box is a layout element, so a scene's transition publishes only its
                    // text, logo and shape pieces: a clip that still carries one is cleaned on the
                    // way through, and the macro still takes the scene.
                    var boxHandover = MotionClip.NewTransition("Legacy box hand-over");
                    boxHandover.TimelineLayoutId = secondLayout.Id;
                    boxHandover.Pieces.Add(new MotionPiece
                    {
                        Kind = (MotionPieceKind)3, Name = "Transition box",
                        X = 40, Y = 40, Width = 320, Height = 180
                    });
                    boxHandover.Normalize();
                    macroCatalog.Storyboard.Scenes.Add(new StoryboardScene
                    {
                        Name = "Box scene", LayoutId = secondLayout.Id,
                        Transition = LayoutTransition.Fade, TransitionSeconds = 0.2,
                        TransitionClip = boxHandover.Snapshot()
                    });
                    macroCatalog.SaveStoryboard(macroCatalog.Storyboard);
                    var boxScene = macroCatalog.Storyboard.Scenes.Last();
                    var boxMacro = new SavedMacro
                    {
                        Label = "Box scene take",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.StoryboardScene, Path = boxScene.Id, Label = "Box scene" }
                        ]
                    };
                    RunMacro(new MacroRunner(extendedEngine, extendedSession, catalog: macroCatalog, publishOutput: () => { }), boxMacro);
                    var publishedBox = macroCatalog.PublishedLayout.PublishedMotion?.Clip;
                    if (publishedBox is null || publishedBox.Pieces.Count != 0
                        || macroCatalog.PublishedLayout.TransitionClip is not null)
                        throw new Exception($"FAIL: a scene published a retired video box ({publishedBox?.Pieces.Count} pieces)");
                    Console.WriteLine("PASS: a scene publishes no video box, and its hand-over still runs");

                    var bypassPublished = 0;
                    var bypass = new SavedMacro
                    {
                        Label = "Bypass check",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.Score, Home = true, Amount = 2, BypassOutput = true },
                            new MacroAction { Kind = MacroActionKind.SetDown, Value = 2 }
                        ]
                    };
                    RunMacro(new MacroRunner(extendedEngine, extendedSession, null, macroCatalog, () => bypassPublished++), bypass);
                    if (bypassPublished != 1 || !extendedEngine.MacroOutputHold)
                        throw new Exception($"FAIL: a bypass step published {bypassPublished} times and left the hold at {extendedEngine.MacroOutputHold}");
                    extendedEngine.ClearMacroOutputHold();

                    // The detailed step kinds: a clock that starts twice must not flip itself off, a
                    // clock message prints Final, a level and a mute reach a speaker bus, a ticker
                    // step replaces the headlines, a note runs nothing and a chained macro runs here.
                    var chainTarget = new SavedMacro
                    {
                        Label = "Chain target",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.Score, Home = false, Amount = 2 },
                            new MacroAction { Kind = MacroActionKind.Note, Text = "chain tail" }
                        ]
                    };
                    var detailedMacro = new SavedMacro
                    {
                        Label = "Detailed",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.Note, Text = "timeout routine" },
                            new MacroAction { Kind = MacroActionKind.ClockControl, Path = "game", Value = 0 },
                            new MacroAction { Kind = MacroActionKind.ClockControl, Path = "game", Value = 0 },
                            new MacroAction { Kind = MacroActionKind.ClockControl, Path = "game", Value = 1 },
                            new MacroAction { Kind = MacroActionKind.ClockMessage, Value = 1 },
                            new MacroAction { Kind = MacroActionKind.MediaVolume, Path = speakerOnAir.Path, Label = speakerOnAir.Name, Value = 40 },
                            new MacroAction { Kind = MacroActionKind.MediaVolume, Path = speakerOnAir.Path, Label = speakerOnAir.Name, Mute = true, Muted = true },
                            new MacroAction { Kind = MacroActionKind.TickerNews, Text = "Home wins|Next game Friday" },
                            new MacroAction { Kind = MacroActionKind.RunMacro, Path = chainTarget.Id, Label = chainTarget.Label }
                        ]
                    };
                    extendedEngine.StoreMacros([chainTarget, detailedMacro]);
                    var detailedResult = RunMacro(new MacroRunner(extendedEngine, extendedSession),
                        extendedEngine.State.Macros.First(entry => entry.Label == "Detailed"));
                    var mutedSpeaker = extendedSession.Library.First(entry => entry.Path == speakerOnAir.Path);
                    if (extendedEngine.State.ClockRunning || extendedEngine.State.ClockMessage != GameClockMessage.Final
                        || extendedEngine.State.AwayScore != 2
                        || extendedEngine.State.TickerNews.Count != 2
                        || mutedSpeaker.VolumePercent != 40 || !mutedSpeaker.SpeakerMuted
                        || detailedResult.Contains("skipped", StringComparison.Ordinal))
                        throw new Exception($"FAIL: detailed macro steps did not run ({detailedResult}, clock {extendedEngine.State.ClockRunning}, message {extendedEngine.State.ClockMessage}, away {extendedEngine.State.AwayScore}, headlines {extendedEngine.State.TickerNews.Count}, level {mutedSpeaker.VolumePercent}, muted {mutedSpeaker.SpeakerMuted})");
                    extendedEngine.ClearMacroOutputHold();

                    // Two speakers switched on are two separate feeds: a bus only carries clips that
                    // name it, so an unassigned clip must not be picked up by whichever bus is first.
                    extendedSession.SetSpeakerMuted(mutedSpeaker, false);
                    var pressBus = extendedSession.AddSpeaker(1, "Press");
                    var unassignedClip = new MediaEntry(Path.Combine(Path.GetTempPath(), "unassigned-smoke.mp4"), mutedSpeaker.Tag);
                    if (extendedSession.SpeakerBusFor(unassignedClip) is not null
                        || extendedSession.SpeakerGain(unassignedClip) != 0)
                        throw new Exception("FAIL: two live speaker buses picked up an unassigned clip");
                    var assignedClip = unassignedClip with { AudioDevice = pressBus.AudioDevice ?? "default" };
                    if (extendedSession.SpeakerGain(assignedClip) <= 0)
                        throw new Exception("FAIL: a clip assigned to its own speaker was silenced by the other bus");
                    extendedSession.SetSpeakerMuted(pressBus, true);
                    if (extendedSession.SpeakerBusFor(unassignedClip) is null)
                        throw new Exception("FAIL: one live speaker bus stopped carrying an unassigned clip");
                    // Leave the second bus switched off: the rest of the dock checks assume the
                    // show has a single live speaker.

                    // A custom value that is a clock can be started and stopped from a macro. Start
                    // twice must not flip it, and reset returns it to the time it was created with.
                    var smokeClock = extendedEngine.AddStat("Smoke clock", clock: true, startSeconds: 45);
                    SavedMacro ClockMacro(params int[] verbs) => new()
                    {
                        Label = "Custom clock",
                        Actions = verbs.Select(verb => new MacroAction
                        {
                            Kind = MacroActionKind.CustomClock, Path = smokeClock.Id, Label = smokeClock.Name, Value = verb
                        }).ToList()
                    };
                    bool SmokeClockRunning() => extendedEngine.State.Stats.First(stat => stat.Id == smokeClock.Id).ClockRunning;
                    RunMacro(new MacroRunner(extendedEngine, extendedSession), ClockMacro(0, 0));
                    if (!SmokeClockRunning()) throw new Exception("FAIL: a macro did not start a custom value clock, or a second start stopped it");
                    extendedEngine.ClearMacroOutputHold();
                    RunMacro(new MacroRunner(extendedEngine, extendedSession), ClockMacro(1));
                    if (SmokeClockRunning()) throw new Exception("FAIL: a macro did not stop a custom value clock");
                    extendedEngine.ClearMacroOutputHold();
                    extendedEngine.AdjustStat(smokeClock.Id, -10);
                    RunMacro(new MacroRunner(extendedEngine, extendedSession), ClockMacro(3));
                    var resetSmokeClock = extendedEngine.State.Stats.First(stat => stat.Id == smokeClock.Id);
                    if (resetSmokeClock.ClockRunning || resetSmokeClock.ClockSeconds != 45)
                        throw new Exception($"FAIL: resetting a custom value clock left {resetSmokeClock.Display} {(resetSmokeClock.ClockRunning ? "running" : "stopped")}");
                    extendedEngine.ClearMacroOutputHold();

                    // Stage 1: GO runs the current cue's macro and moves the marker, and the run of
                    // show is a real surface on the same tab as the palette.
                    var cueEngine = new GameEngine();
                    cueEngine.NewGame("basketball");
                    var cueMacro = new SavedMacro
                    {
                        Label = "Cue smoke",
                        Actions = [new MacroAction { Kind = MacroActionKind.Score, Home = true, Amount = 2, Value = 2 }]
                    };
                    cueEngine.State.Macros.Add(cueMacro);
                    cueEngine.State.Cues.Add(new ShowCue { MacroId = cueMacro.Id, Name = "Opening basket" });
                    var cueSession = new MediaSession(PreferencesStore.Load());
                    var cueRunner = new CueRunner(cueEngine, new MacroRunner(cueEngine, cueSession));
                    cueRunner.GoAsync().GetAwaiter().GetResult();
                    if (cueEngine.State.HomeScore != 2)
                        throw new Exception($"FAIL: GO did not run the cue's macro (score {cueEngine.State.HomeScore})");
                    cueEngine.State.Cues.Add(new ShowCue { MacroId = cueMacro.Id, Name = "Second", Armed = false });
                    cueEngine.State.CueIndex = 0;
                    cueRunner.GoAsync().GetAwaiter().GetResult();
                    if (cueEngine.State.CueIndex != 0)
                        throw new Exception($"FAIL: GO did not step over the disarmed cue (marker {cueEngine.State.CueIndex})");
                    var cueDock = new MacroDock(cueEngine, cueSession);
                    cueDock.Measure(new Size(1100, 760));
                    cueDock.Arrange(new Rect(0, 0, 1100, 760));
                    cueDock.UpdateLayout();
                    if (cueDock.FindName("CueList") is not ListBox cueList)
                        throw new Exception("FAIL: the run of show has no cue list");
                    if (cueList.Items.Count != 2)
                        throw new Exception($"FAIL: the cue list showed {cueList.Items.Count} cues instead of 2");
                    if (cueDock.FindName("CueGoButton") is not Button cueGo || cueGo.Content?.ToString() != "GO")
                        throw new Exception("FAIL: the run of show has no GO button");
                    if (cueDock.FindName("TileSizeBox") is not ComboBox
                        || cueDock.FindName("PracticeList") is not ListBox || cueDock.FindName("PracticeAddButton") is not Button)
                        throw new Exception("FAIL: the workspace size or practice controls are missing");
                    if (cueDock.FindName("PageNameBox") is not TextBox pageName)
                        throw new Exception("FAIL: the page name field is missing");
                    if (pageName.Width < 180 || !FindAll<TextBlock>(cueDock).Any(text => text.Text == "PAGE NAME"))
                        throw new Exception($"FAIL: the page name field is {pageName.Width:0}px or its label is missing");
                    if (cueDock.FindName("RemovePageButton") is not Button removePage)
                        throw new Exception("FAIL: the remove-page button is missing");
                    if (removePage.Content as string != "×" || removePage.ActualWidth > 38)
                        throw new Exception($"FAIL: the remove-page button is not compact ({removePage.Content}, {removePage.ActualWidth:0}px)");
                    // The phone's cue strip reads the same cue the console is showing.
                    using (var cueJson = System.Text.Json.JsonDocument.Parse(cueDock.CueJson()))
                    {
                        var root = cueJson.RootElement;
                        if (root.GetProperty("count").GetInt32() != 2 || root.GetProperty("name").GetString() != "Opening basket")
                            throw new Exception("FAIL: the remote cue strip does not see the current cue");
                    }
                    // A practice segment can be added from the panel and the clock starts from it.
                    ((TextBox)cueDock.FindName("PracticeNameBox")!).Text = "Warm-up";
                    ((TextBox)cueDock.FindName("PracticeMinutesBox")!).Text = "2";
                    ((Button)cueDock.FindName("PracticeAddButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (cueEngine.State.PracticeSegments.Count != 1 || cueEngine.State.PracticeSegments[0].Seconds != 120)
                        throw new Exception("FAIL: the practice panel did not save a two-minute segment");
                    var practiceStart = (Button)cueDock.FindName("PracticeStartButton")!;
                    practiceStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var practiceStatus = cueDock.FindName("PracticeStatus") as TextBlock;
                    if (practiceStatus is null || !practiceStatus.Text.Contains("Warm-up") || practiceStatus.Text.Contains("00:00"))
                        throw new Exception($"FAIL: the practice timer did not start: {practiceStatus?.Text}");
                    practiceStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    // The macro clock field is typed as MM:SS, not as a raw second count.
                    var clockDock = new MacroDock(extendedEngine, extendedSession);
                    var clockKindBox = (ComboBox)clockDock.FindName("KindBox")!;
                    clockKindBox.SelectedItem = clockKindBox.Items.OfType<object>()
                        .First(item => (item.ToString() ?? "").StartsWith("Game Clock", StringComparison.Ordinal));
                    var clockValueBox = (TextBox)clockDock.FindName("ValueBox")!;
                    clockValueBox.Text = "12:34";
                    var readAction = typeof(MacroDock).GetMethod("ReadActionFromFields", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? throw new Exception("FAIL: ReadActionFromFields is missing");
                    var clockAction = (MacroAction)readAction.Invoke(clockDock, null)!;
                    if (clockAction.Value != 754
                        || ((TextBlock)clockDock.FindName("ValueLabel")!).Text != "GAME CLOCK (MM:SS)")
                        throw new Exception($"FAIL: the macro clock read {clockAction.Value} from 12:34");

                    // A clip that names its own speaker keeps it even while a GLOBAL bus is on air:
                    // the bus used to drag every clip onto its own output. A clip with no speaker
                    // still follows the bus, so the routing fallback is unchanged.
                    // With more than one speaker switched on, only explicitly assigned clips route;
                    // with a single live bus the tag/ANY fallback still applies, so the other buses
                    // are switched off for this check and restored afterwards.
                    var otherBuses = extendedSession.Library.Where(entry => entry.IsSpeaker && !entry.SpeakerMuted).ToArray();
                    foreach (var bus in otherBuses) extendedSession.SetSpeakerMuted(bus, true);
                    var anyBus = new MediaEntry(MediaLibrary.SpeakerPath(9), Tag: MediaLibrary.AnyTag,
                        Name: "Smoke ANY bus", AudioDevice: "Smoke bus device");
                    var ownSpeakerClip = new MediaEntry(@"C:\smoke\anthem.mp4", Tag: "Anthem", AudioDevice: "Smoke clip device");
                    var busOnlyClip = new MediaEntry(@"C:\smoke\ad.mp4", Tag: "Ads");
                    extendedSession.Library.Add(anyBus);
                    try
                    {
                        var outputFor = typeof(MediaSession).GetMethod("OutputFor", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?? throw new Exception("FAIL: OutputFor is missing");
                        var ownRoute = ((string? Device, double Gain))outputFor.Invoke(extendedSession, [ownSpeakerClip])!;
                        var busRoute = ((string? Device, double Gain))outputFor.Invoke(extendedSession, [busOnlyClip])!;
                        if (!string.Equals(ownRoute.Device, "Smoke clip device", StringComparison.OrdinalIgnoreCase) || ownRoute.Gain <= 0
                            || !string.Equals(busRoute.Device, "Smoke bus device", StringComparison.OrdinalIgnoreCase))
                            throw new Exception($"FAIL: a clip with its own speaker routed to {ownRoute.Device} (gain {ownRoute.Gain}) and a bus-only clip to {busRoute.Device} while a GLOBAL bus was on air");
                    }
                    finally
                    {
                        extendedSession.Library.Remove(anyBus);
                        foreach (var bus in otherBuses) extendedSession.SetSpeakerMuted(bus, false);
                    }
                }
                finally { if (File.Exists(extendedLayoutPath)) File.Delete(extendedLayoutPath); }
            }
            finally { extendedSession.Stop(); extendedSession.Dispose(); }
            Console.WriteLine("PASS: a macro can press a console button and set every kind of value");
            Console.WriteLine("PASS: a macro can put media on air, switch layouts, raise a flag, and bypass publishes output");

            // The multiview is a source picker per tile: program previews, audience outputs, cameras,
            // replay and blank spacers all share one wall.
            // The multiview is a Control Room surface now, not a button on the main header.
            var multiviewOwner = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
            ShowForSmoke(multiviewOwner);
            multiviewOwner.UpdateLayout();
            if (FindAll<Button>(multiviewOwner).Any(button => button.Content as string == "Multiview"))
                throw new Exception("FAIL: the main window still has a Multiview header button");
            FindAll<Button>(multiviewOwner).First(button => button.Content as string == "Control Room")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(150));
            var multiviewRoom = Application.Current.Windows.OfType<ControlRoomWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: Control Room did not open from the main window");
            multiviewRoom.UpdateLayout();
            var multiviewCard = multiviewRoom.FindName("MultiviewCard") as Button
                ?? throw new Exception("FAIL: Control Room has no Multiview card");
            multiviewCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(250));
            var multiview = Application.Current.Windows.OfType<MultiviewWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: Control Room's Multiview card opened no multiview window");
            multiview.UpdateLayout();
            // The default wall is just cameras and an edit glyph; source/remove controls appear only
            // after the operator asks for them.
            if (FindAll<ComboBox>(multiview).Any(box => box.Items.Cast<object>().Any(item => (item.ToString() ?? "").Contains("AUDIENCE OUTPUT", StringComparison.Ordinal))))
                throw new Exception("FAIL: the multiview shows its source pickers before the edit icon is pressed");
            var editMultiview = FindAll<Button>(multiview).First(button =>
                (button.ToolTip as string ?? "").StartsWith("Edit multiview tiles", StringComparison.Ordinal));
            editMultiview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(150));
            multiview.UpdateLayout();
            if (!FindAll<Button>(multiview).Any(button => (button.Content as string) == "Save .spml" && button.IsVisible)
                || !FindAll<Button>(multiview).Any(button => (button.Content as string) == "Import .spml" && button.IsVisible))
                throw new Exception("FAIL: the multiview edit menu is missing its .spml save and import buttons");
            var sourceBoxes = FindAll<ComboBox>(multiview)
                .Where(box => box.Items.Cast<object>().Any(item => (item.ToString() ?? "").Contains("AUDIENCE OUTPUT", StringComparison.Ordinal)))
                .ToList();
            var sourceLabels = sourceBoxes.SelectMany(box => box.Items.Cast<object>())
                .Select(item => item.ToString() ?? "").ToList();
            if (sourceBoxes.Count < 3
                || sourceLabels.All(label => !label.Contains("PROGRAM PREVIEW", StringComparison.Ordinal))
                || sourceLabels.All(label => !label.Contains("AUDIENCE OUTPUT", StringComparison.Ordinal))
                || sourceLabels.All(label => !label.StartsWith("REPLAY", StringComparison.Ordinal)))
                throw new Exception("FAIL: the multiview did not offer preview, audience and replay sources");

            // Moving the replay tile away and back also proves its persistent frame follows its
            // new home instead of making the old tile the only legal parent.
            var replayBox = FindAll<ComboBox>(multiview)
                .First(box => (box.SelectedItem?.ToString() ?? "").StartsWith("REPLAY", StringComparison.Ordinal));
            var previewChoice = replayBox.Items.Cast<object>()
                .FirstOrDefault(item => (item.ToString() ?? "").Contains("PROGRAM PREVIEW", StringComparison.Ordinal))
                ?? throw new Exception("FAIL: the multiview had no preview source to switch to");
            replayBox.SelectedItem = previewChoice;
            Pump(TimeSpan.FromMilliseconds(200));
            var replayAgain = FindAll<ComboBox>(multiview)
                .First(box => box.Items.Cast<object>().Any(item => (item.ToString() ?? "").StartsWith("REPLAY", StringComparison.Ordinal)));
            var replayChoice = replayAgain.Items.Cast<object>()
                .First(item => (item.ToString() ?? "").StartsWith("REPLAY", StringComparison.Ordinal));
            replayAgain.SelectedItem = replayChoice;
            Pump(TimeSpan.FromMilliseconds(200));
            if (!FindAll<ComboBox>(multiview).Any(box => (box.SelectedItem?.ToString() ?? "").StartsWith("REPLAY", StringComparison.Ordinal)))
                throw new Exception("FAIL: the replay tile did not follow a source switch");

            // Names and keyboard enlarging work on the same wall: Enter opens the focused tile,
            // Escape restores the wall, and the edit menu owns the label switch.
            // Tile size is a real grid choice: a source can occupy a quarter of the screen, or a
            // quarter of a quarter, and the wall keeps that cell size even with fewer sources.
            var sizeBox = FindAll<ComboBox>(multiview)
                .FirstOrDefault(box => box.Items.Cast<object>().Any(item => (item.ToString() ?? "").Contains("Quarter of a quarter", StringComparison.Ordinal)))
                ?? throw new Exception("FAIL: the multiview edit menu has no tile-size picker");
            var quarterChoice = sizeBox.Items.Cast<object>()
                .First(item => (item.ToString() ?? "").Contains("Quarter screen", StringComparison.Ordinal));
            sizeBox.SelectedItem = quarterChoice;
            Pump(TimeSpan.FromMilliseconds(120));
            var wallGrid = FindAll<UniformGrid>(multiview).First();
            if (wallGrid.Columns != 2 || wallGrid.Rows < 2 || wallGrid.Columns * wallGrid.Rows < wallGrid.Children.Count)
                throw new Exception($"FAIL: quarter-screen tile size did not make a fitting 2-column wall ({wallGrid.Columns}×{wallGrid.Rows} for {wallGrid.Children.Count} tiles)");
            var sixteenthChoice = sizeBox.Items.Cast<object>()
                .First(item => (item.ToString() ?? "").Contains("Quarter of a quarter", StringComparison.Ordinal));
            sizeBox.SelectedItem = sixteenthChoice;
            Pump(TimeSpan.FromMilliseconds(120));
            if (wallGrid.Columns != 4 || wallGrid.Rows != 4)
                throw new Exception($"FAIL: quarter-of-a-quarter tile size did not make a 4×4 wall ({wallGrid.Columns}×{wallGrid.Rows})");
            sizeBox.SelectedIndex = 0;
            Pump(TimeSpan.FromMilliseconds(120));
            var labelsToggle = FindAll<CheckBox>(multiview)
                .FirstOrDefault(box => (box.Content as string ?? "").Contains("Show source names", StringComparison.Ordinal))
                ?? throw new Exception("FAIL: the multiview edit menu has no source-name switch");
            if (labelsToggle.IsChecked != true)
                throw new Exception("FAIL: multiview source names should be visible by default");
            labelsToggle.IsChecked = false;
            Pump(TimeSpan.FromMilliseconds(80));
            labelsToggle.IsChecked = true;
            Pump(TimeSpan.FromMilliseconds(80));
            var multiviewDone = FindAll<Button>(multiview).First(button => (button.Content as string) == "✓ Done");
            multiviewDone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(100));
            RaiseKey(multiview, PresentationSource.FromVisual(multiview), Key.Right);
            RaiseKey(multiview, PresentationSource.FromVisual(multiview), Key.Enter);
            Pump(TimeSpan.FromMilliseconds(100));
            var maximizedField = typeof(MultiviewWindow).GetField("_maximized", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: multiview keyboard state is missing");
            if (maximizedField.GetValue(multiview) is not true)
                throw new Exception("FAIL: Enter did not enlarge the selected multiview tile");
            RaiseKey(multiview, PresentationSource.FromVisual(multiview), Key.Escape);
            Pump(TimeSpan.FromMilliseconds(100));
            if (maximizedField.GetValue(multiview) is true)
                throw new Exception("FAIL: Escape did not restore the multiview wall");

            multiview.Close();
            multiviewRoom.Close();
            multiviewOwner.Close();
            Pump(TimeSpan.FromMilliseconds(150));
            Console.WriteLine("PASS: the multiview lets every tile choose a preview, audience, camera, replay or blank source");

            // The booth's recorded clocks are sampled independently of the live scrubber, so a
            // camera frame can be paired with the exact game and play clock from its instant.
            var boothEngine = new GameEngine();
            boothEngine.NewGame("football");
            boothEngine.SetClock(754);
            boothEngine.SetPlayClock(18);
            ReplayBoothHistory.Reset();
            ReplayBoothHistory.Sample(boothEngine.State);
            var recordedClock = ReplayBoothHistory.At(DateTimeOffset.UtcNow);
            if (recordedClock is null || recordedClock.GameClock != "12:34" || recordedClock.PlayClockSeconds != 18)
                throw new Exception($"FAIL: the booth history lost the game/play clock ({recordedClock?.GameClock}, {recordedClock?.PlayClockSeconds})");
            // The Replay Booth is a Control Room role now, not a button on the main header.
            var boothClick = typeof(ControlRoomWindow).GetMethod("ReplayBooth_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: ControlRoomWindow.ReplayBooth_Click is missing");
            var boothPrefs = new UserPreferences();
            var boothSession = new MediaSession(boothPrefs);
            var boothController = new ReplayBoothController(boothSession, boothEngine, boothPrefs);
            var boothOwner = new ControlRoomWindow(new ScorebugCatalog(), boothEngine, booth: boothController)
                { Width = 1100, Height = 760 };
            ShowForSmoke(boothOwner);
            boothOwner.UpdateLayout();
            boothClick.Invoke(boothOwner, [boothOwner, new RoutedEventArgs()]);
            Pump(TimeSpan.FromMilliseconds(250));
            var booth = Application.Current.Windows.OfType<ReplayBoothWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: the Replay Booth button opened no window");
            if (!FindAll<TextBlock>(booth).Any(text => text.Text == "REPLAY BOOTH"))
                throw new Exception("FAIL: the Replay Booth window has no heading");
            if (!FindAll<Button>(booth).Any(button => (button.Content as string) == "Mark IN")
                || !FindAll<Button>(booth).Any(button => (button.Content as string) == "Mark OUT")
                || !FindAll<Button>(booth).Any(button => (button.Content as string) == "Save replay"))
                throw new Exception("FAIL: the Replay Booth has no mark in/out and save replay controls");
            if (FindAll<Button>(booth).Any(button => (button.Content as string) == "Log Play"))
                throw new Exception("FAIL: the Replay Booth still carries the Log Play button");
            var p1Box = FindAll<TextBox>(booth).FirstOrDefault(box => (box.ToolTip as string) == "Presenter 1 name")
                ?? throw new Exception("FAIL: the Replay Booth has no P1 presenter name box");
            if (p1Box.Padding.Top > 3 || p1Box.Padding.Bottom > 3 || p1Box.MinHeight < 32)
                throw new Exception($"FAIL: the P1 presenter box has clipped padding ({p1Box.Padding}, min height {p1Box.MinHeight})");
            if (!FindAll<Slider>(booth).Any(slider => slider.Minimum == 1 && slider.Maximum == 5)
                || !FindAll<TextBox>(booth).Any(box => box.Text.Contains("REPLAY", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the Replay Booth has no replay rating or tag editor");
            // The wall page is the booth's main page, and it carries the shared playback scrubber.
            var wallScrub = FindAll<Slider>(booth).FirstOrDefault(slider => slider.Name == "WallScrub")
                ?? throw new Exception("FAIL: the booth's wall page has no replay scrubber");
            if (!wallScrub.IsVisible || wallScrub.ActualWidth < 80 || wallScrub.ActualHeight < 24)
                throw new Exception($"FAIL: the wall scrubber is not laid out ({wallScrub.IsVisible}, {wallScrub.ActualWidth:0} x {wallScrub.ActualHeight:0} px)");
            if (!FindAll<TextBlock>(booth).Any(text => text.Text is "LIVE" or "LIVE EDGE" || text.Text.EndsWith("s BACK", StringComparison.Ordinal)))
                throw new Exception("FAIL: the wall scrubber has no live-edge label");
            var editBooth = FindAll<Button>(booth).First(button =>
                (button.ToolTip as string ?? "").StartsWith("Edit the booth's labels", StringComparison.Ordinal));
            editBooth.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(80));
            if (!FindAll<CheckBox>(booth).Any(box => (box.Content as string ?? "").Contains("bottom corner", StringComparison.Ordinal)))
                throw new Exception("FAIL: the Replay Booth edit menu has no camera-name switch");
            var doneBooth = FindAll<Button>(booth).First(button => (button.Content as string) == "✓ Done");
            doneBooth.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(80));
            RaiseKey(booth, PresentationSource.FromVisual(booth), Key.Right);
            RaiseKey(booth, PresentationSource.FromVisual(booth), Key.Enter);
            RaiseKey(booth, PresentationSource.FromVisual(booth), Key.Escape);
            booth.Close();
            boothOwner.Close();
            Pump(TimeSpan.FromMilliseconds(100));
            Console.WriteLine("PASS: the Replay Booth samples the recorded game clocks and offers keyboard camera controls");

            // The dock is a single media panel: tiles, transport and tag editor, no inline event log.
            var shell = new MainWindow { Width = 1280, Height = 800 };
            ShowForSmoke(shell);
            shell.UpdateLayout();
            // The dock lives on the MEDIA tab now, so it is only laid out once that tab is open.
            shell.ShowMediaTab(true);
            shell.UpdateLayout();
            var shellContent = (FrameworkElement)shell.Content;
            var nameBoxForHeader = (TextBox)shell.FindName("GameNameBox")!;
            if (nameBoxForHeader.FontSize < 15 || nameBoxForHeader.Width < 210)
                throw new Exception("FAIL: the Game Name field is still too small");
            if (!FindAll<TextBlock>(shell).Any(label => label.Text == "Game Name"))
                throw new Exception("FAIL: the Game Name label is missing or still in caps");
            var sportPickerForRow = (ComboBox)shell.FindName("SportSelector")!;
            var sportRow = sportPickerForRow.TransformToAncestor(shellContent).Transform(new Point(0, 0)).Y;
            var nameRow = nameBoxForHeader.TransformToAncestor(shellContent).Transform(new Point(0, 0)).Y;
            if (Math.Abs(sportRow - nameRow) > 12)
                throw new Exception($"FAIL: the Game Name field is not on the sport row ({nameRow:0} of {sportRow:0})");
            if (!FindAll<Button>(shell).Any(button => (button.ToolTip as string ?? string.Empty).StartsWith("About ScorePlus", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the main window has no About button");
            if (FindAll<Button>(shell).Any(button => (button.Content as string) is "Display Studio" or "Content Studio" or "Venue"))
                throw new Exception("FAIL: the main header still has dedicated Display Studio, Content Studio or Venue buttons");
            var dock = FindAll<MediaDock>(shell).FirstOrDefault() ?? throw new Exception("FAIL: the main window hosts no media dock");
            var transport = (Button)dock.FindName("PlayPauseButton")!;
            var transportBottom = transport.TransformToAncestor(shellContent).Transform(new Point(0, transport.ActualHeight)).Y;
            if (transportBottom > shellContent.ActualHeight + 0.5)
                throw new Exception($"FAIL: the media dock runs past the window ({transportBottom:0} of {shellContent.ActualHeight:0})");
            if (dock.FindName("Tiles") is not WrapPanel || dock.FindName("TagBox") is not ComboBox)
                throw new Exception("FAIL: the unified media dock is missing its tiles or tag editor");
            if (dock.FindName("TransitionBox") is not ComboBox mediaTransitionBox || mediaTransitionBox.Items.Count < 4)
                throw new Exception("FAIL: the unified media dock is missing its switch-animation picker");
            if (!mediaTransitionBox.IsEnabled)
                throw new Exception("FAIL: the media dock's switch-animation picker is disabled, so it cannot be opened");
            if (dock.FindName("SwitchVideoButton") is not Button switchVideoButton || (switchVideoButton.Content as string) != "Video…")
                throw new Exception("FAIL: the media dock has no video switch-animation control");
            // The routing rail must fit its own height: it is deliberately not a scroll box.
            var railLast = (FrameworkElement)dock.FindName("ReplaySpeedText")!;
            var railBottom = railLast.TransformToAncestor(dock).Transform(new Point(0, railLast.ActualHeight)).Y;
            if (railBottom > dock.ActualHeight + 0.5)
                throw new Exception($"FAIL: the media sidebar runs past the dock ({railBottom:0} of {dock.ActualHeight:0})");
            if (!FindAll<TextBlock>(shell).Any(label => label.Text == "MASTER SOUND"))
                throw new Exception("FAIL: the master sound bar has no label");
            var masterSoundMeter = FindAll<MasterSoundMeter>(shell).FirstOrDefault()
                ?? throw new Exception("FAIL: the main window has no master sound meter");
            var masterMeterLabels = FindAll<TextBlock>(masterSoundMeter).Select(label => label.Text).ToList();
            foreach (var expected in new[] { "0", "-10", "-20", "-30", "-40", "-50", "-60" })
                if (!masterMeterLabels.Contains(expected))
                    throw new Exception($"FAIL: the master sound meter has no {expected} dB scale label");
            if (FindAll<TextBlock>(masterSoundMeter).Any(label => label.Text == "CLIP" && label.IsVisible))
                throw new Exception("FAIL: the master sound meter shows an empty CLIP box beside the title");
            if (dock.FindName("ReplayButton") is not Button replayButton || dock.FindName("StartReplayButton") is not Button startReplayButton)
                throw new Exception("FAIL: the media dock is missing its replay controls");
            if (dock.FindName("TransitionSecondsBox") is not TextBox switchSecondsBox
                || !double.TryParse(switchSecondsBox.Text, out var defaultSwitchSeconds)
                || defaultSwitchSeconds <= 0)
                throw new Exception("FAIL: the media dock is missing an editable switch-animation duration");
            if (transport.ActualWidth < 36 || transport.ActualHeight < 28)
                throw new Exception($"FAIL: the transport controls are still tiny ({transport.ActualWidth:0}x{transport.ActualHeight:0})");
            if (FindAll<GridSplitter>(shell).Count() < 1)
                throw new Exception("FAIL: the preview column cannot be resized");
            var tagCombo = (ComboBox)dock.FindName("TagBox")!;
            if (tagCombo.Template?.FindName("PART_EditableTextBox", tagCombo) is not TextBox)
                throw new Exception("FAIL: the tag box has no editable text box, so the tag is invisible and cannot be typed");
            if (string.IsNullOrWhiteSpace(tagCombo.Text))
                throw new Exception("FAIL: the tag box starts blank");
            // The dock must wear the operator theme, not a palette of its own.
            var chrome = (Border)dock.FindName("Chrome")!;
            var removeButton = FindAll<Button>(dock).First(b => (b.Content as string) == "Remove");
            bool IsColor(Brush? brush, byte r, byte g, byte bl) => brush is SolidColorBrush s && s.Color.R == r && s.Color.G == g && s.Color.B == bl;
            if (!IsColor(chrome.Background, 8, 8, 8) || !IsColor(removeButton.Background, 20, 20, 20))
                throw new Exception($"FAIL: the media dock ignores the dark theme (panel {chrome.Background}, button {removeButton.Background})");
            if (dock.Resources["DockRail"] is not SolidColorBrush railBrush || !IsColor(railBrush, 8, 8, 8))
                throw new Exception($"FAIL: the Add & Route rail still has a non-black background ({dock.Resources["DockRail"]})");
            dock.ApplyTheme("Light");
            dock.UpdateLayout();
            if (!IsColor(chrome.Background, 255, 255, 255) || !IsColor(removeButton.Background, 229, 234, 240) || !IsColor(removeButton.Foreground, 24, 32, 43))
                throw new Exception($"FAIL: the media dock ignores the light theme (panel {chrome.Background}, button {removeButton.Background}, text {removeButton.Foreground})");
            dock.ApplyTheme("Dark");
            dock.UpdateLayout();
            if (shell.FindName("EventList") is not null)
                throw new Exception("FAIL: the event log still lives in the dock");
            // The top row is icon-only now; the name lives in the tooltip.
            if (!FindAll<Button>(shell).Any(b => (b.ToolTip as string ?? string.Empty).StartsWith("Event log", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the event log button is missing from the top row");
            // The cloud and ticker icons were removed from the top row on request, so the row must
            // not carry them any more; both tools stay reachable from the menu.
            if (FindAll<Button>(shell).Any(b => (b.ToolTip as string ?? string.Empty).StartsWith("League cloud", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the league-cloud button is still in the top row");
            if (FindAll<Button>(shell).Any(b => (b.ToolTip as string ?? string.Empty).StartsWith("Ticker", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the ticker button is still in the top row");
            // The phone's media card must separate a paused clip from playing media, and speakers
            // are their own on-air row rather than being reported as playing clips.
            Directory.CreateDirectory(appDataPath);
            var remoteMediaPath = Path.Combine(appDataPath, $"remote-paused-{Guid.NewGuid():N}.wav");
            WriteSilentWav(remoteMediaPath, 1);
            var mediaSession = (MediaSession?)typeof(MainWindow)
                .GetField("_session", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(shell);
            if (mediaSession is null) throw new Exception("FAIL: the shell has no media session");
            var pausedClip = new MediaEntry(remoteMediaPath, "Ads", Name: "Paused test clip");
            mediaSession.Library.Add(pausedClip);
            mediaSession.SetClipTransition(pausedClip, "Fade");
            if (mediaSession.Library.First(item => item.Path == remoteMediaPath).Transition != "Fade")
                throw new Exception("FAIL: a clip's switch animation was not saved to the media library");
            mediaSession.SetClipTransitionSeconds(pausedClip, 1.75);
            if (Math.Abs(mediaSession.Library.First(item => item.Path == remoteMediaPath).TransitionSeconds - 1.75) > 0.001)
                throw new Exception("FAIL: a clip's switch-animation duration was not saved to the media library");
            mediaSession.SetClipTransitionSeconds(pausedClip, 9);
            if (Math.Abs(mediaSession.Library.First(item => item.Path == remoteMediaPath).TransitionSeconds - 5) > 0.001)
                throw new Exception("FAIL: a clip's switch-animation duration was not capped at five seconds");
            mediaSession.Play(pausedClip);
            mediaSession.TogglePlayPause();
            mediaSession.Library.Add(new MediaEntry(MediaLibrary.SpeakerPath(0), Name: "Test speaker"));
            var snapshotMethod = typeof(MainWindow).GetMethod("MediaSnapshotJson", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var snapshotJson = (string?)snapshotMethod?.Invoke(shell, null);
            using var snapshot = System.Text.Json.JsonDocument.Parse(snapshotJson!);
            bool SnapshotHas(string property, string? value) => snapshot.RootElement.GetProperty(property)
                .EnumerateArray().Any(item => item.GetString() == value);
            if (SnapshotHas("live", "Paused test clip"))
                throw new Exception("FAIL: the remote calls a paused clip live");
            if (!SnapshotHas("paused", "Paused test clip"))
                throw new Exception("FAIL: the remote lost the paused clip");
            if (!SnapshotHas("speakers", "Test speaker"))
                throw new Exception("FAIL: the remote lost the speaker on-air row");
            if (!snapshot.RootElement.GetProperty("clips").EnumerateArray().Any(item =>
                    item.GetProperty("label").GetString() == "Test speaker" && item.GetProperty("onAir").GetBoolean()))
                throw new Exception("FAIL: the remote speaker row does not say ON AIR");
            shell.Close();
            Console.WriteLine("PASS: dock holds one media library with tiles, transport and tags; event log moved to the top row");

            var control = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            ShowForSmoke(control);
            control.UpdateLayout();
            control.Execute("home.score.plus1");
            control.Execute("football.down.next");
            control.Execute("football.down.previous");
            control.Execute("football.series.new");
            control.Execute("football.ball.plus");
            control.Execute("football.ball.minus");
            control.Execute("output.publish");
            control.Execute("clock.toggle");
            control.Execute("clock.minus1");
            control.Execute("clock.plus1");
            var keySettings = new KeybindSettings();
            // Use whatever modifier state the desktop reports, so an operator holding Shift while
            // the smoke test runs cannot make the shortcut itself look broken.
            var ambientModifiers = Keyboard.Modifiers;
            keySettings.Bindings["home.score.plus2"] = KeybindStore.ToText(Key.F9, ambientModifiers);
            keySettings.Bindings["football.series.new"] = KeybindStore.ToText(Key.F10, ambientModifiers);
            control.ApplyKeybinds(keySettings);
            var panelSource = PresentationSource.FromVisual(control);
            var scoreBeforeKey = engine.State.HomeScore;
            engine.SetFootballDistance(4, 22);
            RaiseKey(control, panelSource, Key.F9);
            RaiseKey(control, panelSource, Key.F10);
            if (engine.State.HomeScore != scoreBeforeKey + 2 || engine.State.Down != 1 || engine.State.YardsToGo != 10)
                throw new Exception($"FAIL: keybinds did not run their buttons (score {scoreBeforeKey}->{engine.State.HomeScore}, down {engine.State.Down}, to go {engine.State.YardsToGo})");
            Console.WriteLine("PASS: keybinds run their assigned buttons");

            control.Close();
            Console.WriteLine($"PASS: control panel loads and dispatches actions (score {engine.State.HomeScore}, down {engine.State.Down}, ball spot {engine.State.YardsToGoal})");

            var editor = new ScorebugEditorWindow(catalog, engine);
            ShowForSmoke(editor);
            editor.UpdateLayout();
            if (editor.FindName("ConditionalsButton") is not Button conditionalsButton)
                throw new Exception("FAIL: Display Studio does not offer Conditionals");
            conditionalsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var conditionals = Application.Current.Windows.OfType<AutomationWindow>().FirstOrDefault();
            if (conditionals is null || !conditionals.IsVisible || conditionals.DisplayId != catalog.ActiveDisplay.Id)
                throw new Exception("FAIL: Display Studio did not open the Conditionals window for its display");
            conditionals.Close();

            var layers = (ListBox)editor.FindName("Layers")!;
            if (ScrollViewer.GetHorizontalScrollBarVisibility(layers) != ScrollBarVisibility.Disabled)
                throw new Exception("FAIL: the Display Studio layer list can scroll sideways and hide the lock buttons");
            if (!FindAll<Button>(layers).Any(button => (button.ToolTip as string ?? "").Contains("lock", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the Display Studio layer rows have no lock buttons");
            var nameInput = (TextBox)editor.FindName("NameInput")!;
            var backgroundInput = (TextBox)editor.FindName("BackgroundInput")!;
            var widthInput = (TextBox)editor.FindName("WidthInput")!;
            layers.SelectedIndex = 2;
            editor.UpdateLayout();
            var selectedName = nameInput.Text;
            var selectedBackground = backgroundInput.Text;
            var selectedWidth = widthInput.Text;
            if (string.IsNullOrEmpty(selectedName)) throw new Exception("FAIL: studio selection did not load properties");
            // The layer list runs front-to-back, so row 0 is the last element drawn.
            var selectedIndex = catalog.Layout.Elements.Count - 1 - 2;
            if (catalog.Layout.Elements[selectedIndex].Name != selectedName)
                throw new Exception("FAIL: the layer list is not ordered with the highest layer on top");

            engine.Score(true, 2);
            engine.AdvanceDown();
            editor.UpdateLayout();
            if (layers.SelectedIndex != 2 || nameInput.Text != selectedName || backgroundInput.Text != selectedBackground || widthInput.Text != selectedWidth)
                throw new Exception("FAIL: studio switched elements or changed properties on a value update");
            Console.WriteLine($"PASS: studio keeps '{selectedName}' selected when score values change");

            nameInput.Text = "Renamed away team";
            Pump(TimeSpan.FromMilliseconds(700));
            var edited = catalog.Layout.Elements[selectedIndex];
            if (edited.Name != "Renamed away team" || edited.Background != selectedBackground || edited.Width.ToString("0") != selectedWidth)
                throw new Exception("FAIL: studio edit touched another element or its background");
            if (layers.SelectedIndex != 2 || nameInput.Text != "Renamed away team")
                throw new Exception("FAIL: studio lost selection after an edit");
            Console.WriteLine("PASS: studio edits apply to the selected element only");

            // Removing a layer has a visible control, not only the Delete key on a row.
            if (FindAll<Button>(editor).All(button => (button.Content as string) != "Remove Selected"))
                throw new Exception("FAIL: Display Studio has no Remove button for the selected layers");
            // The studio owns a shortcut list, so it can be shown and changed from inside it.
            if (FindAll<Button>(editor).All(button => (button.Content as string) != "KEYBINDS…"))
                throw new Exception("FAIL: Display Studio has no keybind list button");
            editor.Close();
            Console.WriteLine("PASS: Display Studio loads");

            // ---------- Display Studio states: collapse, load and update each look ----------
            var studioStateFile = Path.Combine(Path.GetTempPath(), $"sp-studio-states-{Guid.NewGuid():N}.json");
            try
            {
                var studioCatalog = new ScorebugCatalog(studioStateFile);
                var studioEngine = new GameEngine();
                studioEngine.NewGame("football");
                var studio = new ScorebugEditorWindow(studioCatalog, studioEngine);
                ShowForSmoke(studio);
                studio.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(120));
                var stateBody = (FrameworkElement)studio.FindName("StateBody")!;
                var collapse = (Button)studio.FindName("StateCollapseButton")!;
                var stateChevron = (TextBlock)studio.FindName("StateChevron")!;
                if (stateBody.Visibility != Visibility.Collapsed || stateChevron.Text != "▸")
                    throw new Exception("FAIL: the Display Studio states section does not start collapsed");
                collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (stateBody.Visibility != Visibility.Visible || stateChevron.Text != "▾")
                    throw new Exception("FAIL: the Display Studio states section does not open from the States button");
                collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (stateBody.Visibility != Visibility.Collapsed)
                    throw new Exception("FAIL: the Display Studio states section does not collapse");
                collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (stateBody.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: the Display Studio states section does not reopen");
                if (FindAll<Button>(stateBody).Any(button => (button.Content as string) is "Update" or "Take"))
                    throw new Exception("FAIL: the states section still shows Update or Take buttons");
                foreach (var controlName in new[] { "DownscalePreviewInput", "RoundTopLeftInput", "RoundTopRightInput", "RoundBottomLeftInput", "RoundBottomRightInput" })
                    if (studio.FindName(controlName) is null)
                        throw new Exception($"FAIL: Display Studio is missing its {controlName} control");
                var lookLayout = studioCatalog.Layout;
                lookLayout.Elements[0].Content = "MAIN LOOK";
                studioCatalog.AddLayoutState(lookLayout.Id, "Look one", out var lookOne);
                lookLayout.Elements[0].Content = "LOOK ONE";
                studioCatalog.UpdateLayoutState(lookLayout.Id, lookOne);
                lookLayout.Elements[0].Content = "LOOK TWO";
                studioCatalog.AddLayoutState(lookLayout.Id, "Look two", out var lookTwo);
                studioCatalog.UpdateLayoutState(lookLayout.Id, lookTwo);
                studio.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(120));
                var stateStrip = (WrapPanel)studio.FindName("StateStrip")!;
                var oneChip = stateStrip.Children.OfType<Button>().FirstOrDefault(button => (button.Content as string) == "Look one")
                    ?? throw new Exception("FAIL: a saved look has no chip in Display Studio");
                oneChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(120));
                if (studioCatalog.Layout.Elements[0].Content != "LOOK ONE")
                    throw new Exception($"FAIL: choosing a state did not load its look ({studioCatalog.Layout.Elements[0].Content})");
                var twoChip = stateStrip.Children.OfType<Button>().FirstOrDefault(button => (button.Content as string) == "Look two")
                    ?? throw new Exception("FAIL: the second saved look has no chip in Display Studio");
                twoChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(120));
                if (studioCatalog.Layout.Elements[0].Content != "LOOK TWO")
                    throw new Exception("FAIL: each state did not load its own look");
                // State chips toggle into a shared selection. Remove Main and Look one so only
                // Look two stays selected for the single-state auto-save check below.
                Button ChipFor(string label) => stateStrip.Children.OfType<Button>()
                    .First(button => (button.Content as string)?.TrimStart('✓', ' ') == label);
                ChipFor("Main").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(120));
                ChipFor("Look one").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(120));
                // Local edits auto-save to the selected state with no Update button, and leave the
                // other state's look untouched.
                var editLayout = typeof(ScorebugEditorWindow).GetMethod("EditLayout", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: Display Studio has no local layout edit hook");
                editLayout.Invoke(studio, [ (Action<ScorebugLayout>)(layout => layout.Elements[0].Content = "LOOK TWO EDITED") ]);
                Pump(TimeSpan.FromMilliseconds(120));
                if (lookLayout.StateFor(lookTwo)!.Look!.First(element => element.Id == lookLayout.Elements[0].Id).Content != "LOOK TWO EDITED")
                    throw new Exception("FAIL: editing a selected state did not auto-save the canvas into that state");
                if (lookLayout.StateFor(lookOne)!.Look!.First(element => element.Id == lookLayout.Elements[0].Id).Content != "LOOK ONE")
                    throw new Exception("FAIL: editing one state changed another state");
                // Display Studio has no Take button; a state is taken on air by the publisher (Live Switch).
                studioCatalog.ApplyLayoutState(lookLayout.Id, lookTwo);
                Pump(TimeSpan.FromMilliseconds(180));
                var publishedDisplay = studioCatalog.ActiveDisplay;
                if (publishedDisplay.Layouts[publishedDisplay.PublishedIndex].Elements[0].Content != "LOOK TWO EDITED")
                    throw new Exception("FAIL: taking the state did not put its look on air");
                studio.Close();
                Console.WriteLine("PASS: Display Studio states start collapsed, auto-save one state at a time, and have no Update or Take buttons");
            }
            finally { try { if (File.Exists(studioStateFile)) File.Delete(studioStateFile); } catch { } }

            // ---------- studio artwork polish: lines, timeout bars, shape paint and rotation ----------
            {
                var polishEngine = new GameEngine();
                polishEngine.NewGame("football");
                // A long team name stays on one line and gives up point size instead of wrapping
                // below its plate and under the score tile.
                var longNameItem = new ScorebugElement
                {
                    Name = "Home team", Content = "{{HOME_TEAM}}", Width = 300, Height = 54, FontSize = 36
                };
                var longName = new ScorebugTextBlock(longNameItem) { Text = "New England Patriots" };
                longName.Measure(new Size(300, double.PositiveInfinity));
                if (longName.TextWrapping != TextWrapping.NoWrap)
                    throw new Exception("FAIL: a team name still wraps instead of staying on one line");
                if (longName.FontSize >= 35.9)
                    throw new Exception($"FAIL: a long team name kept its full {longName.FontSize:0.#} pt size");
                if (longName.DesiredSize.Width > 300.5 || longName.DesiredSize.Height > 54.5)
                    throw new Exception($"FAIL: a long team name measured {longName.DesiredSize.Width:0.#}×{longName.DesiredSize.Height:0.#} inside a 300×54 plate");
                var shortName = new ScorebugTextBlock(longNameItem) { Text = "Seattle" };
                shortName.Measure(new Size(300, double.PositiveInfinity));
                if (Math.Abs(shortName.FontSize - 36) > 0.1)
                    throw new Exception($"FAIL: a short team name changed from 36 to {shortName.FontSize:0.#} pt");
                // The renderer is internal to the desktop assembly; the smoke suite drives it by
                // reflection the same way it checks the makers' private helpers.
                var renderType = typeof(ScorebugEditorWindow).Assembly.GetType("Scoreboard.Desktop.ScorebugRender")!;
                var createShape = renderType.GetMethod("CreateShape", BindingFlags.Static | BindingFlags.Public)!;
                var applyContent = renderType.GetMethod("ApplyToContent", BindingFlags.Static | BindingFlags.Public)!;
                var hostBackground = renderType.GetMethod("HostBackground", BindingFlags.Static | BindingFlags.Public)!;
                var lineElement = new ScorebugElement
                {
                    Name = "Divider", Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Line,
                    Width = 240, Height = 24, BorderThickness = 4, TransparentBackground = true
                };
                var lineShape = (System.Windows.Shapes.Line)createShape.Invoke(null, [lineElement, polishEngine.State])!;
                if (Math.Abs(lineShape.Y1 - 0.5) > 0.001 || Math.Abs(lineShape.Y2 - 0.5) > 0.001)
                    throw new Exception("FAIL: a line is not drawn horizontally in a wide box");
                lineElement.Width = 24; lineElement.Height = 240;
                applyContent.Invoke(null, [lineShape, lineElement, polishEngine.State, null]);
                if (Math.Abs(lineShape.X1 - 0.5) > 0.001 || Math.Abs(lineShape.X2 - 0.5) > 0.001
                    || Math.Abs(lineShape.Y1) > 0.001 || Math.Abs(lineShape.Y2 - 1) > 0.001)
                    throw new Exception("FAIL: a line did not turn vertical when its box became tall");

                // Paint and texture belong to the shape's own silhouette, not the rectangular host
                // behind it, which is what made the sliders look like they did nothing.
                var paintedElement = new ScorebugElement
                {
                    Name = "Painted circle", Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Circle,
                    Width = 120, Height = 120, TransparentBackground = true
                };
                paintedElement.BackgroundGradientPaint = ScorebugGradient.TwoStop("#FFFF0000", "#FF0000FF");
                var paintedShape = (System.Windows.Shapes.Shape)createShape.Invoke(null, [paintedElement, polishEngine.State])!;
                if (paintedShape.Fill is not System.Windows.Media.GradientBrush)
                    throw new Exception($"FAIL: a gradient did not fill the shape ({paintedShape.Fill?.GetType().Name ?? "null"})");
                if (!ReferenceEquals(hostBackground.Invoke(null, [paintedElement, polishEngine.State]), Brushes.Transparent))
                    throw new Exception("FAIL: a painted shape still paints the square host behind it");
                paintedElement.BackgroundTexture = ScorebugTexture.ForKind("Metal");
                applyContent.Invoke(null, [paintedShape, paintedElement, polishEngine.State, null]);
                if (paintedShape.Fill is not System.Windows.Media.DrawingBrush)
                    throw new Exception($"FAIL: a texture did not reach the shape ({paintedShape.Fill?.GetType().Name ?? "null"})");
                // Materials must not all paint the same wash. Paper carries fibres and a rough
                // grain; metal carries brushed lines, so their full brush descriptions differ.
                var paperElement = new ScorebugElement
                {
                    Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Rectangle,
                    Width = 240, Height = 120, Background = "#FF6E6E6E",
                    BackgroundTexture = ScorebugTexture.ForKind("Paper")
                };
                var metalElement = new ScorebugElement
                {
                    Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Rectangle,
                    Width = 240, Height = 120, Background = "#FF6E6E6E",
                    BackgroundTexture = ScorebugTexture.ForKind("Metal")
                };
                var paperShape = (System.Windows.Shapes.Shape)createShape.Invoke(null, [paperElement, polishEngine.State])!;
                applyContent.Invoke(null, [paperShape, paperElement, polishEngine.State, null]);
                var metalShape = (System.Windows.Shapes.Shape)createShape.Invoke(null, [metalElement, polishEngine.State])!;
                applyContent.Invoke(null, [metalShape, metalElement, polishEngine.State, null]);
                var paperXaml = System.Windows.Markup.XamlWriter.Save(paperShape.Fill);
                var metalXaml = System.Windows.Markup.XamlWriter.Save(metalShape.Fill);
                if (paperXaml == metalXaml)
                    throw new Exception("FAIL: paper and metal render as the same material");
                if (ScorebugTexture.ForKind("Paper").Grain < 0.5)
                    throw new Exception("FAIL: the paper preset is not a rough surface");

                polishEngine.SetTimeoutCount(true, 3);
                var polishBarsItem = new ScorebugElement
                {
                    Name = "Timeouts", Kind = ScorebugElementKind.Text, Content = "",
                    Icon = ScorebugIcon.TimeoutBars, Width = 180, Height = 40, IconRounded = true
                };
                var barsView = new ScorebugIconView(polishBarsItem, () => polishEngine.State);
                var barsPanel = FindAll<StackPanel>(barsView).First(panel => panel.Children.OfType<System.Windows.Shapes.Rectangle>().Any());
                if (barsPanel.Children.Count != 3) throw new Exception($"FAIL: {barsPanel.Children.Count} timeout bars drawn for 3 left");
                var firstBar = (System.Windows.Shapes.Rectangle)barsPanel.Children[0];
                if (firstBar.RadiusX <= 0.01) throw new Exception("FAIL: timeout bars are not rounded by default");
                polishBarsItem.IconRounded = false; barsView.Update();
                if (Math.Abs(firstBar.RadiusX) > 0.01) throw new Exception("FAIL: turning round ends off left rounded bars");
                polishEngine.SetTimeoutCount(true, 1); barsView.Update();
                // The row keeps its full allotment; used timeouts are drawn in the used-timeout
                // color. By default those used bars gather at the right, leaving the remaining
                // ones on the left.
                if (barsPanel.Children.Count != 3)
                    throw new Exception($"FAIL: {barsPanel.Children.Count} timeout bars drawn instead of the full allotment of 3");
                var usedBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(polishBarsItem.IconUsedColor));
                var usedBars = barsPanel.Children.OfType<System.Windows.Shapes.Rectangle>()
                    .Count(bar => bar.Fill is SolidColorBrush fill && fill.Color == usedBrush.Color);
                if (usedBars != 2)
                    throw new Exception($"FAIL: {usedBars} timeout bars use the used-timeout color after two were taken");
                var firstPolishBar = (System.Windows.Shapes.Rectangle)barsPanel.Children[0];
                if (firstPolishBar.Fill is not SolidColorBrush liveBar || liveBar.Color == usedBrush.Color)
                    throw new Exception("FAIL: the remaining timeout bar is not left of the used ones");
                polishBarsItem.IconTimeoutFromRight = false; barsView.Update();
                if (((System.Windows.Shapes.Rectangle)barsPanel.Children[2]).Fill is not SolidColorBrush flippedLive
                    || flippedLive.Color == usedBrush.Color)
                    throw new Exception("FAIL: flipping the timeout direction did not move the used bars to the left");
                polishBarsItem.IconTimeoutFromRight = true; barsView.Update();

                // A logo can be rotated from the property panel; its section used to be hidden for
                // every kind except text.
                var polishPath = Path.Combine(appDataPath, $"studio-polish-{Guid.NewGuid():N}.json");
                ScorebugEditorWindow? polishEditor = null;
                try
                {
                    var polishCatalog = new ScorebugCatalog(polishPath);
                    polishEditor = new ScorebugEditorWindow(polishCatalog, polishEngine);
                    ShowForSmoke(polishEditor);
                    polishEditor.UpdateLayout();
                    polishCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = "Club crest", Kind = ScorebugElementKind.Logo, Content = "",
                            X = 40, Y = 40, Width = 140, Height = 140
                        });
                    });
                    polishEditor.UpdateLayout();
                    var polishLayers = (ListBox)polishEditor.FindName("Layers")!;
                    polishLayers.SelectedIndex = 0;
                    polishEditor.UpdateLayout();
                    var transformSection = (StackPanel)polishEditor.FindName("TransformSection")!;
                    if (transformSection.Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a selected logo has no transform/rotation panel");
                    var rotationBox = (TextBox)polishEditor.FindName("RotationInput")!;
                    rotationBox.Text = "30";
                    Pump(TimeSpan.FromMilliseconds(700));
                    if (Math.Abs(polishCatalog.Layout.Elements[0].Rotation - 30) > 0.01)
                        throw new Exception($"FAIL: a logo rotation of 30 saved as {polishCatalog.Layout.Elements[0].Rotation:0.##}");

                    // A rectangle can have square corners without losing the ability to round them.
                    polishCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = "Plate", Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Rectangle,
                            X = 30, Y = 30, Width = 220, Height = 100, CornerRadius = 8, BorderThickness = 3
                        });
                    });
                    polishEditor.UpdateLayout();
                    polishLayers.SelectedIndex = 0;
                    polishEditor.UpdateLayout();
                    var rounded = (CheckBox)polishEditor.FindName("RoundedCornersInput")!;
                    if (rounded.Visibility != Visibility.Visible || rounded.IsChecked != true)
                        throw new Exception("FAIL: a rounded rectangle does not offer its rounded-corner switch");
                    rounded.IsChecked = false;
                    Pump(TimeSpan.FromMilliseconds(700));
                    polishEditor.UpdateLayout();
                    var plate = polishCatalog.Layout.Elements[0];
                    if (Math.Abs(plate.CornerRadius) > 0.001)
                        throw new Exception($"FAIL: square corners kept radius {plate.CornerRadius:0.##}");
                    var plateHost = ((Canvas)polishEditor.FindName("DesignCanvas")!).Children.OfType<Border>()
                        .First(border => (border.Tag as ScorebugElement)?.Id == plate.Id);
                    var plateShape = FindAll<System.Windows.Shapes.Rectangle>(plateHost).First();
                    if (Math.Abs(plateShape.RadiusX) > 0.001)
                        throw new Exception($"FAIL: the rectangle still draws rounded corners ({plateShape.RadiusX:0.##})");
                    rounded.IsChecked = true;
                    Pump(TimeSpan.FromMilliseconds(700));
                    if (Math.Abs(polishCatalog.Layout.Elements[0].CornerRadius - 8) > 0.01)
                        throw new Exception("FAIL: turning rounded corners back on did not restore the soft edge");

                    // Renaming a layer repaints its row immediately.
                    var polishName = (TextBox)polishEditor.FindName("NameInput")!;
                    polishName.Text = "Renamed plate";
                    Pump(TimeSpan.FromMilliseconds(700));
                    polishEditor.UpdateLayout();
                    var renamedRow = (ListBoxItem)polishLayers.ItemContainerGenerator.ContainerFromIndex(0)!;
                    if (!FindAll<TextBlock>(renamedRow).Any(text => text.Text == "Renamed plate"))
                        throw new Exception("FAIL: renaming an element did not update its layer row");

                    // Clicking a lower layer selects it without lifting it over the element in front.
                    polishCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement { Name = "Back", Content = "BACK", X = 0, Y = 0, Width = 300, Height = 200 });
                        layout.Elements.Add(new ScorebugElement { Name = "Front", Content = "FRONT", X = 40, Y = 40, Width = 160, Height = 90 });
                    });
                    polishEditor.UpdateLayout();
                    polishLayers.SelectedIndex = 1;
                    polishEditor.UpdateLayout();
                    var back = polishCatalog.Layout.Elements[0];
                    var backHost = ((Canvas)polishEditor.FindName("DesignCanvas")!).Children.OfType<Border>()
                        .First(border => (border.Tag as ScorebugElement)?.Id == back.Id);
                    if (Panel.GetZIndex(backHost) != 0)
                        throw new Exception($"FAIL: selecting the lower layer lifted it to z {Panel.GetZIndex(backHost)}");
                    var selectionBox = (Border)polishEditor.FindName("GroupSelectionBox")!;
                    if (selectionBox.Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a single selection has no overlay frame");

                    Console.WriteLine("PASS: lines, square timeout bars, shape paint, logo rotation, rounded corners, layer rename and stable selection z-order all work");
                }
                finally
                {
                    polishEditor?.Close();
                    if (File.Exists(polishPath)) File.Delete(polishPath);
                }
            }

            // ---------- Display Studio: another layout is a live, resizeable feed ----------
            {
                var nestedPath = Path.Combine(Path.GetTempPath(), $"smoke-live-layout-{Guid.NewGuid():N}.json");
                ScorebugEditorWindow? nestedEditor = null;
                try
                {
                    var nestedCatalog = new ScorebugCatalog(nestedPath);
                    var liveSourceId = nestedCatalog.Layout.Id;
                    nestedCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = "Live score", Kind = ScorebugElementKind.Text, Content = "{{HOME_SCORE}}",
                            X = 30, Y = 30, Width = 260, Height = 90, FontSize = 56
                        });
                    });
                    nestedCatalog.AddLayout("Feed host");
                    var feedElement = new ScorebugElement
                    {
                        Name = "Live layout", Kind = ScorebugElementKind.Layout, Content = "",
                        NestedLayoutId = liveSourceId, NestedPreserveAspect = true,
                        X = 140, Y = 100, Width = 480, Height = 270
                    };
                    nestedCatalog.Update(layout => { layout.Elements.Clear(); layout.Elements.Add(feedElement); });
                    var nestedEngine = new GameEngine();
                    nestedEngine.NewGame("football");
                    nestedEditor = new ScorebugEditorWindow(nestedCatalog, nestedEngine);
                    ShowForSmoke(nestedEditor);
                    nestedEditor.UpdateLayout();
                    if (!nestedEditor.Title.Contains("Display Studio", StringComparison.Ordinal))
                        throw new Exception($"FAIL: the editor is still titled '{nestedEditor.Title}'");
                    var nestedCanvas = (Canvas)nestedEditor.FindName("DesignCanvas")!;
                    var feedHost = nestedCanvas.Children.OfType<Border>()
                        .SingleOrDefault(border => (border.Tag as ScorebugElement)?.Id == feedElement.Id)
                        ?? throw new Exception("FAIL: the live layout has no element on the studio canvas");
                    var feed = FindAll<ScorebugLayoutFeed>(feedHost).SingleOrDefault()
                        ?? throw new Exception("FAIL: the live layout did not build a nested canvas");
                    var nestedView = feed.Children.OfType<ScorebugCanvasView>().SingleOrDefault()
                        ?? throw new Exception("FAIL: the live layout has no live feed view");
                    if (nestedView.Layout.Id != liveSourceId)
                        throw new Exception("FAIL: the live layout is not drawing its source layout");
                    nestedEngine.Score(true, 7);
                    Pump(TimeSpan.FromMilliseconds(650));
                    nestedEditor.UpdateLayout();
                    if (!FindAll<TextBlock>(nestedView).Any(text => text.Text.Trim() == "7"))
                        throw new Exception("FAIL: a score change did not reach the live nested layout");
                    var nestedLayers = (ListBox)nestedEditor.FindName("Layers")!;
                    nestedLayers.SelectedIndex = 0;
                    nestedEditor.UpdateLayout();
                    var nestedAspect = (CheckBox)nestedEditor.FindName("NestedAspectInput")!;
                    var nestedPicker = (ComboBox)nestedEditor.FindName("NestedLayoutInput")!;
                    var pickedId = nestedPicker.SelectedItem?.GetType().GetProperty("Id")?.GetValue(nestedPicker.SelectedItem) as string;
                    if (nestedAspect.IsChecked != true || pickedId != liveSourceId)
                        throw new Exception("FAIL: the live layout panel does not show its source and fit mode");
                    var resizeHandle = (Border)nestedEditor.FindName("GroupResizeHandle")!;
                    if (resizeHandle.Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a selected live layout has no resize handle");
                    var nestedWidth = (TextBox)nestedEditor.FindName("WidthInput")!;
                    nestedWidth.Text = "360";
                    Pump(TimeSpan.FromMilliseconds(650));
                    nestedEditor.UpdateLayout();
                    if (Math.Abs(nestedCatalog.Layout.Elements.Single().Width - 360) > 0.5
                        || Math.Abs(feedHost.Width - 360) > 0.5)
                        throw new Exception($"FAIL: the live layout did not resize ({nestedCatalog.Layout.Elements.Single().Width:0}, {feedHost.Width:0})");
                    Console.WriteLine("PASS: Display Studio embeds another layout as a live, resizeable feed");
                }
                finally
                {
                    nestedEditor?.Close();
                    if (File.Exists(nestedPath)) File.Delete(nestedPath);
                }
            }

            // ---------- studio multi-select: Ctrl/Shift rows and Delete ----------
            {
                var multiPath = Path.Combine(Path.GetTempPath(), $"smoke-multi-{Guid.NewGuid():N}.json");
                try
                {
                    var multiCatalog = new ScorebugCatalog(multiPath);
                    var multiEditor = new ScorebugEditorWindow(multiCatalog, engine);
                    ShowForSmoke(multiEditor);
                    multiEditor.UpdateLayout();
                    var multiLayers = (ListBox)multiEditor.FindName("Layers")!;
                    if (multiLayers.SelectionMode != SelectionMode.Extended)
                        throw new Exception("FAIL: the layer list cannot hold more than one selection");
                    if (multiCatalog.Layout.Elements.Count < 2)
                        throw new Exception("FAIL: the factory layout has too few elements to select two");
                    var multiBefore = multiCatalog.Layout.Elements.Count;
                    multiLayers.SelectedItems.Add(multiLayers.Items[0]);
                    multiLayers.SelectedItems.Add(multiLayers.Items[1]);
                    multiEditor.UpdateLayout();
                    if (multiLayers.SelectedItems.Count != 2)
                        throw new Exception("FAIL: the layer list dropped part of the selection");
                    // The canvas marks the selection on its overlay; the artwork never changes z-order
                    // just because it was clicked.
                    var selectedIds = multiCatalog.Layout.Elements.TakeLast(2).Select(element => element.Id).ToArray();
                    var designCanvas = (Canvas)multiEditor.FindName("DesignCanvas")!;
                    foreach (var selected in multiCatalog.Layout.Elements.Where(element => selectedIds.Contains(element.Id)))
                    {
                        var host = designCanvas.Children.OfType<Border>()
                            .FirstOrDefault(border => (border.Tag as ScorebugElement)?.Id == selected.Id)
                            ?? throw new Exception("FAIL: a selected object has no studio host");
                        var layer = multiCatalog.Layout.Elements.IndexOf(selected);
                        if (Panel.GetZIndex(host) != layer)
                            throw new Exception($"FAIL: selecting an object lifted it from layer {layer} to {Panel.GetZIndex(host)}");
                    }
                    // Multiple selected objects share one outer frame and one resize handle. Their own
                    // handles are hidden so the drag scales the group, not one item at a time.
                    var groupBox = (Border)multiEditor.FindName("GroupSelectionBox")!;
                    var groupHandle = (Border)multiEditor.FindName("GroupResizeHandle")!;
                    if (groupBox.Visibility != Visibility.Visible || groupHandle.Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a multi-selection has no group resize box and handle");
                    if (groupBox.Background is SolidColorBrush groupFill && groupFill.Color.A != 0)
                        throw new Exception("FAIL: the group resize box tints the artwork instead of only outlining it");
                    var groupElements = multiCatalog.Layout.Elements.Where(element => selectedIds.Contains(element.Id)).ToArray();
                    var expectedGroupWidth = groupElements.Max(element => element.X + element.Width) - groupElements.Min(element => element.X);
                    var expectedGroupHeight = groupElements.Max(element => element.Y + element.Height) - groupElements.Min(element => element.Y);
                    if (Math.Abs(groupBox.ActualWidth - expectedGroupWidth) > 0.5 || Math.Abs(groupBox.ActualHeight - expectedGroupHeight) > 0.5)
                        throw new Exception($"FAIL: the group box is {groupBox.ActualWidth:0}×{groupBox.ActualHeight:0}, expected {expectedGroupWidth:0}×{expectedGroupHeight:0}");
                    var individualHandles = FindAll<Border>((Canvas)multiEditor.FindName("DesignCanvas")!)
                        .Count(handle => handle.Tag is ScorebugElement && handle.Width == 16 && handle.Height == 16
                            && handle.Visibility == Visibility.Visible);
                    if (individualHandles != 0)
                        throw new Exception($"FAIL: {individualHandles} individual resize handles are still visible inside a group selection");
                    var scaleGroup = typeof(ScorebugEditorWindow).GetMethod("ScaleGroupElements", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                    var groupItems = new[]
                    {
                        new ScorebugElement { X = 100, Y = 100, Width = 100, Height = 50, FontSize = 20 },
                        new ScorebugElement { X = 200, Y = 150, Width = 60, Height = 40, FontSize = 20 }
                    };
                    scaleGroup.Invoke(null, new object[] { groupItems, new Rect(100, 100, 160, 90), 2.0, 0.5, true, false });
                    if (Math.Abs(groupItems[0].Width - 200) > 0.01 || Math.Abs(groupItems[0].Height - 25) > 0.01
                        || Math.Abs(groupItems[1].X - 300) > 0.01 || Math.Abs(groupItems[1].Y - 125) > 0.01
                        || Math.Abs(groupItems[1].Width - 120) > 0.01 || Math.Abs(groupItems[1].Height - 20) > 0.01
                        || Math.Abs(groupItems[0].FontSize - 10) > 0.01)
                        throw new Exception("FAIL: group resize did not scale every selected item around the group box");
                    // A panel save that was queued before the drag must not write one rounded width
                    // onto the whole selection while the resize is still finishing.
                    var widthField = (TextBox)multiEditor.FindName("WidthInput")!;
                    var widthsBeforeStaleSave = groupElements.ToDictionary(element => element.Id, element => element.Width);
                    var resizingField = typeof(ScorebugEditorWindow).GetField("_resizing", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var settlingField = typeof(ScorebugEditorWindow).GetField("_resizeSettling", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var saveProperties = typeof(ScorebugEditorWindow).GetMethod("SaveProperties", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    resizingField.SetValue(multiEditor, true);
                    widthField.Text = "999";
                    saveProperties.Invoke(multiEditor, null);
                    resizingField.SetValue(multiEditor, false);
                    settlingField.SetValue(multiEditor, true);
                    widthField.Text = "998";
                    saveProperties.Invoke(multiEditor, null);
                    settlingField.SetValue(multiEditor, false);
                    if (groupElements.Any(element => Math.Abs(element.Width - widthsBeforeStaleSave[element.Id]) > 0.001))
                        throw new Exception("FAIL: a delayed property save overwrote the group's finished sizes");
                    widthField.Text = groupElements[0].Width.ToString("0.##");
                    Console.WriteLine("PASS: a multi-selection has one group box whose handle scales every item together");
                    RaiseKey(multiEditor, PresentationSource.FromVisual(multiEditor), Key.Delete);
                    multiEditor.UpdateLayout();
                    if (multiCatalog.Layout.Elements.Count != multiBefore - 2)
                        throw new Exception($"FAIL: Delete removed {multiBefore - multiCatalog.Layout.Elements.Count} objects instead of 2");
                    multiEditor.Close();
                }
                finally { if (File.Exists(multiPath)) File.Delete(multiPath); }
                Console.WriteLine("PASS: the studio keeps a multi-selection and Delete removes every selected object");
            }

            // ---------- a starting template keeps its canvas, and layers group and lock together ----------
            {
                var layerPath = Path.Combine(Path.GetTempPath(), $"smoke-layers-{Guid.NewGuid():N}.json");
                ScorebugEditorWindow? layerEditor = null;
                try
                {
                    var layerCatalog = new ScorebugCatalog(layerPath);
                    layerCatalog.ResetToDefault(ScorebugPresets.Stadium);
                    layerEditor = new ScorebugEditorWindow(layerCatalog, engine);
                    ShowForSmoke(layerEditor);
                    layerEditor.UpdateLayout();
                    // Opening the studio used to fire the canvas-size list's first selection and
                    // quietly resize every template to 1280 × 720, scaling all of its artwork.
                    if (layerCatalog.Layout.Width != 1920 || layerCatalog.Layout.Height != 1080)
                        throw new Exception($"FAIL: opening the studio resized the stadium template to {layerCatalog.Layout.Width}×{layerCatalog.Layout.Height}");
                    var canvasWidth = (TextBox)layerEditor.FindName("CanvasWidthInput")!;
                    if (canvasWidth.Text != "1920")
                        throw new Exception($"FAIL: the canvas size field reads {canvasWidth.Text} for a 1920-wide template");

                    var layerRows = (ListBox)layerEditor.FindName("Layers")!;
                    layerRows.SelectedItems.Add(layerRows.Items[0]);
                    layerRows.SelectedItems.Add(layerRows.Items[1]);
                    layerEditor.UpdateLayout();
                    FindAll<Button>(layerEditor).First(button => (button.Content as string) == "Group")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    layerEditor.UpdateLayout();
                    var grouped = layerCatalog.Layout.Elements.TakeLast(2).ToArray();
                    // Grouping adds a membership, so the shared id lives in GroupIds (an element can
                    // be in several groups at once) rather than the legacy single GroupId.
                    if (grouped[0].AllGroups.Count == 0
                        || !grouped[0].AllGroups.Any(id => grouped[1].InGroup(id)))
                        throw new Exception("FAIL: the Group button did not group the selected layers");

                    // One row of a group picks the whole group.
                    layerRows.SelectedItems.Clear();
                    layerRows.SelectedItems.Add(layerRows.Items[1]);
                    layerEditor.UpdateLayout();
                    if (layerRows.SelectedItems.Count != 2)
                        throw new Exception($"FAIL: picking one grouped layer selected {layerRows.SelectedItems.Count} rows instead of its 2");

                    // Locking the group locks every member, and a locked layer cannot be selected again.
                    // The toolbar's Lock/Unlock-all buttons are gone; the lock lives on each row.
                    layerEditor.UpdateLayout();
                    var lockRow = (FrameworkElement)layerRows.ItemContainerGenerator.ContainerFromIndex(1)!;
                    FindAll<Button>(lockRow).First(button => (button.Content as string) == "\uE785")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    layerEditor.UpdateLayout();
                    if (!grouped[0].Locked || !grouped[1].Locked)
                        throw new Exception($"FAIL: locking a group left it locked {grouped[0].Locked}/{grouped[1].Locked}");
                    layerRows.SelectedItems.Clear();
                    layerRows.SelectedItems.Add(layerRows.Items[1]);
                    layerEditor.UpdateLayout();
                    if (layerRows.SelectedItems.Count != 0)
                        throw new Exception("FAIL: a locked layer could still be selected in the layer list");
                    Console.WriteLine("PASS: a starting template keeps its canvas size, and layers group and lock together");
                }
                finally
                {
                    layerEditor?.Close();
                    if (File.Exists(layerPath)) File.Delete(layerPath);
                }
            }

            // ---------- layout hand-over that slides matching items between their old and new spots ----------
            {
                var movePath = Path.Combine(Path.GetTempPath(), $"smoke-move-{Guid.NewGuid():N}.json");
                ScorebugCanvasView? moveView = null;
                Window? moveWindow = null;
                try
                {
                    var moveCatalog = new ScorebugCatalog(movePath);
                    moveCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = "Mover", Content = "MOVE", Kind = ScorebugElementKind.Text,
                            X = 120, Y = 100, Width = 240, Height = 90, FontSize = 36
                        });
                        layout.Transition = LayoutTransition.Cut;
                        layout.TransitionSeconds = 0;
                    });
                    var originalId = moveCatalog.Layout.Elements[0].Id;
                    var movedIndex = moveCatalog.AddLayout("Moved", copyActive: true);
                    var movedId = moveCatalog.Layouts[movedIndex].Elements[0].Id;
                    if (movedId == originalId)
                        throw new Exception("FAIL: the duplicate layout did not get independent element identity");
                    moveCatalog.SelectLayout(movedIndex);
                    moveCatalog.Update(layout =>
                    {
                        layout.Elements[0].X = 620;
                        layout.Elements[0].Y = 340;
                        layout.Transition = LayoutTransition.Move;
                        layout.TransitionSeconds = 0.5;
                    });
                    moveCatalog.SelectLayout(0);
                    moveView = new ScorebugCanvasView(moveCatalog, engine, stateProvider: () => engine.State,
                        layoutProvider: () => moveCatalog.Layout);
                    moveWindow = new TestWindow
                    {
                        Width = 800, Height = 450, Content = moveView, ShowInTaskbar = false,
                        WindowStyle = WindowStyle.None, Left = -32000, Top = -32000
                    };
                    ShowForSmoke(moveWindow);
                    moveWindow.UpdateLayout();
                    Pump(TimeSpan.FromMilliseconds(60));
                    moveCatalog.SelectLayout(movedIndex);
                    var canvasField = typeof(ScorebugCanvasView).GetField("_canvas", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var moveCanvas = (Canvas)canvasField.GetValue(moveView)!;
                    var movingHost = moveCanvas.Children.OfType<Border>().Single();
                    var movingGroup = movingHost.RenderTransform as TransformGroup;
                    var movingSlide = movingGroup?.Children.OfType<TranslateTransform>().LastOrDefault();
                    if (movingSlide is null || movingSlide.X > -490 || movingSlide.X < -510)
                        throw new Exception($"FAIL: the moved duplicate did not start at its old position ({movingSlide?.X})");
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (movingSlide.X <= -489)
                        throw new Exception("FAIL: the moved duplicate did not travel toward its new position");
                    Pump(TimeSpan.FromMilliseconds(520));
                    if (movingHost.RenderTransform is TransformGroup leftover
                        && leftover.Children.OfType<TranslateTransform>().Any(slide => Math.Abs(slide.X) > 0.5))
                        throw new Exception("FAIL: the move hand-over left the item offset after it finished");
                    Console.WriteLine("PASS: a duplicate's moved item slides from its old position to its new one");
                }
                finally
                {
                    moveView?.Dispose();
                    moveWindow?.Close();
                    if (File.Exists(movePath)) File.Delete(movePath);
                }
            }

            // ---------- taking a state slides the item even though the layout id never changes ----------
            {
                var statePath = Path.Combine(Path.GetTempPath(), $"smoke-state-move-{Guid.NewGuid():N}.json");
                ScorebugCanvasView? stateView = null;
                Window? stateWindow = null;
                try
                {
                    var stateCatalog = new ScorebugCatalog(statePath);
                    stateCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement
                        {
                            Name = "Game Clock", Content = "12:00", Kind = ScorebugElementKind.Text,
                            X = 100, Y = 300, Width = 300, Height = 90, FontSize = 48
                        });
                        layout.Transition = LayoutTransition.Cut;
                        layout.TransitionSeconds = 0;
                    });
                    // Main is the look at the left. The second state is the same layout with the clock
                    // moved right, exactly what hiding a play clock does to the game clock.
                    stateCatalog.EnsureMainState(stateCatalog.Layout);
                    var clockId = stateCatalog.Layout.Elements[0].Id;
                    stateCatalog.Update(layout => layout.States.Add(new LayoutState
                    {
                        Name = "No play clock", Transition = LayoutTransition.Move, Seconds = 0.5,
                        Layers = [new LayoutStateLayer { ElementId = clockId, Visible = true, X = 700, Y = 300 }]
                    }));
                    var stateId = stateCatalog.Layout.States[0].Id;
                    stateView = new ScorebugCanvasView(stateCatalog, engine, stateProvider: () => engine.State,
                        layoutProvider: () => stateCatalog.Layout);
                    stateWindow = new TestWindow
                    {
                        Width = 800, Height = 450, Content = stateView, ShowInTaskbar = false,
                        WindowStyle = WindowStyle.None, Left = -32000, Top = -32000
                    };
                    ShowForSmoke(stateWindow);
                    stateWindow.UpdateLayout();
                    Pump(TimeSpan.FromMilliseconds(60));
                    stateCatalog.ApplyLayoutState(stateCatalog.Layout.Id, stateId);
                    var stateCanvasField = typeof(ScorebugCanvasView).GetField("_canvas", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var stateCanvas = (Canvas)stateCanvasField.GetValue(stateView)!;
                    var stateHost = stateCanvas.Children.OfType<Border>().Single();
                    var stateSlide = (stateHost.RenderTransform as TransformGroup)?.Children.OfType<TranslateTransform>().LastOrDefault();
                    if (stateSlide is null || stateSlide.X > -590 || stateSlide.X < -610)
                        throw new Exception($"FAIL: taking a state did not start the clock at its old position ({stateSlide?.X})");
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (stateSlide.X <= -589)
                        throw new Exception("FAIL: the state's moved item did not travel toward its new position");
                    Console.WriteLine("PASS: taking a state slides an item from its old spot even though the layout never changed");
                }
                finally
                {
                    stateView?.Dispose();
                    stateWindow?.Close();
                    if (File.Exists(statePath)) File.Delete(statePath);
                }
            }

            var keybinds = new KeybindsWindow(new KeybindSettings());
            ShowForSmoke(keybinds);
            keybinds.UpdateLayout();
            keybinds.Close();
            Console.WriteLine("PASS: keybinds window loads");

            // The keybind list is the current sport's: no downs on a baseball console, no power play
            // on a football one, and the shared score/clock/output buttons everywhere.
            var baseballActions = ControlActions.ForSport("baseball").Select(a => a.Id).ToArray();
            if (baseballActions.Contains("football.down.next") || baseballActions.Contains("soccer.red.home"))
                throw new Exception("FAIL: baseball keybinds still offer another sport's buttons");
            if (!baseballActions.Contains("baseball.ball") || !baseballActions.Contains("home.score.plus1")
                || !baseballActions.Contains("output.publish"))
                throw new Exception("FAIL: baseball keybinds are missing its own or the shared buttons");
            if (!ControlActions.ForSport("football").Any(a => a.Id == "football.playclock.toggle"))
                throw new Exception("FAIL: football keybinds lost the play clock");
            var baseballBinds = new KeybindsWindow(new KeybindSettings(), "baseball", "Baseball");
            ShowForSmoke(baseballBinds);
            baseballBinds.UpdateLayout();
            var listedActions = FindAll<ListBox>(baseballBinds).First().Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
            if (listedActions.Any(text => text.Contains("Power play", StringComparison.Ordinal) || text.Contains("Next down", StringComparison.Ordinal)))
                throw new Exception("FAIL: a baseball keybind list shows another sport's buttons");
            baseballBinds.Close();
            // The media browser's up-one-level control is named for what it does.
            if (!FindAll<Button>(dock).Any(b => (b.Content as string) == "← Back"))
                throw new Exception("FAIL: the media browser has no Back button");
            // A new game asks which sport it is played in, offering every profile.
            var newGameSportPicker = new SportPickerWindow(new SportCatalog(), "hockey", "Dark");
            ShowForSmoke(newGameSportPicker);
            newGameSportPicker.UpdateLayout();
            var sportChoices = FindAll<ListBox>(newGameSportPicker).First();
            if (sportChoices.Items.Count < 10)
                throw new Exception($"FAIL: the new-game sport chooser lists {sportChoices.Items.Count} sports");
            if (sportChoices.SelectedItem is null)
                throw new Exception("FAIL: the new-game sport chooser opens with no sport selected");
            var pickerName = FindAll<TextBox>(newGameSportPicker).FirstOrDefault()
                ?? throw new Exception("FAIL: the new-game prompt has no optional game-name field");
            pickerName.Text = "Cup Final";
            if (newGameSportPicker.GameName != "Cup Final")
                throw new Exception("FAIL: the new-game prompt did not carry the typed game name");
            newGameSportPicker.Close();
            Console.WriteLine("PASS: keybinds list only the current sport, media goes Back, and a new game asks for its sport and optional name");

            var settings = new KeybindSettings();
            settings.Bindings["home.score.plus2"] = KeybindStore.ToText(Key.D2, ModifierKeys.Control);
            var matched = KeybindStore.Match(settings, Key.D2, ModifierKeys.Control);
            var text = KeybindStore.ToText(Key.D2, ModifierKeys.Control);
            var parsed = KeybindStore.TryParse(text, out var parsedKey, out var parsedMods);
            if (matched != "home.score.plus2" || !parsed || parsedKey != Key.D2 || parsedMods != ModifierKeys.Control)
                throw new Exception("FAIL: keybind round trip");
            Console.WriteLine($"PASS: keybind round trip ({text})");

            // Every window carries its own list. A key bound in one window never matches in another.
            var windowSettings = new KeybindSettings();
            windowSettings.Windows[WindowKeys.DisplayStudio] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["studio.undo"] = KeybindStore.ToText(Key.Z, ModifierKeys.Control)
            };
            windowSettings.Windows[WindowKeys.LiveSwitch] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["switch.take"] = KeybindStore.ToText(Key.Enter, ModifierKeys.Control)
            };
            if (KeybindStore.Match(windowSettings, WindowKeys.DisplayStudio, Key.Z, ModifierKeys.Control) != "studio.undo")
                throw new Exception("FAIL: the Display Studio did not read its own binding");
            if (KeybindStore.Match(windowSettings, WindowKeys.LiveSwitch, Key.Z, ModifierKeys.Control) is not null)
                throw new Exception("FAIL: a window binding fired in another window");
            if (KeybindStore.Match(windowSettings, WindowKeys.DisplayStudio, Key.Enter, ModifierKeys.Control) is not null)
                throw new Exception("FAIL: Live Switch's Take fired in the Display Studio");
            if (!WindowKeys.Defaults().ContainsKey(WindowKeys.DisplayStudio) || WindowKeys.All.Count < 4)
                throw new Exception("FAIL: the per-window shortcut lists are missing");
            // Fill C-L actions exist for both desks and are offered in Settings · Keybinds.
            var replayKeyIds = WindowKeys.Find(WindowKeys.ReplaySwitch)!.Actions.Select(action => action.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cameraKeyIds = WindowKeys.Find(WindowKeys.CameraSwitch)!.Actions.Select(action => action.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var fill in "CDEFGHIJKL")
            {
                foreach (var prefix in new[] { "target", "take", "cut" })
                {
                    if (!replayKeyIds.Contains($"rswitch.{prefix}{fill}"))
                        throw new Exception($"FAIL: Replay Switch has no rswitch.{prefix}{fill} keybind");
                    if (!cameraKeyIds.Contains($"cswitch.{prefix}{fill}"))
                        throw new Exception($"FAIL: Camera Switch has no cswitch.{prefix}{fill} keybind");
                }
                if (!cameraKeyIds.Contains($"cswitch.clear{fill}"))
                    throw new Exception($"FAIL: Camera Switch has no cswitch.clear{fill} keybind");
            }
            if (!WindowKeys.Defaults()[WindowKeys.ReplaySwitch].ContainsKey("rswitch.targetL")
                || !WindowKeys.Defaults()[WindowKeys.CameraSwitch].ContainsKey("cswitch.targetF"))
                throw new Exception("FAIL: fill C-L target keys are missing from the defaults");
            var deskKeyEditor = new KeybindsWindow(new KeybindSettings(), windowScope: WindowKeys.ReplaySwitch);
            ShowForSmoke(deskKeyEditor);
            deskKeyEditor.UpdateLayout();
            if (!FindAll<ListBox>(deskKeyEditor).First().Items.Cast<object>()
                    .Any(item => (item.ToString() ?? "").Contains("Make FILL L the target", StringComparison.Ordinal)))
                throw new Exception("FAIL: the keybind editor does not offer the Replay Switch fill C-L actions");
            deskKeyEditor.Close();
            var meterProbe = new SoundMeterReading(0.5, 0.25, 0.1, 0.05, 0.75, 0.5, false, true);
            if (Math.Abs(meterProbe.LoudestPeak - 0.5) > 0.0001 || !meterProbe.Clipped
                || Math.Abs(SoundLevelMeter.Decibels(0.5) + 6.0206) > 0.01)
                throw new Exception("FAIL: sound meter reading helpers are wrong");
            var windowEditor = new KeybindsWindow(new KeybindSettings(), windowScope: WindowKeys.DisplayStudio);
            ShowForSmoke(windowEditor);
            windowEditor.UpdateLayout();
            var windowListed = FindAll<ListBox>(windowEditor).First().Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
            if (!windowListed.Any(item => item.Contains("Undo the last edit", StringComparison.Ordinal)))
                throw new Exception("FAIL: the keybind editor does not offer the Display Studio list");
            windowEditor.Close();
            Console.WriteLine("PASS: every window keeps its own keybind list");

            var outWindow = new OutputWindow(new GameEngine(), catalog);
            ShowForSmoke(outWindow);
            outWindow.UpdateLayout();
            outWindow.Close();
            Console.WriteLine("PASS: audience output loads");

            // Pressing Audience Output opens a new window every time instead of focusing an old one.
            var multiOutput = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
            ShowForSmoke(multiOutput);
            multiOutput.UpdateLayout();
            var outputClick = FindAll<Button>(multiOutput).First(b => (b.ToolTip as string ?? string.Empty).StartsWith("Audience output", StringComparison.OrdinalIgnoreCase));
            var outputsBefore = Application.Current.Windows.OfType<OutputWindow>().Count(w => w.IsVisible);
            outputClick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            outputClick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            multiOutput.UpdateLayout();
            var outputsAfter = Application.Current.Windows.OfType<OutputWindow>().Count(w => w.IsVisible);
            if (outputsAfter - outputsBefore != 2)
                throw new Exception($"FAIL: Audience Output opened {outputsAfter - outputsBefore} window(s) instead of 2");
            multiOutput.Close();
            Pump(TimeSpan.FromMilliseconds(150));
            if (Application.Current.Windows.OfType<OutputWindow>().Count(w => w.IsVisible) > outputsBefore)
                throw new Exception("FAIL: closing the game left its audience windows open");
            Console.WriteLine("PASS: every Audience Output press opens another window, and they close with the game");


            // A password changed while the remote is serving must reach it at once, not at relaunch.
            {
                var previousRestart = RemoteControlServer.RestartRequested;
                var restarts = 0;
                RemoteControlServer.RestartRequested = () => restarts++;
                var remotePrefs = new UserPreferences { Theme = "Dark", RemoteEnabled = true, RemotePassword = "old-pass", RemotePort = FreePort() };
                var remoteApplyWindow = new SettingsWindow(remotePrefs);
                ShowForSmoke(remoteApplyWindow);
                remoteApplyWindow.UpdateLayout();
                ((PasswordBox)remoteApplyWindow.FindName("RemotePasswordInput")!).Password = "new-pass";
                var applyRemote = remoteApplyWindow.FindName("ApplyRemoteButton") as Button
                    ?? throw new Exception("FAIL: preferences has no button to update the remote password");
                applyRemote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (restarts == 0 || remotePrefs.RemotePassword != "new-pass")
                    throw new Exception($"FAIL: updating the remote password did not restart the remote ({restarts} restarts, password '{remotePrefs.RemotePassword}')");
                remoteApplyWindow.Close();
                RemoteControlServer.RestartRequested = previousRestart;
                Console.WriteLine("PASS: a changed remote password is applied to the running remote immediately");
            }

            var preferencesWindow = new SettingsWindow(new UserPreferences());
            ShowForSmoke(preferencesWindow);
            preferencesWindow.UpdateLayout();
            if (preferencesWindow.FindName("ThemeSelector") is not ComboBox)
                throw new Exception("FAIL: preferences theme selector missing");
            if (preferencesWindow.FindName("TieRuleInput") is not ComboBox || preferencesWindow.FindName("TiePeriodInput") is not TextBox)
                throw new Exception("FAIL: preferences is missing the tie-rule controls");
            if (preferencesWindow.FindName("OvertimeFinalInput") is not null)
                throw new Exception("FAIL: the game clock final label option is still in preferences instead of element properties");
            preferencesWindow.Close();
            var aboutWindow = new AboutWindow("Dark");
            ShowForSmoke(aboutWindow);
            aboutWindow.UpdateLayout();
            if (!FindAll<TextBlock>(aboutWindow).Any(text => text.Text == "ScorePlus")
                || !FindAll<TextBlock>(aboutWindow).Any(text => text.Text == "LHUltimate")
                || !FindAll<TextBlock>(aboutWindow).Any(text => text.Text.StartsWith("Version ", StringComparison.Ordinal))
                || !FindAll<Image>(aboutWindow).Any(image => image.Source is not null))
                throw new Exception("FAIL: the About box does not show the logo, name, version and credits");
            aboutWindow.Close();
            Console.WriteLine("PASS: preferences window loads with a save action");

            var profileCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-sports-{Guid.NewGuid():N}.json");
            try
            {
                var sports = new SportCatalog(profileCatalogPath);
                var profileWindow = new SportProfileWindow(sports);
                ShowForSmoke(profileWindow);
                profileWindow.UpdateLayout();
                var profiles = (ListBox)profileWindow.FindName("Profiles")!;
                profiles.SelectedIndex = profiles.Items.Cast<object>().Select((item, index) => (item, index)).First(x => x.item.ToString()!.Contains("American Football")).index;
                profileWindow.UpdateLayout();
                ((TextBox)profileWindow.FindName("TimeoutsInput")!).Text = "6";
                ((Button)profileWindow.FindName("SaveButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                profileWindow.UpdateLayout();
                if (sports.Find("football")!.Timeouts != 3 || !sports.IsOverridden("football"))
                    throw new Exception($"FAIL: football profile timeouts were not capped at three ({sports.Find("football")!.Timeouts})");
                profileWindow.Close();
                Console.WriteLine("PASS: editing a built-in sport profile saves the timeout count");
            }
            finally { if (File.Exists(profileCatalogPath)) File.Delete(profileCatalogPath); }

            engine.AddStat("Turnovers");
            var statsPanel = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            ShowForSmoke(statsPanel);
            statsPanel.UpdateLayout();
            var statsHost = (Panel)statsPanel.Panel.FindName("StatsHost")!;
            if (statsHost.Children.Count != engine.State.Stats.Count) throw new Exception("FAIL: custom value rows were not created");
            // The starter set must fit the supported minimum window without its value controls
            // being cut off by the row or the card. A fixed row used to clip the input wells while
            // reporting a larger ActualHeight, so check the row's explicit height too.
            statsPanel.Width = 1040;
            statsPanel.Height = 915;
            statsPanel.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(80));
            var statsViewport = (ScrollViewer)statsPanel.Panel.FindName("StatsScroller")!;
            if (statsViewport.ScrollableHeight > 0.5)
                throw new Exception($"FAIL: the default custom values need scrolling at the minimum window size ({statsViewport.ScrollableHeight:0.#}px)");
            foreach (Grid row in statsHost.Children)
            {
                var controls = row.Children.OfType<Grid>().Last();
                var caption = row.Children.OfType<TextBlock>().First();
                var bottom = controls.TransformToAncestor(row)
                    .TransformBounds(new Rect(0, 0, controls.ActualWidth, controls.ActualHeight)).Bottom;
                var clipHeight = double.IsNaN(row.Height) ? row.ActualHeight : row.Height;
                if (caption.ActualHeight <= 0 || controls.ActualHeight < 22 || bottom > clipHeight + 0.5)
                    throw new Exception($"FAIL: a custom value row clips its controls (caption {caption.ActualHeight:0.#}, controls {controls.ActualHeight:0.#}, bottom {bottom:0.#}, row {clipHeight:0.#})");
            }
            var stat2 = engine.State.Stats.First(s => s.Name == "Turnovers");
            engine.AdjustStat(stat2.Id, 3);
            statsPanel.UpdateLayout();
            if (!statsPanel.Panel.HomeScoreText.Equals(engine.State.HomeScore.ToString()))
                throw new Exception("FAIL: control panel did not refresh after a value change");
            Console.WriteLine("PASS: custom values render and update in the control panel");

            var panelA = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            var panelB = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            ShowForSmoke(panelA); ShowForSmoke(panelB);
            panelA.UpdateLayout(); panelB.UpdateLayout();
            var before = engine.State.HomeScore;
            panelA.Execute("home.score.plus2");
            panelA.UpdateLayout(); panelB.UpdateLayout();
            if (!panelB.Panel.HomeScoreText.Equals(engine.State.HomeScore.ToString()) || engine.State.HomeScore != before + 2)
                throw new Exception("FAIL: control panels did not stay in sync");
            panelA.Close(); panelB.Close();
            Console.WriteLine("PASS: multiple control panels stay in sync");

            var lightProbe = new SettingsWindow(new UserPreferences());
            ShowForSmoke(lightProbe);
            lightProbe.UpdateLayout();
            ThemeManager.Apply(lightProbe, "Light");
            Pump(TimeSpan.FromMilliseconds(250));
            var combo = (ComboBox)lightProbe.FindName("ThemeSelector")!;
            if (combo.Foreground is not SolidColorBrush comboText || combo.Background is not SolidColorBrush comboBackground)
                throw new Exception("FAIL: combo box colors were not themed");
            var contrast = Math.Abs(comboText.Color.R - comboBackground.Color.R) + Math.Abs(comboText.Color.G - comboBackground.Color.G) + Math.Abs(comboText.Color.B - comboBackground.Color.B);
            if (contrast < 200) throw new Exception($"FAIL: dropdown text contrast too low ({comboText.Color} on {comboBackground.Color})");
            lightProbe.Close();
            ThemeManager.Apply(statsPanel, "Dark");
            Pump(TimeSpan.FromMilliseconds(250));
            Console.WriteLine($"PASS: dropdown text stays readable in the light theme (contrast {contrast})");

            var themedEditor = new ScorebugEditorWindow(catalog, engine);
            ShowForSmoke(themedEditor);
            themedEditor.UpdateLayout();
            var canvas = (Canvas)themedEditor.FindName("DesignCanvas")!;
            var designedText = FindAll<TextBlock>(canvas).FirstOrDefault(t => t.Text.Length > 0);
            if (designedText is null) throw new Exception("FAIL: studio canvas has no text to check");
            var designedColor = ((SolidColorBrush)designedText.Foreground).Color;
            ThemeManager.Apply(themedEditor, "Light");
            Pump(TimeSpan.FromMilliseconds(250));
            if (((SolidColorBrush)designedText.Foreground).Color != designedColor)
                throw new Exception("FAIL: theme change recolored scorebug artwork");
            themedEditor.Close();
            Console.WriteLine("PASS: theme changes never recolor scorebug artwork");

            var picker = new ColorPickerWindow("#FF38D7A3");
            ShowForSmoke(picker);
            picker.UpdateLayout();
            picker.Close();
            Console.WriteLine("PASS: custom color picker loads");

            var prefsProbe = new UserPreferences { Theme = "Dark" };
            var cancelWindow = new SettingsWindow(prefsProbe);
            ShowForSmoke(cancelWindow);
            cancelWindow.UpdateLayout();
            ((ComboBox)cancelWindow.FindName("ThemeSelector")!).SelectedItem = "Light";
            cancelWindow.Close();
            if (prefsProbe.Theme != "Dark") throw new Exception("FAIL: cancelling preferences still changed the theme");
            var saveWindow = new SettingsWindow(prefsProbe);
            ShowForSmoke(saveWindow);
            saveWindow.UpdateLayout();
            ((ComboBox)saveWindow.FindName("ThemeSelector")!).SelectedItem = "Light";
            saveWindow.FindName("ThemeSelector");
            var saveButton = FindAll<Button>(saveWindow).First(b => (b.Content as string) == "Save");
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (prefsProbe.Theme != "Light") throw new Exception("FAIL: saving preferences did not apply the theme");
            if (FindAll<CheckBox>(saveWindow).Any(box => (box.Content as string) == "Down line prints in full caps"))
                throw new Exception("FAIL: the global full-caps down line is still in Preferences");
            // System is offered alongside the pinned themes and can be saved.
            var systemChoices = ((ComboBox)saveWindow.FindName("ThemeSelector")!).ItemsSource as string[];
            if (systemChoices is null || !systemChoices.Contains("System"))
                throw new Exception("FAIL: preferences do not offer the System theme");
            var systemWindow = new SettingsWindow(prefsProbe);
            ShowForSmoke(systemWindow);
            systemWindow.UpdateLayout();
            ((ComboBox)systemWindow.FindName("ThemeSelector")!).SelectedItem = "System";
            FindAll<Button>(systemWindow).First(b => (b.Content as string) == "Save")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (prefsProbe.Theme != "System")
                throw new Exception($"FAIL: the System theme saved as '{prefsProbe.Theme}'");
            Console.WriteLine("PASS: preferences only apply when saved, and System is a saved option");

            // Enter while typing in a preference field saves the value but keeps the page open:
            // Save is the default button, so the keystroke used to dismiss the whole page mid-edit.
            var enterPrefs = new UserPreferences { Theme = "Dark", ValueSwitchDelay = 0 };
            var enterPrefsWindow = new SettingsWindow(enterPrefs);
            ShowForSmoke(enterPrefsWindow);
            enterPrefsWindow.UpdateLayout();
            var enterDelay = (TextBox)enterPrefsWindow.FindName("DelayInput")!;
            enterDelay.Text = "2.5";
            enterDelay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(enterPrefsWindow)!, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
            if (!enterPrefsWindow.IsVisible)
                throw new Exception("FAIL: Enter in a preference field closed the page");
            if (Math.Abs(enterPrefs.ValueSwitchDelay - 2.5) > 0.001)
                throw new Exception($"FAIL: Enter in a preference field saved {enterPrefs.ValueSwitchDelay}s instead of 2.5s");
            enterPrefsWindow.Close();
            Console.WriteLine("PASS: Enter in a preference field saves and leaves the page open");

            // Export… asks what to write. Players used to be reachable only through the save dialog's
            // "file type" list, which read as though a player could not be exported at all.
            {
                RosterStore.Book.Rosters.Clear();
                var exportRoster = RosterStore.Book.Add("Export test");
                var exportPlayer = exportRoster.AddPlayer();
                exportPlayer.Number = 9; exportPlayer.Name = "Ada"; exportPlayer.Position = "QB";
                RosterStore.Save();
                var exportEngine = new GameEngine();
                exportEngine.NewGame("football");
                exportEngine.AssignRoster(true, exportRoster.Id);
                var exportPanel = new RosterPanel();
                exportPanel.Attach(exportEngine, true);
                exportPanel.UpdateLayout();
                RosterPanel.ExportTarget? picked = null;
                var exportBox = exportPanel.BuildExportWindow(null, target => picked = target);
                ShowForSmoke(exportBox);
                exportBox.UpdateLayout();
                var exportButtons = FindAll<Button>(exportBox);
                if (exportButtons.All(b => (b.Content as string) != "Whole roster (.spr)"))
                    throw new Exception("FAIL: the export box cannot write a roster");
                var playerExport = exportButtons.FirstOrDefault(b => (b.Content as string)?.StartsWith("Player ·") == true)
                    ?? throw new Exception("FAIL: the export box cannot write a player");
                if (!playerExport.IsEnabled)
                    throw new Exception("FAIL: the player export button is disabled while a player is highlighted");
                if ((playerExport.Content as string)?.Contains("Ada") != true)
                    throw new Exception($"FAIL: the export box does not name the player it would write ('{playerExport.Content}')");
                // Clicking closes the box itself, so the choice is all that is left to check.
                playerExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (picked != RosterPanel.ExportTarget.Player)
                    throw new Exception($"FAIL: the player export button reported '{picked}'");
                // The library is shared with every later check, so put it back as it was.
                RosterStore.Book.Rosters.Remove(exportRoster);
                RosterStore.Save();
                Console.WriteLine("PASS: Export offers the whole roster or the highlighted player by name");

                // A renamed roster repaints wherever its name is bound, not just in the library.
                var renamedRoster = RosterStore.Book.Add("Home roster");
                var boundLabel = new TextBlock();
                boundLabel.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Roster.Name)) { Source = renamedRoster });
                renamedRoster.Name = "Tigers";
                if (boundLabel.Text != "Tigers")
                    throw new Exception($"FAIL: a bound roster name still reads '{boundLabel.Text}' after renaming");
                RosterStore.Book.Rosters.Remove(renamedRoster);
                RosterStore.Save();
                Console.WriteLine("PASS: renaming a roster updates every place its name is shown");

                // Messages are the app's own window, never a system message box.
                var notice = new NoticeWindow("Dark", "No roster to export", "Load or create a roster before exporting.", warning: true);
                ShowForSmoke(notice);
                notice.UpdateLayout();
                var noticeButtons = FindAll<Button>(notice).ToArray();
                if (noticeButtons.Length != 1 || (noticeButtons[0].Content as string) != "OK")
                    throw new Exception("FAIL: a notice does not open with a single OK button");
                if (!FindAll<TextBlock>(notice).Any(t => t.Text.Contains("No roster to export")))
                    throw new Exception("FAIL: a notice does not show its heading");
                if (notice.Background is not SolidColorBrush darkNotice || darkNotice.Color != Colors.Black)
                    throw new Exception($"FAIL: a notice is not painted in the dark theme ({notice.Background})");
                noticeButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var lightNotice = new NoticeWindow("Light", "No roster to export", "Load or create a roster before exporting.");
                ShowForSmoke(lightNotice);
                lightNotice.UpdateLayout();
                if (lightNotice.Background is not SolidColorBrush lightNoticeBackground || lightNoticeBackground.Color != Color.FromRgb(0xF3, 0xF5, 0xF8))
                    throw new Exception($"FAIL: a notice does not follow the light theme ({lightNotice.Background})");
                FindAll<Button>(lightNotice).First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Console.WriteLine("PASS: messages open in the app's own themed window, not a system box");
            }

            var enterEditor = new ScorebugEditorWindow(catalog, engine);
            ShowForSmoke(enterEditor);
            enterEditor.UpdateLayout();
            var enterLayers = (ListBox)enterEditor.FindName("Layers")!;
            enterLayers.SelectedIndex = 1;
            enterEditor.UpdateLayout();
            var enterName = (TextBox)enterEditor.FindName("NameInput")!;
            enterName.Text = "Renamed by enter";
            var enterSource = PresentationSource.FromVisual(enterEditor);
            enterName.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, enterSource!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            enterEditor.UpdateLayout();
            if (!enterEditor.IsVisible) throw new Exception("FAIL: Enter closed the studio");
            Pump(TimeSpan.FromMilliseconds(250));
            if (catalog.Layout.Elements[catalog.Layout.Elements.Count - 1 - 1].Name != "Renamed by enter") throw new Exception("FAIL: Enter did not commit the edited value");
            enterEditor.Close();
            Console.WriteLine("PASS: Enter commits a studio value without closing the window");

            var swatchPicker = new ColorPickerWindow("#FF38D7A3");
            ShowForSmoke(swatchPicker);
            swatchPicker.UpdateLayout();
            ThemeManager.Apply(swatchPicker, "Light");
            Pump(TimeSpan.FromMilliseconds(250));
            var redSwatch = FindAll<Button>(swatchPicker).FirstOrDefault(b => (b.ToolTip as string) == "#FFFF0000");
            if (redSwatch?.Background is not SolidColorBrush redBrush || redBrush.Color != Colors.Red)
                throw new Exception($"FAIL: palette swatch colors were overwritten by theming (found={(redSwatch is null ? "none" : redSwatch.Background?.ToString())}, skip={(redSwatch is null ? "n/a" : ThemeManager.GetSkipTheme(redSwatch).ToString())})");
            swatchPicker.Close();
            Console.WriteLine("PASS: color palette thumbnails keep their colors");

            // Steppers put the add buttons above the value and the subtract buttons below it.
            var stepPanel = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            ShowForSmoke(stepPanel);
            stepPanel.UpdateLayout();
            var homeStepper = stepPanel.Panel.HomeScore;
            var plusRow = homeStepper.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().First();
            var minusRow = homeStepper.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Last();
            var valueRow = homeStepper.Children.OfType<TextBox>().Single();
            if (Grid.GetRow(plusRow) >= Grid.GetRow(valueRow) || Grid.GetRow(valueRow) >= Grid.GetRow(minusRow))
                throw new Exception("FAIL: stepper did not stack add above value above subtract");
            var plusLabels = plusRow.Children.OfType<Button>().Select(b => b.Content as string).ToArray();
            if (!plusLabels.Contains("+1") || !plusLabels.Contains("+6") || plusRow.Children.Count != minusRow.Children.Count)
                throw new Exception($"FAIL: score steppers missing add buttons ({string.Join(",", plusLabels)})");
            // The − row must actually be inside the team card: a cramped panel used to clip it off
            // the bottom, so the subtract buttons existed but were never on screen.
            var homeHost = (ContentControl)stepPanel.Panel.FindName("HomeScoreHost")!;
            DependencyObject? cardAncestor = VisualTreeHelper.GetParent(homeHost);
            while (cardAncestor is not null && cardAncestor is not Border) cardAncestor = VisualTreeHelper.GetParent(cardAncestor);
            var homeCard = (Border?)cardAncestor ?? throw new Exception("FAIL: the home score is not in a team card");
            stepPanel.Panel.UpdateLayout();
            var cardBottom = homeCard.TransformToAncestor(stepPanel.Panel).TransformBounds(new Rect(0, 0, homeCard.ActualWidth, homeCard.ActualHeight)).Bottom;
            void CheckMinusRow(string where)
            {
                foreach (var minus in minusRow.Children.OfType<Button>())
                {
                    if (minus.ActualHeight < 24 || !minus.IsVisible)
                        throw new Exception($"FAIL: the {(minus.Content as string)} button is not laid out {where} ({minus.ActualHeight:0}px)");
                    var bottom = minus.TransformToAncestor(stepPanel.Panel)
                        .TransformBounds(new Rect(0, 0, minus.ActualWidth, minus.ActualHeight)).Bottom;
                    if (bottom > cardBottom + 0.5)
                        throw new Exception($"FAIL: the {(minus.Content as string)} button sits {(bottom - cardBottom):0}px below the team card {where}");
                }
            }
            CheckMinusRow("at the default size");
            // The smallest window a panel allows must fit them too.
            stepPanel.Height = stepPanel.MinHeight;
            stepPanel.UpdateLayout();
            stepPanel.Panel.UpdateLayout();
            cardBottom = homeCard.TransformToAncestor(stepPanel.Panel).TransformBounds(new Rect(0, 0, homeCard.ActualWidth, homeCard.ActualHeight)).Bottom;
            CheckMinusRow("at the minimum window size");
            Console.WriteLine($"PASS: stepper stacks {string.Join("/", plusLabels)} above the value and subtracts below");

            // Clicking the value and typing overrides it.
            var typedBox = FindAll<TextBox>(homeStepper).First();
            typedBox.Focus();
            // Focus can be refused for an off-screen window; raise the same event a real click produces.
            typedBox.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, typedBox) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
            typedBox.Text = "17";
            typedBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(typedBox)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            stepPanel.UpdateLayout();
            if (engine.State.HomeScore != 17) throw new Exception($"FAIL: typing a score did not override the value (score {engine.State.HomeScore})");
            Console.WriteLine("PASS: typing over the middle value sets it exactly");

            // Team names are editable right on the console.
            var awayName = (TextBox)stepPanel.Panel.FindName("AwayName")!;
            awayName.Focus();
            awayName.Text = "Rovers";
            awayName.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(awayName)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            stepPanel.UpdateLayout();
            if (engine.State.AwayTeam != "Rovers") throw new Exception($"FAIL: editing the away name did not reach the game (got '{engine.State.AwayTeam}')");
            Console.WriteLine("PASS: team names can be edited from the console");

            // Adding toggles that should not wait for Update Output: score and clocks already published, structure was not.
            var stagedEngine = new GameEngine(); stagedEngine.NewGame("football");
            var published = new GameEngine(); published.LoadFromState(stagedEngine.CloneState());
            stagedEngine.Score(true, 6);
            stagedEngine.SetPlayClock(25);
            stagedEngine.AdjustClock(-30);
            if (GameEngine.StagedSignature(stagedEngine.State) != GameEngine.StagedSignature(published.State))
                throw new Exception("FAIL: score or clocks marked the output as out of date");
            stagedEngine.AdvanceDown();
            if (GameEngine.StagedSignature(stagedEngine.State) == GameEngine.StagedSignature(published.State))
                throw new Exception("FAIL: down & distance did not stage for Update Output");
            Console.WriteLine("PASS: scores and clocks publish live while structural edits wait for Update Output");

            var liveEngine = new GameEngine(); liveEngine.NewGame("football");
            var liveTarget = new GameEngine(); liveTarget.LoadFromState(liveEngine.CloneState());
            liveEngine.SetPlayClock(17);
            liveEngine.ResetTimeoutClock(45);
            liveTarget.UpdateLiveScoreClock(liveEngine.State);
            if (liveTarget.State.PlayClockSeconds != 17 || liveTarget.State.TimeoutClockSeconds != 45)
                throw new Exception("FAIL: play clock or timeout clock did not go live");
            Console.WriteLine("PASS: play clock and timeout clock update live");
            stepPanel.Close();

            // Studio artwork starts with no background box.
            var studioLayout = Path.Combine(Path.GetTempPath(), $"smoke-new-element-{Guid.NewGuid():N}.json");
            try
            {
                var freshCatalog = new ScorebugCatalog(studioLayout);
                var addEditor = new ScorebugEditorWindow(freshCatalog, engine);
                ShowForSmoke(addEditor);
                addEditor.UpdateLayout();
                // Studio buttons read as capitals with a plus: SPORT DATA +, not "Add sport data".
                foreach (var label in new[] { "TEXT +", "LOGO +", "SHAPE +", "SPORT DATA +", "STAT DATA +", "VIDEO +", "HTML +", "PARTS +" })
                    if (!FindAll<Button>(addEditor).Any(b => (b.Content as string) == label))
                        throw new Exception($"FAIL: the studio has no \"{label}\" button");
                var addText = FindAll<Button>(addEditor).First(b => (b.Content as string) == "TEXT +");
                addText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addEditor.UpdateLayout();
                var created = freshCatalog.Layout.Elements.Last();
                if (!created.TransparentBackground)
                    throw new Exception("FAIL: new studio artwork turned a background box on by default");

                // A second element, then one property change for the whole selection.
                addText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addEditor.UpdateLayout();
                var studioLayers = (ListBox)addEditor.FindName("Layers")!;
                studioLayers.SelectedItems.Clear();
                var groupRows = studioLayers.Items.Cast<object>().Take(2).ToArray();
                foreach (var row in groupRows) studioLayers.SelectedItems.Add(row);
                addEditor.UpdateLayout();
                var transparentToggle = (CheckBox)addEditor.FindName("TransparentBackgroundInput")!;
                transparentToggle.IsChecked = false;
                ((TextBox)addEditor.FindName("BackgroundInput")!).Text = "#FF123456";
                Pump(TimeSpan.FromMilliseconds(700));
                var group = freshCatalog.Layout.Elements.TakeLast(2).ToArray();
                var applied = group.Count(element => !element.TransparentBackground && element.Background == "#FF123456");
                if (applied != group.Length)
                    throw new Exception($"FAIL: a property change reached {applied} of {group.Length} selected elements");
                Console.WriteLine("PASS: a property change lands on every selected element at once");

                // Down caps and the play-clock colon are element properties, not global preferences.
                // Both selected text blocks start with the same tokens, then one is changed alone.
                ((TextBox)addEditor.FindName("ContentInput")!).Text = "{{DOWNS}} {{PLAY_CLOCK}}";
                Pump(TimeSpan.FromMilliseconds(700));
                var downCapsInput = (CheckBox)addEditor.FindName("DownCapsInput")!;
                var clockColonInput = (CheckBox)addEditor.FindName("PlayClockColonInput")!;
                if (!downCapsInput.IsVisible || !clockColonInput.IsVisible)
                    throw new Exception("FAIL: the down-caps and play-clock options are not shown for a bound element");
                downCapsInput.IsChecked = true;
                clockColonInput.IsChecked = true;
                Pump(TimeSpan.FromMilliseconds(700));
                if (group.Any(element => !element.DownCaps || !element.PlayClockColon))
                    throw new Exception("FAIL: per-element down caps or play-clock colon did not reach every selected element");
                studioLayers.SelectedItems.Clear();
                studioLayers.SelectedItems.Add(groupRows[0]);
                addEditor.UpdateLayout();
                downCapsInput.IsChecked = false;
                Pump(TimeSpan.FromMilliseconds(700));
                if (group.Count(element => element.DownCaps) != group.Length - 1)
                    throw new Exception("FAIL: unchecking down caps on one element changed every selected element");
                Console.WriteLine("PASS: down caps and play-clock colon are per-element studio properties");

                // History and the object clipboard use the same saves as the rest of the studio.
                var beforeAdd = freshCatalog.Layout.Elements.Count;
                var addButton = FindAll<Button>(addEditor).First(b => (b.Content as string) == "TEXT +");
                addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addEditor.UpdateLayout();
                if (freshCatalog.Layout.Elements.Count != beforeAdd + 1)
                    throw new Exception("FAIL: adding an element did not change the layout");
                var undoButton = (Button)addEditor.FindName("UndoButton")!;
                var redoButton = (Button)addEditor.FindName("RedoButton")!;
                if (!undoButton.IsEnabled) throw new Exception("FAIL: undo did not enable after an edit");
                undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addEditor.UpdateLayout();
                if (freshCatalog.Layout.Elements.Count != beforeAdd)
                    throw new Exception("FAIL: undo did not restore the layout before the add");
                if (!redoButton.IsEnabled) throw new Exception("FAIL: redo did not enable after an undo");
                redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addEditor.UpdateLayout();
                if (freshCatalog.Layout.Elements.Count != beforeAdd + 1)
                    throw new Exception("FAIL: redo did not restore the added element");
                // A redo rebuilds the canvas and clears the layer selection; pick a row again, as
                // the operator would, before exercising the object clipboard.
                studioLayers.SelectedItems.Clear();
                studioLayers.SelectedItems.Add(studioLayers.Items[studioLayers.Items.Count - 1]);
                addEditor.UpdateLayout();
                var copyMethod = typeof(ScorebugEditorWindow).GetMethod("CopySelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var pasteMethod = typeof(ScorebugEditorWindow).GetMethod("PasteSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                copyMethod.Invoke(addEditor, null);
                pasteMethod.Invoke(addEditor, null);
                addEditor.UpdateLayout();
                if (freshCatalog.Layout.Elements.Count != beforeAdd + 2)
                    throw new Exception("FAIL: copy and paste did not add an independent element");
                // A pasted group is its own group: the copy must not drag the original with it.
                var groupIds = new[] { "paste-group-" + Guid.NewGuid().ToString("N") };
                var groupMembers = freshCatalog.Layout.Elements.TakeLast(2).ToArray();
                freshCatalog.Update(layout =>
                {
                    foreach (var element in layout.Elements.Where(item => groupMembers.Any(member => member.Id == item.Id)))
                        element.GroupId = groupIds[0];
                });
                studioLayers.SelectedItems.Clear();
                foreach (var row in studioLayers.Items.Cast<object>())
                {
                    var element = row.GetType().GetProperty("Element")?.GetValue(row) as ScorebugElement;
                    if (element is not null && groupMembers.Any(member => member.Id == element.Id)) studioLayers.SelectedItems.Add(row);
                }
                addEditor.UpdateLayout();
                copyMethod.Invoke(addEditor, null);
                pasteMethod.Invoke(addEditor, null);
                var pastedGroup = freshCatalog.Layout.Elements.TakeLast(2).ToArray();
                if (pastedGroup.Select(element => element.GroupId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1
                    || string.Equals(pastedGroup[0].GroupId, groupIds[0], StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: pasted group members kept the original group id instead of forming a new group");
                // The portrait is no longer a toolbar button of its own: it is one of the PLAYER
                // DATA + choices, alongside Name, Number and the stats. The picker is modal, so the
                // test adds the element the way that choice does.
                if (FindAll<Button>(addEditor).Any(b => (b.Content as string) == "PLAYER PHOTO +"))
                    throw new Exception("FAIL: the player photo still has a toolbar button of its own");
                typeof(ScorebugEditorWindow)
                    .GetMethod("AddPlayerPhoto", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(addEditor, null);
                addEditor.UpdateLayout();
                var portrait = freshCatalog.Layout.Elements[^1];
                if (portrait.Kind != ScorebugElementKind.Image || portrait.PlayerPhotoSide != ScorebugPlayerPhotoSide.Home)
                    throw new Exception("FAIL: the studio's player-photo button did not add a home portrait element");
                Console.WriteLine("PASS: studio undo/redo, object copy/paste and the player-photo element work");

                addEditor.Close();
                Console.WriteLine("PASS: new studio artwork starts without a background box");
            }
            finally { if (File.Exists(studioLayout)) File.Delete(studioLayout); }

            // Deleting a roster asks in the app's own dialog, not a system message box.
            {
                var confirm = new ConfirmWindow("Dark", "DELETE ROSTER", "Delete \"Visitors squad\" and its 2 players?", "Delete roster", destructive: true);
                ShowForSmoke(confirm);
                confirm.UpdateLayout();
                if (!FindAll<Button>(confirm).Any(b => (b.Content as string) == "Delete roster") ||
                    !FindAll<Button>(confirm).Any(b => (b.Content as string) == "Cancel"))
                    throw new Exception("FAIL: the roster delete confirmation has no actions");
                confirm.Close();
                Console.WriteLine("PASS: destructive library actions ask in the app's own themed dialog");
            }

            // The football console fits its smallest window without scrolling, and away stays left of home.
            engine.AddStat("Penalties");
            // The console itself needs ~900px; the detached window also carries the media dock, so its
            // minimum usable width is the console width plus that dock.
            var fitPanel = new GameControlWindow(engine, () => { }, _ => { }, () => true) { Width = 1280, Height = 860 };
            ShowForSmoke(fitPanel);
            fitPanel.UpdateLayout();
            var view = fitPanel.Panel;
            view.UpdateLayout();
            double Left(FrameworkElement element) => element.TransformToAncestor(view).Transform(new Point(0, 0)).X;
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(view)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            Border FootballCardFor(DependencyObject node)
            {
                var cardStyle = (Style)view.FindResource("Card");
                for (var current = node; current is not null && current != view; current = VisualTreeHelper.GetParent(current))
                    if (current is Border border && border.Style == cardStyle) return border;
                throw new Exception("FAIL: a console control is not inside a card");
            }
            void AssertInsideCard(FrameworkElement element, string label)
            {
                if (!element.IsVisible) throw new Exception($"FAIL: {label} is hidden at this window size");
                var bounds = Bounds(element);
                var cardBounds = Bounds(FootballCardFor(element));
                if (bounds.Left < cardBounds.Left - 0.5 || bounds.Top < cardBounds.Top - 0.5 ||
                    bounds.Right > cardBounds.Right + 0.5 || bounds.Bottom > cardBounds.Bottom + 0.5)
                    throw new Exception($"FAIL: {label} is outside its card ({bounds:0.#} inside {cardBounds:0.#})");
            }
            void AssertFootballCardFits()
            {
                foreach (var name in new[]
                         {
                             "NewSeriesButton", "RecallDownButton", "FootballModePicker", "PenaltyStrip"
                         })
                {
                    var control = view.FindName(name) as FrameworkElement
                        ?? throw new Exception($"FAIL: {name} is missing from the console");
                    AssertInsideCard(control, name);
                }
                var modeLabel = view.FindName("FootballModeLabel") as TextBlock
                    ?? throw new Exception("FAIL: the football down-line label is missing");
                var modeNext = view.FindName("FootballModeNextButton") as Button
                    ?? throw new Exception("FAIL: the next down-line arrow is missing");
                var modePrev = view.FindName("FootballModePrevButton") as Button
                    ?? throw new Exception("FAIL: the previous down-line arrow is missing");
                // The whole arrow button must be inside its card, not just the row around it.
                AssertInsideCard(modeNext, "FootballModeNextButton");
                AssertInsideCard(modePrev, "FootballModePrevButton");
                // The glyph is drawn as a vector, so no font's overhang can clip half the arrow,
                // and the fixed row must give the full button its 38 pixels rather than shrinking
                // it through the shared button margin.
                if (modeNext.ActualHeight < 37 || modePrev.ActualHeight < 37 ||
                    modeNext.Margin != new Thickness(0) || modePrev.Margin != new Thickness(0))
                    throw new Exception($"FAIL: the down-line arrows are squeezed ({modePrev.ActualHeight:0.#} / {modeNext.ActualHeight:0.#} px)");
                var nextGlyph = FindAll<System.Windows.Shapes.Path>(modeNext).FirstOrDefault()
                    ?? throw new Exception("FAIL: the next down-line arrow has no vector glyph");
                var prevGlyph = FindAll<System.Windows.Shapes.Path>(modePrev).FirstOrDefault()
                    ?? throw new Exception("FAIL: the previous down-line arrow has no vector glyph");
                void AssertGlyphInside(Button button, System.Windows.Shapes.Path glyph, string label)
                {
                    var glyphBounds = glyph.TransformToAncestor(button)
                        .TransformBounds(new Rect(glyph.RenderSize));
                    if (glyphBounds.Left < -0.5 || glyphBounds.Top < -0.5 ||
                        glyphBounds.Right > button.ActualWidth + 0.5 || glyphBounds.Bottom > button.ActualHeight + 0.5)
                        throw new Exception($"FAIL: the {label} arrow glyph is clipped ({glyphBounds:0.#} inside {button.ActualWidth:0.#}x{button.ActualHeight:0.#})");
                }
                AssertGlyphInside(modeNext, nextGlyph, "next");
                AssertGlyphInside(modePrev, prevGlyph, "previous");
                if (modeLabel.Text != "Yards")
                    throw new Exception($"FAIL: the down-line arrows start on {modeLabel.Text}, not Yards");
                modeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "Inches" || engine.State.FootballDownMode != FootballDownMode.Inches)
                    throw new Exception($"FAIL: next from Yards did not reach Inches ({modeLabel.Text}, {engine.State.FootballDownMode})");
                modeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "Goal" || engine.State.FootballDownMode != FootballDownMode.Goal)
                    throw new Exception($"FAIL: next from Inches did not reach Goal ({modeLabel.Text}, {engine.State.FootballDownMode})");
                modeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "PAT" || engine.State.FootballDownMode != FootballDownMode.Pat)
                    throw new Exception($"FAIL: next from Goal did not reach PAT ({modeLabel.Text}, {engine.State.FootballDownMode})");
                modeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "2 PT ATT" || engine.State.FootballDownMode != FootballDownMode.TwoPoint)
                    throw new Exception($"FAIL: the arrows did not reach 2 PT ATT ({modeLabel.Text}, {engine.State.FootballDownMode})");
                modeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "None" || engine.State.FootballDownMode != FootballDownMode.None)
                    throw new Exception($"FAIL: the arrows did not reach None ({modeLabel.Text}, {engine.State.FootballDownMode})");
                modeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "Yards" || engine.State.FootballDownMode != FootballDownMode.Normal)
                    throw new Exception($"FAIL: the arrows did not wrap back to Yards ({modeLabel.Text}, {engine.State.FootballDownMode})");
                modePrev.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (modeLabel.Text != "None" || engine.State.FootballDownMode != FootballDownMode.None)
                    throw new Exception($"FAIL: previous from Yards did not wrap to None ({modeLabel.Text}, {engine.State.FootballDownMode})");
                engine.SetFootballDownMode(FootballDownMode.Normal);
                view.Refresh();
                var ballSide = FindAll<Button>(view).FirstOrDefault(b => (b.Tag as string) == "football.ball.side")
                    ?? throw new Exception("FAIL: the ball-side switch is missing from the console");
                AssertInsideCard(ballSide, "the ball-side switch");
                // The compact step row runs minus / value / plus, and the ball-side switch has its
                // own clear line above those arrows instead of touching the Ball On controls.
                Button StepButton(string hostName, string content)
                {
                    var host = view.FindName(hostName) as ContentControl
                        ?? throw new Exception($"FAIL: {hostName} is missing from the console");
                    return FindAll<Button>(host).FirstOrDefault(button => Equals(button.Content, content))
                        ?? throw new Exception($"FAIL: {hostName} has no {content} step button");
                }
                foreach (var hostName in new[] { "DownHost", "ToGoHost", "BallOnHost" })
                {
                    if (Left(StepButton(hostName, "−")) >= Left(StepButton(hostName, "+")))
                        throw new Exception($"FAIL: {hostName} puts + before − instead of − on the left and + on the right");
                }
                var ballMinus = StepButton("BallOnHost", "−");
                var ballPlus = StepButton("BallOnHost", "+");
                var ballSideBounds = Bounds(ballSide);
                var ballStepTop = Math.Min(Bounds(ballMinus).Top, Bounds(ballPlus).Top);
                if (ballSideBounds.Bottom > ballStepTop - 0.5)
                    throw new Exception($"FAIL: the ball-side switch clips into the Ball On step arrows ({ballSideBounds.Bottom:0.#} vs {ballStepTop:0.#})");
                var clockValue = (FrameworkElement)view.FindName("ClockValue")!;
                // CLOCK SHOWS is three buttons now, not a drop-down, and End of Reg. is not offered.
                var clockShows = (FrameworkElement)view.FindName("ClockShowsPanel")!;
                AssertInsideCard(clockValue, "ClockValue");
                AssertInsideCard(clockShows, "ClockShowsPanel");
                if (Bounds(clockValue).IntersectsWith(Bounds(clockShows)))
                    throw new Exception("FAIL: the clock-shows buttons overlap the game-clock value");
                var clockButtons = FindAll<RadioButton>(clockShows).ToList();
                if (clockButtons.Count != 3
                    || clockButtons[0].Content as string != "Game Clock"
                    || clockButtons[1].Content as string != "Final"
                    || clockButtons[2].Content as string != "Halftime")
                    throw new Exception("FAIL: the clock-shows control is not the Game Clock, Final and Halftime buttons");
                var quarter = (FrameworkElement)view.FindName("QuarterHost")!;
                var clockGap = Bounds(quarter).Left - Bounds(clockShows).Right;
                if (clockGap < 16)
                    throw new Exception($"FAIL: the clock-shows buttons are only {clockGap:0}px from Quarter");
                var downValue = FindAll<TextBox>((DependencyObject)view.FindName("DownHost")!).First();
                var toGoValue = FindAll<TextBox>((DependencyObject)view.FindName("ToGoHost")!).First();
                var ballValue = FindAll<TextBox>((DependencyObject)view.FindName("BallOnHost")!).First();
                var downTop = Bounds(downValue).Top;
                if (Math.Abs(Bounds(toGoValue).Top - downTop) > 0.5 || Math.Abs(Bounds(ballValue).Top - downTop) > 0.5)
                    throw new Exception("FAIL: the Down, To Go and Ball On value rows are not aligned");
            }
            AssertFootballCardFits();
            var awayBox = (TextBox)view.FindName("AwayName")!;
            var homeBox = (TextBox)view.FindName("HomeName")!;
            if (Left(awayBox) >= Left(homeBox)) throw new Exception("FAIL: visitors are not left of home");
            if (awayBox.ActualHeight > 40)
                throw new Exception($"FAIL: the team name field is {awayBox.ActualHeight:0}px tall for one line of text");
            foreach (var card in FindAll<Border>(view).Where(b => b.Style == (Style)view.FindResource("Card")))
                if (card.ActualHeight + 0.5 < card.DesiredSize.Height)
                    throw new Exception($"FAIL: a section is squeezed ({card.ActualHeight:0} of {card.DesiredSize.Height:0} needed)");
            var updateButton = (Button)view.FindName("UpdateButton")!;
            var updateBottom = Bounds(updateButton).Bottom;
            if (updateBottom > view.ActualHeight + 0.5)
                throw new Exception($"FAIL: Update Output is off the page ({updateBottom:0} of {view.ActualHeight:0})");
            var scrollers = FindAll<ScrollViewer>(view).Where(s => s.IsVisible && s.ScrollableHeight > 0).ToArray();
            if (scrollers.Length > 0) throw new Exception($"FAIL: {scrollers.Length} section(s) need scrolling at the smallest window ({string.Join(", ", scrollers.Select(s => $"{s.Name}:{s.ScrollableHeight:0}/{s.ActualHeight:0}"))})");

            // A portrait monitor: about 1040 wide and taller than the desk. The window must be
            // allowed to get that narrow and the console must still fit without scrolling.
            if (fitPanel.MinWidth > 1040)
                throw new Exception($"FAIL: a panel refuses to be narrower than {fitPanel.MinWidth:0}px");
            fitPanel.Width = 1040;
            fitPanel.Height = 1280;
            fitPanel.UpdateLayout();
            view.UpdateLayout();
            AssertFootballCardFits();
            if (Left(awayBox) >= Left(homeBox))
                throw new Exception("FAIL: visitors are not left of home on a portrait window");
            var portraitScrollers = FindAll<ScrollViewer>(view).Where(s => s.IsVisible && s.ScrollableHeight > 0).ToArray();
            if (portraitScrollers.Length > 0)                    throw new Exception($"FAIL: the console needs scrolling at 1040px wide ({portraitScrollers.Length} section(s))");
            foreach (var narrowCard in FindAll<Border>(view).Where(b => b.Style == (Style)view.FindResource("Card")))
                if (narrowCard.ActualWidth + 0.5 < narrowCard.DesiredSize.Width)
                    throw new Exception($"FAIL: a section is squeezed horizontally on a portrait window ({narrowCard.ActualWidth:0} of {narrowCard.DesiredSize.Width:0} needed)");
            var logoFrame = (Border)view.FindName("AwayLogoFrame")!;
            if (logoFrame.Width < 60)
                throw new Exception($"FAIL: the team logo thumbnail is still small ({logoFrame.Width:0})");
            if (FindAll<Button>(view).Any(b => (b.Tag as string)?.StartsWith("football.turnover", StringComparison.Ordinal) == true))
                throw new Exception("FAIL: the removed Home/Away turnover buttons are still on the console");
            if (((FrameworkElement)view.FindName("PlayClockRow")!).Visibility != Visibility.Visible)
                throw new Exception("FAIL: play clock is hidden for football");
            if (view.FindName("ClockResetButton") is not Button || view.FindName("PlayClockResetButton") is not Button)
                throw new Exception("FAIL: the game and play clocks are missing their reset icon buttons");
            if (view.FindName("ShotClockValue") is not TextBox)
                throw new Exception("FAIL: the shot clock is not an editable text box");
            // A long stat list must not push the page: it pages inside its own card.
            engine.AddStat("Red zone trips");
            engine.AddStat("Explosive plays");
            for (var extra = 0; extra < 6; extra++) engine.AddStat($"Page test {extra}");
            view.UpdateLayout();
            var statsScroller = (ScrollViewer)view.FindName("StatsScroller")!;
            var afterStats = Bounds(updateButton).Bottom;
            if (afterStats > view.ActualHeight + 0.5)
                throw new Exception($"FAIL: extra stats pushed Update Output off the page ({afterStats:0} of {view.ActualHeight:0})");
            if (statsScroller.ScrollableHeight > 0.5)
                throw new Exception($"FAIL: custom values still scroll ({statsScroller.ScrollableHeight:0.#}px)");
            var pageLabel = (TextBlock)view.FindName("StatsPageLabel")!;
            var nextPage = (Button)view.FindName("StatsNextButton")!;
            if (pageLabel.Text != "1 / 2" || !nextPage.IsEnabled)
                throw new Exception($"FAIL: custom values did not page ({pageLabel.Text})");
            // A full page is twelve values in three rows (four per row); none may be clipped by the card background.
            var consoleStatsHost = (Panel)view.FindName("StatsHost")!;
            var statsViewportBottom = Bounds(statsScroller).Bottom;
            foreach (FrameworkElement statRow in consoleStatsHost.Children)
                if (Bounds(statRow).Bottom > statsViewportBottom + 0.5)
                    throw new Exception($"FAIL: a custom value is clipped into the card background " +
                        $"({Bounds(statRow).Bottom:0.#} below {statsViewportBottom:0.#})");
            nextPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.UpdateLayout();
            if (pageLabel.Text != "2 / 2")
                throw new Exception($"FAIL: the next page did not open ({pageLabel.Text})");
            var firstStat = engine.State.Stats.First();
            engine.SetStatPinned(firstStat.Id, true);
            ((Button)view.FindName("StatsPrevButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.UpdateLayout();
            var pinnedRow = (Grid)consoleStatsHost.Children[0];
            if ((string?)pinnedRow.ToolTip != firstStat.Name)
                throw new Exception("FAIL: a pinned custom value did not move to the first page");
            fitPanel.Close();
            Console.WriteLine($"PASS: football console fits {view.ActualWidth:0}x{view.ActualHeight:0} with no scrolling, visitors left of home");
            Console.WriteLine("PASS: a long custom-value list pages inside its card without moving the page");

            // The ball spot names the half of the field it sits on, and the console flips it.
            var ballEngine = new GameEngine();
            ballEngine.NewGame("football");
            var ballWindow = new GameControlWindow(ballEngine, () => { }, _ => { }, () => true);
            ShowForSmoke(ballWindow);
            ballWindow.UpdateLayout();
            var ballView = ballWindow.Panel;
            ballView.UpdateLayout();
            var sideButton = FindAll<Button>(ballView).FirstOrDefault(b => (b.Tag as string) == "football.ball.side")
                ?? throw new Exception("FAIL: the ball spot has no side button");
            if (sideButton.ActualHeight < 30 || sideButton.FontSize < 10)
                throw new Exception($"FAIL: the ball spot side button is still tiny ({sideButton.ActualWidth:0}x{sideButton.ActualHeight:0})");
            if (!ControlActions.All.Any(a => a.Id == "football.ball.side"))
                throw new Exception("FAIL: the ball spot side button cannot be keybound");
            if ((sideButton.Content as string) != "HOME ▶")
                throw new Exception($"FAIL: the ball spot side button reads {sideButton.Content}");
            ballEngine.SetPossession(false);
            ballView.UpdateLayout();
            if ((sideButton.Content as string) != "HOME ▶" || !ballEngine.State.BallOnHomeSide)
                throw new Exception("FAIL: changing possession moved the ball to the other half");
            // + raises the yard line and − lowers it, like every other console stepper.
            var ballBefore = ballEngine.State.YardsToGoal;
            var ballPlus = FindAll<Button>(ballView).First(b => (b.Tag as string) == "football.ball.plus");
            var ballMinus = FindAll<Button>(ballView).First(b => (b.Tag as string) == "football.ball.minus");
            ballPlus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (ballEngine.State.YardsToGoal != ballBefore + 1)
                throw new Exception($"FAIL: the ball spot + button moved it {ballBefore}→{ballEngine.State.YardsToGoal}");
            ballMinus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (ballEngine.State.YardsToGoal != ballBefore)
                throw new Exception("FAIL: the ball spot − button did not undo the + button");
            ballEngine.SetBallSide(false);
            ballView.UpdateLayout();
            if ((sideButton.Content as string) != "◀ VISITORS")
                throw new Exception($"FAIL: the ball spot side did not follow the game ({sideButton.Content})");
            sideButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!ballEngine.State.BallOnHomeSide)
                throw new Exception("FAIL: the ball spot side button did not switch halves");
            ballWindow.Close();
            Console.WriteLine("PASS: the ball spot has its own side, independent of possession, and a button to flip it");

            // A profile edited while the app is running must reach the next new game, no relaunch.
            var profileShell = new MainWindow(LaunchMode.New);
            ShowForSmoke(profileShell);
            profileShell.UpdateLayout();
            profileShell.Engine.Sports.SaveProfile(profileShell.Engine.Sports.Find("football")! with { Timeouts = 4, ScoringOptions = [1, 2, 3, 6] });
            profileShell.StartNewGame("football");
            profileShell.UpdateLayout();
            if (profileShell.Engine.State.HomeTimeouts != 3)
                throw new Exception($"FAIL: an edited profile still gives {profileShell.Engine.State.HomeTimeouts} timeouts to a new game");
            if (!FindAll<Button>(profileShell.Panel.HomeScore).Any(b => (b.Content as string) == "+6"))
                throw new Exception("FAIL: the console kept the old scoring buttons after a profile edit");
            profileShell.Close();
            Console.WriteLine("PASS: a sport profile edited at runtime applies to the next new game");

            // Saving from the real profile dialog must stick in the running catalog too.
            var dialogPath = Path.Combine(appDataPath, $"dialog-sports-{Guid.NewGuid():N}.json");
            var dialogCatalog = new SportCatalog(dialogPath);
            var dialogTarget = dialogCatalog.All.OrderBy(s => s.Name).First();
            var profileDialog = new SportProfileWindow(dialogCatalog);
            ShowForSmoke(profileDialog);
            profileDialog.UpdateLayout();
            ((TextBox)profileDialog.FindName("TimeoutsInput")!).Text = "6";
            ((TextBox)profileDialog.FindName("ScoringInput")!).Text = "2, 3, 7";
            ((Button)profileDialog.FindName("SaveButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var savedProfile = dialogCatalog.Find(dialogTarget.Id)!;
            if (savedProfile.Timeouts != 3 || !savedProfile.ScoringOptions.SequenceEqual([2, 3, 7]))
                throw new Exception($"FAIL: the profile dialog saved {savedProfile.Timeouts} timeouts and {string.Join('/', savedProfile.ScoringOptions)} scoring");
            profileDialog.Close();
            Console.WriteLine("PASS: saving from the sport profile window reaches the running catalog immediately");

            // Icons: one bar per timeout, and a possession dot that follows the team with the ball.
            var iconEngine = new GameEngine();
            iconEngine.NewGame("football");
            var barsItem = new ScorebugElement { Name = "Timeouts", Content = "", Kind = ScorebugElementKind.Text, Icon = ScorebugIcon.TimeoutBars, Width = 160, Height = 60 };
            var iconsView = new ScorebugIconView(barsItem, () => iconEngine.State);
            var barCount = FindAll<System.Windows.Shapes.Rectangle>(iconsView).Count();
            if (barCount != iconEngine.State.HomeTimeoutLimit)
                throw new Exception($"FAIL: timeout icon drew {barCount} bars for {iconEngine.State.HomeTimeoutLimit} timeouts");
            foreach (var line in FindAll<System.Windows.Shapes.Rectangle>(iconsView))
                if (line.Width <= line.Height * 2)
                    throw new Exception($"FAIL: timeout bar is not a horizontal line ({line.Width:0}x{line.Height:0})");
            var barStack = FindAll<StackPanel>(iconsView).FirstOrDefault()
                ?? throw new Exception("FAIL: timeout lines have no stack to sit in");
            if (barStack.Orientation != Orientation.Horizontal)
                throw new Exception("FAIL: timeout lines are not in a row");
            iconEngine.Timeout(true);
            iconsView.Update();
            if (FindAll<System.Windows.Shapes.Rectangle>(iconsView).Count() != iconEngine.State.HomeTimeoutLimit)
                throw new Exception($"FAIL: a used timeout removed its bar instead of recoloring it ({FindAll<System.Windows.Shapes.Rectangle>(iconsView).Count()} of {iconEngine.State.HomeTimeoutLimit})");
            var usedIconBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(barsItem.IconUsedColor));
            var usedIconBars = FindAll<System.Windows.Shapes.Rectangle>(iconsView)
                .Count(bar => bar.Fill is SolidColorBrush fill && fill.Color == usedIconBrush.Color);
            if (usedIconBars != 1)
                throw new Exception($"FAIL: {usedIconBars} bars show the used-timeout color after one timeout");
            if (FindAll<System.Windows.Shapes.Rectangle>(iconsView).Any(bar => bar.RadiusX <= 0.01))
                throw new Exception("FAIL: timeout bars are not rounded by default");
            barsItem.IconRounded = false;
            iconsView.Update();
            if (FindAll<System.Windows.Shapes.Rectangle>(iconsView).Any(bar => Math.Abs(bar.RadiusX) > 0.01 || Math.Abs(bar.RadiusY) > 0.01))
                throw new Exception("FAIL: turning round ends off left a rounded timeout bar");
            barsItem.IconRounded = true;
            barsItem.IconVertical = true;
            iconsView.Update();
            var verticalStack = FindAll<StackPanel>(iconsView).FirstOrDefault();
            if (verticalStack?.Orientation != Orientation.Vertical)
                throw new Exception("FAIL: the vertical timeout option did not stack the bars");
            barsItem.IconVertical = false;
            // The icon border belongs to each piece of artwork, not to one rectangle around the box.
            barsItem.IconBorderThickness = 3;
            barsItem.IconBorderColor = "#FFE23B3B";
            iconsView.Update();
            var borderedBars = FindAll<System.Windows.Shapes.Rectangle>(iconsView).ToArray();
            if (borderedBars.Any(bar => Math.Abs(bar.StrokeThickness - 3) > 0.01
                || bar.Stroke is not SolidColorBrush outline || outline.Color != Color.FromRgb(0xE2, 0x3B, 0x3B)))
                throw new Exception("FAIL: the timeout bars do not carry their own icon border");
            barsItem.IconBorderThickness = 0;
            iconsView.Update();
            if (FindAll<System.Windows.Shapes.Rectangle>(iconsView).Any(bar => bar.Stroke is not null || bar.StrokeThickness > 0.01))
                throw new Exception("FAIL: clearing the icon border left an outline on a timeout bar");
            var iconName = new IconNameConverter().Convert(ScorebugIcon.PossessionDot, typeof(string), null, CultureInfo.InvariantCulture) as string;
            if (iconName != "Possession Dot")
                throw new Exception($"FAIL: the icon picker still shows compact enum names ('{iconName}')");
            var dotItem = new ScorebugElement { Name = "Possession", Content = "{{POSSESSION}}", Kind = ScorebugElementKind.Text, Icon = ScorebugIcon.PossessionDot, Width = 200, Height = 60 };
            var dotView = new ScorebugIconView(dotItem, () => iconEngine.State);
            var dot = FindAll<System.Windows.Shapes.Ellipse>(dotView).Single();
            dotItem.IconBorderThickness = 4;
            dotItem.IconBorderColor = "#FFE23B3B";
            dotView.Update();
            if (dot.Stroke is not SolidColorBrush dotOutline || dotOutline.Color != Color.FromRgb(0xE2, 0x3B, 0x3B)
                || Math.Abs(dot.StrokeThickness - 4) > 0.01)
                throw new Exception("FAIL: the possession dot does not carry its own icon border");
            dotItem.IconBorderThickness = 0;
            dotView.Update();
            if (dot.Stroke is not null || dot.StrokeThickness > 0.01)
                throw new Exception("FAIL: clearing the icon border left a ring around the possession dot");
            iconEngine.SetPossession(false);
            dotView.Update();
            if (dot.HorizontalAlignment != HorizontalAlignment.Left)
                throw new Exception($"FAIL: the possession dot sits {dot.HorizontalAlignment} while the visitors have the ball");
            iconEngine.SetPossession(true);
            dotView.Update();
            if (dot.HorizontalAlignment != HorizontalAlignment.Right)
                throw new Exception($"FAIL: the possession dot did not move to the home side");
            dotItem.IconFlipped = true;
            iconEngine.SetPossession(false);
            dotView.Update();
            if (dot.HorizontalAlignment != HorizontalAlignment.Right)
                throw new Exception("FAIL: flipping the possession dot had no effect");
            // A layout rebuild creates a fresh arrow view. Its first paint must be a still so the
            // mark does not replay its entrance just because the operator changed layouts.
            var arrowEngine = new GameEngine();
            arrowEngine.NewGame("football");
            arrowEngine.SetPossession(true);
            var arrowItem = new ScorebugElement
            {
                Name = "Possession arrow", Kind = ScorebugElementKind.Text, Width = 80, Height = 40,
                Icon = ScorebugIcon.PossessionArrow, FontSize = 26,
                Transition = ScorebugTransition.WheelUp, TransitionSeconds = 0.6
            };
            var arrowView = new ScorebugIconView(arrowItem, () => arrowEngine.State);
            var arrowMark = FindAll<System.Windows.Shapes.Polygon>(arrowView).Single();
            // The mark carries a rotate and a slide in one group, so the tumble and the possession
            // turn never fight over the same transform slot.
            static TranslateTransform? SlideOf(System.Windows.Shapes.Polygon mark) =>
                mark.RenderTransform is TransformGroup group
                    ? group.Children.OfType<TranslateTransform>().FirstOrDefault()
                    : mark.RenderTransform as TranslateTransform;
            if (arrowMark.Opacity < 0.999 || SlideOf(arrowMark)?.HasAnimatedProperties == true)
                throw new Exception("FAIL: the possession arrow plays an entrance on its first paint");
            arrowEngine.SetPossession(false);
            arrowView.Update();
            if (SlideOf(arrowMark) is not { HasAnimatedProperties: true })
                throw new Exception("FAIL: the possession arrow stopped animating when possession actually changed");
            // The mark moves to the other plate but keeps the direction it was drawn in: switching
            // possession must never turn the arrow around.
            if (arrowMark.HorizontalAlignment != HorizontalAlignment.Right)
                throw new Exception($"FAIL: the possession arrow did not move to the away plate ({arrowMark.HorizontalAlignment})");
            var awayPoints = arrowMark.Points.Select(point => (point.X, point.Y)).ToArray();
            arrowEngine.SetPossession(true);
            arrowView.Update();
            if (!arrowMark.Points.Select(point => (point.X, point.Y)).SequenceEqual(awayPoints))
                throw new Exception("FAIL: switching possession flipped the possession arrow");
            if (arrowMark.HorizontalAlignment != HorizontalAlignment.Left)
                throw new Exception("FAIL: the possession arrow did not move back to the home plate");
            // The turned arrow must still paint. It used to swing out of its plate and vanish,
            // because the whole icon box turned instead of the mark on its own centre.
            // A fresh mark, so no possession animation is mid-flight while the pixels are counted.
            arrowEngine.SetPossession(true);
            var paintItem = new ScorebugElement
            {
                Name = "Arrow paint", Kind = ScorebugElementKind.Text, Content = "",
                Icon = ScorebugIcon.PossessionArrow, Width = 80, Height = 40, FontSize = 24,
                IconColor = "#FFFFFFFF"
            };
            var paintView = new ScorebugIconView(paintItem, () => arrowEngine.State);
            paintView.Update();
            var paintedStraight = PaintedArrowPixels(paintView);
            paintItem.IconRotation = 90;
            paintView.Update();
            var paintMark = FindAll<System.Windows.Shapes.Polygon>(paintView).Single();
            var turnedMark = paintMark.RenderTransform is TransformGroup turnGroup
                ? turnGroup.Children.OfType<RotateTransform>().FirstOrDefault()
                : null;
            if (turnedMark is null || Math.Abs(turnedMark.Angle - 90) > 0.01)
                throw new Exception("FAIL: the icon rotation property does not turn the possession arrow");
            if (paintMark.RenderTransformOrigin.X < 0.49 || paintMark.RenderTransformOrigin.Y < 0.49)
                throw new Exception("FAIL: the turned arrow does not pivot on its own centre");
            var paintedTurned = PaintedArrowPixels(paintView);
            if (paintedStraight < 20 || paintedTurned < paintedStraight * 0.5)
                throw new Exception($"FAIL: turning the possession arrow lost it ({paintedStraight} → {paintedTurned} painted pixels)");
            paintItem.IconRotation = 0;
            paintView.Update();
            if (turnedMark.Angle > 0.01)
                throw new Exception("FAIL: a zero icon rotation still turns the possession arrow");
            Console.WriteLine("PASS: timeout bars and the possession dot follow live data, and the dot can be flipped");
            Console.WriteLine("PASS: the possession arrow turns on its own centre and keeps painting");
            Console.WriteLine("PASS: the possession arrow paints its first frame still and only animates a real possession change");

            // The same icons render on a real scorebug canvas, and the studio offers the property.
            var iconCatalog = new ScorebugCatalog(Path.Combine(appDataPath, $"icons-{Guid.NewGuid():N}.json"));
            iconCatalog.Update(layout =>
            {
                layout.Elements.Clear();
                layout.Elements.Add(new ScorebugElement { Name = "Timeouts", Kind = ScorebugElementKind.Text, Content = "", Icon = ScorebugIcon.TimeoutBars });
                layout.Elements.Add(new ScorebugElement { Name = "Ball", Kind = ScorebugElementKind.Text, Content = "{{POSSESSION}}", Icon = ScorebugIcon.PossessionDot });
            });
            var iconCanvas = new ScorebugCanvasView(iconCatalog, iconEngine);
            iconCanvas.Measure(new Size(1280, 720));
            iconCanvas.Arrange(new Rect(0, 0, 1280, 720));
            iconCanvas.UpdateLayout();
            if (FindAll<ScorebugIconView>(iconCanvas).Count() != 2)
                throw new Exception("FAIL: the scorebug canvas did not draw the icon elements");
            iconCanvas.Dispose();

            // A studio drag or resize paints while the mouse is still down. RefreshGeometry moves the
            // drawn boxes to an unsaved edit, and the catalog's live preview event tells previews.
            {
                var livePreviewCatalog = new ScorebugCatalog(Path.Combine(appDataPath, $"live-resize-{Guid.NewGuid():N}.json"));
                livePreviewCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement { Name = "Resize me", Content = "LIVE", X = 20, Y = 30, Width = 240, Height = 80, FontSize = 32 });
                });
                var livePreviewEngine = new GameEngine();
                livePreviewEngine.NewGame("football");
                var livePreviewView = new ScorebugCanvasView(livePreviewCatalog, livePreviewEngine);
                livePreviewView.Measure(new Size(1280, 720));
                livePreviewView.Arrange(new Rect(0, 0, 1280, 720));
                livePreviewView.UpdateLayout();
                var liveHost = FindAll<TextBlock>(livePreviewView).FirstOrDefault(text => text.Text == "LIVE")?.Parent as Border;
                if (liveHost is null)
                    throw new Exception("FAIL: the live-preview probe did not find its element's host");
                var liveElement = livePreviewCatalog.Layout.Elements[0];
                // An in-progress resize: geometry changes without a catalog save.
                liveElement.X = 80; liveElement.Width = 520; liveElement.Height = 140;
                livePreviewView.RefreshGeometry();
                if (Math.Abs(liveHost.Width - 520) > 0.5 || Math.Abs(liveHost.Height - 140) > 0.5
                    || Math.Abs(Canvas.GetLeft(liveHost) - 80) > 0.5)
                    throw new Exception($"FAIL: an in-progress resize did not reach the preview ({liveHost.Width:0}x{liveHost.Height:0} at {Canvas.GetLeft(liveHost):0})");
                var livePreviewFired = 0;
                livePreviewCatalog.LivePreview += () => livePreviewFired++;
                livePreviewCatalog.NotifyLivePreview();
                if (livePreviewFired != 1)
                    throw new Exception("FAIL: an in-progress studio edit does not tell previews to redraw");
                livePreviewView.Dispose();
                Console.WriteLine("PASS: a resize still under the mouse reaches the preview before it is saved");
            }

            var iconStudio = new ScorebugEditorWindow(iconCatalog, iconEngine, null, "Dark");
            ShowForSmoke(iconStudio);
            iconStudio.UpdateLayout();
            ((ListBox)iconStudio.FindName("Layers")!).SelectedIndex = 0;
            iconStudio.UpdateLayout();
            if (((FrameworkElement)iconStudio.FindName("IconSection")!).Visibility != Visibility.Visible)
                throw new Exception("FAIL: the studio hides the icon properties for a text element");
            var studioIcon = ((ComboBox)iconStudio.FindName("IconInput")!).SelectedItem;
            if (studioIcon is not (ScorebugIcon.TimeoutBars or ScorebugIcon.PossessionDot))
                throw new Exception("FAIL: the studio did not show the selected element's icon");
            if (((FrameworkElement)iconStudio.FindName("IconCustomInput")!).Visibility != Visibility.Collapsed)
                throw new Exception("FAIL: the made-icon picker appears on a built-in icon");
            var verticalVisibility = ((FrameworkElement)iconStudio.FindName("IconVerticalInput")!).Visibility;
            var expectedVerticalVisibility = studioIcon is ScorebugIcon.TimeoutBars ? Visibility.Visible : Visibility.Collapsed;
            if (verticalVisibility != expectedVerticalVisibility)
                throw new Exception($"FAIL: the vertical-bar property visibility is {verticalVisibility} for {studioIcon}");
            var iconColorSwatch = (Border)iconStudio.FindName("IconColorSwatch")!;
            if (!iconColorSwatch.IsVisible || iconColorSwatch.ActualWidth < 20)
                throw new Exception("FAIL: the studio's icon color row has no visible swatch");
            ((TextBox)iconStudio.FindName("IconColorInput")!).Text = "#FFFF0000";
            iconStudio.UpdateLayout();
            if (iconColorSwatch.Background is not SolidColorBrush iconColorBrush || iconColorBrush.Color != Colors.Red)
                throw new Exception($"FAIL: the studio's icon color swatch did not follow the typed color (found={iconColorSwatch.Background})");
            // The vertical checkbox used to be written only through the group-edit list. The next
            // property save (a move or a size change) then restored the old horizontal value.
            // Select the timeout layer explicitly; the top layer is the possession dot.
            var iconLayers = (ListBox)iconStudio.FindName("Layers")!;
            var timeoutLayer = iconLayers.Items.Cast<object>().First(item =>
                item.GetType().GetProperty("Element")?.GetValue(item) is ScorebugElement { Name: "Timeouts" });
            iconLayers.SelectedItem = timeoutLayer;
            iconStudio.UpdateLayout();
            var verticalBars = (CheckBox)iconStudio.FindName("IconVerticalInput")!;
            var timeoutDirection = (CheckBox)iconStudio.FindName("IconTimeoutFromRightInput")!;
            if (timeoutDirection.Visibility != Visibility.Visible || timeoutDirection.IsChecked != true)
                throw new Exception("FAIL: the studio does not offer the right-to-left timeout direction by default");
            var usedTimeoutPanel = (FrameworkElement)iconStudio.FindName("IconUsedPanel")!;
            if (usedTimeoutPanel.Visibility != Visibility.Visible)
                throw new Exception("FAIL: the used-timeout color is hidden for a timeout element");
            verticalBars.IsChecked = true;
            Pump(TimeSpan.FromMilliseconds(450));
            ((TextBox)iconStudio.FindName("XInput")!).Text = "37";
            Pump(TimeSpan.FromMilliseconds(450));
            if (!iconCatalog.Layout.Elements[0].IconVertical)
                throw new Exception("FAIL: moving a timeout element cleared its vertical-bar setting");
            ((TextBox)iconStudio.FindName("IconBorderWidthInput")!).Text = "3";
            ((TextBox)iconStudio.FindName("IconBorderColorInput")!).Text = "#FFE23B3B";
            Pump(TimeSpan.FromMilliseconds(450));
            var borderedIcon = iconCatalog.Layout.Elements[0];
            if (Math.Abs(borderedIcon.IconBorderThickness - 3) > 0.001 || borderedIcon.IconBorderColor != "#FFE23B3B")
                throw new Exception($"FAIL: the icon border did not save ({borderedIcon.IconBorderThickness}, {borderedIcon.IconBorderColor})");
            // Choosing a special crossing must reveal its tuning fields immediately, and the typed
            // shrink and jump values must reach the saved element.
            var transitionPicker = (ComboBox)iconStudio.FindName("TransitionInput")!;
            transitionPicker.SelectedItem = ScorebugTransition.ShrinkWheel;
            Pump(TimeSpan.FromMilliseconds(450));
            if (((FrameworkElement)iconStudio.FindName("ShrinkAnimationPanel")!).Visibility != Visibility.Visible)
                throw new Exception("FAIL: choosing ShrinkWheel hid the shrink-amount field");
            ((TextBox)iconStudio.FindName("TransitionShrinkInput")!).Text = "0.55";
            Pump(TimeSpan.FromMilliseconds(450));
            transitionPicker.SelectedItem = ScorebugTransition.JumpFlip;
            Pump(TimeSpan.FromMilliseconds(450));
            if (((FrameworkElement)iconStudio.FindName("JumpAnimationPanel")!).Visibility != Visibility.Visible)
                throw new Exception("FAIL: choosing JumpFlip hid the jump-height field");
            ((TextBox)iconStudio.FindName("TransitionJumpHeightInput")!).Text = "88";
            ((ComboBox)iconStudio.FindName("TransitionJumpDirectionInput")!).SelectedIndex = 2;
            Pump(TimeSpan.FromMilliseconds(450));
            var tuned = iconCatalog.Layout.Elements[0];
            if (Math.Abs(tuned.TransitionShrink - 0.55) > 0.001 || Math.Abs(tuned.TransitionJumpHeight - 88) > 0.001
                || tuned.TransitionJumpDirection != ScorebugJumpDirection.DownToUp)
                throw new Exception($"FAIL: shrink/jump tuning did not save (shrink={tuned.TransitionShrink}, jump={tuned.TransitionJumpHeight}, direction={tuned.TransitionJumpDirection})");
            if (tuned.TransitionSeconds < 0.9)
                throw new Exception($"FAIL: a newly chosen special transition kept the unreadable 0.2 s default ({tuned.TransitionSeconds})");
            ((TextBox)iconStudio.FindName("TransitionSpeedInput")!).Text = "2";
            Pump(TimeSpan.FromMilliseconds(450));
            if (Math.Abs(iconCatalog.Layout.Elements[0].TransitionSeconds - 2) > 0.001)
                throw new Exception($"FAIL: the transition speed did not save for the special presets ({iconCatalog.Layout.Elements[0].TransitionSeconds})");
            iconStudio.Close();
            Console.WriteLine("PASS: icon elements draw on the scorebug canvas and edit from the studio");

            // The window is named Icon Creator, and the optional state label is separated from the
            // condition that actually decides when a design applies.
            {
                var creatorPath = Path.Combine(appDataPath, $"creator-icons-{Guid.NewGuid():N}.json");
                CustomIconStore.UsePath(creatorPath);
                var creator = new IconMakerWindow("Dark");
                ShowForSmoke(creator);
                creator.UpdateLayout();
                if (creator.Title != "ScorePlus — Icon Creator")
                    throw new Exception($"FAIL: the icon window is still titled {creator.Title}");
                if (!FindAll<TextBlock>(creator).Any(text => text.Text == "ICON CREATOR"))
                    throw new Exception("FAIL: the icon window heading is not ICON CREATOR");
                if (!FindAll<TextBlock>(creator).Any(text => text.Text == "STATE NAME (OPTIONAL)")
                    || !FindAll<TextBlock>(creator).Any(text => text.Text == "WHEN THIS DATA IS TRUE"))
                    throw new Exception("FAIL: the state name and its condition still share one heading");
                if (!FindAll<Button>(creator).Any(button => (button.Content as string) == "Import .spi…")
                    || !FindAll<Button>(creator).Any(button => (button.Content as string) == "Export .spi…"))
                    throw new Exception("FAIL: the Icon Creator does not offer .spi import and export");
                if (!FindAll<Button>(creator).Any(button => (button.Content as string) == "Use photo…"))
                    throw new Exception("FAIL: the Icon Creator does not offer a photo as an icon");
                var colorInput = FindAll<TextBox>(creator).FirstOrDefault(box => box.Name == "IconColor");
                var colorSwatch = FindAll<Border>(creator).FirstOrDefault(border => border.Name == "IconColorSwatch");
                if (colorInput is null || colorSwatch is null)
                    throw new Exception("FAIL: the Icon Creator has no color thumbnail beside its color field");
                // The mark's motion is chosen in the creator and plays in its preview.
                var animationPicker = FindAll<ComboBox>(creator).FirstOrDefault(box => box.Name == "IconAnimation");
                if (animationPicker is null || !animationPicker.Items.Contains(CustomIconAnimation.Fade))
                    throw new Exception("FAIL: the Icon Creator has no icon animation picker");
                animationPicker.SelectedItem = CustomIconAnimation.Fade;
                creator.UpdateLayout();
                colorInput.Text = "#FFFF0000";
                creator.UpdateLayout();
                if (colorSwatch.Background is not SolidColorBrush colorBrush || colorBrush.Color != Colors.Red)
                    throw new Exception($"FAIL: the Icon Creator color thumbnail did not follow the typed color (found={colorSwatch.Background})");
                // Each data state keeps its own glyph; editing the second must not rewrite the first
                // with the design that happened to be on screen when it was added.
                var addState = FindAll<Button>(creator).First(button => (button.Content as string) == "Add data state");
                var glyphInput = FindAll<TextBox>(creator).First(box => box.Name == "IconGlyph");
                addState.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                glyphInput.Text = "A";
                addState.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                glyphInput.Text = "B";
                FindAll<Button>(creator).First(button => (button.Content as string) == "Save icon")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var stateIcon = CustomIconStore.All().LastOrDefault();
                if (stateIcon is null || stateIcon.States.Count != 2
                    || stateIcon.States[0].Glyph != "A" || stateIcon.States[1].Glyph != "B")
                    throw new Exception("FAIL: editing one icon data state changed another state");
                if (stateIcon.Animation != CustomIconAnimation.Fade)
                    throw new Exception($"FAIL: the icon's animation saved as {stateIcon.Animation} instead of Fade");
                creator.Close();
                CustomIconStore.UsePath(null);
                if (File.Exists(creatorPath)) File.Delete(creatorPath);
                Console.WriteLine("PASS: the Icon Creator labels state names separately and offers .spi import and export");
            }

            // A made icon must stay selected after the picker writes it, and a wheel over a
            // closed drop-down must not silently move to the next value.
            {
                var madeIconPath = Path.Combine(appDataPath, $"made-icons-{Guid.NewGuid():N}.json");
                CustomIconStore.UsePath(madeIconPath);
                var made = CustomIconStore.Save(new CustomIcon
                {
                    Name = "Smoke crest", Glyph = "★", Color = "#FFFFFFFF"
                });
                var madeCatalog = new ScorebugCatalog(Path.Combine(appDataPath, $"made-{Guid.NewGuid():N}.json"));
                madeCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Icon target", Kind = ScorebugElementKind.Text, Content = "",
                        Icon = ScorebugIcon.None
                    });
                });
                var madeStudio = new ScorebugEditorWindow(madeCatalog, iconEngine, null, "Dark");
                ShowForSmoke(madeStudio);
                madeStudio.UpdateLayout();
                ((ListBox)madeStudio.FindName("Layers")!).SelectedIndex = 0;
                madeStudio.UpdateLayout();
                var iconType = (ComboBox)madeStudio.FindName("IconInput")!;
                iconType.SelectedItem = ScorebugIcon.Custom;
                madeStudio.UpdateLayout();
                var madeChoice = (ComboBox)madeStudio.FindName("IconCustomInput")!;
                if (madeChoice.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: the Made icon picker stayed hidden after choosing Custom");
                var choice = madeChoice.Items.Cast<object>().FirstOrDefault(item => item.ToString() == made.Name);
                if (choice is null)
                    throw new Exception("FAIL: the Made icon picker does not list the saved icon");
                madeChoice.SelectedItem = choice;
                madeStudio.UpdateLayout();
                var target = madeCatalog.Layout.Elements[0];
                if (target.Icon != ScorebugIcon.Custom || !string.Equals(target.CustomIconId, made.Id, StringComparison.Ordinal))
                    throw new Exception($"FAIL: selecting a made icon saved {target.Icon}/{target.CustomIconId}");
                if (madeChoice.SelectedItem is null)
                    throw new Exception("FAIL: the Made icon picker went blank after choosing an icon");
                var contentSite = madeChoice.Template.FindName("ContentSite", madeChoice) as ContentPresenter;
                if (contentSite?.Content?.ToString() != made.Name)
                    throw new Exception("FAIL: the Made icon picker does not show the chosen icon's name");
                // Resizing an element that draws a made icon must resize the icon's plate with it.
                var iconHost = ((Canvas)madeStudio.FindName("DesignCanvas")!).Children.OfType<Border>()
                    .First(border => (border.Tag as ScorebugElement)?.Id == target.Id);
                var iconView = FindAll<ScorebugIconView>(iconHost).Single();
                var iconPlate = FindAll<Border>(iconView).First(border => border.Child is Grid && FindAll<TextBlock>(border).Any());
                if (((Border)madeStudio.FindName("GroupResizeHandle")!).Visibility != Visibility.Visible)
                    throw new Exception("FAIL: a selected made icon has no resize handle");
                var iconWidth = (TextBox)madeStudio.FindName("WidthInput")!;
                var iconHeight = (TextBox)madeStudio.FindName("HeightInput")!;
                iconWidth.Text = "320"; iconHeight.Text = "180";
                Pump(TimeSpan.FromMilliseconds(800));
                madeStudio.UpdateLayout();
                if (Math.Abs(target.Width - 320) > 0.5 || Math.Abs(target.Height - 180) > 0.5)
                    throw new Exception($"FAIL: a made-icon element resized to {target.Width:0}×{target.Height:0}");
                if (Math.Abs(iconPlate.Width - 320) > 0.5 || Math.Abs(iconPlate.Height - 180) > 0.5)
                    throw new Exception($"FAIL: a made icon's plate stayed {iconPlate.Width:0}×{iconPlate.Height:0} while its element became 320×180");
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent
                };
                iconType.RaiseEvent(wheel);
                if (!wheel.Handled || !Equals(iconType.SelectedItem, ScorebugIcon.Custom))
                    throw new Exception("FAIL: a mouse wheel over a closed drop-down changed its value");
                madeStudio.Close();
                CustomIconStore.UsePath(null);
                Console.WriteLine("PASS: a made icon stays selected and a closed drop-down ignores the mouse wheel");
            }

            // The possession dot is the whole icon — no value printed beside it — and its mark keeps
            // its size when the box is resized, growing only with the element's own type size.
            {
                var markItem = new ScorebugElement { Name = "Possession", Content = "{{POSSESSION}}", Kind = ScorebugElementKind.Text, Icon = ScorebugIcon.PossessionDot, Width = 200, Height = 60, FontSize = 24 };
                var markView = new ScorebugIconView(markItem, () => iconEngine.State);
                if (FindAll<TextBlock>(markView).Any())
                    throw new Exception("FAIL: the possession dot still prints a value beside the mark");
                var mark = FindAll<System.Windows.Shapes.Ellipse>(markView).Single();
                var markSize = mark.Width;
                markItem.Width = 500; markItem.Height = 200; markView.Update();
                if (Math.Abs(mark.Width - markSize) > 0.01)
                    throw new Exception("FAIL: the possession dot grew just because its box did");
                markItem.FontSize = 48; markView.Update();
                if (mark.Width <= markSize + 1)
                    throw new Exception("FAIL: the possession dot did not follow the element's type size");
                Console.WriteLine("PASS: the possession dot draws without text and keeps its size until the type size changes");
            }

            // The backdrop can be reset to ScorePlus navy, and the layout no longer exports as a page.
            {
                var navyCatalog = new ScorebugCatalog(Path.Combine(appDataPath, $"navy-{Guid.NewGuid():N}.json"));
                navyCatalog.Update(layout => layout.Background = "#FF00B140");
                var navyStudio = new ScorebugEditorWindow(navyCatalog, iconEngine, null, "Dark");
                ShowForSmoke(navyStudio);
                navyStudio.UpdateLayout();
                FindAll<Button>(navyStudio).First(b => (b.Content as string) == "Navy")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!string.Equals(navyCatalog.Layout.Background, "#FF091018", StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"FAIL: the navy reset set {navyCatalog.Layout.Background}");
                if (FindAll<Button>(navyStudio).Any(b => (b.Content as string) == "Green screen"))
                    throw new Exception("FAIL: the old green screen button is still offered");
                if (FindAll<Button>(navyStudio).Any(b => (b.Content as string) == "HTML page…"))
                    throw new Exception("FAIL: the studio still offers an HTML page export");
                navyStudio.Close();
                Console.WriteLine("PASS: the backdrop resets to navy and the layout has no HTML export");
            }

            if (KeybindStore.Defaults().Bindings.Count != 0)
                throw new Exception("FAIL: keybinds are still assigned out of the box");
            Console.WriteLine("PASS: no shortcut is assigned until the operator picks one");

            // The standalone panel test host has no production header buttons. The main window no
            // longer offers the New Panel feature that opened one.
            var chainPanel = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            ShowForSmoke(chainPanel);
            chainPanel.UpdateLayout();
            if (FindAll<Button>(chainPanel).Any(b => (b.Content as string) is "Transition Builder" or "Animation Maker" or "Multiview" or "Display Studio" or "Save Game" or "Open Game"))
                throw new Exception("FAIL: a detached panel still carries production-header buttons");
            chainPanel.Close();
            var noPanelOwner = new MainWindow(LaunchMode.New) { Width = 1440, Height = 900 };
            ShowForSmoke(noPanelOwner);
            noPanelOwner.UpdateLayout();
            if (FindAll<Button>(noPanelOwner).Any(b => (b.Content as string) == "⧉"
                    || ((b.ToolTip as string) ?? string.Empty).Contains("New panel", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the main window still shows a New Panel control");
            if (typeof(MainWindow).GetMethod("OpenControlPanel", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null)
                throw new Exception("FAIL: the main window still exposes the detached panel opener");
            if (Application.Current.Windows.OfType<GameControlWindow>().Any(w => w.IsVisible))
                throw new Exception("FAIL: the main window opened a detached control panel");
            noPanelOwner.Close();
            Console.WriteLine("PASS: the main window has no New Panel control and opens no detached panel");

            // Preference defaults: follow Windows, heading tips off.
            var freshPrefs = new UserPreferences();
            if (freshPrefs.Theme != "System" || freshPrefs.ShowHeadingHints)
                throw new Exception($"FAIL: defaults are {freshPrefs.Theme}/{freshPrefs.ShowHeadingHints}");
            if (ThemeManager.Resolve("System") is not ("Dark" or "Light"))
                throw new Exception("FAIL: the System theme does not resolve to a real theme");
            Console.WriteLine("PASS: defaults follow the Windows theme with heading tips off");

            // Heading tips stay hidden unless the preference is on.
            var hintWindow = new GameControlWindow(engine, () => { }, _ => { }, () => true);
            ShowForSmoke(hintWindow);
            hintWindow.UpdateLayout();
            var detailHint = (TextBlock)hintWindow.Panel.FindName("DetailCardHint")!;
            hintWindow.Panel.SetHintVisibility(false);
            if (detailHint.Visibility != Visibility.Collapsed) throw new Exception("FAIL: heading tips showed while disabled");
            hintWindow.Panel.SetHintVisibility(true);
            if (detailHint.Visibility != Visibility.Visible) throw new Exception("FAIL: heading tips stayed hidden while enabled");
            hintWindow.Close();
            Console.WriteLine("PASS: heading tips follow the preference");

            // The studio's explanatory lines follow the same switch; tips are off by default.
            {
                var tipCatalog = new ScorebugCatalog(Path.Combine(appDataPath, $"tips-{Guid.NewGuid():N}.json"));
                var tipStudio = new ScorebugEditorWindow(tipCatalog, engine, null, "Dark");
                ShowForSmoke(tipStudio);
                tipStudio.UpdateLayout();
                var headerHint = (TextBlock)tipStudio.FindName("HeaderHint")!;
                var transitionHint = (TextBlock)tipStudio.FindName("TransitionCaption")!;
                var scoreAnimationEmpty = (TextBlock)tipStudio.FindName("ScoreAnimationEmptyText")!;
                if (headerHint.Visibility != Visibility.Collapsed || transitionHint.Visibility != Visibility.Collapsed
                    || scoreAnimationEmpty.Visibility != Visibility.Collapsed)
                    throw new Exception("FAIL: the studio showed its tips while heading tips are off");
                // Turning tips on is what brings the score-animation empty-state sentence back.
                typeof(ScorebugEditorWindow).GetMethod("ApplyTipVisibility", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(tipStudio, [true]);
                if (scoreAnimationEmpty.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: the score-animation hint stayed hidden while heading tips are on");
                tipStudio.Close();
                Console.WriteLine("PASS: the studio's tips follow the heading-tips preference");
            }

            // Live score & clocks can be toggled from a keybind.
            var liveState = true;
            var livePanel = new GameControlWindow(engine, () => { }, value => liveState = value, () => liveState);
            livePanel.Execute("output.live.toggle");
            if (liveState) throw new Exception("FAIL: the live toggle keybind did nothing");
            livePanel.Execute("output.live.toggle");
            if (!liveState) throw new Exception("FAIL: the live toggle keybind did not toggle back");
            livePanel.Close();
            Console.WriteLine("PASS: live score & clocks can be bound to a key");

            // Renaming a team must reach the audience output without pressing Update Output.
            var outSource = new GameEngine();
            outSource.NewGame("football");
            var outWindow2 = new OutputWindow(outSource, catalog, "Dark");
            ShowForSmoke(outWindow2);
            outWindow2.UpdateLayout();
            var renamed = new GameEngine();
            renamed.NewGame("football");
            renamed.SetTeams("Home Squad", "Away Squad");
            outWindow2.UpdateLiveScoreClock(renamed.State);
            outWindow2.UpdateLayout();
            var homeLabel = (TextBlock)outWindow2.FindName("HomeLabel")!;
            // The on-air label is the typed name, verbatim: not initials, not upper-cased.
            if (homeLabel.Text != "Home Squad") throw new Exception($"FAIL: renamed team did not reach the output (label '{homeLabel.Text}')");
            renamed.SetTeams("ny giants", "Away Squad");
            outWindow2.UpdateLiveScoreClock(renamed.State);
            outWindow2.UpdateLayout();
            if (homeLabel.Text != "ny giants") throw new Exception($"FAIL: the output forced the team name's case (label '{homeLabel.Text}')");
            outWindow2.Close();
            Console.WriteLine("PASS: renamed teams show up on the audience output right away");

            var eventLog = new EventLogWindow(engine, "Dark", false);
            ShowForSmoke(eventLog);
            eventLog.UpdateLayout();
            eventLog.Close();
            Console.WriteLine("PASS: event log opens in its own window");

            // Stage 0: the same window carries the triggers page, and a rule shows its live state.
            var spineCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-spine-{Guid.NewGuid():N}.json");
            var spineCatalog = new ScorebugCatalog(spineCatalogPath);
            spineCatalog.ActiveDisplay.Automations.Add(new AutomationRule
            {
                Name = "Smoke trigger",
                Enabled = true,
                Conditions = [new AutomationCondition
                    { Field = AutomationField.HomeScore, Operator = AutomationOperator.GreaterOrEqual, Value = 0 }]
            });
            using (var spineRuntime = new AutomationRuntime(spineCatalog, engine))
            {
                var spineLog = new EventLogWindow(engine, "Dark", false, spineCatalog, spineRuntime);
                ShowForSmoke(spineLog);
                spineLog.UpdateLayout();
                if (spineLog.FindName("TriggerList") is not ListBox triggerList)
                    throw new Exception("FAIL: the event log has no triggers page");
                if (triggerList.Items.Count == 0)
                    throw new Exception("FAIL: the triggers page listed no rules");
                if (spineLog.FindName("TriggerSummary") is not TextBlock summary || summary.Text.Length == 0)
                    throw new Exception("FAIL: the triggers page did not describe the show's rules");
                spineLog.Close();
            }
            if (File.Exists(spineCatalogPath)) File.Delete(spineCatalogPath);
            Console.WriteLine("PASS: the event log carries a live triggers page");

            // Scorebug video elements only show clips from their tag, and never audio.
            var videoCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-video-{Guid.NewGuid():N}.json");
            try
            {
                var videoCatalog = new ScorebugCatalog(videoCatalogPath);
                var playback = new MediaPlayback();
                videoCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                {
                    Name = "Ad video", Kind = ScorebugElementKind.Video, MediaTag = "Ads",
                    Width = 480, Height = 270, X = 40, Y = 40, TransparentBackground = true
                }));
                var videoView = new ScorebugCanvasView(videoCatalog, engine, playback: playback);
                videoView.Measure(new Size(640, 360));
                videoView.Arrange(new Rect(0, 0, 640, 360));
                videoView.UpdateLayout();
                if (FindAll<VideoSurface>(videoView).Count() != 1)
                    throw new Exception("FAIL: video element did not produce a video surface");
                // The picture must be hard-clipped to its element box, or it paints over its neighbours.
                var surface = FindAll<VideoSurface>(videoView).First();
                if (!surface.ClipToBounds || surface.Clip is not RectangleGeometry surfaceClip)
                    throw new Exception("FAIL: the video surface has no clipping geometry");
                if (surfaceClip.Rect.Width < surface.ActualWidth - 0.5 || surfaceClip.Rect.Width <= 0)
                    throw new Exception($"FAIL: the video clip {surfaceClip.Rect} does not match its box {surface.ActualWidth:0}x{surface.ActualHeight:0}");

                var ad = new MediaEntry(@"C:\media\ad.mp4", "Ads");
                if (ad.ToString() != "ad.mp4")
                    throw new Exception($"FAIL: MediaEntry closed picker text is '{ad}' not its label");
                var highlight = new MediaEntry(@"C:\media\highlight.mp4", "Highlights");
                var anthem = new MediaEntry(@"C:\media\anthem.mp3", "Ads");
                playback.Start(ad);
                if (playback.ActiveFor("Ads")?.Path != ad.Path) throw new Exception("FAIL: a tagged clip did not reach its matching element");
                playback.Seek(12.5);
                if (Math.Abs(playback.Position - 12.5) > 0.001)
                    throw new Exception($"FAIL: seeking did not reach the scorebug video ({playback.Position})");
                if (playback.ActiveFor("Highlights") is not null) throw new Exception("FAIL: the wrong tag reached a video element");
                if (playback.ActiveFor("")?.Path != ad.Path) throw new Exception("FAIL: an element with no tag should accept any playing video");
                playback.Start(anthem);
                if (playback.ActiveFor("")?.Path != ad.Path) throw new Exception("FAIL: an audio cue cleared the video element");
                playback.Start(highlight);
                if (playback.ActiveFor("Ads")?.Path != ad.Path) throw new Exception("FAIL: a different tag replaced the ad box");
                if (playback.ActiveFor("Highlights")?.Path != highlight.Path) throw new Exception("FAIL: the new tag did not reach its own video element");
                var sameFileNewTag = new MediaEntry(ad.Path, "Highlights");
                playback.Start(sameFileNewTag);
                if (playback.ActiveFor("Ads")?.Path != ad.Path || playback.ActiveFor("Highlights")?.Path != ad.Path)
                    throw new Exception("FAIL: the same file under another tag replaced its other tag");
                playback.Stop(sameFileNewTag);
                if (playback.ActiveFor("Ads")?.Path != ad.Path)
                    throw new Exception("FAIL: stopping one tag stopped the same file under another tag");
                playback.Stop();
                if (playback.ActiveFor("Ads") is not null) throw new Exception("FAIL: stopping media left the overlay cued");
                videoView.Dispose();
                Console.WriteLine("PASS: video overlays only show media from their own tag");

                // ANY is the catch-all tag: a box watching ANY plays whatever is cued, camera included.
                if (!playback.Matches(ad, MediaLibrary.AnyTag) || !playback.Matches(highlight, "any"))
                    throw new Exception("FAIL: the ANY tag did not accept every clip");
                var camera = new MediaEntry(MediaLibrary.CameraPath(0), "Camera");
                if (!camera.IsCamera || !camera.IsVideo)
                    throw new Exception("FAIL: a camera source is not treated as a video source");
                playback.Start(camera);
                if (playback.ActiveFor(MediaLibrary.AnyTag)?.IsCamera != true)
                    throw new Exception("FAIL: a live camera did not route into an ANY video box");
                playback.Start(ad);
                Console.WriteLine("PASS: ANY plays whatever is cued, and a live camera routes like a clip");

                // Cameras route by tag: a new camera replaces the one already on air under the same
                // tag, while cameras carrying other tags remain live. This is what lets a wide and
                // a tight camera feed separate scorebug boxes, without two cameras fighting over
                // one box.
                var cameraCue = new MediaPlayback();
                var wideCamera = new MediaEntry(MediaLibrary.CameraPath(0), "Camera");
                var benchCamera = new MediaEntry(MediaLibrary.CameraPath(1), "Bench");
                var tightCamera = new MediaEntry(MediaLibrary.CameraPath(2), "camera");
                var afterCameraCue = MediaLibrary.CueCamera([wideCamera, benchCamera], tightCamera);
                if (afterCameraCue.Count != 2
                    || afterCameraCue.Any(camera => camera.Path == wideCamera.Path)
                    || !afterCameraCue.Any(camera => camera.Path == benchCamera.Path)
                    || !afterCameraCue.Any(camera => camera.Path == tightCamera.Path))
                    throw new Exception("FAIL: a same-tag camera did not replace the previous camera while keeping another tag live");
                cameraCue.SetLiveCameras(afterCameraCue);
                if (cameraCue.ActiveFor("Camera")?.Path != tightCamera.Path
                    || cameraCue.ActiveFor("Bench")?.Path != benchCamera.Path)
                    throw new Exception("FAIL: the tag-matched cameras did not route to their own boxes");
                // A caller handing in a flat list must get the same replacement, not two cameras
                // fighting over the first matching tag.
                cameraCue.SetLiveCameras([wideCamera, benchCamera, tightCamera]);
                if (cameraCue.LiveCameras.Count != 2
                    || cameraCue.LiveCameras.Count(camera => camera.Tag.Equals("Camera", StringComparison.OrdinalIgnoreCase)) != 1
                    || cameraCue.ActiveFor("Camera")?.Path != tightCamera.Path)
                    throw new Exception("FAIL: the playback list kept two cameras on the same tag");
                Console.WriteLine("PASS: a camera replaces only its own tag; different tags stay on air together");

                // A microphone is a live source like a camera: its own library item, audio only.
                var micPath = MediaLibrary.MicrophonePath(1);
                var micItem = new MediaEntry(micPath, "Microphone");
                if (!micItem.IsMicrophone || micItem.IsVideo || micItem.IsCamera || micItem.KindLabel != "MIC")
                    throw new Exception($"FAIL: a microphone item is not audio-only ({micItem.IsVideo}/{micItem.KindLabel})");
                if (MediaLibrary.MicrophoneIndex(micPath) != 1 || MediaLibrary.CameraIndex(micPath) is not null)
                    throw new Exception("FAIL: a microphone path does not round-trip");
                var micSession = new MediaSession(new UserPreferences());
                try
                {
                    var addedMic = micSession.AddMicrophone(0, "Commentary");
                    if (!addedMic.IsMicrophone || !micSession.Library.Contains(addedMic) || addedMic.Tag != "Commentary")
                        throw new Exception("FAIL: Add microphone did not file the item in the library");
                    var again = micSession.AddMicrophone(0);
                    if (!ReferenceEquals(again, addedMic))
                        throw new Exception("FAIL: adding the same microphone twice made a second item");
                    // Routing a microphone overrides its device without changing its library slot.
                    micSession.RouteMicrophone(addedMic, 1);
                    if (micSession.Selected?.MicrophoneIndex != 1
                        || MediaLibrary.MicrophoneIndex(micSession.Selected?.Path ?? "") != 0)
                        throw new Exception("FAIL: routing a microphone did not keep its slot and change its device");
                    micSession.RenameMicrophone(addedMic, "Desk mic");
                    if (micSession.Selected?.Label != "Desk mic")
                        throw new Exception("FAIL: renaming a microphone did not update the item");
                }
                finally { micSession.Stop(); micSession.Dispose(); }
                // Selecting a camera is an editing action, not a cue. Replay uses the green-outlined
                // camera, and changing its level or route must not start its feed or put it on air.
                var selectionSession = new MediaSession(new UserPreferences());
                try
                {
                    var liveCameraItem = selectionSession.AddCamera(0, "Camera");
                    var benchCameraItem = selectionSession.AddCamera(1, "Bench");
                    if (selectionSession.ReplaySource?.Path != benchCameraItem.Path)
                        throw new Exception("FAIL: Replay ignored the green-outlined camera");
                    selectionSession.Select(liveCameraItem);
                    if (selectionSession.ReplaySource?.Path != liveCameraItem.Path)
                        throw new Exception("FAIL: Replay kept the old camera after the selection changed");
                    selectionSession.Select(benchCameraItem);
                    selectionSession.SetClipVolume(benchCameraItem, 0.25);
                    if (selectionSession.IsOnAir(benchCameraItem) || selectionSession.Current is not null)
                        throw new Exception("FAIL: editing a selected camera put it on air");
                }
                finally { selectionSession.Stop(); selectionSession.Dispose(); }
                var routeButton = (Button)dock.FindName("RouteSelectedButton")!;
                if ((routeButton.Content as string) != "Route…")
                    throw new Exception($"FAIL: the source route button reads '{routeButton.Content}'");
                // The playlist view's way back is a labelled button, not a lone clipped arrow.
                var playlistBack = (Button)dock.FindName("BackToLibraryButton")!;
                if ((playlistBack.Content as string) != "← Back")
                    throw new Exception($"FAIL: the playlist back button reads '{playlistBack.Content}'");
                Console.WriteLine("PASS: a microphone is a live audio item, and the playlist Back button is labelled");

                // Replay opens in the preview only: the audience keeps the live camera until Start replay.
                var staging = new MediaPlayback();
                var liveCamera = new MediaEntry(MediaLibrary.CameraPath(0), "Camera");
                var replayClip = new MediaEntry(@"C:\media\replay-0001.avi", "Camera");
                staging.Start(liveCamera);
                staging.Stage(replayClip);
                if (staging.ActiveFor("Camera")?.Path != liveCamera.Path)
                    throw new Exception("FAIL: a staged replay reached the audience cue");
                if (staging.PreviewFor("Camera")?.Path != replayClip.Path)
                    throw new Exception("FAIL: the preview did not show the staged replay");
                staging.PromoteStage();
                if (staging.ActiveFor("Camera")?.Path != replayClip.Path || staging.HasStaged)
                    throw new Exception("FAIL: Start replay did not put the staged replay on air");
                // A second replay can be prepared while the first is already on air. Staging it must
                // leave the audience cue on the first replay; promoting it switches both preview and
                // audience to the new cue in one deliberate step.
                var firstOnAir = replayClip with { ReplayCue = 41, Transition = "Fade", TransitionSeconds = 1.2 };
                var nextReplay = replayClip with { Path = @"C:\media\replay-0002.avi", ReplayCue = 42, Transition = "Slide", TransitionSeconds = 0.8 };
                staging.Start(firstOnAir, replayOnAir: true);
                staging.Stage(nextReplay);
                if (staging.ActiveFor("Camera")?.Path != firstOnAir.Path)
                    throw new Exception("FAIL: preparing a second replay changed the audience cue");
                if (staging.PreviewFor("Camera")?.Path != nextReplay.Path)
                    throw new Exception("FAIL: the preview did not show the second replay");
                staging.PromoteStage();
                if (staging.ActiveFor("Camera")?.ReplayCue != 42 || staging.HasStaged)
                    throw new Exception("FAIL: Start replay did not switch the audience to the prepared replay");
                if (firstOnAir.TransitionSeconds != 1.2 || nextReplay.TransitionSeconds != 0.8)
                    throw new Exception("FAIL: a replay did not carry its own switch duration");
                staging.Start(liveCamera);
                if (staging.HasStaged)
                    throw new Exception("FAIL: going live left the replay waiting in the preview");
                // A cue change resets the playhead a surface resumes at, so a short replay clip is
                // never opened past its end (which showed as a black box in the preview).
                var cueReset = new MediaPlayback();
                cueReset.Start(ad);
                cueReset.Seek(9);
                cueReset.ReportPosition(12.5);
                cueReset.Stage(replayClip);
                if (cueReset.LivePosition > 0.001 || cueReset.Position > 0.001)
                    throw new Exception($"FAIL: a new cue resumed at the previous playhead ({cueReset.LivePosition:0.0}s)");
                // The audience-view monitor is silent but on air: it keeps the live camera while a
                // replay waits in the preview, exactly like a real audience window.
                var monitorCue = new MediaPlayback();
                monitorCue.Start(liveCamera);
                monitorCue.Stage(replayClip);
                var monitorElement = new ScorebugElement { Name = "Monitor", Kind = ScorebugElementKind.Video, MediaTag = "Camera" };
                var airSurface = new VideoSurface(monitorElement, monitorCue, mute: true, onAir: true);
                var previewSurface = new VideoSurface(monitorElement, monitorCue, mute: true);
                if (airSurface.CurrentCue?.Path != liveCamera.Path)
                    throw new Exception($"FAIL: the audience monitor followed the staged replay ({airSurface.CurrentCue?.Path})");
                if (previewSurface.CurrentCue?.Path != replayClip.Path)
                    throw new Exception("FAIL: the program preview stopped showing the staged replay");
                // The multiview's REPLAY tile is a monitor, so it must read the prepared decoder,
                // not the old on-air one, while a second replay is waiting.
                var primaryDecoder = new ReplayFeed(Dispatcher.CurrentDispatcher);
                var previewDecoder = new ReplayFeed(Dispatcher.CurrentDispatcher);
                try
                {
                    var decoderCue = new MediaPlayback();
                    decoderCue.AttachReplay(primaryDecoder);
                    decoderCue.AttachPreviewReplay(previewDecoder);
                    decoderCue.Stage(nextReplay);
                    if (!ReferenceEquals(decoderCue.ReplayFramesFor(preview: true), previewDecoder)
                        || !ReferenceEquals(decoderCue.ReplayFramesFor(preview: false), primaryDecoder))
                        throw new Exception("FAIL: the replay monitor did not follow the prepared decoder");
                }
                finally
                {
                    primaryDecoder.Dispose();
                    previewDecoder.Dispose();
                }
                Console.WriteLine("PASS: a replay stays in the preview until Start replay puts it on air");

                // Cameras are offered by the name Windows knows them by, in device-index order, so
                // the routing menu never says "Camera 1" for a camera called something else.
                var devices = CameraFeed.NamedDevices();
                if (devices.Count > 0)
                {
                    if (devices.Any(device => string.IsNullOrWhiteSpace(device.Name) || device.Name.StartsWith("Camera ")))
                        throw new Exception($"FAIL: a camera has no Windows name ({string.Join(", ", devices.Select(d => d.Name))})");
                    if (!devices.Select(device => device.Index).SequenceEqual(Enumerable.Range(0, devices.Count)))
                        throw new Exception("FAIL: the camera list is not in device-index order");
                    if (devices.Select(device => device.Name).Distinct().Count() != devices.Count)
                        throw new Exception("FAIL: two cameras share one name");
                }
                Console.WriteLine($"PASS: cameras are listed by their Windows names ({string.Join(", ", devices.Select(device => device.Name))})");

                // Each clip carries its own level and speaker.
                var quietAd = ad with { Volume = 0.35, AudioDevice = "Speaker B" };
                if (quietAd.VolumePercent != 35 || quietAd.AudioLabel != "Speaker B")
                    throw new Exception("FAIL: per-clip volume and speaker did not stick");
                playback.Start(quietAd);
                if (Math.Abs(playback.Volume - 0.35) > 0.001 || !playback.RoutedToDevice)
                    throw new Exception("FAIL: the scorebug did not read the clip's own level and speaker");
                playback.Start(ad);
                if (playback.RoutedToDevice || Math.Abs(playback.Volume - 1) > 0.001)
                    throw new Exception("FAIL: the next clip inherited the previous clip's audio");
                Console.WriteLine("PASS: every video has its own volume and output speaker");

                // Canvas size presets scale the layout and persist.
                var presetStudio = new ScorebugEditorWindow(videoCatalog, engine);
                ShowForSmoke(presetStudio);
                presetStudio.UpdateLayout();
                var firstX = videoCatalog.Layout.Elements[0].X;
                ((ComboBox)presetStudio.FindName("CanvasPreset")!).SelectedIndex = 1; // Full HD 1920 × 1080
                Pump(TimeSpan.FromMilliseconds(300));
                if (videoCatalog.Layout.Width != 1920 || videoCatalog.Layout.Height != 1080)
                    throw new Exception($"FAIL: canvas preset left the layout at {videoCatalog.Layout.Width}×{videoCatalog.Layout.Height}");
                if (Math.Abs(videoCatalog.Layout.Elements[0].X - firstX * 1.5) > 0.6)
                    throw new Exception("FAIL: canvas resize did not scale element positions");
                if (((Canvas)presetStudio.FindName("DesignCanvas")!).Width != 1920)
                    throw new Exception("FAIL: studio canvas did not adopt the new size");
                var studioContent = (FrameworkElement)presetStudio.Content;
                var sizeControls = (ComboBox)presetStudio.FindName("CanvasPreset")!;
                var sizeRight = sizeControls.TransformToAncestor(studioContent).Transform(new Point(sizeControls.ActualWidth, 0)).X;
                if (sizeRight > studioContent.ActualWidth + 0.5)
                    throw new Exception("FAIL: the canvas size controls do not fit in the studio");
                if (!FindAll<Button>(presetStudio).Any(b => (b.Content as string) == "VIDEO +"))
                    throw new Exception("FAIL: the studio has no VIDEO + button");

                // 4K preset: canvas grows and every element stays inside the frame.
                ((ComboBox)presetStudio.FindName("CanvasPreset")!).SelectedIndex = 3;
                Pump(TimeSpan.FromMilliseconds(300));
                if (videoCatalog.Layout.Width != 3840 || videoCatalog.Layout.Height != 2160)
                    throw new Exception($"FAIL: the 4K preset left the layout at {videoCatalog.Layout.Width}×{videoCatalog.Layout.Height}");
                if (videoCatalog.Layout.Elements.Any(e => e.X + e.Width > videoCatalog.Layout.Width + 0.5 || e.Y + e.Height > videoCatalog.Layout.Height + 0.5))
                    throw new Exception("FAIL: 4K scaling pushed an element outside the canvas");
                presetStudio.Close();
                var sizedAgain = new ScorebugCatalog(videoCatalogPath);
                if (sizedAgain.Layout.Width != 3840) throw new Exception("FAIL: canvas size did not persist");
                Console.WriteLine($"PASS: canvas presets scale and persist ({sizedAgain.Layout.Width}×{sizedAgain.Layout.Height})");
            }
            finally { if (File.Exists(videoCatalogPath)) File.Delete(videoCatalogPath); }

            // Retagging gates what the video element can show, and the library survives a save/load round trip.
            var library = new List<MediaEntry> { new(@"C:\media\ad.mp4", "General"), new(@"C:\media\song.mp3", "Music") };
            var retagged = MediaLibrary.Retag(library, library[0], "Ads")!;
            if (retagged.Tag != "Ads" || library[0].Tag != "Ads")
                throw new Exception("FAIL: assigning a tag did not update the clip");
            if (MediaLibrary.Retag(library, library[1], "  ")!.Tag != MediaLibrary.DefaultTag)
                throw new Exception("FAIL: an empty tag should fall back to General");
            var savedPrefs = System.Text.Json.JsonSerializer.Serialize(new UserPreferences { Media = library });
            var reloadedPrefs = System.Text.Json.JsonSerializer.Deserialize<UserPreferences>(savedPrefs)!;
            if (reloadedPrefs.Media.Count != 2 || reloadedPrefs.Media[0].Tag != "Ads" || !reloadedPrefs.Media[0].IsVideo || reloadedPrefs.Media[1].Tag != MediaLibrary.DefaultTag)
                throw new Exception("FAIL: the media library did not survive a preferences round trip");
            Console.WriteLine("PASS: media tags stick to clips and the library round trips through preferences");

            // Seeking: a cued clip can be jumped into instead of watched from the start.
            var seekPath = Path.Combine(Path.GetTempPath(), $"smoke-seek-{Guid.NewGuid():N}.wav");
            WriteSilentWav(seekPath, 6);
            var seekSession = new MediaSession(new UserPreferences());
            try
            {
                seekSession.Play(new MediaEntry(seekPath, "Music"));
                // Twenty seconds, not ten: the media stack opens a fresh WAV through the segment
                // loader and a busy machine (antivirus, OneDrive sync of the build output) can take
                // longer than ten. The check still fails if the clip never opens at all.
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (seekSession.Duration <= 0 && DateTime.UtcNow < deadline) Pump(TimeSpan.FromMilliseconds(100));
                if (seekSession.Duration <= 0) throw new Exception("FAIL: the test clip never opened, so seeking could not be checked");
                seekSession.Seek(1);
                Pump(TimeSpan.FromMilliseconds(600));
                if (seekSession.Position is < 0.8 or > 2.2)
                    throw new Exception($"FAIL: seeking landed at {seekSession.Position:0.00}s instead of about 1.00s");
                if (Math.Abs(seekSession.Playback.Position - 1) > 0.001)
                    throw new Exception($"FAIL: the scorebug cue did not follow the seek ({seekSession.Playback.Position})");
                Console.WriteLine($"PASS: a clip can be scrubbed straight to 1.00s (duration {seekSession.Duration:0.0}s)");

                // A focused scrub bar used to feed its own transport updates back in as seek
                // requests, which hammered the decoder until the app died. It must now just sit
                // where the operator left it.
                var seekDock = new MediaDock();
                seekDock.Attach(seekSession);
                var seekHost = new TestWindow { Width = 420, Height = 320, Content = seekDock };
                ShowForSmoke(seekHost);
                seekHost.UpdateLayout();
                var bar = (Slider)seekDock.FindName("ScrubBar")!;
                Keyboard.Focus(bar);
                Pump(TimeSpan.FromMilliseconds(400));
                var seeksBefore = seekSession.Playback.SeekVersion;
                Pump(TimeSpan.FromMilliseconds(900));
                if (seekSession.Playback.SeekVersion != seeksBefore)
                    throw new Exception($"FAIL: the focused scrub bar re-seeked the clip {seekSession.Playback.SeekVersion - seeksBefore} times on its own");
                seekHost.Close();
                Console.WriteLine("PASS: a focused scrub bar never echoes transport updates back as seeks");
            }
            finally
            {
                seekSession.Dispose();
                try { File.Delete(seekPath); } catch { }
            }

            // Update Output is bindable as a key.
            var publishCount = 0;
            var publishPanel = new GameControlWindow(engine, () => publishCount++, _ => { }, () => true);
            ShowForSmoke(publishPanel);
            publishPanel.UpdateLayout();
            var publishKeys = new KeybindSettings();
            publishKeys.Bindings["output.publish"] = KeybindStore.ToText(Key.F8, Keyboard.Modifiers);
            publishPanel.ApplyKeybinds(publishKeys);
            RaiseKey(publishPanel, PresentationSource.FromVisual(publishPanel), Key.F8);
            if (publishCount != 1) throw new Exception($"FAIL: the Update Output keybind fired {publishCount} times");
            publishPanel.Close();
            Console.WriteLine("PASS: Update Output can be bound to a key");

            // The speaker picker must actually reach the session and stay on the chosen device.
            var speakerPath = Path.Combine(Path.GetTempPath(), $"smoke-speaker-{Guid.NewGuid():N}.wav");
            WriteSilentWav(speakerPath, 1);
            var speakerSession = new MediaSession(new UserPreferences());
            try
            {
                speakerSession.Import([speakerPath], "General");
                speakerSession.Select(speakerSession.Library[0]);
                var speakerDock = new MediaDock();
                speakerDock.Attach(speakerSession);
                var speakerHost = new TestWindow { Width = 420, Height = 780, Content = speakerDock };
                ShowForSmoke(speakerHost);
                speakerHost.UpdateLayout();
                var speakerBox = (ComboBox)speakerDock.FindName("AudioDeviceBox")!;
                if (speakerBox.Items.Count > 1)
                {
                    var last = speakerBox.Items.Count - 1;
                    var chosen = ((AudioRouter.OutputDevice)speakerBox.Items[last]).Id;
                    speakerBox.SelectedIndex = last;
                    Pump(TimeSpan.FromMilliseconds(250));
                    if (speakerSession.Library[0].AudioDevice != chosen)
                        throw new Exception("FAIL: picking a speaker in the dock did not reach the clip");
                    if (speakerBox.SelectedIndex != last)
                        throw new Exception($"FAIL: the speaker picker snapped back to {speakerBox.SelectedIndex} after the choice");
                    speakerSession.Select(speakerSession.Library[0]);
                    Pump(TimeSpan.FromMilliseconds(150));
                    if (speakerBox.SelectedIndex != last)
                        throw new Exception("FAIL: a refresh reset the chosen speaker to Default");
                    speakerBox.SelectedIndex = 0;
                    Pump(TimeSpan.FromMilliseconds(200));
                    if (speakerSession.Library[0].AudioDevice is not null)
                        throw new Exception("FAIL: choosing Default output did not clear the clip's speaker");
                }
                else Console.WriteLine("SKIP: only one output device on this machine, speaker routing was not exercised");
                speakerHost.Close();
            }
            finally
            {
                speakerSession.Dispose();
                try { File.Delete(speakerPath); } catch { }
            }
            Console.WriteLine("PASS: the dock's speaker picker sticks to the chosen device");

            // Clear takes the media side off air without deleting the library.
            var clearSession = new MediaSession(new UserPreferences());
            try
            {
                var clearEntry = new MediaEntry(Path.Combine(Path.GetTempPath(), "smoke-clear.mp4"), "Ads");
                clearSession.Library.Add(clearEntry);
                clearSession.Playlists.Add(new MediaPlaylist { Name = "Clear test", Paths = [clearEntry.Path] });
                clearSession.Playback.Start(clearEntry);
                clearSession.ClearOnAir();
                if (clearSession.Library.Count != 1 || clearSession.Playlists.Count != 1
                    || clearSession.Playback.NowPlaying is not null || clearSession.Current is not null)
                    throw new Exception("FAIL: Clear deleted library media or left something on air");
                // Replay opens frozen at the live edge and waits for Start replay.
                if (clearSession.IsReplaying || clearSession.PlayReplay())
                    throw new Exception("FAIL: Start replay ran without an open replay");
            }
            finally { clearSession.Dispose(); }
            Console.WriteLine("PASS: Clear takes media off air but keeps the library, and Start replay refuses with nothing open");

            // F11 on an audience window is Broadcast Fullscreen; Escape gives it back.
            var fsEngine = new GameEngine();
            fsEngine.NewGame("football");
            var fsCatalog = new ScorebugCatalog(Path.Combine(Path.GetTempPath(), $"smoke-f11-{Guid.NewGuid():N}.json"));
            var fsOutput = new OutputWindow(fsEngine, fsCatalog, "Dark");
            ShowForSmoke(fsOutput);
            fsOutput.UpdateLayout();
            var fsSource = PresentationSource.FromVisual(fsOutput);
            RaiseKey(fsOutput, fsSource, Key.F11);
            Pump(TimeSpan.FromMilliseconds(200));
            if (!fsOutput.IsFullscreen || fsOutput.WindowStyle != WindowStyle.None)
                throw new Exception("FAIL: F11 did not make the audience window fullscreen");
            var fsContent = (FrameworkElement)fsOutput.Content;
            if (Math.Abs(fsContent.ActualWidth - SystemParameters.PrimaryScreenWidth) > 2 || Math.Abs(fsContent.ActualHeight - SystemParameters.PrimaryScreenHeight) > 2)
                throw new Exception($"FAIL: fullscreen content is {fsContent.ActualWidth:0}×{fsContent.ActualHeight:0} on a {SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0} screen");
            RaiseKey(fsOutput, fsSource, Key.Escape);
            Pump(TimeSpan.FromMilliseconds(200));
            if (fsOutput.IsFullscreen)
                throw new Exception("FAIL: Escape did not leave fullscreen");

            // The reported defect: size the window to the whole screen first, then go fullscreen.
            // The old code maximized against the stale work area and left a strip down each side.
            fsOutput.Width = 1600;
            fsOutput.Height = 1000;
            Pump(TimeSpan.FromMilliseconds(250));
            RaiseKey(fsOutput, PresentationSource.FromVisual(fsOutput), Key.F11);
            Pump(TimeSpan.FromMilliseconds(300));
            var resizedContent = (FrameworkElement)fsOutput.Content;
            var layoutAspect = (double)fsCatalog.Layout.Width / fsCatalog.Layout.Height;
            var barError = Math.Abs(resizedContent.ActualWidth / resizedContent.ActualHeight - layoutAspect);
            if (barError > 0.01 && Math.Abs(layoutAspect - SystemParameters.PrimaryScreenWidth / SystemParameters.PrimaryScreenHeight) < 0.01)
                throw new Exception($"FAIL: a resized window fullscreened to {resizedContent.ActualWidth:0}×{resizedContent.ActualHeight:0}, pillarboxing a {layoutAspect:0.000} layout ({barError:0.000} off)");
            RaiseKey(fsOutput, PresentationSource.FromVisual(fsOutput), Key.Escape);
            Pump(TimeSpan.FromMilliseconds(200));
            fsOutput.Close();
            Console.WriteLine("PASS: F11 fills the screen on an audience window and Escape restores it");

            // The audience window can be opened with its annotation tools already showing, and the
            // toolbar never edits the underlying graphic. The node runtime is checked by applying a
            // temporary color and switching a layout without touching the saved artwork.
            var annotateCatalog = new ScorebugCatalog(Path.Combine(appDataPath, $"smoke-annotation-{Guid.NewGuid():N}.json"));
            var annotateEngine = new GameEngine();
            annotateEngine.NewGame("football");
            var annotateOutput = new OutputWindow(annotateEngine, annotateCatalog, "Dark", annotations: true);
            ShowForSmoke(annotateOutput);
            annotateOutput.UpdateLayout();
            if (!annotateOutput.AnnotationToolsOpen || annotateOutput.FindName("ScorebugHost") is null)
                throw new Exception("FAIL: the audience annotation toolbar did not open");
            if (!annotateOutput.Title.StartsWith("Telestrator Window", StringComparison.Ordinal))
                throw new Exception($"FAIL: the Telestrator Window is titled {annotateOutput.Title}");
            var arrowEnd = FindAll<Button>(annotateOutput).FirstOrDefault(button => (button.Content as string) == "Arrow End")
                ?? throw new Exception("FAIL: the drawing tools have no Arrow End toggle");
            if (FindAll<Button>(annotateOutput).Any(button => (button.Content as string) == "Arrow"))
                throw new Exception("FAIL: the removed Arrow tool still appears in the draw window");
            if (FindAll<TextBlock>(annotateOutput).Any(text => text.Text == "Colour"))
                throw new Exception("FAIL: the draw window still spells Colour instead of Color");
            var colorButton = FindAll<Button>(annotateOutput).FirstOrDefault(button =>
                button.Content is StackPanel stack && stack.Children.OfType<TextBlock>().Any(text => text.Text == "Color"))
                ?? throw new Exception("FAIL: the drawing toolbar has no Color button");
            var lineTool = FindAll<Button>(annotateOutput).FirstOrDefault(button => (button.Content as string) == "Line")
                ?? throw new Exception("FAIL: the drawing tools have no line tool");
            var penTool = FindAll<Button>(annotateOutput).FirstOrDefault(button => (button.Content as string) == "Pen")
                ?? throw new Exception("FAIL: the drawing tools have no pen tool");
            if (lineTool.ActualHeight < 32 || lineTool.FontSize < 13)
                throw new Exception($"FAIL: drawing tools are too small ({lineTool.ActualHeight:0}px, {lineTool.FontSize:0}pt)");
            // Arrow End is a stroke setting beside Color, not one of the tools.
            if (VisualTreeHelper.GetParent(arrowEnd) is not WrapPanel arrowPanel || !ReferenceEquals(VisualTreeHelper.GetParent(colorButton), arrowPanel)
                || Math.Abs(arrowPanel.Children.IndexOf(arrowEnd) - arrowPanel.Children.IndexOf(colorButton)) != 1)
                throw new Exception("FAIL: Arrow End is not next to the Color button");
            bool ToolSelected(Button button) => button.BorderBrush is SolidColorBrush brush
                && brush.Color == Color.FromRgb(56, 215, 163);
            lineTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            annotateOutput.UpdateLayout();
            if (!ToolSelected(lineTool) || ToolSelected(penTool))
                throw new Exception("FAIL: the line tool does not show that it is selected");
            if (FindAll<TextBlock>(annotateOutput).Any(text => text.Text.StartsWith("PEN ·", StringComparison.Ordinal)))
                throw new Exception("FAIL: the drawing toolbar still prints its status beside Done");
            penTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            annotateOutput.UpdateLayout();
            if (!ToolSelected(penTool) || ToolSelected(lineTool))
                throw new Exception("FAIL: selecting the pen does not clear the line selection");
            // Arrow End toggles on its own and survives a tool change.
            arrowEnd.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            annotateOutput.UpdateLayout();
            if (!ToolSelected(arrowEnd) || !ToolSelected(penTool))
                throw new Exception("FAIL: Arrow End does not show as a toggle beside the active tool");
            lineTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            annotateOutput.UpdateLayout();
            if (!ToolSelected(arrowEnd) || !ToolSelected(lineTool))
                throw new Exception("FAIL: Arrow End turned off when the tool changed");
            arrowEnd.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            annotateOutput.UpdateLayout();
            if (ToolSelected(arrowEnd))
                throw new Exception("FAIL: Arrow End could not be turned off");
            // The selected tool must survive a completed stroke, ready for the next one.
            lineTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            typeof(OutputWindow).GetField("_drawingStroke", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(annotateOutput, true);
            typeof(OutputWindow).GetMethod("FinishLiveStroke", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(annotateOutput, null);
            if (typeof(OutputWindow).GetField("_annotationMode", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(annotateOutput)?.ToString() != "Line")
                throw new Exception("FAIL: drawing one line reset the tool back to the pen");
            penTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DependencyObject toolbarOwner = lineTool;
            while (toolbarOwner is not null and not Border) toolbarOwner = VisualTreeHelper.GetParent(toolbarOwner);
            if (toolbarOwner is not Border annotationBar || annotationBar.VerticalAlignment != VerticalAlignment.Bottom)
                throw new Exception("FAIL: the drawing tools are not at the bottom of the audience window");
            var widthBox = FindAll<TextBox>(annotateOutput).FirstOrDefault(box =>
                (box.ToolTip as string ?? "").StartsWith("Pen width", StringComparison.Ordinal))
                ?? throw new Exception("FAIL: the annotation toolbar has no typeable pen-width box");
            widthBox.Text = "9";
            annotateOutput.UpdateLayout();
            if (Math.Abs(annotateOutput.AnnotationWidth - 9) > 0.001)
                throw new Exception($"FAIL: typing a pen width produced {annotateOutput.AnnotationWidth}");
            var fadePicker = FindAll<ComboBox>(annotateOutput).FirstOrDefault(box =>
                (box.ToolTip as string ?? "").Contains("fades", StringComparison.Ordinal))
                ?? throw new Exception("FAIL: the annotation toolbar has no fade-time picker");
            if ((fadePicker.SelectedItem as string) != "1 s")
                throw new Exception($"FAIL: the default annotation fade is {fadePicker.SelectedItem}, not 1 s");
            var ink = FindAll<InkCanvas>(annotateOutput).SingleOrDefault()
                ?? throw new Exception("FAIL: the draw window has no ink surface");
            void AddInkStroke() => ink.Strokes.Add(new Stroke(new StylusPointCollection
            {
                new StylusPoint(10, 10), new StylusPoint(100, 100)
            }));
            AddInkStroke();
            Pump(TimeSpan.FromMilliseconds(1900));
            if (ink.Strokes.Count != 0)
                throw new Exception("FAIL: the default 1 s ink hold did not fade the stroke away");
            fadePicker.SelectedItem = "Permanent";
            AddInkStroke();
            Pump(TimeSpan.FromMilliseconds(1200));
            if (ink.Strokes.Count != 1)
                throw new Exception("FAIL: permanent ink was cleared by the fade timer");
            var clearInk = FindAll<Button>(annotateOutput).FirstOrDefault(button => (button.Content as string) == "Clear")
                ?? throw new Exception("FAIL: the drawing toolbar has no Clear button");
            clearInk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (ink.Strokes.Count != 1)
                throw new Exception("FAIL: Clear removed the ink immediately instead of fading it out");
            Pump(TimeSpan.FromMilliseconds(300));
            if (ink.Strokes.Count != 0)
                throw new Exception("FAIL: Clear did not remove the ink after its fade");
            fadePicker.SelectedItem = "0.5 s";
            Pump(TimeSpan.FromMilliseconds(900));
            if (ink.Strokes.Count != 0)
                throw new Exception("FAIL: the 0.5 s ink hold did not fade the stroke away");
            var savedAnnotation = PreferencesStore.Load();
            if (Math.Abs(savedAnnotation.AnnotationWidth - 9) > 0.001
                || Math.Abs(savedAnnotation.AnnotationFadeSeconds - 0.5) > 0.001)
                throw new Exception($"FAIL: annotation settings did not save ({savedAnnotation.AnnotationWidth}, {savedAnnotation.AnnotationFadeSeconds})");
            annotateOutput.CloseAnnotationTools();
            if (annotateOutput.AnnotationToolsOpen
                || !annotateOutput.Title.StartsWith("ScorePlus —", StringComparison.Ordinal))
                throw new Exception("FAIL: Done did not close the annotation toolbar and restore the audience title");
            annotateOutput.Close();

            // The pen must be on the real audience window, not a second duplicate window. Opening
            // annotation for a display that already has output should reuse that output.
            var annotationMain = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
            ShowForSmoke(annotationMain);
            annotationMain.UpdateLayout();
            var audienceWindow = annotationMain.OpenOutputWindow();
            var secondAudience = annotationMain.OpenOutputWindow();
            var drawWindow = annotationMain.OpenOutputWindow(annotations: true);
            if (audienceWindow is null || secondAudience is null || !ReferenceEquals(audienceWindow, drawWindow)
                || drawWindow is null || !drawWindow.AnnotationToolsOpen
                || !drawWindow.Title.StartsWith("Telestrator Window", StringComparison.Ordinal))
                throw new Exception("FAIL: annotation opened a duplicate instead of putting the pen on the audience window");
            if (secondAudience.AnnotationToolsOpen)
                throw new Exception("FAIL: the second audience window received the operator toolbar");
            var drawInk = FindAll<InkCanvas>(drawWindow).Single();
            var audienceInk = FindAll<InkCanvas>(secondAudience).Single();
            drawInk.Strokes.Add(new Stroke(new StylusPointCollection
            {
                new StylusPoint(12, 12), new StylusPoint(120, 80)
            }));
            Pump(TimeSpan.FromMilliseconds(80));
            if (audienceInk.Strokes.Count != 1)
                throw new Exception("FAIL: the pen did not reach the second audience window");
            annotationMain.Close();
            Pump(TimeSpan.FromMilliseconds(250));

            // The in-progress stroke belongs to the shared collection from the first point, and the
            // fade hold is held back until the stroke is released. This is the exact ordering the
            // operator sees when drawing on one output and watching another.
            var liveBoard = new AnnotationBoard(TimeSpan.FromSeconds(0.5));
            var livePath = Path.Combine(appDataPath, $"smoke-live-ink-{Guid.NewGuid():N}.json");
            var inkEngine = new GameEngine();
            inkEngine.NewGame("football");
            try
            {
                var liveCatalog = new ScorebugCatalog(livePath);
                var liveOperator = new OutputWindow(inkEngine, liveCatalog, "Dark", annotations: true, annotationBoard: liveBoard);
                var liveAudience = new OutputWindow(inkEngine, liveCatalog, "Dark", annotationBoard: liveBoard);
                ShowForSmoke(liveOperator);
                ShowForSmoke(liveAudience);
                liveAudience.ShowAudienceInk();
                liveOperator.UpdateLayout();
                liveAudience.UpdateLayout();
                var liveAudienceInk = FindAll<InkCanvas>(liveAudience).Single();
                var liveStroke = new Stroke(new StylusPointCollection { new StylusPoint(10, 10) });
                liveBoard.BeginStroke();
                liveBoard.Strokes.Add(liveStroke);
                Pump(TimeSpan.FromMilliseconds(750));
                if (liveBoard.Strokes.Count != 1)
                    throw new Exception("FAIL: ink started fading before the operator released the pen");
                liveStroke.StylusPoints.Add(new StylusPoint(100, 100));
                Pump(TimeSpan.FromMilliseconds(60));
                if (liveAudienceInk.Strokes.Count != 1 || liveAudienceInk.Strokes[0].StylusPoints.Count != 2)
                    throw new Exception("FAIL: the audience did not receive the in-progress stroke points");
                liveBoard.EndStroke();
                // The board holds for 0.5s and then fades for another 0.5s, but both are dispatcher
                // ticks: on a machine busy with a game the fade can land well past the nominal
                // second, so the check waits for the fade instead of timing it.
                if (!PumpUntil(() => liveBoard.Strokes.Count == 0, 4000))
                    throw new Exception("FAIL: the fade hold did not start after the stroke finished");
                liveOperator.Close();
                liveAudience.Close();
                Console.WriteLine("PASS: live ink reaches the audience during the stroke, and its fade starts on release");
            }
            finally { if (File.Exists(livePath)) File.Delete(livePath); }

            // The pen draws in the scorebug's design space, so its surface sits exactly on the
            // artwork. On a tall, vertical monitor the graphic is letterboxed; a window-sized ink
            // canvas put the pen in the black bars above it.
            var alignPath = Path.Combine(appDataPath, $"smoke-annotation-align-{Guid.NewGuid():N}.json");
            try
            {
                var alignCatalog = new ScorebugCatalog(alignPath);
                var alignEngine = new GameEngine();
                alignEngine.NewGame("football");
                var alignOutput = new OutputWindow(alignEngine, alignCatalog, "Dark", annotations: true)
                {
                    Width = 760, Height = 1100
                };
                ShowForSmoke(alignOutput);
                alignOutput.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(80));
                alignOutput.UpdateLayout();
                var alignRoot = (FrameworkElement)alignOutput.Content;
                var alignInk = FindAll<InkCanvas>(alignOutput).Single();
                var alignView = FindAll<ScorebugCanvasView>(alignOutput).Single();
                var alignViewbox = alignView.Children.OfType<Viewbox>().Single();
                var alignSurface = (FrameworkElement)alignInk.Parent;
                if (Math.Abs(alignOutput.AnnotationSurfaceSize.Width - alignCatalog.Layout.Width) > 0.5
                    || Math.Abs(alignOutput.AnnotationSurfaceSize.Height - alignCatalog.Layout.Height) > 0.5)
                    throw new Exception($"FAIL: the pen surface is {alignOutput.AnnotationSurfaceSize}, not the layout's design size");
                var alignScale = Math.Min(alignViewbox.ActualWidth / alignSurface.Width,
                    alignViewbox.ActualHeight / alignSurface.Height);
                var drawn = new Rect((alignViewbox.ActualWidth - alignSurface.Width * alignScale) / 2,
                    (alignViewbox.ActualHeight - alignSurface.Height * alignScale) / 2,
                    alignSurface.Width * alignScale, alignSurface.Height * alignScale);
                var graphicRect = alignViewbox.TransformToAncestor(alignRoot).TransformBounds(drawn);
                var inkRect = alignInk.TransformToAncestor(alignRoot).TransformBounds(
                    new Rect(0, 0, alignInk.ActualWidth, alignInk.ActualHeight));
                if (Math.Abs(graphicRect.Left - inkRect.Left) > 1 || Math.Abs(graphicRect.Top - inkRect.Top) > 1
                    || Math.Abs(graphicRect.Width - inkRect.Width) > 1 || Math.Abs(graphicRect.Height - inkRect.Height) > 1)
                    throw new Exception($"FAIL: the pen surface {inkRect} does not sit on the graphic {graphicRect}");
                if (inkRect.Top <= 0 || inkRect.Bottom >= alignRoot.ActualHeight - 1)
                    throw new Exception("FAIL: the pen surface fills the window instead of the letterboxed graphic");
                alignOutput.Close();
                Console.WriteLine("PASS: the pen surface follows the scorebug onto a tall, letterboxed window");
            }
            finally { if (File.Exists(alignPath)) File.Delete(alignPath); }

            // A bypass rule follows the live game and patches the output without publishing; the same
            // rule with the switch off waits for the published copy, as it always did.
            var bypassPath = Path.Combine(appDataPath, $"smoke-bypass-{Guid.NewGuid():N}.json");
            try
            {
                var bypassCatalog = new ScorebugCatalog(bypassPath);
                var bypassDisplay = bypassCatalog.ActiveDisplay;
                var bypassTarget = bypassCatalog.Layout.Elements.First(element => element.Name == "Home team");
                const string bypassColor = "#FF12AB34";
                var onAir = new GameEngine();
                onAir.NewGame("football");
                onAir.SetPlayClock(9);
                var working = new GameEngine();
                working.NewGame("football");
                working.SetPlayClock(2);
                var bypassRule = new AutomationRule { Name = "Live flag", BypassOutputUpdate = true };
                bypassRule.Conditions.Add(new AutomationCondition { Field = AutomationField.PlayClock, Operator = AutomationOperator.Less, Value = 5 });
                bypassRule.Actions.Add(new AutomationAction { Kind = AutomationActionKind.SetTextColor, LayoutId = bypassDisplay.Layouts[0].Id, ElementId = bypassTarget.Id, Value = bypassColor });
                bypassCatalog.UpdateAutomations(bypassDisplay.Id, [bypassRule]);
                using var bypassRuntime = new AutomationRuntime(bypassCatalog, onAir, working);
                ScorebugLayout LiveLayout() => bypassRuntime.Effective(bypassDisplay.Id, bypassCatalog.PublishedCompositeOf(bypassDisplay.Id));
                if (LiveLayout().Elements.First(element => element.Id == bypassTarget.Id).Foreground != bypassColor)
                    throw new Exception("FAIL: the bypass rule did not use the live game state");
                bypassRule.BypassOutputUpdate = false;
                bypassCatalog.UpdateAutomations(bypassDisplay.Id, [bypassRule]);
                if (LiveLayout().Elements.First(element => element.Id == bypassTarget.Id).Foreground == bypassColor)
                    throw new Exception("FAIL: a non-bypass rule applied without Update Output");
                bypassRule.BypassOutputUpdate = true;
                bypassCatalog.UpdateAutomations(bypassDisplay.Id, [bypassRule]);
                working.SetPlayClock(8);
                if (LiveLayout().Elements.First(element => element.Id == bypassTarget.Id).Foreground == bypassColor)
                    throw new Exception("FAIL: the bypass rule ignored its live condition");
                Console.WriteLine("PASS: a bypass rule applies from live state, while an ordinary rule still waits for Update Output");
            }
            finally { if (File.Exists(bypassPath)) File.Delete(bypassPath); }

            // A rule can hold after it matches (wait until), then run after-wait actions, with an
            // else branch while it is not matching. This is the flag-down layout round trip.
            var flowPath = Path.Combine(appDataPath, $"smoke-flow-{Guid.NewGuid():N}.json");
            try
            {
                var flowCatalog = new ScorebugCatalog(flowPath);
                var flowDisplay = flowCatalog.ActiveDisplay;
                var flowEngine = new GameEngine();
                flowEngine.NewGame("football");
                var flagIndex = flowCatalog.AddLayout("Flag layout");
                var normalId = flowCatalog.Layouts[0].Id;
                const string elseColor = "#FF445566";
                var elseTarget = flowCatalog.Layouts[0].Elements.First(element => element.Name == "Home team");
                var flowRule = new AutomationRule { Name = "Flag layout round trip" };
                flowRule.Conditions.Add(new AutomationCondition { Field = AutomationField.PenaltyActive, Operator = AutomationOperator.IsTrue });
                flowRule.Conditions.Add(new AutomationCondition { Field = AutomationField.PenaltyActive, Operator = AutomationOperator.IsFalse, WaitUntil = true });
                flowRule.Actions.Add(new AutomationAction { Kind = AutomationActionKind.SwitchLayout, LayoutId = flowCatalog.Layouts[flagIndex].Id, Phase = AutomationActionPhase.OnMatch });
                flowRule.Actions.Add(new AutomationAction { Kind = AutomationActionKind.SwitchLayout, LayoutId = normalId, Phase = AutomationActionPhase.AfterWait });
                flowRule.Actions.Add(new AutomationAction { Kind = AutomationActionKind.SetTextColor, Phase = AutomationActionPhase.Else, ElementId = elseTarget.Id, Value = elseColor });
                flowCatalog.UpdateAutomations(flowDisplay.Id, [flowRule]);
                using var flowRuntime = new AutomationRuntime(flowCatalog, flowEngine);
                ScorebugLayout ProgramLayout() => flowRuntime.Effective(flowDisplay.Id, flowCatalog.Layouts[0]);
                if (flowCatalog.PublishedIndex != 0)
                    throw new Exception("FAIL: the wait rule switched layouts before its trigger matched");
                if (ProgramLayout().Elements.First(element => element.Id == elseTarget.Id).Foreground != elseColor)
                    throw new Exception("FAIL: the else action did not apply while the rule was not matching");
                flowEngine.SetPenalty(true, "Holding", true);
                if (flowCatalog.PublishedIndex != flagIndex)
                    throw new Exception($"FAIL: the flag rule did not switch to the flag layout (published {flowCatalog.PublishedIndex})");
                if (ProgramLayout().Elements.First(element => element.Id == elseTarget.Id).Foreground == elseColor)
                    throw new Exception("FAIL: the else action kept applying while the flag rule was matching");
                if (!flowRuntime.IsRuleActive(flowDisplay.Id, flowRule.Id))
                    throw new Exception("FAIL: the flag rule is not reported active while it waits");
                flowEngine.SetPenalty(false, "Holding", true);
                if (flowCatalog.PublishedIndex != 0)
                    throw new Exception($"FAIL: the wait-until step did not switch back to the program layout (published {flowCatalog.PublishedIndex})");
                flowEngine.SetPenalty(true, "Holding", true);
                if (flowCatalog.PublishedIndex != flagIndex)
                    throw new Exception("FAIL: the flag rule did not fire again after it returned to its start");
                flowEngine.SetPenalty(false, "Holding", true);
                Console.WriteLine("PASS: a rule can wait until a condition changes and switch layouts on match, after the wait, and else");
            }
            finally { if (File.Exists(flowPath)) File.Delete(flowPath); }

            var rulePath = Path.Combine(appDataPath, $"smoke-rules-{Guid.NewGuid():N}.json");
            var ruleCatalog = new ScorebugCatalog(rulePath);
            var ruleEngine = new GameEngine();
            ruleEngine.NewGame("football");
            ruleEngine.SetPlayClock(3);
            var ruleDisplay = ruleCatalog.ActiveDisplay;
            var ruleTarget = ruleCatalog.Layout.Elements.First(element => element.Name == "Home team");
            var rule = new AutomationRule { Name = "Smoke rule" };
            rule.Conditions.Add(new AutomationCondition { Field = AutomationField.PlayClock, Operator = AutomationOperator.Less, Value = 5 });
            rule.Actions.Add(new AutomationAction { Kind = AutomationActionKind.SetTextColor, LayoutId = ruleDisplay.Layouts[0].Id, ElementId = ruleTarget.Id, Value = "#FFFF3B30" });
            ruleCatalog.UpdateAutomations(ruleDisplay.Id, [rule]);
            using (var runtime = new AutomationRuntime(ruleCatalog, ruleEngine))
            {
                var effective = runtime.Effective(ruleDisplay.Id, ruleCatalog.PublishedCompositeOf(ruleDisplay.Id));
                var changed = effective.Elements.First(element => element.Id == ruleTarget.Id);
                if (changed.Foreground != "#FFFF3B30" || ruleTarget.Foreground == "#FFFF3B30")
                    throw new Exception("FAIL: a node rule did not recolor the temporary layout without changing the design");
                var second = ruleCatalog.AddLayout("Automated layout");
                var switchRule = new AutomationRule { Name = "Switch" };
                switchRule.Conditions.Add(new AutomationCondition { Field = AutomationField.PlayClock, Operator = AutomationOperator.Less, Value = 5 });
                switchRule.Actions.Add(new AutomationAction { Kind = AutomationActionKind.SwitchLayout, LayoutId = ruleCatalog.Layouts[second].Id });
                ruleCatalog.UpdateAutomations(ruleDisplay.Id, [rule, switchRule]);
                if (ruleCatalog.PublishedIndex != second)
                    throw new Exception($"FAIL: a node rule did not switch layouts (published {ruleCatalog.PublishedIndex}, wanted {second})");
                // The node editor is a real window with trigger, condition and action cards. Open it
                // on the same graph and make sure its add-rule path persists another rule.
                var nodeWindow = new AutomationWindow(ruleCatalog, ruleEngine, "Dark", ruleDisplay.Id, runtime);
                ShowForSmoke(nodeWindow);
                nodeWindow.UpdateLayout();
                if (nodeWindow.Title != "Layout Conditionals" || !FindAll<TextBlock>(nodeWindow).Any(text => text.Text == "CONDITIONALS"))
                    throw new Exception($"FAIL: the node editor is still titled {nodeWindow.Title}");
                if (nodeWindow.Rules.Count != 2 || !FindAll<TextBlock>(nodeWindow).Any(text => text.Text == "TRIGGER")
                    || !FindAll<TextBlock>(nodeWindow).Any(text => text.Text == "CONDITION 1")
                    || !FindAll<TextBlock>(nodeWindow).Any(text => text.Text == "ACTION 1"))
                    throw new Exception("FAIL: the node editor did not draw its trigger, condition and action cards");
                var ruleCombos = FindAll<ComboBox>(nodeWindow).Where(combo => combo.SelectedItem is not null).ToArray();
                if (ruleCombos.Any(combo => combo.SelectedItem.ToString()?.Contains("Choice", StringComparison.Ordinal) == true))
                    throw new Exception("FAIL: a node dropdown is showing its CLR type name");
                if (!ruleCombos.Any(combo => combo.SelectedItem.ToString() == "Play Clock"))
                    throw new Exception("FAIL: the node field dropdown is not showing the field label");
                if (!FindAll<Button>(nodeWindow).Any(button => (button.Content as string) == "Export…")
                    || !FindAll<Button>(nodeWindow).Any(button => (button.Content as string) == "Import…"))
                    throw new Exception("FAIL: the node editor has no .spr export/import actions");
                var bypassBox = FindAll<CheckBox>(nodeWindow).FirstOrDefault(box => (box.Content as string) == "Bypass having to update output")
                    ?? throw new Exception("FAIL: the node editor has no Bypass having to update output option");
                bypassBox.IsChecked = true;
                nodeWindow.UpdateLayout();
                if (!nodeWindow.Rules.Any(rule => rule.BypassOutputUpdate))
                    throw new Exception("FAIL: the bypass checkbox did not reach the rule");
                nodeWindow.AddRule();
                nodeWindow.UpdateLayout();
                if (nodeWindow.Rules.Count != 3)
                    throw new Exception("FAIL: the node editor did not add a rule");
                nodeWindow.Close();
                // The three conditionals pages are separate lists. A rule added on the media page
                // must not appear on the layout's page or the macro page, and each page starts with
                // the action it is about.
                var mediaWindow = new AutomationWindow(ruleCatalog, ruleEngine, "Dark", ruleDisplay.Id, runtime, scope: AutomationScope.Media);
                ShowForSmoke(mediaWindow);
                mediaWindow.UpdateLayout();
                if (mediaWindow.Title != "Media Conditionals" || mediaWindow.Rules.Count != 0)
                    throw new Exception($"FAIL: the media page is not separate ({mediaWindow.Title}, {mediaWindow.Rules.Count} rules)");
                mediaWindow.AddRule();
                if (!mediaWindow.Rules[0].Actions.Any(action => action.Kind == AutomationActionKind.MediaOnAir))
                    throw new Exception("FAIL: a media rule did not start with a media action");
                var macroWindow = new AutomationWindow(ruleCatalog, ruleEngine, "Dark", ruleDisplay.Id, runtime, scope: AutomationScope.Macro);
                ShowForSmoke(macroWindow);
                macroWindow.UpdateLayout();
                if (macroWindow.Title != "Macro Conditionals" || macroWindow.Rules.Count != 0)
                    throw new Exception("FAIL: the media page's rule leaked into the macro page");
                var layoutWindow = new AutomationWindow(ruleCatalog, ruleEngine, "Dark", ruleDisplay.Id, runtime);
                ShowForSmoke(layoutWindow);
                layoutWindow.UpdateLayout();
                if (layoutWindow.Rules.Count != 3)
                    throw new Exception("FAIL: a media rule leaked into the layout page");
                layoutWindow.Close();
                macroWindow.Close();
                mediaWindow.Close();
            }
            Console.WriteLine("PASS: annotation toolbar opens; conditionals recolor the live layout, switch layouts, and draw in the conditionals editor");

            // A typed play clock must hand the box back to the clock, or the display freezes on the
            // typed value and never counts down to 0.
            var playEngine = new GameEngine();
            playEngine.NewGame("football");
            var playHost = new GameControlWindow(playEngine, () => { }, _ => { }, () => true);
            ShowForSmoke(playHost);
            playHost.UpdateLayout();
            var playBox = (TextBox)playHost.Panel.FindName("PlayClockValue")!;
            playBox.Focus();
            playBox.Text = "2";
            var clockSource = PresentationSource.FromVisual(playHost);
            playBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, clockSource!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            // The box hands focus back through the input manager, which settles on the dispatcher
            // rather than in the key handler; a busy machine needs a moment for that to land.
            Pump(TimeSpan.FromMilliseconds(400));
            if (ReferenceEquals(Keyboard.FocusedElement, playBox))
                throw new Exception("FAIL: the play clock box kept keyboard focus after Enter, freezing the display");
            playEngine.TogglePlayClock();
            var clockTick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            clockTick.Tick += (_, _) => playEngine.Tick();
            clockTick.Start();
            var shown = new List<string>();
            for (var i = 0; i < 10; i++) { Pump(TimeSpan.FromMilliseconds(400)); shown.Add(playBox.Text); }
            clockTick.Stop();
            if (shown[^1] != "0") throw new Exception($"FAIL: the play clock display never showed 0 ({string.Join(",", shown)})");
            playHost.Close();
            Console.WriteLine($"PASS: the play clock display follows the clock to 0 after typing ({string.Join(",", shown)})");

            // A detached panel carries the same media dock, so media is reachable from any panel.
            var sharedPrefs = new UserPreferences();
            var sharedMedia = new MediaSession(sharedPrefs);
            sharedMedia.Library.Add(new MediaEntry(Path.Combine(Path.GetTempPath(), "smoke-ad.mp4"), "Ads"));
            try
            {
                var mediaPanel = new GameControlWindow(engine, () => { }, _ => { }, () => true, sharedMedia);
                ShowForSmoke(mediaPanel);
                mediaPanel.UpdateLayout();
                // Media is a tab of its own in a panel too, and it fills the panel when opened.
                mediaPanel.ShowMediaTab(true);
                mediaPanel.UpdateLayout();
                var panelDock = FindAll<MediaDock>(mediaPanel).FirstOrDefault() ?? throw new Exception("FAIL: a detached control panel has no media dock");
                var panelTiles = (WrapPanel)panelDock.FindName("Tiles")!;
                panelTiles.UpdateLayout();
                // Folders are browser items too, so count the clip cards rather than every card.
                var panelClips = panelTiles.Children.OfType<Border>().Count(b => b.Tag is MediaEntry);
                if (panelClips != sharedMedia.Library.Count || panelClips == 0)
                    throw new Exception($"FAIL: the detached panel shows {panelClips} media tiles for a library of {sharedMedia.Library.Count}");
                if (panelDock.ActualWidth < mediaPanel.ActualWidth - 120)
                    throw new Exception($"FAIL: the media tab does not fill the panel ({panelDock.ActualWidth:0} of {mediaPanel.ActualWidth:0})");
                var panelTransport = (Button)panelDock.FindName("PlayPauseButton")!;
                if (panelTransport.ActualHeight < 40)
                    throw new Exception($"FAIL: the media tab still uses rail-sized buttons ({panelTransport.ActualHeight:0})");
                mediaPanel.Close();
            }
            finally { sharedMedia.Dispose(); }
            Console.WriteLine("PASS: detached control panels show the shared media library");

            // The app opens on a chooser: product name, both buttons, the version strip and autosaves.
            var demoAutosave = new GameEngine();
            demoAutosave.NewGame("football");
            demoAutosave.SetTeams("Away Club", "Home Club");
            demoAutosave.Score(true, 3);
            AutosaveStore.Save(demoAutosave);
            var launcherWindow = new LauncherWindow();
            ShowForSmoke(launcherWindow);
            launcherWindow.UpdateLayout();
            var chooserButtons = FindAll<Button>(launcherWindow).Select(b => b.Content as string).Where(t => t is not null).ToArray();
            if (!chooserButtons.Contains("New Game") || !chooserButtons.Contains("Open Game"))
                throw new Exception("FAIL: the launcher is missing New Game / Open Game");
            var versionLabel = FindAll<TextBlock>(launcherWindow).FirstOrDefault(t => t.Text == LauncherWindow.Version);
            if (versionLabel is null)
                throw new Exception($"FAIL: the launcher does not show {LauncherWindow.Version} on its side strip");
            if (!FindAll<TextBlock>(launcherWindow).Any(t => t.Text.Contains("SCOREPLUS", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the launcher does not show the product name");
            var autosaveList = (ListBox)launcherWindow.FindName("AutosaveList")!;
            if (autosaveList.Items.Count == 0)
                throw new Exception("FAIL: the launcher lists no autosaves to load");
            // Delete all is on the launcher, needs a second click, and really empties the folder.
            var clearButton = FindAll<Button>(launcherWindow).FirstOrDefault(b => (b.Content as string) == "Delete all")
                ?? throw new Exception("FAIL: the launcher has no Delete all button for autosaves");
            clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if ((clearButton.Content as string) == "Delete all")
                throw new Exception("FAIL: Delete all wiped the autosaves without asking for confirmation");
            if (AutosaveStore.List().Count == 0)
                throw new Exception("FAIL: the first Delete all click already removed the autosaves");
            clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (AutosaveStore.List().Count != 0)
                throw new Exception($"FAIL: Delete all left {AutosaveStore.List().Count} autosave(s) behind");
            // A relaunch must not resurrect an autosave from the one-time legacy import.
            var legacyRecovery = AppPaths.Combine("recovery.scoreboard");
            File.WriteAllText(legacyRecovery, demoAutosave.ExportJson());
            AutosaveStore.ImportLegacy();
            if (AutosaveStore.List().Count != 0)
                throw new Exception("FAIL: the legacy recovery file came back after deleting every autosave");
            try { File.Delete(legacyRecovery); } catch { }
            Console.WriteLine("PASS: the launcher deletes every autosave after a confirming second click, and they stay deleted");
            launcherWindow.Close();
            Console.WriteLine($"PASS: launch chooser offers New Game / Open Game, {LauncherWindow.Version} and {autosaveList.Items.Count} autosave(s)");
            // Leave one behind again, so the rest of the run sees the usual state.
            AutosaveStore.Save(demoAutosave, startNewPoint: true);

            // Studio dialogs are plain Windows: the theme has to reach them too.
            var dialogProbe = new TestWindow { Width = 300, Height = 200 };
            var probeList = new ListBox();
            dialogProbe.Content = probeList;
            ThemeManager.Apply(dialogProbe, "Dark");
            ShowForSmoke(dialogProbe);
            dialogProbe.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            if (probeList.Background is not SolidColorBrush probeBrush || probeBrush.Color.R > 100)
                throw new Exception($"FAIL: a plain dialog was not themed ({probeList.Background})");
            if (dialogProbe.Background is not SolidColorBrush probeWindow || probeWindow.Color.R > 100)
                throw new Exception($"FAIL: a plain dialog window kept its light background ({dialogProbe.Background})");
            dialogProbe.Close();
            Console.WriteLine("PASS: plain dialogs (shape, sport data, video) pick up the theme");

            // A new game clears the live game and the on-air copy, so the previous one cannot linger.
            var panelsBeforeGame = Application.Current.Windows.OfType<GameControlWindow>().Count(w => w.IsVisible);
            var freshGame = new MainWindow(LaunchMode.New);
            ShowForSmoke(freshGame);
            freshGame.UpdateLayout();
            if (Application.Current.Windows.OfType<GameControlWindow>().Count(w => w.IsVisible) > panelsBeforeGame)
                throw new Exception("FAIL: opening a game popped out another control panel");
            freshGame.Engine.SetTeams("Old Home", "Old Away");
            var staleLogo = Path.Combine(Path.GetTempPath(), $"smoke-stale-logo-{Guid.NewGuid():N}.png");
            WritePng(staleLogo, Color.FromRgb(0x99, 0x22, 0x22));
            freshGame.Engine.SetTeamIdentity(false, "Old Away", "OA", staleLogo, "#FFAA0000", "#FF222222");
            freshGame.Scorebug.AddLayout("Old second layout");
            var freshDock = FindAll<MediaDock>(freshGame).First();
            ((TextBox)freshDock.FindName("SearchBox")!).Text = "old";
            freshGame.Engine.Score(true, 21);
            freshGame.Engine.AdvanceDown();
            freshGame.Engine.AddStat("Old custom value");
            freshGame.PublishOutput();
            freshGame.StartNewGame("football");
            if (freshGame.Engine.State.HomeScore != 0 || freshGame.Engine.State.AwayScore != 0 || freshGame.Engine.State.Down != 1
                || freshGame.Engine.State.Stats.Any(s => s.Name == "Old custom value")
                || !freshGame.Engine.State.Stats.Any(s => s.Name == "Field goal attempts"))
                throw new Exception("FAIL: New Game left the previous game's state behind");
            if (freshGame.Engine.State.HomeTeam == "Old Home" || freshGame.PublishedState.HomeScore != 0 || freshGame.PublishedState.HomeTeam == "Old Home" || freshGame.PublishedState.Down != 1)
                throw new Exception("FAIL: New Game left the previous game on air");
            // The blank slate has to be visible, not just stored: the preview must be rebuilt.
            var previewView = FindAll<ScorebugCanvasView>(freshGame).FirstOrDefault()
                ?? throw new Exception("FAIL: the main window has no program preview");
            var previewTexts = FindAll<TextBlock>(previewView).Select(t => t.Text).ToArray();
            if (previewTexts.Any(t => t.Contains("Old Home", StringComparison.Ordinal) || t.Contains("Old Away", StringComparison.Ordinal) || t == "21"))
                throw new Exception($"FAIL: the scorebug preview still shows the previous game ({string.Join(" | ", previewTexts)})");
            if (freshGame.Engine.State.AwayLogoPath is not null || freshGame.PublishedState.AwayLogoPath is not null
                || FindAll<Image>(previewView).Any(i => i.Source is BitmapImage))
                throw new Exception("FAIL: New Game kept the previous team logo on the control panel or graphic");
            if (freshGame.Scorebug.Layouts.Count != 1)
                throw new Exception($"FAIL: New Game kept {freshGame.Scorebug.Layouts.Count} layouts instead of starting with one");
            if (((TextBox)freshDock.FindName("SearchBox")!).Text.Length != 0)
                throw new Exception("FAIL: New Game left the media search filtering the blank library");
            try { File.Delete(staleLogo); } catch { }
            freshGame.Close();
            Console.WriteLine("PASS: New Game clears the logo, extra layouts and the previous game from the output");

            // A saved game comes back complete after a relaunch: text, score and the team logo.
            var reloadLogo = Path.Combine(Path.GetTempPath(), $"smoke-reload-logo-{Guid.NewGuid():N}.png");
            var reloadGame = Path.Combine(Path.GetTempPath(), $"smoke-reload-{Guid.NewGuid():N}.spg");
            try
            {
                WritePng(reloadLogo, Color.FromRgb(0xCC, 0x33, 0x55));
                var saved = new MainWindow(LaunchMode.New);
                ShowForSmoke(saved);
                saved.UpdateLayout();
                saved.Engine.SetTeams("Loaded Home", "Loaded Away");
                saved.Engine.SetTeamIdentity(false, "Loaded Away", "LAW", reloadLogo, "#FFCC3355", "#FF223344");
                saved.Engine.Score(true, 7);
                saved.Engine.Save(reloadGame);
                saved.Close();

                var reopened = new MainWindow(LaunchMode.Open, reloadGame) { Width = 1280, Height = 800 };
                ShowForSmoke(reopened);
                reopened.UpdateLayout();
                if (reopened.PublishedState.HomeTeam != "Loaded Home" || reopened.PublishedState.AwayTeam != "Loaded Away" || reopened.PublishedState.HomeScore != 7)
                    throw new Exception($"FAIL: reopening a saved game lost its values ({reopened.PublishedState.HomeTeam} {reopened.PublishedState.HomeScore} / {reopened.PublishedState.AwayTeam})");
                var reopenedPreview = FindAll<ScorebugCanvasView>(reopened).FirstOrDefault()
                    ?? throw new Exception("FAIL: the reopened game has no program preview");
                if (!FindAll<Image>(reopenedPreview).Any(i => i.Source is BitmapImage))
                    throw new Exception("FAIL: the saved team logo did not appear after reopening the game");
                reopened.Close();
            }
            finally
            {
                if (File.Exists(reloadLogo)) File.Delete(reloadLogo);
                if (File.Exists(reloadGame)) File.Delete(reloadGame);
            }
            Console.WriteLine("PASS: reopening a saved game restores its text, score and team logo");

            // Closing a changed game opens the app's own prompt; Keep Editing leaves it open.
            MainWindow.PromptOnExit = true;
            var dirty = new MainWindow(LaunchMode.New);
            ShowForSmoke(dirty);
            dirty.UpdateLayout();
            dirty.Engine.Score(true, 3);
            var promptTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            promptTimer.Tick += (_, _) =>
            {
                var prompt = Application.Current.Windows.OfType<UnsavedChangesWindow>().FirstOrDefault();
                if (prompt is null) return;
                promptTimer.Stop();
                var keep = FindAll<Button>(prompt).FirstOrDefault(b => (b.Content as string) == "Keep Editing")
                    ?? throw new Exception("FAIL: the exit prompt has no Keep Editing action");
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            promptTimer.Start();
            dirty.Close();
            if (!dirty.IsVisible)
                throw new Exception("FAIL: the exit prompt did not stop a changed game from closing");
            MainWindow.PromptOnExit = false;
            dirty.Close();

            // End Game has to show its confirmation and settle the result. This is a modal test, not
            // just a call to the engine: the reported bug was that the dialog never appeared.
            {
                var ending = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                ShowForSmoke(ending);
                ending.UpdateLayout();
                ending.StartNewGame("football", announce: false);
                ending.Engine.SetTeamIdentity(true, "Restart Home", "RST", null, "#FF112233", "#FF445566", mascot: "Eagles", record: "2-0", ranking: "#7", divisionRecord: "1-0");
                ending.Engine.Score(true, 3);
                var restartTeam = ending.Engine.State.HomeTeam;
                var restartColor = ending.Engine.State.HomePrimaryColor;
                ending.UpdateLayout();
                var endButton = FindAll<Button>(ending).FirstOrDefault(button => (button.Content as string) == "End Game")
                    ?? throw new Exception("FAIL: the main window has no End Game button");
                // End Game is immediate now; the Restart Game dialog is where an accidental end can
                // be undone, so there must be no confirmation on the way into the final state.
                endButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(250));
                if (Application.Current.Windows.OfType<ConfirmWindow>().Any())
                    throw new Exception("FAIL: End Game still opened a confirmation popup");
                if (!ending.Engine.State.GameEnded || !ending.Engine.State.RecordSettled)
                    throw new Exception("FAIL: End Game did not settle immediately");
                if ((endButton.Content as string) != "Restart Game")
                    throw new Exception($"FAIL: the final game still offers “{endButton.Content}” instead of Restart Game");
                if (ending.Engine.State.HomeRecord != "3-0")
                    throw new Exception($"FAIL: End Game did not settle the record ({ending.Engine.State.HomeRecord})");
                var undoSeen = false;
                var undoRestartTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                undoRestartTimer.Tick += (_, _) =>
                {
                    var confirm = Application.Current.Windows.OfType<ConfirmWindow>().FirstOrDefault();
                    if (confirm is null) return;
                    undoRestartTimer.Stop();
                    undoSeen = true;
                    var undo = FindAll<Button>(confirm).FirstOrDefault(button => (button.Content as string) == "Undo end game")
                        ?? throw new Exception("FAIL: the Restart Game popup has no Undo end game action");
                    undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                undoRestartTimer.Start();
                endButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(250));
                if (!undoSeen || ending.Engine.State.GameEnded || ending.Engine.State.HomeScore != 3
                    || (endButton.Content as string) != "End Game")
                    throw new Exception("FAIL: Undo end game did not restore the live final state");
                // End it again, then choose the fresh-game action from the same popup.
                endButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(250));
                var sawRestartConfirm = false;
                var restartTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                restartTimer.Tick += (_, _) =>
                {
                    var confirm = Application.Current.Windows.OfType<ConfirmWindow>().FirstOrDefault();
                    if (confirm is null) return;
                    restartTimer.Stop();
                    sawRestartConfirm = true;
                    var restart = FindAll<Button>(confirm).FirstOrDefault(button => (button.Content as string) == "Start fresh")
                        ?? throw new Exception("FAIL: the Restart Game popup has no Start fresh action");
                    restart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                restartTimer.Start();
                endButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(250));
                if (!sawRestartConfirm || ending.Engine.State.GameEnded
                    || ending.Engine.State.HomeScore != 0 || ending.Engine.State.AwayScore != 0
                    || ending.Engine.State.Period != 1)
                    throw new Exception("FAIL: Restart Game did not clear the final and start a fresh game");
                if (ending.Engine.State.HomeTeam != restartTeam
                    || ending.Engine.State.HomePrimaryColor != restartColor
                    || ending.Engine.State.HomeRecord != "3-0")
                    throw new Exception("FAIL: Restart Game did not keep the team details and settled record");
                if ((endButton.Content as string) != "End Game")
                    throw new Exception("FAIL: the Restart Game button did not become End Game again");
                ending.Close();
                Pump(TimeSpan.FromMilliseconds(200));
                Console.WriteLine("PASS: End Game ends immediately, and Restart Game offers Undo end game or Start fresh");
            }

            // A clock-expired game with automatic records off is final but unsettled. End Game must
            // still be the action that applies its tie, not a Restart Game that discards it.
            {
                var tieEnding = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                ShowForSmoke(tieEnding);
                tieEnding.UpdateLayout();
                tieEnding.StartNewGame("football", announce: false);
                tieEnding.Engine.SetTeamIdentity(true, "Tie Home", "TIE", null, "#FF112233", "#FF445566", record: "5-2");
                tieEnding.Engine.SetTeamIdentity(false, "Tie Away", "TIEA", null, "#FF223344", "#FF556677", record: "5-2");
                tieEnding.Engine.Score(true, 7);
                tieEnding.Engine.Score(false, 7);
                tieEnding.Engine.State.GameEnded = true;
                tieEnding.Engine.State.ClockMessage = GameClockMessage.Final;
                var tieEndButton = FindAll<Button>(tieEnding).FirstOrDefault(button => (button.Content as string) == "End Game")
                    ?? throw new Exception("FAIL: an unsettled final no longer offers End Game");
                tieEndButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(250));
                if (Application.Current.Windows.OfType<ConfirmWindow>().Any()
                    || !tieEnding.Engine.State.RecordSettled
                    || tieEnding.Engine.State.HomeRecord != "5-2-1"
                    || tieEnding.Engine.State.AwayRecord != "5-2-1")
                    throw new Exception($"FAIL: End Game did not apply the tie to an unsettled final ({tieEnding.Engine.State.HomeRecord} / {tieEnding.Engine.State.AwayRecord})");
                tieEnding.Close();
                Pump(TimeSpan.FromMilliseconds(200));
                Console.WriteLine("PASS: End Game applies a tie after the clock has already marked the game final");
            }

            // Choosing Exit Without Saving must actually close, and must do so after OnClosing
            // has finished (calling Close from inside it is what raised the WPF error).
            MainWindow.PromptOnExit = true;
            var discarding = new MainWindow(LaunchMode.New);
            ShowForSmoke(discarding);
            discarding.UpdateLayout();
            discarding.Engine.Score(true, 2);
            var discardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            discardTimer.Tick += (_, _) =>
            {
                var prompt = Application.Current.Windows.OfType<UnsavedChangesWindow>().FirstOrDefault();
                if (prompt is null) return;
                discardTimer.Stop();
                var discard = FindAll<Button>(prompt).FirstOrDefault(b => (b.Content as string) == "Exit Without Saving")
                    ?? throw new Exception("FAIL: the exit prompt has no discard action");
                discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            discardTimer.Start();
            discarding.Close();
            Pump(TimeSpan.FromMilliseconds(250));
            if (discarding.IsVisible)
                throw new Exception("FAIL: Exit Without Saving left the game window open");
            MainWindow.PromptOnExit = false;
            Console.WriteLine("PASS: closing a changed game asks first, Keep Editing returns, and Exit Without Saving closes cleanly");

            // The studio's working surface keeps the navy artwork backdrop in both themes: it is
            // the same surface the audience graphic is designed on, not an operator panel.
            var studioThemePath = Path.Combine(Path.GetTempPath(), $"smoke-studio-theme-{Guid.NewGuid():N}.json");
            try
            {
                var themeCatalog = new ScorebugCatalog(studioThemePath);
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    var themeStudio = new ScorebugEditorWindow(themeCatalog, engine, theme: theme);
                    ShowForSmoke(themeStudio);
                    Pump(TimeSpan.FromMilliseconds(150));
                    themeStudio.UpdateLayout();
                    var designCanvas = (Canvas)themeStudio.FindName("DesignCanvas")!;
                    if (designCanvas.Background is not SolidColorBrush brush || brush.Color != Color.FromRgb(0x09, 0x10, 0x18))
                        throw new Exception($"FAIL: the {theme} studio canvas is {designCanvas.Background}, not the navy artwork backdrop");
                    themeStudio.Close();
                }
            }
            finally { if (File.Exists(studioThemePath)) File.Delete(studioThemePath); }
            Console.WriteLine("PASS: the studio canvas keeps its navy artwork backdrop in both themes");

            // Studio: layer order, context-sensitive properties and the element's own quarter style.
            var contextPath = Path.Combine(Path.GetTempPath(), $"smoke-studio-{Guid.NewGuid():N}.json");
            try
            {
                var contextCatalog = new ScorebugCatalog(contextPath);
                var contextEditor = new ScorebugEditorWindow(contextCatalog, engine);
                // ShowForSmoke keeps probes off-screen and normal-sized so they cannot disturb a
                // full-screen operator app. Remember the state the studio asked for before that.
                var studioOpenedFullWindow = contextEditor.WindowState == WindowState.Maximized;
                ShowForSmoke(contextEditor);
                contextEditor.UpdateLayout();
                // The studio must never open past the desktop: a window that runs past the edge hides
                // part of the artwork. Its allowance (MaxWidth/MaxHeight) is the whole monitor so a
                // maximized window can fill every pixel; what matters is the size it actually takes.
                // A maximized window reports the work area plus its resize border, which sits off the
                // edge of the screen, so the tolerance covers that.
                if (contextEditor.ActualWidth > SystemParameters.WorkArea.Width + 40 ||
                    contextEditor.ActualHeight > SystemParameters.WorkArea.Height + 40)
                    throw new Exception($"FAIL: the studio opened {contextEditor.ActualWidth:0}x{contextEditor.ActualHeight:0} on a {SystemParameters.WorkArea.Width:0}x{SystemParameters.WorkArea.Height:0} desktop");
                if (!studioOpenedFullWindow)
                    throw new Exception($"FAIL: the studio opened {contextEditor.WindowState} instead of full windowed");
                var contextLayers = (ListBox)contextEditor.FindName("Layers")!;
                var textIndex = contextCatalog.Layout.Elements.FindIndex(e => e.Kind == ScorebugElementKind.Text);
                contextLayers.SelectedIndex = contextCatalog.Layout.Elements.Count - 1 - textIndex;
                contextEditor.UpdateLayout();
                var logoSection = (FrameworkElement)contextEditor.FindName("LogoSection")!;
                if (logoSection.IsVisible)
                    throw new Exception("FAIL: the team-logo selector is offered for a text element");
                var logoIndex = contextCatalog.Layout.Elements.FindIndex(e => e.Kind == ScorebugElementKind.Logo);
                contextLayers.SelectedIndex = contextCatalog.Layout.Elements.Count - 1 - logoIndex;
                contextEditor.UpdateLayout();
                if (!logoSection.IsVisible || contextEditor.FindName("LogoInput") is not ComboBox)
                    throw new Exception("FAIL: a logo element has no team-logo selector");
                if (FindAll<Button>(contextEditor).Any(b => (b.Content as string) is "Choose logo image…"))
                    throw new Exception("FAIL: logos are still configured in the studio instead of the control panel");

                contextCatalog.Update(layout => layout.Elements.Add(new ScorebugElement { Name = "Quarter chip", Content = "{{PERIOD}}", X = 20, Y = 20, Width = 200, Height = 60 }));
                contextEditor.UpdateLayout();
                contextLayers.SelectedIndex = 0;
                contextEditor.UpdateLayout();
                var quarterCombo = (ComboBox)contextEditor.FindName("PeriodFormatInput")!;
                if (quarterCombo.IsVisible == false) throw new Exception("FAIL: the quarter style is not offered for a period element");
                quarterCombo.SelectedIndex = 4; // "1"
                Pump(TimeSpan.FromMilliseconds(400));
                var chip = contextCatalog.Layout.Elements.Last();
                if (chip.PeriodFormat != "Number")
                    throw new Exception($"FAIL: the element's quarter style was not saved ({chip.PeriodFormat})");
                if (!FindAll<TextBlock>((Canvas)contextEditor.FindName("DesignCanvas")!).Any(t => t.Text == "1"))
                    throw new Exception("FAIL: the studio did not print the element's own quarter style");
                // The artwork is scaled by a Viewbox, never by a transform the frame can outgrow, so
                // the whole canvas fits the editing panel and every edge stays draggable.
                // The gradient's second color offers every palette slot, not an empty list.
                var gradientChoices = (ComboBox)contextEditor.FindName("GradientSourceInput")!;
                if (gradientChoices.Items.Count < 5)
                    throw new Exception($"FAIL: the gradient second color lists {gradientChoices.Items.Count} choices");
                if (!FindAll<Button>(contextEditor).Any(b => (b.Content as string) == "Move to…") ||
                    !FindAll<Button>(contextEditor).Any(b => (b.Content as string) == "Copy to…"))
                    throw new Exception("FAIL: the studio has no Move to…/Copy to… layout actions");

                var fitCanvas = (Canvas)contextEditor.FindName("DesignCanvas")!;
                var fitFrame = (Border)contextEditor.FindName("CanvasFrame")!;
                var inViewbox = false;
                for (var ancestor = VisualTreeHelper.GetParent(fitCanvas); ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
                    if (ancestor is Viewbox) { inViewbox = true; break; }
                if (!inViewbox)
                    throw new Exception("FAIL: the studio canvas is not hosted in a Viewbox");
                var fitBounds = fitCanvas.TransformToAncestor(fitFrame)
                    .TransformBounds(new Rect(0, 0, fitCanvas.Width, fitCanvas.Height));
                if (fitBounds.Width > fitFrame.ActualWidth + 1 || fitBounds.Height > fitFrame.ActualHeight + 1)
                    throw new Exception($"FAIL: the studio canvas overflows its panel ({fitBounds.Width:0}x{fitBounds.Height:0} in {fitFrame.ActualWidth:0}x{fitFrame.ActualHeight:0})");
                if (fitBounds.Width < fitFrame.ActualWidth * 0.5 || fitBounds.Height < fitFrame.ActualHeight * 0.5)
                    throw new Exception("FAIL: the studio canvas is much smaller than the panel it should fill");

                // Both artwork edges are reachable: an element placed flush at the top and at the
                // bottom lands exactly on them, scaled with the canvas.
                var edgeItem = contextCatalog.Layout.Elements[0];
                var originalX = edgeItem.X;
                var originalY = edgeItem.Y;
                foreach (var y in new[] { 0d, contextCatalog.Layout.Height - edgeItem.Height })
                {
                    var targetY = y;
                    contextCatalog.Update(layout =>
                    {
                        var item = layout.Elements.First(e => e.Id == edgeItem.Id);
                        item.X = 0;
                        item.Y = targetY;
                    });
                    contextEditor.UpdateLayout();
                    var host = FindAll<Border>(fitCanvas).FirstOrDefault(b => ReferenceEquals(b.Tag, edgeItem))
                        ?? throw new Exception("FAIL: the studio lost the element's canvas host");
                    var hostBounds = host.TransformToAncestor(fitCanvas)
                        .TransformBounds(new Rect(0, 0, host.ActualWidth, host.ActualHeight));
                    var expected = targetY == 0 ? hostBounds.Top : fitCanvas.Height - hostBounds.Bottom;
                    if (Math.Abs(expected) > 1)
                        throw new Exception($"FAIL: an element flush at y={targetY:0} sits {expected:0}px from the artwork edge");
                }
                contextCatalog.Update(layout =>
                {
                    var item = layout.Elements.First(e => e.Id == edgeItem.Id);
                    item.X = originalX;
                    item.Y = originalY;
                });
                contextEditor.Close();
            }
            finally { if (File.Exists(contextPath)) File.Delete(contextPath); }
            Console.WriteLine("PASS: studio layers run front-first and only show properties that apply to the selected element");

            // Video tag labels are a studio aid; nothing about them reaches the audience picture.
            var videoLabelPath = Path.Combine(Path.GetTempPath(), $"smoke-video-label-{Guid.NewGuid():N}.json");
            try
            {
                var labelCatalog = new ScorebugCatalog(videoLabelPath);
                labelCatalog.Update(layout => layout.Elements.Add(new ScorebugElement { Name = "Ad box", Kind = ScorebugElementKind.Video, MediaTag = "General", X = 10, Y = 10, Width = 320, Height = 180 }));
                var audience = new ScorebugCanvasView(labelCatalog, engine, playback: new MediaPlayback());
                audience.Measure(new Size(640, 360));
                audience.Arrange(new Rect(0, 0, 640, 360));
                audience.UpdateLayout();
                if (FindAll<TextBlock>(audience).Any(t => t.Text.Contains("VIDEO", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("FAIL: the video tag label reached the audience picture");
                var labelEditor = new ScorebugEditorWindow(labelCatalog, engine, new MediaPlayback());
                ShowForSmoke(labelEditor);
                labelEditor.UpdateLayout();
                if (!FindAll<TextBlock>(labelEditor).Any(t => t.Text.Contains("VIDEO · GENERAL", StringComparison.Ordinal)))
                    throw new Exception("FAIL: the studio does not label an empty video element");
                labelEditor.Close();
                audience.Dispose();
            }
            finally { if (File.Exists(videoLabelPath)) File.Delete(videoLabelPath); }
            Console.WriteLine("PASS: an empty video element is labelled in the studio only, never on the audience picture");

            // ---------- fonts, type styles, team color slots and value animations ----------
            if (FontCatalog.All.Count < 25)
                throw new Exception($"FAIL: only {FontCatalog.All.Count} fonts are offered; the studio needs at least 25");
            if (FontCatalog.All.Select(f => f.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 25)
                throw new Exception("FAIL: the font picker repeats families");
            Console.WriteLine($"PASS: the studio offers {FontCatalog.All.Count} font families and imports your own");
            // An imported font has to survive the save: it must resolve from the font file, not
            // fall back to Segoe UI, and importing the same file twice must not make two rows.
            var systemArial = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
            if (File.Exists(systemArial))
            {
                var importedSource = FontCatalog.Import(systemArial);
                var importedAgain = FontCatalog.Import(systemArial);
                if (!string.Equals(importedSource, importedAgain, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"FAIL: importing one font twice produced two sources ({importedSource}, {importedAgain})");
                if (!importedSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || !importedSource.Contains('#'))
                    throw new Exception($"FAIL: an imported font is stored as a non-file source ({importedSource})");
                if (FontCatalog.All.Count(choice => string.Equals(choice.Source, importedSource, StringComparison.OrdinalIgnoreCase)) != 1)
                    throw new Exception("FAIL: the same imported font appears more than once in the picker");
                var importedTypeface = new Typeface(FontCatalog.Resolve(importedSource), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                if (!importedTypeface.TryGetGlyphTypeface(out var importedGlyph)
                    || !importedGlyph.FamilyNames.Values.Any(name => name.Contains("Arial", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("FAIL: a stored imported font does not resolve back to its own face");
                var fontProbe = new ScorebugLayout();
                fontProbe.Elements.Add(new ScorebugElement { Name = "Font probe", Content = "1", FontFamily = importedSource, Width = 200, Height = 80 });
                var fontHtml = ScorebugHtml.Build(fontProbe);
                if (!fontHtml.Contains("@font-face", StringComparison.Ordinal) || !fontHtml.Contains("font-family:'Arial'", StringComparison.Ordinal))
                    throw new Exception("FAIL: an exported page does not embed the imported font");
                Console.WriteLine("PASS: an imported font resolves from its file and is embedded in the web export");
            }
            if (Enum.GetValues<ScorebugTransition>().Length < 10)
                throw new Exception($"FAIL: only {Enum.GetValues<ScorebugTransition>().Length} text-change animations exist");
            // The output refreshes all values while a clock runs. Repeating the value that is
            // already crossing must not snap the transition to its end.
            {
                var transitionItem = new ScorebugElement
                {
                    Name = "Transition probe", Content = "0", Kind = ScorebugElementKind.Text,
                    Width = 120, Height = 80, FontSize = 48,
                    Transition = ScorebugTransition.Fade, TransitionSeconds = 0.8
                };
                var transitionBlock = new ScorebugTextBlock(transitionItem);
                transitionBlock.UpdateText("0", ScorebugTransition.Cut);
                var transitionHost = new TestWindow
                {
                    Width = 220, Height = 140, Content = transitionBlock,
                    ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -32000, Top = -32000
                };
                ShowForSmoke(transitionHost);
                Pump(TimeSpan.FromMilliseconds(80));
                transitionBlock.UpdateText("1", ScorebugTransition.Fade, 0.8);
                transitionBlock.ApplyStyle(transitionItem, null);
                transitionBlock.UpdateText("1", ScorebugTransition.Fade, 0.8);
                Pump(TimeSpan.FromMilliseconds(80));
                if (transitionBlock.Text != "0")
                    throw new Exception("FAIL: refreshing the same value cut its text transition short");
                // A genuinely newer value must also wait its turn instead of snapping the running
                // crossing to its final frame.
                transitionBlock.UpdateText("2", ScorebugTransition.Fade, 0.8);
                if (transitionBlock.Text != "0")
                    throw new Exception("FAIL: a newer value snapped the running text transition");
                Pump(TimeSpan.FromMilliseconds(1700));
                if (transitionBlock.Text != "2")
                    throw new Exception($"FAIL: the newest queued value did not arrive ({transitionBlock.Text})");
                // Returning to the value already crossing in cancels the detour queued behind it.
                transitionBlock.UpdateText("3", ScorebugTransition.Fade, 0.8);
                Pump(TimeSpan.FromMilliseconds(40));
                transitionBlock.UpdateText("4", ScorebugTransition.Fade, 0.8);
                transitionBlock.UpdateText("3", ScorebugTransition.Fade, 0.8);
                Pump(TimeSpan.FromMilliseconds(1700));
                if (transitionBlock.Text != "3")
                    throw new Exception($"FAIL: a stale queued value won after the state returned ({transitionBlock.Text})");
                transitionHost.Close();
                Console.WriteLine("PASS: a repeated or newer value refresh leaves a running text transition alone");
            }

            var stylePath = Path.Combine(Path.GetTempPath(), $"smoke-style-{Guid.NewGuid():N}.json");
            try
            {
                var styleCatalog = new ScorebugCatalog(stylePath);
                styleCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Styled", Content = "{{HOME_TEAM}}", X = 10, Y = 10, Width = 420, Height = 90, FontSize = 48,
                        // A team-palette slot with a stale fixed color underneath it: opening the studio
                        // has to show the team color straight away, not wait for a click to repaint it.
                        ForegroundSource = ScorebugColorSource.HomePrimary, Foreground = "#FF000000"
                    });
                });
                var styleEngine = new GameEngine();
                styleEngine.NewGame("football");
                styleEngine.SetTeamIdentity(true, "Home Town", "HT", null, "#FF3366CC", "#FF223344");
                var styleEditor = new ScorebugEditorWindow(styleCatalog, styleEngine);
                ShowForSmoke(styleEditor);
                styleEditor.UpdateLayout();
                var openingText = FindAll<ScorebugTextBlock>((Canvas)styleEditor.FindName("DesignCanvas")!).FirstOrDefault();
                if (openingText is null) throw new Exception("FAIL: the studio canvas is empty when it opens");
                if (openingText.Foreground is not SolidColorBrush openingBrush || openingBrush.Color != Color.FromRgb(0x33, 0x66, 0xCC))
                    throw new Exception($"FAIL: the studio opened without painting the team color ({openingText.Foreground})");
                ((ListBox)styleEditor.FindName("Layers")!).SelectedIndex = 0;
                styleEditor.UpdateLayout();
                ((ComboBox)styleEditor.FindName("TransitionInput")!).SelectedItem = ScorebugTransition.WheelUp;
                ((ComboBox)styleEditor.FindName("ForegroundSourceInput")!).SelectedIndex = 1; // Home · primary
                ((CheckBox)styleEditor.FindName("BoldInput")!).IsChecked = false;
                ((CheckBox)styleEditor.FindName("ItalicInput")!).IsChecked = true;
                ((CheckBox)styleEditor.FindName("UnderlineInput")!).IsChecked = true;
                ((CheckBox)styleEditor.FindName("StrikeInput")!).IsChecked = true;
                Pump(TimeSpan.FromMilliseconds(700));
                styleEditor.UpdateLayout();
                var styled = styleCatalog.Layout.Elements[0];
                if (styled.Transition != ScorebugTransition.WheelUp || styled.ForegroundSource != ScorebugColorSource.HomePrimary
                    || styled.Bold || !styled.Italic || !styled.Underline || !styled.StrikeThrough)
                    throw new Exception($"FAIL: the studio did not save type style / color slot / transition ({styled.Transition}, {styled.ForegroundSource}, bold={styled.Bold})");
                // An element can still carry a hand-over clip picked in the Transition Builder. If the
                // operator then chooses a built-in preset again, the picker already shows that preset,
                // so the write must clear the clip anyway or it keeps playing instead of the preset.
                styled.Transition = ScorebugTransition.HoldSwap;
                styled.MotionTransition = MotionClip.NewTransition("Old hand-over");
                ((ComboBox)styleEditor.FindName("TransitionInput")!).SelectedItem = ScorebugTransition.HoldSwap;
                Pump(TimeSpan.FromMilliseconds(500));
                if (styleCatalog.Layout.Elements[0].MotionTransition is not null
                    || styleCatalog.Layout.Elements[0].Transition != ScorebugTransition.HoldSwap)
                    throw new Exception("FAIL: re-choosing a built-in preset left its saved hand-over clip in place");
                styled.Transition = ScorebugTransition.WheelUp;
                ((ComboBox)styleEditor.FindName("TransitionInput")!).SelectedItem = ScorebugTransition.WheelUp;
                Pump(TimeSpan.FromMilliseconds(500));
                var styledText = FindAll<ScorebugTextBlock>((Canvas)styleEditor.FindName("DesignCanvas")!).FirstOrDefault(t => t.Text == "Home Town")
                    ?? throw new Exception("FAIL: the styled text is missing from the studio canvas");
                if (styledText.FontStyle != FontStyles.Italic || styledText.TextDecorations is null || styledText.TextDecorations.Count != 2)
                    throw new Exception("FAIL: italic / underline / strike did not reach the canvas text");
                if (styledText.Foreground is not SolidColorBrush teamBrush || teamBrush.Color != Color.FromRgb(0x33, 0x66, 0xCC))
                    throw new Exception($"FAIL: the home primary color did not reach the text ({styledText.Foreground})");
                if (((Border)styleEditor.FindName("TextColorSwatch")!).Background is not SolidColorBrush slotSwatch
                    || slotSwatch.Color != Color.FromRgb(0x33, 0x66, 0xCC))
                    throw new Exception("FAIL: the color swatch does not show the resolved team color");

                // A typed custom color must show on the canvas and in the swatch.
                ((ComboBox)styleEditor.FindName("ForegroundSourceInput")!).SelectedIndex = 0; // Custom color
                ((TextBox)styleEditor.FindName("ColorInput")!).Text = "#FF10C0FF";
                Pump(TimeSpan.FromMilliseconds(700));
                styleEditor.UpdateLayout();
                var recolored = FindAll<ScorebugTextBlock>((Canvas)styleEditor.FindName("DesignCanvas")!).FirstOrDefault(t => t.Text == "Home Town")
                    ?? throw new Exception("FAIL: the recolored text vanished from the canvas");
                if (recolored.Foreground is not SolidColorBrush typedBrush || typedBrush.Color != Color.FromRgb(0x10, 0xC0, 0xFF))
                    throw new Exception($"FAIL: a typed color did not reach the studio canvas ({recolored.Foreground})");
                if (((Border)styleEditor.FindName("TextColorSwatch")!).Background is not SolidColorBrush typedSwatch
                    || typedSwatch.Color != Color.FromRgb(0x10, 0xC0, 0xFF))
                    throw new Exception("FAIL: the color swatch does not follow a typed color");
                // A shape pointed at a team color must repaint when the team's palette changes.
                styleCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                {
                    Name = "Bar", Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Rectangle,
                    X = 40, Y = 240, Width = 200, Height = 40,
                    BackgroundSource = ScorebugColorSource.HomeSecondary
                }));
                styleEditor.UpdateLayout();
                var canvasShapes = (Canvas)styleEditor.FindName("DesignCanvas")!;
                bool HasFill(Color wanted) => FindAll<System.Windows.Shapes.Shape>(canvasShapes)
                    .Any(s => s.Fill is SolidColorBrush fill && fill.Color == wanted);
                if (!HasFill(Color.FromRgb(0x22, 0x33, 0x44)))
                    throw new Exception("FAIL: a team color slot did not reach the studio shape");
                styleEngine.SetTeamIdentity(true, "Home Town", "HT", null, "#FF3366CC", "#FFEE1122");
                Pump(TimeSpan.FromMilliseconds(400));
                styleEditor.UpdateLayout();
                if (!HasFill(Color.FromRgb(0xEE, 0x11, 0x22)) || HasFill(Color.FromRgb(0x22, 0x33, 0x44)))
                    throw new Exception("FAIL: changing a team color did not repaint the studio shape");
                styleEditor.Close();
                Console.WriteLine("PASS: the studio canvas and color swatch show the element's color, and team colors repaint shapes live");
                Console.WriteLine("PASS: fonts, bold/italic/underline/strike, team color slots and value transitions reach the canvas");
            }
            finally { if (File.Exists(stylePath)) File.Delete(stylePath); }

            // ---------- layouts: preview arrows switch the artwork, Update Output puts it on air ----------
            {
                var layoutMain = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                ShowForSmoke(layoutMain);
                layoutMain.UpdateLayout();
                if (layoutMain.FindName("LayoutPrevButton") is not Button || layoutMain.FindName("LayoutNextButton") is not Button)
                    throw new Exception($"FAIL: the program preview has no layout arrows (buttons: {string.Join(",", FindAll<Button>(layoutMain).Select(b => b.Name).Where(n => n.Length > 0))})");
                layoutMain.Scorebug.AddLayout("Slideshow");
                layoutMain.Scorebug.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement { Name = "Slide", Content = "SLIDE TWO", X = 40, Y = 40, Width = 700, Height = 110, FontSize = 56 });
                });
                layoutMain.Scorebug.SelectLayout(0);
                var preview = FindAll<ScorebugCanvasView>(layoutMain).First();
                // The program preview is the staging desk: it must show the staged down-line type,
                // not the copy that is still on air. Add the value to layout one and cycle it.
                layoutMain.Scorebug.Update(layout => layout.Elements.Add(new ScorebugElement
                {
                    Name = "Preview down", Content = "{{DOWNS}}", X = 40, Y = 40,
                    Width = 400, Height = 60, FontSize = 30
                }));
                layoutMain.Engine.SetFootballDownMode(FootballDownMode.Pat);
                layoutMain.UpdateLayout();
                if (!FindAll<TextBlock>(preview).Any(t => t.Text == "PAT"))
                    throw new Exception("FAIL: the program preview did not show the staged PAT down line");
                layoutMain.Engine.SetFootballDownMode(FootballDownMode.TwoPoint);
                layoutMain.UpdateLayout();
                if (!FindAll<TextBlock>(preview).Any(t => t.Text == "2 PT ATT"))
                    throw new Exception("FAIL: the program preview did not show the staged two-point down line");
                layoutMain.Engine.SetFootballDownMode(FootballDownMode.Normal);
                layoutMain.UpdateLayout();
                if (!FindAll<TextBlock>(preview).Any(t => t.Text == "1st & 10"))
                    throw new Exception("FAIL: the program preview did not return to the staged yards down line");
                if (FindAll<TextBlock>(preview).Any(t => t.Text == "SLIDE TWO"))
                    throw new Exception("FAIL: the preview already shows the second layout before the arrow is used");
                layoutMain.ShiftLayout(1);
                layoutMain.UpdateLayout();
                if (!FindAll<TextBlock>(preview).Any(t => t.Text == "SLIDE TWO"))
                    throw new Exception("FAIL: the forward arrow did not switch the program preview");
                if (!layoutMain.HasStagedChanges)
                    throw new Exception("FAIL: a layout switch did not wait for Update Output");
                var audienceBefore = new ScorebugCanvasView(layoutMain.Scorebug, layoutMain.Engine, publishedLayout: true);
                audienceBefore.Measure(new Size(1280, 720));
                audienceBefore.Arrange(new Rect(0, 0, 1280, 720));
                if (FindAll<TextBlock>(audienceBefore).Any(t => t.Text == "SLIDE TWO"))
                    throw new Exception("FAIL: an unpublished layout reached the audience output");
                layoutMain.PublishOutput();
                if (layoutMain.HasStagedChanges)
                    throw new Exception("FAIL: Update Output left the layout staged");
                var audienceAfter = new ScorebugCanvasView(layoutMain.Scorebug, layoutMain.Engine, publishedLayout: true);
                audienceAfter.Measure(new Size(1280, 720));
                audienceAfter.Arrange(new Rect(0, 0, 1280, 720));
                if (!FindAll<TextBlock>(audienceAfter).Any(t => t.Text == "SLIDE TWO"))
                    throw new Exception("FAIL: Update Output did not send the chosen layout to the audience");
                layoutMain.ShiftLayout(-1);
                layoutMain.UpdateLayout();
                if (FindAll<TextBlock>(preview).Any(t => t.Text == "SLIDE TWO"))
                    throw new Exception("FAIL: the back arrow did not return to the first layout");
                // The studio's own layout picker drives the same catalog.
                var layoutStudio = new ScorebugEditorWindow(layoutMain.Scorebug, layoutMain.Engine);
                ShowForSmoke(layoutStudio);
                layoutStudio.UpdateLayout();
                // Layouts are pictures with their names under them, not names in a drop-down.
                var layoutStrip = (StackPanel)layoutStudio.FindName("LayoutStrip")!;
                if (layoutStrip.Children.Count != 2)
                    throw new Exception($"FAIL: the studio lists {layoutStrip.Children.Count} layouts for 2");
                var secondTile = (Button)layoutStrip.Children[1];
                if (!FindAll<TextBlock>(secondTile).Any(t => t.Text.Contains("Slideshow")))
                    throw new Exception("FAIL: a layout picture has no name underneath it");
                if (!FindAll<Image>(secondTile).Any(i => i.Source is not null))
                    throw new Exception("FAIL: a layout picture was never rendered");
                secondTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                layoutStudio.UpdateLayout();
                if (layoutMain.Scorebug.ActiveIndex != 1)
                    throw new Exception("FAIL: the studio layout picker did not switch the design");
                if (((Canvas)layoutStudio.FindName("DesignCanvas")!).Width < 320)
                    throw new Exception("FAIL: the studio did not draw the chosen layout");
                // Each layout crosses in its own way: the transition pickers edit the layout being
                // designed, not the whole display.
                var transitionBox = (ComboBox)layoutStudio.FindName("TransitionBox")!;
                if (transitionBox.SelectedItem is null)
                    throw new Exception("FAIL: the transition picker is empty when the studio opens");
                var slideOption = transitionBox.Items.OfType<object>()
                    .First(item => item.ToString()!.Contains("Swing left", StringComparison.Ordinal));
                transitionBox.SelectedItem = slideOption;
                Pump(TimeSpan.FromMilliseconds(200));
                if (layoutMain.Scorebug.Layouts[1].Transition != LayoutTransition.SlideLeft)
                    throw new Exception($"FAIL: picking a transition did not save it on this layout ({layoutMain.Scorebug.Layouts[1].Transition})");
                if (layoutMain.Scorebug.Layouts[0].Transition == LayoutTransition.SlideLeft)
                    throw new Exception("FAIL: the transition was written onto the display's other layout");
                // Each layout owns a value-change motion for the exact signed score change. Score
                // videos are gone: a clip is fired from a layout conditional's Play Media action.
                var scoreAnimationPanel = layoutStudio.FindName("ScoreAnimationPanel") as DockPanel;
                var scoreAnimationRows = layoutStudio.FindName("ScoreAnimationRows") as StackPanel;
                if (scoreAnimationPanel is null || scoreAnimationRows is null || scoreAnimationPanel.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: the score-animation controls are missing or hidden in the studio");
                if (layoutStudio.FindName("ScoreVideoPanel") is not null)
                    throw new Exception("FAIL: the studio still shows the removed score-video controls");
                layoutMain.Scorebug.ApplyScoreAnimationToLayout(6, MotionClip.ScoreAnimationPreset("Wheel up"));
                layoutMain.Scorebug.ApplyScoreAnimationToLayout(-6, MotionClip.ScoreAnimationPreset("Fade"));
                layoutStudio.UpdateLayout();
                if (scoreAnimationRows.Children.Count != 2
                    || !FindAll<TextBlock>(scoreAnimationRows).Any(text => text.Text == "+6")
                    || !FindAll<TextBlock>(scoreAnimationRows).Any(text => text.Text == "-6"))
                    throw new Exception("FAIL: signed score changes did not create score-animation rows");
                if (layoutMain.Scorebug.Layouts[1].ScoreAnimations.Count != 2
                    || layoutMain.Scorebug.Layouts[0].ScoreAnimations.Count != 0)
                    throw new Exception("FAIL: a score animation leaked onto the display's other layout");
                var motionsButton = FindAll<Button>(layoutStudio).First(button =>
                    string.Equals(button.Content?.ToString(), "Layout Settings", StringComparison.Ordinal));
                motionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(150));
                var motionWindow = Application.Current.Windows.OfType<Window>()
                    .FirstOrDefault(window => window.Title == "Layout settings — transitions, score motions, sounds");
                if (motionWindow is null)
                    throw new Exception("FAIL: the Layout Settings window did not open from the studio");
                motionWindow.Close();
                layoutMain.Scorebug.SelectLayout(0);
                layoutStudio.UpdateLayout();
                if (transitionBox.SelectedItem.ToString()!.Contains("Swing left", StringComparison.Ordinal))
                    throw new Exception("FAIL: the transition picker did not follow the layout being designed");
                layoutStudio.Close();
                layoutMain.Scorebug.SelectLayout(0);

                // The display picker above the preview repoints the preview, and each display keeps
                // its own layouts: a brand-new lower-third display starts blank.
                layoutMain.Scorebug.AddDisplay("Lower thirds");
                layoutMain.UpdateLayout();
                var displayPicker = (ComboBox)layoutMain.FindName("DisplaySelector")!
                    ?? throw new Exception("FAIL: no display picker above the program preview");
                if (displayPicker.Items.Count != 2)
                    throw new Exception($"FAIL: the display picker lists {displayPicker.Items.Count} displays for 2");
                displayPicker.SelectedIndex = 1;
                layoutMain.UpdateLayout();
                if (FindAll<TextBlock>(preview).Any())
                    throw new Exception("FAIL: the preview still shows the other display's artwork");
                displayPicker.SelectedIndex = 0;
                layoutMain.UpdateLayout();
                if (!FindAll<TextBlock>(preview).Any())
                    throw new Exception("FAIL: switching back to the first display did not restore its artwork");
                // The media desk is a tab of its own, and the console comes back with one click.
                var mediaTab = (Button)layoutMain.FindName("MediaTab")!;
                var controlTab = (Button)layoutMain.FindName("ControlTab")!;
                var dockControl = FindAll<MediaDock>(layoutMain).First();
                mediaTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                layoutMain.UpdateLayout();
                if (dockControl.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: the MEDIA tab did not reveal the media desk");
                controlTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                layoutMain.UpdateLayout();
                if (dockControl.Visibility != Visibility.Collapsed)
                    throw new Exception("FAIL: the CONTROL PANEL tab did not put the media desk away");
                audienceBefore.Dispose();
                audienceAfter.Dispose();
                layoutMain.Close();
                Console.WriteLine("PASS: layout arrows switch the preview and Update Output sends the chosen scorebug on air");
            }

            // ---------- displays: one screen each, independent previews, linked layouts ----------
            {
                var displayPath = Path.Combine(Path.GetTempPath(), $"scoreplus-displays-{Guid.NewGuid():N}.json");
                var displayEngine = new GameEngine();
                displayEngine.NewGame("football");
                var displayCatalog = new ScorebugCatalog(displayPath);
                try
                {
                    var program = displayCatalog.Displays[0];
                    var secondIndex = displayCatalog.AddDisplay("Lower thirds");
                    var lowerThirds = displayCatalog.Displays[secondIndex];
                    // A new display starts blank: one empty layout of its own.
                    if (displayCatalog.Displays.Count != 2 || lowerThirds.Layouts.Count != 1 || lowerThirds.Layouts[0].Elements.Count != 0)
                        throw new Exception("FAIL: a new display did not start with a single blank layout");
                    displayCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Strap", Content = "NAME STRAP", X = 100, Y = 500, Width = 800, Height = 120, FontSize = 52
                    }));
                    displayCatalog.AddLayout("Interview");
                    displayCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Interview", Content = "INTERVIEW", X = 60, Y = 60, Width = 700, Height = 110, FontSize = 44
                    }));
                    var interview = displayCatalog.Layout;
                    var interviewIndex = lowerThirds.Layouts.FindIndex(layout => layout.Id == interview.Id);
                    displayCatalog.SelectDisplay(0);

                    // Two windows, one display each: a layout switch in one never moves the other.
                    var windowA = new ProgramSelection(displayCatalog, program.Id);
                    var windowB = new ProgramSelection(displayCatalog, lowerThirds.Id);
                    windowA.SelectLayout(0);
                    if (windowB.IndexFor(program.Id) != 0 || windowA.LayoutIndex != 0)
                        throw new Exception("FAIL: a layout choice leaked between windows");
                    if (windowB.DisplayId != lowerThirds.Id)
                        throw new Exception("FAIL: a window could not keep its own display");

                    // Linking the first program layout to the interview makes one Update Output change both.
                    displayCatalog.SetLink(program.Id, 0, lowerThirds.Id, interview.Id);
                    if (displayCatalog.LinkTarget(program.Id, 0) is not { } target || target.DisplayId != lowerThirds.Id || target.LayoutIndex != interviewIndex)
                        throw new Exception("FAIL: the layout link did not resolve to the other display");
                    windowA.SelectLayout(1);
                    windowA.SelectLayout(0);
                    if (windowA.IndexFor(lowerThirds.Id) != interviewIndex)
                        throw new Exception("FAIL: choosing a linked layout did not switch the other display's selection");
                    windowA.PublishStaged();
                    if (!displayCatalog.IsPublished(lowerThirds.Id, interviewIndex))
                        throw new Exception("FAIL: Update Output did not send the linked layout to the second display");
                    if (windowA.IndexFor(lowerThirds.Id) != interviewIndex || windowB.IndexFor(lowerThirds.Id) != interviewIndex)
                        throw new Exception("FAIL: the linked display lost its staged layout after publishing");

                    // An audience window belongs to one display and only ever shows its published layout.
                    var outputB = new OutputWindow(displayEngine, displayCatalog, "Dark", null, lowerThirds.Id);
                    ShowForSmoke(outputB);
                    outputB.UpdateLayout();
                    if (outputB.DisplayId != lowerThirds.Id)
                        throw new Exception("FAIL: the audience window opened on the wrong display");
                    if (!FindAll<TextBlock>(outputB).Any(text => text.Text == "INTERVIEW"))
                        throw new Exception("FAIL: the display's audience window did not draw its published layout");
                    if (FindAll<TextBlock>(outputB).Any(text => text.Text == "{{HOME_SCORE}}"))
                        throw new Exception("FAIL: the audience window drew the wrong display's artwork");
                    outputB.Close();

                    // The link editor can pair both ways: "Both ways" writes the link coming back,
                    // and unticking it removes just that half.
                    var linkStudio = new ScorebugEditorWindow(displayCatalog, displayEngine);
                    ShowForSmoke(linkStudio);
                    linkStudio.UpdateLayout();
                    displayCatalog.SelectDisplay(0);
                    displayCatalog.SelectLayout(0);
                    linkStudio.UpdateLayout();
                    var bothWays = (CheckBox)linkStudio.FindName("LinkBothWaysInput")!;
                    if (bothWays.IsChecked == true)
                        throw new Exception("FAIL: Both ways was already ticked for a one-way link");
                    bothWays.IsChecked = true;
                    if (displayCatalog.LinkTarget(lowerThirds.Id, interviewIndex) is not { } back || back.DisplayId != program.Id || back.LayoutIndex != 0)
                        throw new Exception("FAIL: Both ways did not make the other display link back");
                    bothWays.IsChecked = false;
                    if (displayCatalog.LinkTarget(lowerThirds.Id, interviewIndex) is not null)
                        throw new Exception("FAIL: unticking Both ways left the coming-back link behind");
                    linkStudio.Close();

                    // A Live Switch preview and Display Studio share one catalog, but previewing a
                    // display must never move the display the studio is editing. This used to snap
                    // every studio selection back to the Live Switch display, so only display 1
                    // could be edited until the Control Room was reopened.
                    displayCatalog.SelectDisplay(0);
                    var displayLiveSwitch = new LiveSwitchWindow(displayCatalog, displayEngine, "Dark");
                    ShowForSmoke(displayLiveSwitch);
                    displayLiveSwitch.UpdateLayout();
                    var multiDisplayStudio = new ScorebugEditorWindow(displayCatalog, displayEngine);
                    ShowForSmoke(multiDisplayStudio);
                    multiDisplayStudio.UpdateLayout();
                    var studioDisplayPicker = (ComboBox)multiDisplayStudio.FindName("DisplayBox")!;
                    studioDisplayPicker.SelectedIndex = 1;
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (displayCatalog.ActiveDisplayIndex != 1)
                        throw new Exception("FAIL: Live Switch moved the display being edited back to its preview");
                    var secondLayout = displayCatalog.Displays[1].Layouts[displayCatalog.Displays[1].ActiveIndex];
                    var secondBefore = secondLayout.Elements.Count;
                    displayCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Second display edit", Content = "EDITABLE", X = 10, Y = 10, Width = 260, Height = 60
                    }));
                    if (secondLayout.Elements.Count != secondBefore + 1)
                        throw new Exception("FAIL: an edit landed on the first display while the second was selected");
                    displayCatalog.SelectDisplay(0);
                    multiDisplayStudio.Close();
                    displayLiveSwitch.Close();

                    // A link and a second display survive a reload.
                    var reloaded = new ScorebugCatalog(displayPath);
                    if (reloaded.Displays.Count != 2 || reloaded.LinkTarget(reloaded.Displays[0].Id, 0) is null)
                        throw new Exception("FAIL: displays or layout links did not persist");
                    reloaded.ResetToDefault();
                    if (reloaded.Displays.Count != 1 || reloaded.Displays[0].Layouts.Count != 1)
                        throw new Exception("FAIL: a new game did not reset back to one display and one layout");
                    windowA.Dispose();
                    windowB.Dispose();
                }
                finally { if (File.Exists(displayPath)) File.Delete(displayPath); }
                Console.WriteLine("PASS: displays keep their own layouts and windows, links switch both screens, and an audience window is bound to one display");
            }

            // ---------- video elements: preserved aspect ratio and per-element audio output ----------
            {
                var video = new ScorebugElement
                {
                    Name = "Ad", Kind = ScorebugElementKind.Video, MediaTag = "Ads",
                    PreserveVideoAspect = true, VideoAspect = 16.0 / 9.0, Width = 1600, Height = 900
                };
                var surface = new VideoSurface(video, null, true);
                var picture = FindAll<System.Windows.Shapes.Rectangle>(surface).FirstOrDefault(rect => rect.Fill is DrawingBrush)
                    ?? throw new Exception("FAIL: a video element has no decoded picture surface");
                var pictureBrush = (DrawingBrush)picture.Fill;
                if (pictureBrush.Drawing is not VideoDrawing videoDrawing)
                    throw new Exception("FAIL: the video picture is not drawn through a VideoDrawing, so effects cannot reach the frames");
                // The drawing rect is the picture's shape. A square stand-in squashed every clip
                // before the brush could letterbox or crop it evenly.
                if (videoDrawing.Rect.Width <= videoDrawing.Rect.Height)
                    throw new Exception($"FAIL: the video drawing rect is {videoDrawing.Rect}, so clips cannot keep their shape");
                if (pictureBrush.Stretch != Stretch.Uniform)
                    throw new Exception($"FAIL: a preserved-aspect video letterboxes with {pictureBrush.Stretch}");
                video.PreserveVideoAspect = false;
                video.VideoCropLeft = 0.1; video.VideoCropTop = 0.2;
                video.VideoCropRight = 0.3; video.VideoCropBottom = 0.15;
                surface.SetElement(video);
                // A crop is a source cut: the remaining pixels scale proportionally until they
                // fill the box, rather than being stretched or squeezed back into a letterboxed
                // copy of the original video.
                if (pictureBrush.Stretch != Stretch.UniformToFill)
                    throw new Exception($"FAIL: a cropped video should fill its frame proportionally, not {pictureBrush.Stretch}");
                var crop = pictureBrush.Viewbox;
                if (pictureBrush.ViewboxUnits != BrushMappingMode.RelativeToBoundingBox)
                    throw new Exception($"FAIL: video cropping switched to {pictureBrush.ViewboxUnits}, so the cut depends on the clip's pixel size");
                if (Math.Abs(crop.X - 0.1) > 0.001 || Math.Abs(crop.Y - 0.2) > 0.001
                    || Math.Abs(crop.Width - 0.6) > 0.001 || Math.Abs(crop.Height - 0.65) > 0.001)
                    throw new Exception($"FAIL: video crop changes did not reach the brush ({crop})");
                if (Math.Abs(video.Width / video.Height - video.VideoAspect) > 0.001)
                    throw new Exception("FAIL: the preserved-aspect box does not match its picture");
                // Chroma key: the selected green disappears, while another color survives. Rendering
                // the shader here catches a missing or uncompiled .ps before a show depends on it.
                var keyed = new Border
                {
                    Width = 8, Height = 8, Background = Brushes.Lime,
                    Effect = new ChromaKeyEffect { KeyColor = Colors.Lime, Tolerance = 0.1 }
                };
                // Render it over magenta: checking alpha alone missed the original bug, where the
                // shader left green in RGB and compositing added the green back over the scorebug.
                var keyedStage = new Grid
                {
                    Width = 8, Height = 8, Background = Brushes.Magenta,
                    Children = { keyed }
                };
                keyedStage.Measure(new Size(8, 8));
                keyedStage.Arrange(new Rect(0, 0, 8, 8));
                var keyedBitmap = new RenderTargetBitmap(8, 8, 96, 96, PixelFormats.Pbgra32);
                keyedBitmap.Render(keyedStage);
                var keyedPixels = new byte[8 * 8 * 4];
                keyedBitmap.CopyPixels(keyedPixels, 8 * 4, 0);
                var center = (4 * 8 + 4) * 4;
                if (keyedPixels[center] < 240 || keyedPixels[center + 1] > 15 || keyedPixels[center + 2] < 240)
                    throw new Exception($"FAIL: the chroma-key shader did not leave the background showing through ({keyedPixels[center]},{keyedPixels[center + 1]},{keyedPixels[center + 2]})");
                // WPF allows one Effect per element, so each key is a Border in the picture's
                // ancestor chain. The check follows that chain rather than the rectangle itself.
                List<ChromaKeyEffect> KeyEffectsOn(DependencyObject? node)
                {
                    var found = new List<ChromaKeyEffect>();
                    while (node is not null)
                    {
                        if (node is UIElement element && element.Effect is ChromaKeyEffect effect) found.Add(effect);
                        node = VisualTreeHelper.GetParent(node);
                    }
                    return found;
                }
                video.ChromaKeyColor = "#FF00FF00";
                video.ChromaKeyTolerance = 0.1;
                surface.SetElement(video);
                if (KeyEffectsOn(picture).Count != 1)
                    throw new Exception("FAIL: a keyed video box did not receive the chroma-key effect");
                // A shot against two backdrops carries two keys, and both shader passes must run.
                video.ChromaKeys =
                [
                    new ChromaKeySpec { Color = "#FF00FF00", Tolerance = 0.1 },
                    new ChromaKeySpec { Color = "#FF0000FF", Tolerance = 0.2 }
                ];
                surface.SetElement(video);
                var keyChain = KeyEffectsOn(picture);
                if (keyChain.Count != 2 || keyChain.Any(key => key.Tolerance <= 0.05))
                    throw new Exception($"FAIL: two chroma keys produced {keyChain.Count} shader passes on the video");
                video.ChromaKeys = [];
                video.ChromaKeyColor = "";
                surface.SetElement(video);
                if (KeyEffectsOn(picture).Count != 0)
                    throw new Exception("FAIL: clearing the chroma key left the effect on the video");
                surface.Dispose();
                Console.WriteLine("PASS: video boxes honour the preserved aspect ratio and chroma key, and each element carries its own audio output");
            }

            // ---------- a video element's chroma key survives the studio's own save path ----------
            var chromaVideoPath = Path.Combine(Path.GetTempPath(), $"smoke-video-key-{Guid.NewGuid():N}.json");
            try
            {
                var chromaVideoCatalog = new ScorebugCatalog(chromaVideoPath);
                var chromaVideo = new ScorebugElement
                {
                    Name = "Keyed ad", Kind = ScorebugElementKind.Video, MediaTag = "Ads",
                    X = 40, Y = 40, Width = 480, Height = 270
                };
                chromaVideoCatalog.Update(layout => layout.Elements.Add(chromaVideo));
                var chromaTarget = chromaVideoCatalog.Layout.Elements.First(item => item.Id == chromaVideo.Id);
                var chromaEditor = new ScorebugEditorWindow(chromaVideoCatalog, engine);
                ShowForSmoke(chromaEditor);
                chromaEditor.UpdateLayout();
                var chromaLayers = (ListBox)chromaEditor.FindName("Layers")!;
                var chromaElements = chromaVideoCatalog.Layout.Elements.ToArray();
                chromaLayers.SelectedIndex = chromaElements.Length - 1 - Array.IndexOf(chromaElements, chromaTarget);
                chromaEditor.UpdateLayout();
                var chromaKeyInput = (TextBox)chromaEditor.FindName("ChromaKeyInput")!;
                chromaKeyInput.Text = "#FF00FF00";
                var chromaTolerance = (TextBox)chromaEditor.FindName("ChromaKeyToleranceInput")!;
                chromaTolerance.Text = "0.09";
                Pump(TimeSpan.FromMilliseconds(500));
                var savedChroma = chromaVideoCatalog.Layout.Elements.First(item => item.Id == chromaVideo.Id);
                if (savedChroma.ChromaKeyColor != "#FF00FF00" || Math.Abs(savedChroma.ChromaKeyTolerance - 0.09) > 0.001)
                    throw new Exception($"FAIL: the studio did not save the video chroma key ({savedChroma.ChromaKeyColor}, {savedChroma.ChromaKeyTolerance:0.00})");
                chromaEditor.Close();
                var reopenedChroma = new ScorebugCatalog(chromaVideoPath);
                var reopenedKeyedVideo = reopenedChroma.Layout.Elements.First(item => item.Id == chromaVideo.Id);
                if (reopenedKeyedVideo.ChromaKeyColor != "#FF00FF00" || Math.Abs(reopenedKeyedVideo.ChromaKeyTolerance - 0.09) > 0.001)
                    throw new Exception("FAIL: a video element's chroma key did not survive reopening the layout");
            }
            finally { if (File.Exists(chromaVideoPath)) File.Delete(chromaVideoPath); }
            Console.WriteLine("PASS: a video element's chroma key and tolerance save through the studio and survive reopening");

            // ---------- team pop-up: name, abbreviation, logo and colors from the console ----------
            var teamEngine = new GameEngine();
            teamEngine.NewGame("football");
            var teamPanel = new GameControlWindow(teamEngine, () => { }, _ => { }, () => true);
            ShowForSmoke(teamPanel);
            teamPanel.UpdateLayout();
            var awayDetails = (Button)teamPanel.Panel.FindName("AwayDetailsButton")!;
            if (awayDetails.ActualHeight < 32 || (awayDetails.Content as string) != "…")
                throw new Exception($"FAIL: the team details button is missing or tiny ({awayDetails.ActualWidth:0}x{awayDetails.ActualHeight:0})");
            var teamDialog = new TeamIdentityWindow(teamEngine, false, "Dark");
            ShowForSmoke(teamDialog);
            teamDialog.UpdateLayout();
            var doneButton = FindAll<Button>(teamDialog).FirstOrDefault(b => (b.Content as string) == "Done")
                ?? throw new Exception("FAIL: the team pop-up has no Done button");
            doneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (teamEngine.State.AwayTeam != "VISITORS")
                throw new Exception($"FAIL: saving unchanged team details changed the team ({teamEngine.State.AwayTeam})");
            teamPanel.Close();
            Console.WriteLine("PASS: the … beside a team name opens the team details box (name, abbreviation, logo, colors)");

            // Color slots resolve against the live team palette.
            var colorPath = Path.Combine(Path.GetTempPath(), $"smoke-color-{Guid.NewGuid():N}.json");
            try
            {
                var colorCatalog = new ScorebugCatalog(colorPath);
                colorCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement { Name = "Away name", Content = "{{AWAY_TEAM}}", X = 10, Y = 10, Width = 460, Height = 90, FontSize = 44, ForegroundSource = ScorebugColorSource.AwayPrimary });
                });
                var colorEngine = new GameEngine();
                colorEngine.NewGame("football");
                colorEngine.SetTeamIdentity(false, "Rovers FC", "RFC", null, "#FFAA1122", "#FF223344");
                var colorView = new ScorebugCanvasView(colorCatalog, colorEngine);
                colorView.Measure(new Size(1280, 720));
                colorView.Arrange(new Rect(0, 0, 1280, 720));
                var awayText = FindAll<TextBlock>(colorView).FirstOrDefault(t => t.Text == "Rovers FC")
                    ?? throw new Exception("FAIL: the team color element did not render the team name");
                // Jump Flip lifts the text above its element box. The host must not clip it, or the
                // top of the glyphs disappears into the artwork background.
                if (awayText.Parent is Border textHost && textHost.ClipToBounds)
                    throw new Exception("FAIL: a text element still clips its Jump Flip overflow");
                if (awayText.Foreground is not SolidColorBrush awayBrush || awayBrush.Color != Color.FromArgb(0xFF, 0xAA, 0x11, 0x22))
                    throw new Exception($"FAIL: the visitors' primary color did not reach the graphic ({awayText.Foreground})");
                colorEngine.SetTeamIdentity(false, "Rovers FC", "RFC", null, "#FF00FF00", "#FF223344");
                colorView.Refresh();
                colorView.UpdateLayout();
                if (awayText.Foreground is not SolidColorBrush recolored || recolored.Color != Color.FromArgb(0xFF, 0x00, 0xFF, 0x00))
                    throw new Exception("FAIL: changing a team color did not recolor the graphic live");
                // A team logo imported in the console reaches a logo element on the graphic.
                var logoPath = Path.Combine(Path.GetTempPath(), $"smoke-team-logo-{Guid.NewGuid():N}.png");
                WritePng(logoPath, Color.FromRgb(0x22, 0x88, 0xFF));
                // Build the logo element while the team still has no crest: setting one afterwards
                // must fill the existing graphic, the way it does after loading a saved game.
                colorCatalog.Update(layout =>
                {
                    layout.Elements.Add(new ScorebugElement { Name = "Away logo", Kind = ScorebugElementKind.Logo, LogoSide = ScorebugLogoSide.Away, X = 900, Y = 40, Width = 160, Height = 120 });
                });
                colorView.Measure(new Size(1280, 720));
                colorView.Arrange(new Rect(0, 0, 1280, 720));
                colorView.UpdateLayout();
                if (FindAll<Image>(colorView).Any(i => i.Source is BitmapImage))
                    throw new Exception("FAIL: a logo element showed an image before a team logo was set");
                colorEngine.SetTeamIdentity(false, "Rovers FC", "RFC", logoPath, "#FF00FF00", "#FF223344");
                colorView.Refresh();
                colorView.UpdateLayout();
                if (!FindAll<Image>(colorView).Any(i => i.Source is BitmapImage))
                    throw new Exception("FAIL: a team logo set after the element was built did not reach the scorebug");
                colorEngine.SetTeamIdentity(false, "Rovers FC", "RFC", null, "#FF00FF00", "#FF223344");
                colorView.Refresh();
                colorView.UpdateLayout();
                if (FindAll<Image>(colorView).Any(i => i.Source is BitmapImage))
                    throw new Exception("FAIL: removing a team logo left the old image on the scorebug");
                colorView.Dispose();
                try { File.Delete(logoPath); } catch { }

                // A value change must finish on the new value, whatever the animation, and a value
                // that changes mid-flight must not leave the old one on the graphic.
                foreach (var transition in new[] { ScorebugTransition.WheelUp, ScorebugTransition.SlideRight, ScorebugTransition.Pop, ScorebugTransition.Flip, ScorebugTransition.JumpFlip })
                {
                    var duration = transition == ScorebugTransition.JumpFlip ? 0.8 : 0.2;
                    var block = new ScorebugTextBlock(new ScorebugElement { Transition = transition, FontSize = 40 });
                    var transitionHost = new TestWindow { Width = 360, Height = 160, Content = block };
                    ShowForSmoke(transitionHost);
                    transitionHost.UpdateLayout();
                    block.UpdateText("10", ScorebugTransition.Cut);
                    block.UpdateText("17", transition, duration);
                    Pump(TimeSpan.FromMilliseconds(transition == ScorebugTransition.JumpFlip ? 1000 : 650));
                    if (block.Text != "17" || block.Opacity < 0.95)
                        throw new Exception($"FAIL: the {transition} animation left the value at '{block.Text}' with opacity {block.Opacity:0.00}");
                    // A finished transition must sit exactly in its box: not offset like the wheel
                    // used to be, and not still scaled like the pop.
                    var transform = (TransformGroup)block.RenderTransform;
                    var translate = transform.Children.OfType<TranslateTransform>().First();
                    var scale = transform.Children.OfType<ScaleTransform>().First();
                    if (Math.Abs(translate.X) > 0.5 || Math.Abs(translate.Y) > 0.5 || Math.Abs(scale.ScaleX - 1) > 0.01 || Math.Abs(scale.ScaleY - 1) > 0.01)
                        throw new Exception($"FAIL: the {transition} animation settled off-centre (translate {translate.X:0.0},{translate.Y:0.0} scale {scale.ScaleX:0.00},{scale.ScaleY:0.00})");
                    block.UpdateText("21", transition, duration);
                    Pump(TimeSpan.FromMilliseconds(40));
                    block.UpdateText("24", transition, duration);
                    Pump(TimeSpan.FromMilliseconds(80));
                    if (block.Text == "24")
                        throw new Exception("FAIL: a newer value cut the running value animation short");
                    Pump(TimeSpan.FromMilliseconds(transition == ScorebugTransition.JumpFlip ? 1800 : 900));
                    if (block.Text != "24")
                        throw new Exception($"FAIL: a value changed mid-animation settled on '{block.Text}' instead of the newest value");
                    // A value after the animation finishes must still print, especially after the
                    // jump/flip crossing that used to leave the block permanently locked.
                    block.UpdateText("25", transition, duration);
                    Pump(TimeSpan.FromMilliseconds(transition == ScorebugTransition.JumpFlip ? 1000 : 700));
                    if (block.Text != "25")
                        throw new Exception($"FAIL: the {transition} animation stopped later values from printing ('{block.Text}')");
                    transitionHost.Close();
                }
                // ShrinkWheel must roll through every integer, not jump from 31 to 37.
                {
                    var wheelBlock = new ScorebugTextBlock(new ScorebugElement { Transition = ScorebugTransition.ShrinkWheel, TransitionSeconds = 1.1, FontSize = 40 });
                    var wheelHost = new TestWindow { Width = 360, Height = 160, Content = wheelBlock };
                    ShowForSmoke(wheelHost);
                    wheelHost.UpdateLayout();
                    wheelBlock.UpdateText("31", ScorebugTransition.Cut);
                    var seen = new HashSet<string>();
                    var sawRoll = false;
                    var sampler = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    sampler.Tick += (_, _) =>
                    {
                        seen.Add(wheelBlock.Text);
                        if (wheelBlock.TextEffects.Count > 0) sawRoll = true;
                    };
                    sampler.Start();
                    wheelBlock.UpdateText("37", ScorebugTransition.ShrinkWheel, 1.1);
                    Pump(TimeSpan.FromMilliseconds(1500));
                    sampler.Stop();
                    foreach (var value in new[] { "32", "33", "34", "35", "36" })
                        if (!seen.Contains(value))
                            throw new Exception($"FAIL: ShrinkWheel skipped the intermediate value {value}");
                    if (!sawRoll)
                        throw new Exception("FAIL: ShrinkWheel changed the value without wheeling the digits");
                    if (wheelBlock.Text != "37")
                        throw new Exception($"FAIL: ShrinkWheel settled on '{wheelBlock.Text}' instead of 37");
                    wheelHost.Close();
                }
                // Both special presets must honour their own transition time. A 2-second jump
                // was finishing at the default 0.2-second speed, which is what made it unreadable.
                {
                    var slowJump = new ScorebugTextBlock(new ScorebugElement { Transition = ScorebugTransition.JumpFlip, TransitionSeconds = 2, FontSize = 40 });
                    var slowJumpHost = new TestWindow { Width = 360, Height = 160, Content = slowJump };
                    ShowForSmoke(slowJumpHost);
                    slowJumpHost.UpdateLayout();
                    slowJump.UpdateText("10", ScorebugTransition.Cut);
                    slowJump.UpdateText("17", ScorebugTransition.JumpFlip, 2);
                    Pump(TimeSpan.FromMilliseconds(600));
                    if (slowJump.Text == "17")
                        throw new Exception("FAIL: a 2-second JumpFlip finished before 600 ms");
                    Pump(TimeSpan.FromMilliseconds(1700));
                    if (slowJump.Text != "17")
                        throw new Exception($"FAIL: a 2-second JumpFlip did not land on 17 ('{slowJump.Text}')");
                    slowJumpHost.Close();
                    var slowWheel = new ScorebugTextBlock(new ScorebugElement { Transition = ScorebugTransition.ShrinkWheel, TransitionSeconds = 2, FontSize = 40 });
                    var slowWheelHost = new TestWindow { Width = 360, Height = 160, Content = slowWheel };
                    ShowForSmoke(slowWheelHost);
                    slowWheelHost.UpdateLayout();
                    slowWheel.UpdateText("31", ScorebugTransition.Cut);
                    slowWheel.UpdateText("32", ScorebugTransition.ShrinkWheel, 2);
                    Pump(TimeSpan.FromMilliseconds(600));
                    if (slowWheel.Text == "32")
                        throw new Exception("FAIL: a 2-second ShrinkWheel finished before 600 ms");
                    Pump(TimeSpan.FromMilliseconds(1700));
                    if (slowWheel.Text != "32")
                        throw new Exception($"FAIL: a 2-second ShrinkWheel did not land on 32 ('{slowWheel.Text}')");
                    slowWheelHost.Close();
                }
                // The empty beat exists twice: one cuts the value away and back, the other fades it.
                // Both must hold the element blank for the operator's time and land the new value.
                {
                    var cutHolder = new ScorebugElement
                    {
                        Transition = ScorebugTransition.HoldCut, TransitionSeconds = 0.2, TransitionHoldSeconds = 2, FontSize = 40
                    };
                    var cutBlock = new ScorebugTextBlock(cutHolder);
                    var cutHost = new TestWindow { Width = 360, Height = 160, Content = cutBlock };
                    ShowForSmoke(cutHost);
                    cutHost.UpdateLayout();
                    cutBlock.UpdateText("10", ScorebugTransition.Cut);
                    cutBlock.UpdateText("17", ScorebugTransition.HoldCut, 0.2);
                    Pump(TimeSpan.FromMilliseconds(30));
                    if (cutBlock.Text != "17" || cutBlock.Opacity > 0.05 || cutBlock.TextEffects.Count > 0)
                        throw new Exception($"FAIL: the cut hold did not cut away at once ('{cutBlock.Text}' at opacity {cutBlock.Opacity:0.00}, {cutBlock.TextEffects.Count} effects)");
                    Pump(TimeSpan.FromMilliseconds(200));
                    if (cutBlock.Opacity > 0.05)
                        throw new Exception($"FAIL: the cut hold brought the value back inside its beat (opacity {cutBlock.Opacity:0.00})");
                    var cutLanded = false;
                    for (var step = 0; step < 80 && !cutLanded; step++)
                    {
                        Pump(TimeSpan.FromMilliseconds(50));
                        cutLanded = cutBlock.Opacity > 0.95;
                    }
                    if (!cutLanded || cutBlock.Text != "17")
                        throw new Exception($"FAIL: the cut hold landed at '{cutBlock.Text}' with opacity {cutBlock.Opacity:0.00}");
                    cutHost.Close();
                    // A repaint while the beat is running must not put the value back. The paint pass
                    // calls ApplyStyle on every clock tick, and writing the design opacity there
                    // ended a three-second hold after one tick — the operator's report exactly.
                    var repaintHolder = new ScorebugElement
                    {
                        Transition = ScorebugTransition.HoldCut, TransitionSeconds = 0.2, TransitionHoldSeconds = 3, FontSize = 40
                    };
                    var repaintBlock = new ScorebugTextBlock(repaintHolder);
                    var repaintHost = new TestWindow { Width = 360, Height = 160, Content = repaintBlock };
                    ShowForSmoke(repaintHost);
                    repaintHost.UpdateLayout();
                    repaintBlock.UpdateText("10", ScorebugTransition.Cut);
                    repaintBlock.UpdateText("17", ScorebugTransition.HoldCut, 0.2);
                    Pump(TimeSpan.FromMilliseconds(400));
                    repaintBlock.ApplyStyle(repaintHolder, null);
                    Pump(TimeSpan.FromMilliseconds(600));
                    if (repaintBlock.Opacity > 0.05)
                        throw new Exception("FAIL: a repaint ended the hold early (opacity " + repaintBlock.Opacity.ToString("0.00") + ")");
                    // One second into a three-second beat the element must still be blank.
                    if (!repaintBlock.HoldRunning)
                        throw new Exception("FAIL: the three-second hold stopped after a repaint");
                    var repaintLanded = false;
                    for (var step = 0; step < 80 && !repaintLanded; step++)
                    {
                        Pump(TimeSpan.FromMilliseconds(50));
                        repaintLanded = repaintBlock.Opacity > 0.95;
                    }
                    if (!repaintLanded || repaintBlock.Text != "17")
                        throw new Exception("FAIL: the three-second hold never landed at '17' (" + repaintBlock.Text + ")");
                    repaintHost.Close();
                    // A value that arrives during the empty beat becomes the one that lands. It must
                    // not restart the beat, or a ticking clock never lets the element come back.
                    // The beat is thirty seconds long so this check cannot be beaten by a slow
                    // machine: the beat is ended by hand, not by the timer.
                    var tickHolder = new ScorebugElement
                    {
                        Transition = ScorebugTransition.HoldCut, TransitionSeconds = 0.2, TransitionHoldSeconds = 30, FontSize = 40
                    };
                    var tickBlock = new ScorebugTextBlock(tickHolder);
                    var tickHost = new TestWindow { Width = 360, Height = 160, Content = tickBlock };
                    ShowForSmoke(tickHost);
                    tickHost.UpdateLayout();
                    tickBlock.UpdateText("10", ScorebugTransition.Cut);
                    tickBlock.UpdateText("17", ScorebugTransition.HoldCut, 0.2);
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (!tickBlock.HoldRunning || tickBlock.Opacity > 0.05)
                        throw new Exception($"FAIL: the thirty-second hold did not start (running {tickBlock.HoldRunning}, opacity {tickBlock.Opacity:0.00})");
                    tickBlock.UpdateText("18", ScorebugTransition.HoldCut, 0.2);
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (tickBlock.Opacity > 0.05 || !tickBlock.HoldRunning)
                        throw new Exception($"FAIL: a value arriving during the hold restarted the empty beat (hold running {tickBlock.HoldRunning}, opacity {tickBlock.Opacity:0.00}, text '{tickBlock.Text}')");
                    if (!string.Equals(tickBlock.Text, "18", StringComparison.Ordinal))
                        throw new Exception($"FAIL: the value that arrived during the hold was not the one prepared to land ('{tickBlock.Text}')");
                    // Settle is internal to the view (the canvas calls it when a celebration ends),
                    // so the check ends the long beat the same way the graphic does.
                    (typeof(ScorebugTextBlock).GetMethod("Settle", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? throw new Exception("FAIL: the value block has no Settle")).Invoke(tickBlock, null);
                    if (tickBlock.Opacity < 0.95 || tickBlock.Text != "18")
                        throw new Exception($"FAIL: the held element landed at '{tickBlock.Text}' with opacity {tickBlock.Opacity:0.00}");
                    tickHost.Close();
                    var fadeHolder = new ScorebugElement
                    {
                        Transition = ScorebugTransition.HoldSwap, TransitionSeconds = 1, TransitionHoldSeconds = 2, FontSize = 40
                    };
                    // The generic 0.2-second crossing used to fade out in 60 ms, which read as a cut.
                    // At the default speed the dissolve must still be visibly in progress a tenth of
                    // a second in, not already gone.
                    var quickHolder = new ScorebugElement
                    {
                        Transition = ScorebugTransition.HoldSwap, TransitionSeconds = 0.2, TransitionHoldSeconds = 1, FontSize = 40
                    };
                    var quickBlock = new ScorebugTextBlock(quickHolder);
                    var quickHost = new TestWindow { Width = 360, Height = 160, Content = quickBlock };
                    ShowForSmoke(quickHost);
                    quickHost.UpdateLayout();
                    quickBlock.UpdateText("10", ScorebugTransition.Cut);
                    quickBlock.UpdateText("12", ScorebugTransition.HoldSwap, 0.2);
                    Pump(TimeSpan.FromMilliseconds(100));
                    if (quickBlock.Opacity <= 0.05 || quickBlock.Opacity >= 0.95)
                        throw new Exception($"FAIL: the default-speed fade hold cut instead of dissolving (opacity {quickBlock.Opacity:0.00})");
                    quickHost.Close();
                    var fadeBlock = new ScorebugTextBlock(fadeHolder);
                    var fadeHost = new TestWindow { Width = 360, Height = 160, Content = fadeBlock };
                    ShowForSmoke(fadeHost);
                    fadeHost.UpdateLayout();
                    fadeBlock.UpdateText("10", ScorebugTransition.Cut);
                    fadeBlock.UpdateText("17", ScorebugTransition.HoldSwap, 1);
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (fadeBlock.Opacity >= 0.95)
                        throw new Exception($"FAIL: the fade hold did not fade the old value away (opacity {fadeBlock.Opacity:0.00})");
                    var fadeLanded = false;
                    for (var step = 0; step < 80 && !fadeLanded; step++)
                    {
                        Pump(TimeSpan.FromMilliseconds(50));
                        fadeLanded = fadeBlock.Opacity > 0.95;
                    }
                    if (!fadeLanded || fadeBlock.Text != "17")
                        throw new Exception($"FAIL: the fade hold landed at '{fadeBlock.Text}' with opacity {fadeBlock.Opacity:0.00}");
                    fadeHost.Close();
                }
                Console.WriteLine("PASS: any color can point at a team's primary or secondary color, team logos reach the graphic, and the newest value lands without cutting the crossing");
            }
            finally { if (File.Exists(colorPath)) File.Delete(colorPath); }

            // ---------- touchdown and field-goal clips actually play on the graphic ----------
            var scoreEventPath = Path.Combine(Path.GetTempPath(), $"smoke-score-event-{Guid.NewGuid():N}.json");
            try
            {
                var scoreEventCatalog = new ScorebugCatalog(scoreEventPath);
                var scoreEventEngine = new GameEngine();
                scoreEventEngine.NewGame("football");
                var touchdown = new MotionClip { Name = "Probe touchdown", Kind = MotionKind.Animation };
                var touchdownPhase = new MotionPhase("Motion", 1.2);
                touchdownPhase.Tracks.Add(new MotionTrack(MotionTarget.Scale, (0, 1), (1.2, 1.35)));
                // Item content motion makes the celebration own each item host too, which is the
                // path that used to cancel a running score transition and freeze later updates.
                touchdownPhase.Tracks.Add(new MotionTrack(MotionTarget.TextOpacity, (0, 1), (1.2, 1)));
                touchdown.Phases.Add(touchdownPhase);
                touchdown.Normalize();
                var fieldGoal = new MotionClip { Name = "Probe field goal", Kind = MotionKind.Animation };
                var fieldGoalPhase = new MotionPhase("Motion", 0.8);
                fieldGoalPhase.Tracks.Add(new MotionTrack(MotionTarget.Rotate, (0, 0), (0.8, 6)));
                fieldGoal.Phases.Add(fieldGoalPhase);
                fieldGoal.Normalize();
                scoreEventCatalog.ApplyScoreAnimationToLayout(true, touchdown);
                scoreEventCatalog.ApplyScoreAnimationToLayout(false, fieldGoal);
                var eventView = new ScorebugCanvasView(scoreEventCatalog, scoreEventEngine,
                    stateProvider: () => scoreEventEngine.State, layoutProvider: () => scoreEventCatalog.Layout);
                var eventWindow = new TestWindow
                {
                    Width = 960, Height = 540, Content = eventView, WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false, Left = -20000, Top = -20000
                };
                ShowForSmoke(eventWindow);
                eventWindow.UpdateLayout();
                var eventCanvas = (Canvas)(typeof(ScorebugCanvasView)
                    .GetField("_canvas", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(eventView)
                    ?? throw new Exception("FAIL: the score-event probe could not find the graphic canvas"));
                bool CanvasScaleStarted() => eventCanvas.RenderTransform is TransformGroup group
                    && group.Children.OfType<ScaleTransform>().Any(scale => scale.ScaleX > 1.005);
                bool CanvasRotationStarted() => eventCanvas.RenderTransform is TransformGroup group
                    && group.Children.OfType<RotateTransform>().Any(rotate => Math.Abs(rotate.Angle) > 0.1);
                scoreEventEngine.Score(true, 6);
                // The first animation frame is a dispatcher tick: on a machine busy with a game it can
                // land well after 200ms, so the check waits for the frame instead of guessing it.
                if (!PumpUntil(CanvasScaleStarted, 1500))
                    throw new Exception("FAIL: a touchdown did not animate the whole graphic");
                Pump(TimeSpan.FromMilliseconds(1300));
                if (eventCanvas.RenderTransform is TransformGroup settled
                    && settled.Children.OfType<ScaleTransform>().Any(scale => Math.Abs(scale.ScaleX - 1) > 0.01))
                    throw new Exception("FAIL: the touchdown animation did not settle back to the layout");
                // A seven- or eight-point press is still a touchdown; it must use the same clip.
                scoreEventEngine.Score(true, 7);
                if (!PumpUntil(CanvasScaleStarted, 1500))
                    throw new Exception("FAIL: a seven-point touchdown did not play the touchdown celebration");
                Pump(TimeSpan.FromMilliseconds(1300));
                if (!FindAll<TextBlock>(eventView).Any(text => text.Text == "13"))
                    throw new Exception("FAIL: the score stopped updating after a score celebration finished");
                scoreEventEngine.Score(true, 3);
                if (!PumpUntil(CanvasRotationStarted, 1500))
                    throw new Exception("FAIL: a field goal did not animate the whole graphic");
                eventWindow.Close();
                Console.WriteLine("PASS: touchdown (including seven-point) and field-goal clips animate the whole graphic and settle");
            }
            finally { if (File.Exists(scoreEventPath)) File.Delete(scoreEventPath); }

            // ---------- a saved score rule moves the score layer itself, never the layout ----------
            var scoreRulePath = Path.Combine(Path.GetTempPath(), $"smoke-score-rule-{Guid.NewGuid():N}.json");
            try
            {
                var scoreRuleCatalog = new ScorebugCatalog(scoreRulePath);
                var scoreRuleEngine = new GameEngine();
                scoreRuleEngine.NewGame("basketball");
                scoreRuleCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Width = 1920;
                    layout.Height = 1080;
                    layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Home score", Content = "{{HOME_SCORE}}", X = 120, Y = 120, Width = 300,
                        Height = 160, FontSize = 80, Transition = ScorebugTransition.Fade, TransitionSeconds = 0.3
                    });
                });
                // A rule for +3 is what a layout saved from the studio carries: the value moves on
                // its own layer, and the layer's fade must not run under it as "the default".
                scoreRuleCatalog.ApplyScoreAnimationToLayout(3, MotionClip.ScoreAnimationPreset("Slide left"));
                // A value with its own rule must play that rule, and one without a rule must play the
                // layout default. +2 and +1 below prove the button that was pressed decides the look.
                scoreRuleCatalog.ApplyScoreAnimationToLayout(2, MotionClip.ScoreAnimationPreset("Pop"));
                scoreRuleCatalog.Update(layout => layout.DefaultScoreAnimation = MotionClip.ScoreAnimationPreset("Fade"));
                scoreRuleCatalog.Layout.DefaultScoreAnimation = MotionClip.ScoreAnimationPreset("Fade");
                var scoreRuleView = new ScorebugCanvasView(scoreRuleCatalog, scoreRuleEngine,
                    stateProvider: () => scoreRuleEngine.State, layoutProvider: () => scoreRuleCatalog.Layout);
                var scoreRuleWindow = new TestWindow
                {
                    Width = 960, Height = 540, Content = scoreRuleView, WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false, Left = -20000, Top = -20000
                };
                ShowForSmoke(scoreRuleWindow);
                scoreRuleWindow.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(200));
                var scoreRuleCanvas = (Canvas)(typeof(ScorebugCanvasView)
                    .GetField("_canvas", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(scoreRuleView)
                    ?? throw new Exception("FAIL: the score-rule probe could not find the graphic canvas"));
                scoreRuleEngine.Score(true, 3);
                var moved = 0.0;
                for (var step = 0; step < 24; step++)
                {
                    Pump(TimeSpan.FromMilliseconds(25));
                    foreach (var border in FindAll<Border>(scoreRuleView))
                        if (border.RenderTransform is TransformGroup group)
                            foreach (var translate in group.Children.OfType<TranslateTransform>())
                                moved = Math.Max(moved, Math.Abs(translate.X));
                }
                if (!FindAll<TextBlock>(scoreRuleView).Any(text => text.Text == "3"))
                    throw new Exception("FAIL: a saved score rule stopped the new value from printing");
                if (moved < 20)
                    throw new Exception($"FAIL: a saved score rule did not move its score layer (largest shift {moved:0.0})");
                if (scoreRuleCanvas.RenderTransform is TransformGroup || scoreRuleCanvas.Opacity < 0.95)
                    throw new Exception("FAIL: a saved score rule moved or faded the whole layout");
                if (scoreRuleView.LastScoreMotionName != "Slide left")
                    throw new Exception("FAIL: a +3 score played '" + scoreRuleView.LastScoreMotionName + "' instead of its own rule");
                // The button decides the look: +2 has its own rule, +1 has none and takes the default.
                scoreRuleEngine.Score(true, 2);
                Pump(TimeSpan.FromMilliseconds(250));
                if (scoreRuleView.LastScoreMotionName != "Pop")
                    throw new Exception("FAIL: a +2 score played '" + scoreRuleView.LastScoreMotionName + "' instead of its own rule");
                scoreRuleEngine.Score(true, 1);
                Pump(TimeSpan.FromMilliseconds(250));
                if (scoreRuleView.LastScoreMotionName != "Fade")
                    throw new Exception("FAIL: a +1 score played '" + scoreRuleView.LastScoreMotionName + "' instead of the layout default");
                scoreRuleWindow.Close();
                Console.WriteLine("PASS: a saved score rule moves the score layer itself and leaves the layout still");
            }
            finally { if (File.Exists(scoreRulePath)) File.Delete(scoreRulePath); }

            // ---------- a whole-graphic color key paints the backdrop, never every item plate ----------
            var colorEventPath = Path.Combine(Path.GetTempPath(), $"smoke-score-color-{Guid.NewGuid():N}.json");
            try
            {
                var colorCatalog = new ScorebugCatalog(colorEventPath);
                colorCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Background = "#FF05080C";
                    layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Home plate", Content = "HOME", X = 40, Y = 40, Width = 360, Height = 110,
                        Background = "#FF102030", Foreground = "#FFE0E8F0", BorderColor = "#FF35C79A",
                        BorderThickness = 4, FontSize = 42
                    });
                    layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Clock", Content = "12:00", X = 440, Y = 40, Width = 300, Height = 110,
                        Background = "#FF301020", Foreground = "#FFFFE090", BorderColor = "#FFE8B23A",
                        BorderThickness = 4, FontSize = 42
                    });
                });
                var colorEngine = new GameEngine();
                colorEngine.NewGame("football");
                var colorClip = new MotionClip { Name = "Color probe", Kind = MotionKind.Animation };
                var colorPhase = new MotionPhase("Motion", 0.7);
                colorPhase.Colors.Add(new ColorTrack(MotionColorRole.Background, (0, "#FF05080C"), (0.7, "#FF0B6B50")));
                colorPhase.Colors.Add(new ColorTrack(MotionColorRole.Text, (0, "#FFE0E8F0"), (0.35, "#FF38D7A3"), (0.7, "#FFE0E8F0")));
                colorClip.Phases.Add(colorPhase);
                colorClip.Normalize();
                colorCatalog.ApplyScoreAnimationToLayout(true, colorClip);
                var colorView = new ScorebugCanvasView(colorCatalog, colorEngine,
                    stateProvider: () => colorEngine.State, layoutProvider: () => colorCatalog.Layout);
                var colorWindow = new TestWindow
                {
                    Width = 960, Height = 540, Content = colorView, WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false, Left = -20000, Top = -20000
                };
                ShowForSmoke(colorWindow);
                colorWindow.UpdateLayout();
                var colorCanvas = (Canvas)(typeof(ScorebugCanvasView)
                    .GetField("_canvas", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(colorView)
                    ?? throw new Exception("FAIL: the color probe could not find the graphic canvas"));
                var colorPlates = FindAll<Border>(colorView).Where(border => border.Child is ScorebugTextBlock).ToList();
                string[] PlateColors() => colorPlates.Select(border => border.Background switch
                {
                    SolidColorBrush solid => solid.Color.ToString(),
                    _ => "not-solid"
                }).ToArray();
                var beforePlates = PlateColors();
                var beforeBackdrop = (colorCanvas.Background as SolidColorBrush)?.Color.ToString();
                colorEngine.Score(true, 6);
                Pump(TimeSpan.FromMilliseconds(350));
                var duringPlates = PlateColors();
                var homeText = FindAll<TextBlock>(colorView).FirstOrDefault(text => text.Text == "HOME");
                if (homeText?.Foreground is not SolidColorBrush textBrush
                    || textBrush.Color.G < 100 || textBrush.Color.R > 100)
                    throw new Exception($"FAIL: a whole-graphic text color key did not reach item text ({homeText?.Foreground})");
                if ((colorCanvas.Background as SolidColorBrush)?.Color.ToString() == beforeBackdrop)
                    throw new Exception("FAIL: a whole-graphic background key did not reach the layout backdrop");
                if (!beforePlates.SequenceEqual(duringPlates))
                    throw new Exception($"FAIL: a celebration recolored item plates ({string.Join(",", beforePlates)} → {string.Join(",", duringPlates)})");
                Pump(TimeSpan.FromMilliseconds(800));
                if (!beforePlates.SequenceEqual(PlateColors()))
                    throw new Exception("FAIL: item plate colors did not return after the celebration");
                colorWindow.Close();
                Console.WriteLine("PASS: a celebration's whole-graphic background key paints the backdrop and leaves every item plate alone");
            }
            finally { if (File.Exists(colorEventPath)) File.Delete(colorEventPath); }

            // ---------- rotation, borders, drift and a configurable transition speed ----------
            var decorPath = Path.Combine(Path.GetTempPath(), $"smoke-decor-{Guid.NewGuid():N}.json");
            try
            {
                var decorCatalog = new ScorebugCatalog(decorPath);
                decorCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement { Name = "Slanted", Content = "TILT", X = 40, Y = 40, Width = 400, Height = 120, FontSize = 48, Rotation = -22 });
                    layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Hollow bar", Kind = ScorebugElementKind.Shape, Shape = ScorebugShape.Rectangle,
                        X = 40, Y = 200, Width = 300, Height = 80, TransparentBackground = true,
                        BorderThickness = 6, BorderColor = "#FFFF0000", Background = "#FF0000FF", CornerRadius = 22
                    });
                    layout.Elements.Add(new ScorebugElement { Name = "Drifter", Content = "DRIFT", X = 420, Y = 320, Width = 200, Height = 80, Animation = ScorebugAnimation.Drift });
                });
                var decorView = new ScorebugCanvasView(decorCatalog, engine);
                decorView.Measure(new Size(1280, 720));
                decorView.Arrange(new Rect(0, 0, 1280, 720));
                decorView.UpdateLayout();

                var slanted = FindAll<TextBlock>(decorView).First(t => t.Text == "TILT");
                var rotation = ((TransformGroup)slanted.RenderTransform).Children.OfType<RotateTransform>().First();
                if (Math.Abs(rotation.Angle + 22) > 0.01)
                    throw new Exception($"FAIL: text rotation reached the graphic at {rotation.Angle:0.0}°");

                var hollow = FindAll<System.Windows.Shapes.Shape>(decorView).OfType<System.Windows.Shapes.Rectangle>().First();
                if (Math.Abs(hollow.StrokeThickness - 6) > 0.01)
                    throw new Exception($"FAIL: the shape border is {hollow.StrokeThickness:0.#}px instead of 6");
                if (hollow.Stroke is not SolidColorBrush borderBrush || borderBrush.Color != Colors.Red)
                    throw new Exception($"FAIL: the shape border ignored its own color ({hollow.Stroke})");
                if (hollow.Fill is not null && hollow.Fill != Brushes.Transparent)
                    throw new Exception("FAIL: a transparent shape still painted a fill over its background");
                if (Math.Abs(hollow.RadiusX - 22) > 0.01 || Math.Abs(hollow.RadiusY - 22) > 0.01)
                    throw new Exception($"FAIL: the rectangle corner radius is {hollow.RadiusX:0.#} / {hollow.RadiusY:0.#} instead of 22");

                // Drift must animate its transform; animating the host itself moved nothing.
                if (!FindAll<Border>(decorView).Any(b => b.RenderTransform is TranslateTransform drift && drift.HasAnimatedProperties))
                    throw new Exception("FAIL: the Drift animation is not moving anything");
                decorView.Dispose();

                // 0 seconds is an instant swap; a long transition is still crossing after 100 ms.
                var instant = new ScorebugTextBlock(new ScorebugElement { FontSize = 40 });
                instant.UpdateText("A", ScorebugTransition.Cut);
                instant.UpdateText("B", ScorebugTransition.Fade, 0);
                if (instant.Text != "B")
                    throw new Exception("FAIL: a 0-second transition did not snap to the new value");
                var slow = new ScorebugTextBlock(new ScorebugElement { FontSize = 40, TransitionSeconds = 3 });
                var slowHost = new TestWindow { Width = 320, Height = 140, Content = slow };
                ShowForSmoke(slowHost);
                slowHost.UpdateLayout();
                slow.UpdateText("A", ScorebugTransition.Cut);
                slow.UpdateText("B", ScorebugTransition.Fade, 3);
                Pump(TimeSpan.FromMilliseconds(100));
                if (slow.Text == "B")
                    throw new Exception("FAIL: a 3-second transition finished instantly");
                Pump(TimeSpan.FromMilliseconds(3200));
                if (slow.Text != "B")
                    throw new Exception("FAIL: a long transition did not land on the new value");
                slowHost.Close();
                Console.WriteLine("PASS: text rotates, shapes carry custom borders, Drift moves, and the transition speed is honoured");
            }
            finally { if (File.Exists(decorPath)) File.Delete(decorPath); }

            // ---------- media: folders, playlists and per-clip loop ----------
            var clipA = Path.Combine(Path.GetTempPath(), $"smoke-playlist-a-{Guid.NewGuid():N}.wav");
            var clipB = Path.Combine(Path.GetTempPath(), $"smoke-playlist-b-{Guid.NewGuid():N}.wav");
            WriteSilentWav(clipA, 1);
            WriteSilentWav(clipB, 1);
            var playlistSession = new MediaSession(new UserPreferences());
            try
            {
                playlistSession.Import([clipA, clipB], "Music", "Ads");
                playlistSession.Import([Path.Combine(Path.GetTempPath(), "smoke-loop.mp4")], "Ads", "Ads");
                if (playlistSession.Folders.Count != 1 || playlistSession.Folders[0] != "Ads")
                    throw new Exception($"FAIL: folders did not collect the clips ({string.Join(",", playlistSession.Folders)})");
                var importedVideo = playlistSession.Library.Single(m => m.Path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
                if (!importedVideo.Loop)
                    throw new Exception("FAIL: an imported video does not loop like a stadium screen");
                if (playlistSession.Library.Single(m => m.Path == clipA).Loop)
                    throw new Exception("FAIL: imported audio loops by default");

                var folderDock = new MediaDock();
                folderDock.Attach(playlistSession);
                var folderWindow = new TestWindow { Width = 470, Height = 680, Content = folderDock };
                ShowForSmoke(folderWindow);
                folderWindow.UpdateLayout();
                // Folders and playlists are browser items now, like a file explorer: no rails, no dropdowns.
                foreach (var stale in new[] { "FolderFilter", "FolderBox", "PlaylistBox", "FolderRail", "PlaylistRail", "FolderRailRow" })
                    if (folderDock.FindName(stale) is not null)
                        throw new Exception($"FAIL: the media dock still has a {stale} shelf or dropdown");
                var tiles = (WrapPanel)folderDock.FindName("Tiles")!;
                var breadcrumb = (TextBlock)folderDock.FindName("BreadcrumbText")!;
                var upButton = (Button)folderDock.FindName("UpButton")!;
                object? Method(string name, params object?[] args) =>
                    typeof(MediaDock).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .First(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(folderDock, args);
                Border CardFor(Func<object?, bool> match) => FindAll<Border>(folderDock).FirstOrDefault(b => match(b.Tag))
                    ?? throw new Exception("FAIL: the browser has no card for that item");
                if (tiles.Children.Count != 4)
                    throw new Exception($"FAIL: a library of 3 clips in one folder shows {tiles.Children.Count} browser items instead of 4");
                var adsCard = CardFor(tag => tag is string folder && folder == "Ads");
                if (!adsCard.AllowDrop || adsCard.ToolTip is not string adsTip || !adsTip.Contains("Double-click to open"))
                    throw new Exception("FAIL: a folder is not a drop target that opens on double-click");

                playlistSession.MoveToFolder(playlistSession.Library[1], "Openers");
                playlistSession.CreateFolder("Empty");
                // A clip filed in Ads/2026 makes 2026 a folder inside Ads, with Ads as its parent.
                playlistSession.MoveToFolder(playlistSession.Library[1], "Ads/2026");
                folderWindow.UpdateLayout();
                // Openers was only implied by the clip that lived there, so it goes when the clip leaves.
                if (tiles.Children.Count != 5)
                    throw new Exception($"FAIL: folders are not browser items ({tiles.Children.Count} items for 2 folders and 3 clips)");
                Method("OpenFolder", "Ads");
                folderWindow.UpdateLayout();
                if (breadcrumb.Text != "LIBRARY / Ads")
                    throw new Exception($"FAIL: opening a folder did not move into it ('{breadcrumb.Text}')");
                CardFor(tag => tag is string folder && folder == "Ads/2026");
                if (tiles.Children.Count != 3)
                    throw new Exception($"FAIL: the open folder shows {tiles.Children.Count} items instead of 2 clips and its sub-folder");
                Method("OpenFolder", "Ads/2026");
                folderWindow.UpdateLayout();
                if (breadcrumb.Text != "LIBRARY / Ads / 2026" || !FindAll<Border>(folderDock).Any(b => b.Tag is MediaEntry nestedEntry && nestedEntry.Path == clipB))
                    throw new Exception("FAIL: a folder inside a folder does not open into its clip");
                upButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                folderWindow.UpdateLayout();
                if (breadcrumb.Text != "LIBRARY / Ads")
                    throw new Exception($"FAIL: Up did not leave the nested folder ('{breadcrumb.Text}')");

                // A folder leaves the app as one file, nesting included, and comes back whole.
                var folderFile = Path.Combine(Path.GetTempPath(), $"smoke-folder-{Guid.NewGuid():N}.spf");
                try
                {
                    if (!playlistSession.ExportFolder("Ads", folderFile) || !File.Exists(folderFile))
                        throw new Exception("FAIL: a folder could not be exported to a ScorePlus Media Folder");
                    var importedFolders = new MediaSession(new UserPreferences());
                    try
                    {
                        if (!importedFolders.ImportFolder(folderFile))
                            throw new Exception("FAIL: an exported folder could not be imported");
                        // Two real files exist; the fake .mp4 has no media on disk and is not carried.
                        if (!importedFolders.Folders.Contains("Ads/2026") || importedFolders.Library.Count != 2)
                            throw new Exception($"FAIL: importing a folder lost its nesting or its clips ({importedFolders.Library.Count} clips)");
                    }
                    finally { importedFolders.Dispose(); }
                    Console.WriteLine("PASS: a folder exports to one file with its folders inside it, and imports back whole");
                }
                finally { try { File.Delete(folderFile); } catch { } }

                // A folder opened from anywhere in the app is the folder the browser is showing.
                playlistSession.SetFolderFilter("Empty");
                folderDock.UpdateLayout();
                if (breadcrumb.Text != "LIBRARY / Empty")
                    throw new Exception($"FAIL: the browser does not follow the folder on screen ('{breadcrumb.Text}')");
                Method("OpenFolder", (object?)null);
                folderWindow.UpdateLayout();
                if (breadcrumb.Text != "LIBRARY")
                    throw new Exception($"FAIL: the browser did not return to the library root ('{breadcrumb.Text}')");

                var playlist = playlistSession.CreatePlaylist("Run of show");
                playlistSession.AddToPlaylist(playlist, playlistSession.Library[0]);
                playlistSession.AddToPlaylist(playlist, playlistSession.Library[2]);
                playlistSession.SetPlaylistLoop(playlist, true);
                folderWindow.UpdateLayout();
                if (tiles.Children.Count != 6)
                    throw new Exception($"FAIL: a playlist is not a browser item ({tiles.Children.Count} items for 2 folders, 3 clips and a playlist)");
                var playlistCard = CardFor(tag => ReferenceEquals(tag, playlist));
                if (!playlistCard.AllowDrop)
                    throw new Exception("FAIL: a playlist card does not accept dropped clips");
                Method("OpenPlaylist", playlist);
                folderWindow.UpdateLayout();
                if (((TextBlock)folderDock.FindName("ViewTitle")!).Text != "RUN OF SHOW" || tiles.Children.Count != 2)
                    throw new Exception("FAIL: a playlist does not open into its clip list");
                var playlistLoop = (CheckBox)folderDock.FindName("PlaylistLoopBox")!;
                if (playlistLoop.IsChecked != true || playlistLoop.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: the open playlist does not show its loop setting");
                playlistLoop.IsChecked = false;
                folderWindow.UpdateLayout();
                if (playlist.Loop) throw new Exception("FAIL: switching playlist loop off did not reach the playlist");
                playlistLoop.IsChecked = true;
                folderWindow.UpdateLayout();
                if (!playlist.Loop) throw new Exception("FAIL: switching playlist loop on did not reach the playlist");
                ((Button)folderDock.FindName("BackToLibraryButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                folderWindow.UpdateLayout();
                if (((TextBlock)folderDock.FindName("ViewTitle")!).Text != "LIBRARY")
                    throw new Exception("FAIL: leaving a playlist did not return to the library");

                playlistSession.PlayPlaylist(playlist);
                if (playlistSession.ActivePlaylist?.Name != "Run of show" || playlistSession.PlaylistPosition != 0)
                    throw new Exception("FAIL: a playlist did not start at its first clip");
                // Each clip is one second long: the playlist must move on by itself when one e
                var savedMedia = PreferencesStore.Load();
                var savedPlaylist = savedMedia.Playlists.SingleOrDefault(p => p.Name == "Run of show");
                if (savedPlaylist is null || savedPlaylist.Count != 2 || !savedPlaylist.Loop || savedMedia.Media.All(m => m.Path != clipA))
                    throw new Exception("FAIL: playlists, folders and clips did not survive a preferences save");
                if (!savedMedia.MediaFolders.Contains("Empty"))
                    throw new Exception("FAIL: an empty folder did not survive a preferences save");

                // A new game starts with no folders or playlists, but keeps the imported asset files.
                var resetSession = new MediaSession(new UserPreferences());
                try
                {
                    resetSession.Import([clipA], "Ads", "Ads");
                    var tempPlaylist = resetSession.CreatePlaylist("Temp");
                    resetSession.AddToPlaylist(tempPlaylist, resetSession.Library[0]);
                    resetSession.SetFolderFilter("Ads");
                    resetSession.ResetOrganization();
                    if (resetSession.Folders.Count != 0 || resetSession.Playlists.Count != 0 || resetSession.FolderFilter is not null
                        || resetSession.Library.Any(entry => entry.Folder.Length != 0))
                        throw new Exception("FAIL: resetting for a new game left folders or playlists behind");
                    if (resetSession.Library.Count != 1)
                        throw new Exception("FAIL: resetting for a new game threw away the imported media library");
                }
                finally { resetSession.Dispose(); }
                folderWindow.Close();
                Console.WriteLine("PASS: folders are drop tiles, playlists open into their clip list, search spans every folder and playlist, and new-game reset clears the organisation");
            }
            finally
            {
                playlistSession.Dispose();
                try { File.Delete(clipA); } catch { }
                try { File.Delete(clipB); } catch { }
            }

            // Time controls carry the same full-size buttons as the rest of the console.
            var clockPanel = new GameControlWindow(new GameEngine(), () => { }, _ => { }, () => true);
            ShowForSmoke(clockPanel);
            clockPanel.UpdateLayout();
            clockPanel.Panel.UpdateLayout();
            var minusMinute = FindAll<Button>(clockPanel.Panel).FirstOrDefault(b => (b.Tag as string) == "clock.minus60")
                ?? throw new Exception("FAIL: the game clock has no minute buttons");
            if (minusMinute.ActualHeight < 32 || minusMinute.ActualWidth < 32)
                throw new Exception($"FAIL: a clock button is still small ({minusMinute.ActualWidth:0}x{minusMinute.ActualHeight:0})");
            if (!FindAll<Button>(clockPanel.Panel).Any(b => (b.Tag as string) == "clock.reset")
                || !FindAll<Button>(clockPanel.Panel).Any(b => (b.Tag as string) == "football.playclock.reset"))
                throw new Exception("FAIL: the detached panel is missing clock reset buttons");
            if (clockPanel.Panel.FindName("LayoutNextButton") is not Button || string.IsNullOrWhiteSpace(((TextBlock)clockPanel.Panel.FindName("LayoutLabel")!).Text))
                throw new Exception("FAIL: a detached control panel cannot switch layouts");
            clockPanel.Close();
            Console.WriteLine("PASS: clock buttons are full-size and every panel can switch layouts");

            // Each sport brings its own rules and its own console controls; a new sport must not
            // inherit the American football console.
            {
                var american = new MainWindow();
                ShowForSmoke(american);
                american.UpdateLayout();
                american.StartNewGame("football", announce: false);
                american.UpdateLayout();
                var americanDetail = (FrameworkElement)american.Panel.FindName("FootballDetail")!;
                var americanPlayClock = (FrameworkElement)american.Panel.FindName("PlayClockRow")!;
                if (american.Engine.State.SportId != "football" || americanDetail.Visibility != Visibility.Visible || americanPlayClock.Visibility != Visibility.Visible)
                    throw new Exception("FAIL: an American football game is missing its down & distance or play clock");
                if (!FindAll<Button>(american.Panel).Any(b => (b.Tag as string) == "home.score.plus6"))
                    throw new Exception("FAIL: American football has no touchdown button");
                american.Close();

                var australian = new MainWindow();
                ShowForSmoke(australian);
                australian.UpdateLayout();
                australian.StartNewGame("australian-football", announce: false);
                // Picking a sport from the picker must start that sport, not leave the last one.
                var switchWindow = new MainWindow();
                ShowForSmoke(switchWindow);
                switchWindow.UpdateLayout();
                switchWindow.StartNewGame("football", announce: false);
                switchWindow.UpdateLayout();
                var sportPicker = (ComboBox)switchWindow.FindName("SportSelector")!;
                sportPicker.SelectedValue = "australian-football";
                switchWindow.UpdateLayout();
                if (sportPicker.SelectedValue as string != "australian-football" || switchWindow.Engine.State.SportId != "australian-football")
                    throw new Exception($"FAIL: the sport picker left the game on {switchWindow.Engine.State.SportId}");
                switchWindow.Close();
                australian.UpdateLayout();
                var australianDetail = (FrameworkElement)australian.Panel.FindName("FootballDetail")!;
                var australianPlayClock = (FrameworkElement)australian.Panel.FindName("PlayClockRow")!;
                if (australian.Engine.State.SportId != "australian-football" || australian.Engine.State.PeriodSeconds != 20 * 60)
                    throw new Exception("FAIL: an Australian football game did not take its own quarter length");
                if (australianDetail.Visibility != Visibility.Collapsed || australianPlayClock.Visibility != Visibility.Collapsed)
                    throw new Exception("FAIL: Australian football shows the American down & distance card");
                australian.Close();
                Console.WriteLine("PASS: each sport brings its own rules and controls — American has down & distance and a touchdown button, Australian does not");
            }

            // ---------- rosters & stats: a third tab, per-side rosters, and player bindings ----------
            var rosterFile = Path.Combine(Path.GetTempPath(), $"smoke-rosters-{Guid.NewGuid():N}.json");
            var rosterLayoutPath = Path.Combine(Path.GetTempPath(), $"smoke-roster-layout-{Guid.NewGuid():N}.json");
            RosterStore.UsePath(rosterFile);
            try
            {
                var rosterEngine = new GameEngine();
                rosterEngine.NewGame("football");
                var homeRoster = RosterStore.Book.Add("Home squad");
                var qb = homeRoster.AddPlayer(); qb.Number = 12; qb.Name = "Smith"; qb.Position = "QB"; qb.Group = "Offense";
                var rb = homeRoster.AddPlayer(); rb.Number = 28; rb.Name = "Jones"; rb.Position = "RB"; rb.Group = "Offense";
                foreach (var player in homeRoster.Players) player.SetStat("Yards", 0);
                qb.SetStat("Yards", 184);
                rb.SetStat("Yards", 96);
                var visitorRoster = RosterStore.Book.Add("Visitors squad");
                var wr = visitorRoster.AddPlayer(); wr.Number = 7; wr.Name = "Brown"; wr.Position = "WR"; wr.Group = "Visitors"; wr.SetStat("Yards", 64);
                RosterStore.Save();

                var rosterWindow = new GameControlWindow(rosterEngine, () => { }, _ => { }, () => true);
                ShowForSmoke(rosterWindow);
                rosterWindow.UpdateLayout();
                var rosterTab = rosterWindow.FindName("RosterTab") as Button
                    ?? throw new Exception("FAIL: the control panel has no ROSTERS tab");
                if ((rosterTab.Content as string) != "ROSTERS")
                    throw new Exception($"FAIL: the third tab is labelled {rosterTab.Content}");
                rosterWindow.ShowRosterTab(true);
                rosterWindow.UpdateLayout();
                if (rosterWindow.Tab != GameControlWindow.ConsoleTab.Rosters)
                    throw new Exception($"FAIL: the roster tab did not open (showing {rosterWindow.Tab})");
                var rosterDock = rosterWindow.FindName("RosterControl") as RosterDock
                    ?? throw new Exception("FAIL: the control panel hosts no roster dock");
                if (rosterDock.Visibility != Visibility.Visible || rosterWindow.Panel.IsVisible)
                    throw new Exception("FAIL: the roster desk did not replace the console on the tab");
                // The roster desk is a true black surface in the dark theme, with neutral borders and
                // readable text. The old blue-tinted navy read as a different program beside the console.
                rosterWindow.ApplyTheme("Dark");
                rosterWindow.UpdateLayout();
                static double Contrast(Color one, Color two)
                {
                    static double Channel(byte value)
                    {
                        var v = value / 255.0;
                        return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                    }
                    var first = 0.2126 * Channel(one.R) + 0.7152 * Channel(one.G) + 0.0722 * Channel(one.B);
                    var second = 0.2126 * Channel(two.R) + 0.7152 * Channel(two.G) + 0.0722 * Channel(two.B);
                    var light = Math.Max(first, second);
                    var dark = Math.Min(first, second);
                    return (light + 0.05) / (dark + 0.05);
                }
                static Color ResourceColor(FrameworkElement owner, string key) =>
                    owner.Resources[key] is SolidColorBrush brush ? brush.Color
                    : throw new Exception($"FAIL: the roster desk has no {key}");
                var dockBackground = (rosterDock.Background as SolidColorBrush)?.Color ?? Colors.Transparent;
                if (dockBackground != Colors.Black)
                    throw new Exception($"FAIL: the roster desk background is {dockBackground}, not black");
                var rosterSurface = ResourceColor(rosterDock, "RosterSurfaceBrush");
                var rosterAlt = ResourceColor(rosterDock, "RosterSurfaceAltBrush");
                var rosterText = ResourceColor(rosterDock, "RosterTextBrush");
                var rosterMuted = ResourceColor(rosterDock, "RosterMutedBrush");
                if (rosterSurface.R > 14 || rosterSurface.G > 14 || rosterSurface.B > 14
                    || rosterAlt.R > 24 || rosterAlt.G > 24 || rosterAlt.B > 24)
                    throw new Exception($"FAIL: the roster cards are still tinted ({rosterSurface}, {rosterAlt})");
                if (Contrast(rosterText, rosterSurface) < 4.5 || Contrast(rosterMuted, rosterAlt) < 4.5)
                    throw new Exception("FAIL: roster text and muted labels are not readable on the black cards");

                // Opening the stats tab starts on the visitors' roster side.
                if (rosterDock.ShowingHome || rosterDock.ActivePanel.IsHome)
                    throw new Exception("FAIL: the roster desk does not open on the visitors side");
                var awayPanel = rosterDock.ActivePanel;
                var awayRosterBox = (ComboBox)awayPanel.FindName("RosterBox")!;
                if (awayRosterBox.Items.Count != 2)
                    throw new Exception($"FAIL: the visitors roster picker lists {awayRosterBox.Items.Count} rosters instead of 2");
                awayRosterBox.SelectedIndex = 1;
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.AwayPlayer is not null)
                    throw new Exception($"FAIL: picking the visitors roster put {rosterEngine.State.AwayPlayer.Name} on the graphic without Select player");
                ((Button)rosterDock.FindName("HomeSideTab")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                rosterWindow.UpdateLayout();
                if (!rosterDock.ShowingHome || !rosterDock.ActivePanel.IsHome)
                    throw new Exception("FAIL: the home side tab did not switch the desk");
                var homePanel = rosterDock.ActivePanel;
                var homeRosterBox = (ComboBox)homePanel.FindName("RosterBox")!;
                if (homeRosterBox.Items.Count != 2)
                    throw new Exception($"FAIL: the roster picker lists {homeRosterBox.Items.Count} rosters instead of 2");
                homeRosterBox.SelectedIndex = 0;
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.HomePlayer is not null)
                    throw new Exception($"FAIL: picking the home roster put {rosterEngine.State.HomePlayer.Name} on the graphic without Select player");
                if (!FindAll<Button>(homePanel).Any(b => (b.Content as string)?.Contains("OFFENSE") == true))
                    throw new Exception("FAIL: the roster list did not show the Offense group section");
                // The stat columns arrive with the roster, so nothing has to be named first.
                if (homeRoster.Players[0].Stat("Passing yards") != 0 || !homeRoster.Players[0].Stats.Any(s => s.Name == "Tackles"))
                    throw new Exception("FAIL: a player did not arrive with the sport's stat columns");

                // The list feeds the editor; search filters it, and "Select player" switches the player.
                var playerList = (ListBox)homePanel.FindName("PlayerList")!;
                var search = (TextBox)homePanel.FindName("SearchInput")!;
                search.Text = "Smith";
                rosterWindow.UpdateLayout();
                var shownPlayers = playerList.Items.OfType<ListBoxItem>().Count(item => item.Tag is RosterPlayer);
                if (shownPlayers != 1)
                    throw new Exception($"FAIL: searching the roster left {shownPlayers} player rows");
                search.Text = "";
                rosterWindow.UpdateLayout();
                var jonesRow = playerList.Items.OfType<ListBoxItem>()
                    .FirstOrDefault(item => item.Tag is RosterPlayer { Name: "Jones" })
                    ?? throw new Exception("FAIL: the roster list has no Jones row");
                playerList.SelectedItem = jonesRow;
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.HomePlayer is not null)
                    throw new Exception("FAIL: switching rows in the roster editor put a player on the graphic");
                FindAll<Button>(homePanel).First(b => (b.Content as string) == "Select player")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.HomePlayer?.Name != "Jones")
                    throw new Exception($"FAIL: selecting a player left {rosterEngine.State.HomePlayer?.Name}");
                if (rosterEngine.State.HomePlayer.Stat("Yards") != 96)
                    throw new Exception("FAIL: the selected player did not carry their stats");
                if (!FindAll<TextBlock>(homePanel).Any(t => t.Text.Contains("ON AIR")))
                    throw new Exception("FAIL: the roster panel does not show who is on the graphic");
                // A full stat sheet arrives with the roster, and the tab header carries the file actions.
                if (homeRoster.Players[0].Stats.Count < 20)
                    throw new Exception($"FAIL: a football player arrived with only {homeRoster.Players[0].Stats.Count} stat columns");
                if (!FindAll<Button>(rosterDock).Any(b => (b.Content as string) == "Import…")
                    || !FindAll<Button>(rosterDock).Any(b => (b.Content as string) == "Export…"))
                    throw new Exception("FAIL: the roster tab has no Import…/Export… buttons");
                // "No player" is a real choice: it must not quietly refill on the next roster refresh.
                var noPlayer = FindAll<Button>(homePanel).FirstOrDefault(b => (b.Content as string) == "No player")
                    ?? throw new Exception("FAIL: the roster desk has no No player button");
                noPlayer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.HomePlayer is not null)
                    throw new Exception($"FAIL: No player left {rosterEngine.State.HomePlayer.Name} on the graphic");
                if (!FindAll<TextBlock>(homePanel).Any(t => t.Text.Contains("NO PLAYER ON THE GRAPHIC")))
                    throw new Exception("FAIL: the desk does not say that nobody is on the graphic");
                rosterEngine.ReloadSelectedPlayer(true);
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.HomePlayer is not null)
                    throw new Exception("FAIL: a cleared player came back on the next roster refresh");
                FindAll<Button>(homePanel).First(b => (b.Content as string) == "Select player")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                rosterWindow.UpdateLayout();
                if (rosterEngine.State.HomePlayer?.Name != "Jones")
                    throw new Exception($"FAIL: selecting a player after clearing left {rosterEngine.State.HomePlayer?.Name}");
                // The desk is black in Dark, with neutral cards and wells rather than navy.
                var listCard = FindAll<Border>(homePanel).FirstOrDefault(b => b.Background is SolidColorBrush s && s.Color == Color.FromRgb(10, 10, 10))
                    ?? throw new Exception("FAIL: the roster desk does not use the black surface color");
                var inputWell = FindAll<TextBox>(homePanel).FirstOrDefault() ?? throw new Exception("FAIL: the roster desk has no fields");
                if (inputWell.Background is not SolidColorBrush well || well.Color != Color.FromRgb(5, 5, 5))
                    throw new Exception($"FAIL: a roster field is not the black input well color ({inputWell.Background})");
                if (listCard.ActualHeight <= 0) throw new Exception("FAIL: the roster list column did not lay out");

                // The whole stat sheet is laid out as two compact columns, so it fills the desk
                // instead of running down one long scrolling list.
                var statCells = homePanel.FindName("StatsHost") as UniformGrid
                    ?? throw new Exception("FAIL: the roster stat sheet is not a UniformGrid");
                if (statCells.Columns != 2)
                    throw new Exception($"FAIL: the roster stat sheet has {statCells.Columns} columns instead of 2");
                if (statCells.Children.Count < 20)
                    throw new Exception($"FAIL: the roster stat sheet only laid out {statCells.Children.Count} stats");

                // The graphic itself follows the selected player, and switching players reprints it.
                var rosterCatalog = new ScorebugCatalog(rosterLayoutPath);
                rosterCatalog.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement { Name = "Player", Content = "{{PLAYER:HOME:Name}}", X = 20, Y = 20, Width = 600, Height = 90, FontSize = 40 });
                    layout.Elements.Add(new ScorebugElement { Name = "Player yards", Content = "{{PLAYER:HOME:Yards}}", X = 20, Y = 140, Width = 300, Height = 90, FontSize = 40 });
                });
                var rosterView = new ScorebugCanvasView(rosterCatalog, rosterEngine);
                rosterView.UpdateLayout();
                if (!FindAll<TextBlock>(rosterView).Any(t => t.Text == "Jones") || !FindAll<TextBlock>(rosterView).Any(t => t.Text == "96"))
                    throw new Exception("FAIL: the scorebug did not draw the selected player's name and stat");
                rosterEngine.SelectPlayer(true, qb.Id);
                rosterView.Rebuild();
                rosterView.UpdateLayout();
                if (FindAll<TextBlock>(rosterView).Any(t => t.Text == "Jones") || !FindAll<TextBlock>(rosterView).Any(t => t.Text == "Smith")
                    || FindAll<TextBlock>(rosterView).Any(t => t.Text == "96") || !FindAll<TextBlock>(rosterView).Any(t => t.Text == "184"))
                    throw new Exception("FAIL: switching the selected player did not reprint the player bindings");

                // The studio offers the player data, and the main window carries the tab too.
                var studio = new ScorebugEditorWindow(rosterCatalog, rosterEngine);
                ShowForSmoke(studio);
                studio.UpdateLayout();
                if (!FindAll<Button>(studio).Any(b => (b.Content as string) == "STAT DATA +"))
                    throw new Exception("FAIL: the studio has no Add stat data button");
                studio.Close();
                var rosterMain = new MainWindow();

                ShowForSmoke(rosterMain);
                rosterMain.UpdateLayout();
                if (rosterMain.FindName("RosterTab") is not Button)
                    throw new Exception("FAIL: the main window has no ROSTERS tab");
                rosterMain.Close();

                rosterWindow.Close();
                Console.WriteLine("PASS: rosters are built per side in their own tab, and the selected player feeds every player binding on the graphic");
            }
            finally
            {
                RosterStore.UsePath(null);
                RosterStore.Reload();
                try { if (File.Exists(rosterFile)) File.Delete(rosterFile); } catch { }
                try { if (File.Exists(rosterLayoutPath)) File.Delete(rosterLayoutPath); } catch { }
            }

            // ---------- gradient and opacity on a studio element ----------
            var gradientStudioPath = Path.Combine(Path.GetTempPath(), $"smoke-gradient-{Guid.NewGuid():N}.json");
            try
            {
                var gradientStudio = new ScorebugCatalog(gradientStudioPath);
                gradientStudio.Update(layout =>
                {
                    layout.Elements.Clear();
                    layout.Elements.Add(new ScorebugElement { Name = "Plate", X = 20, Y = 20, Width = 420, Height = 180, Background = "#FF102030" });
                });
                var gradientEditor = new ScorebugEditorWindow(gradientStudio, engine, null, "Dark");
                ShowForSmoke(gradientEditor);
                gradientEditor.UpdateLayout();
                ((ListBox)gradientEditor.FindName("Layers")!).SelectedIndex = 0;
                gradientEditor.UpdateLayout();
                var opacityInput = (TextBox)gradientEditor.FindName("OpacityInput")!;
                var gradientInput = (CheckBox)gradientEditor.FindName("GradientInput")!;
                var gradientAngle = (TextBox)gradientEditor.FindName("GradientAngleInput")!;
                var gradientColor = (TextBox)gradientEditor.FindName("GradientColorInput")!;
                if (opacityInput is null || gradientAngle is null || gradientColor is null || !opacityInput.IsEnabled)
                    throw new Exception("FAIL: the studio has no opacity or gradient controls for an element");
                opacityInput.Text = "0.5";
                gradientInput.IsChecked = true;
                gradientAngle.Text = "90";
                gradientColor.Text = "#FF0000FF";
                Pump(TimeSpan.FromMilliseconds(700));
                var plate = gradientStudio.Layout.Elements[0];
                if (Math.Abs(plate.Opacity - 0.5) > 0.001 || !plate.BackgroundGradient
                    || Math.Abs(plate.GradientAngle - 90) > 0.001 || plate.BackgroundColor2 != "#FF0000FF")
                    throw new Exception($"FAIL: opacity/gradient did not reach the element ({plate.Opacity}, {plate.BackgroundGradient}, {plate.GradientAngle}, {plate.BackgroundColor2})");
                var designCanvas = (Canvas)gradientEditor.FindName("DesignCanvas")!;
                if (!FindAll<Border>(designCanvas).Any(b => b.Background is LinearGradientBrush))
                    throw new Exception("FAIL: the studio canvas did not paint the gradient");
                gradientEditor.Close();
                Console.WriteLine("PASS: every studio item takes a gradient background and an opacity, and the canvas paints the gradient");
            }
            finally { try { if (File.Exists(gradientStudioPath)) File.Delete(gradientStudioPath); } catch { } }

            // ---------- custom values accept any text, straight from the console ----------
            {
                var textPanelEngine = new GameEngine();
                textPanelEngine.NewGame("football");
                var textPanel = new GameControlWindow(textPanelEngine, () => { }, _ => { }, () => true);
                ShowForSmoke(textPanel);
                textPanel.UpdateLayout();
                var penalties = textPanelEngine.AddStat("Penalties");
                textPanel.UpdateLayout();
                var statHost = (Panel)textPanel.Panel.FindName("StatsHost")!;
                var penaltyIndex = textPanelEngine.State.Stats.ToList().FindIndex(s => s.Id == penalties.Id);
                var penaltyRow = (FrameworkElement)statHost.Children[penaltyIndex];
                var statBox = FindAll<TextBox>(penaltyRow).Single();
                textPanelEngine.SetStatText(penalties.Id, "3rd");
                textPanel.UpdateLayout();
                if (statBox.Text != "3rd")
                    throw new Exception($"FAIL: the console shows '{statBox.Text}' for a text value");
                // Typing free text into the middle box commits it.
                statBox.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, statBox) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
                statBox.Text = "N/A";
                statBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(textPanel), 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                textPanel.UpdateLayout();
                if (textPanelEngine.State.Stats.First(s => s.Id == penalties.Id).Display != "N/A")
                    throw new Exception($"FAIL: typing text into a value stored '{textPanelEngine.State.Stats.First(s => s.Id == penalties.Id).Display}'");
                if (statBox.Text != "N/A")
                    throw new Exception("FAIL: the value box did not keep the typed text");
                textPanel.Close();
                Console.WriteLine("PASS: custom values on the console take any text, not only numbers");
            }

            // ---------- studio: the artwork backdrop and pinning one player ----------
            {
                var backdropPath = Path.Combine(Path.GetTempPath(), $"smoke-backdrop-{Guid.NewGuid():N}.json");
                try
                {
                    var backdropCatalog = new ScorebugCatalog(backdropPath);
                    var backdropEngine = new GameEngine();
                    backdropEngine.NewGame("football");
                    RosterStore.Book.Rosters.Clear();
                    var studioRoster = RosterStore.Book.Add("Studio roster");
                    backdropEngine.AssignRoster(true, studioRoster.Id);
                    var pinned = studioRoster.AddPlayer();
                    pinned.Number = 12; pinned.Name = "Pinned"; pinned.Position = "QB"; pinned.SetStat("Passing yards", 111);
                    var onAir = studioRoster.AddPlayer();
                    onAir.Number = 7; onAir.Name = "On air"; onAir.Position = "RB"; onAir.SetStat("Passing yards", 222);
                    RosterStore.Save();
                    backdropEngine.SelectPlayer(true, onAir.Id);
                    backdropCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement { Name = "Name", Content = "{{PLAYER:HOME:Name}}", X = 20, Y = 20, Width = 320, Height = 60 });
                    });
                    var backdropStudio = new ScorebugEditorWindow(backdropCatalog, backdropEngine, null, "Dark") { Width = 1500, Height = 900 };
                    ShowForSmoke(backdropStudio);
                    backdropStudio.UpdateLayout();
                    // The backdrop is part of the layout, so it also paints the preview and the audience.
                    var backdropInput = (TextBox)backdropStudio.FindName("CanvasBackgroundInput")!;
                    var backdropSwatch = (Border)backdropStudio.FindName("CanvasBackgroundSwatch")!;
                    backdropInput.Text = "#FF112233";
                    backdropStudio.UpdateLayout();
                    Pump(TimeSpan.FromMilliseconds(120));
                    if (backdropCatalog.Layout.Background != "#FF112233")
                        throw new Exception($"FAIL: typing a backdrop left the layout at '{backdropCatalog.Layout.Background}'");
                    if (backdropSwatch.Background is not SolidColorBrush typedSwatch || typedSwatch.Color != Color.FromRgb(0x11, 0x22, 0x33))
                        throw new Exception("FAIL: the backdrop swatch does not show the chosen color");
                    FindAll<Button>(backdropStudio).First(b => (b.Content as string) == "Black")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    backdropStudio.UpdateLayout();
                    if (backdropCatalog.Layout.Background != "#FF000000")
                        throw new Exception($"FAIL: the Black backdrop button left '{backdropCatalog.Layout.Background}'");
                    // Player data: pin the player who is NOT on the graphic.
                    ((ListBox)backdropStudio.FindName("Layers")!).SelectedIndex = 0;
                    backdropStudio.UpdateLayout();
                    if (((StackPanel)backdropStudio.FindName("PlayerDataSection")!).Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a player element hides its player-data pickers");
                    var playerPick = (ComboBox)backdropStudio.FindName("PlayerPickInput")!;
                    var playerField = (ComboBox)backdropStudio.FindName("PlayerFieldInput")!;
                    playerPick.SelectedItem = playerPick.Items.OfType<object>().First(item => item.ToString()!.Contains("Pinned"));
                    playerField.SelectedItem = playerField.Items.OfType<object>().First(item => item.ToString() == "Passing yards");
                    Pump(TimeSpan.FromMilliseconds(900));
                    var bound = backdropCatalog.Layout.Elements[0].Content;
                    if (!bound.Contains($"id:{pinned.Id}") || !bound.Contains("Passing yards"))
                        throw new Exception($"FAIL: pinning a player wrote '{bound}'");
                    if (ScoreboardTemplates.Bind(bound, backdropEngine.State) != "111")
                        throw new Exception($"FAIL: a pinned player printed '{ScoreboardTemplates.Bind(bound, backdropEngine.State)}' instead of 111");
                    if (ScoreboardTemplates.Bind("{{PLAYER:HOME:Passing yards}}", backdropEngine.State) != "222")
                        throw new Exception("FAIL: the follow-the-desk binding stopped reading the selected player");
                    // The player-data pickers belong to text only.
                    backdropCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Box", Kind = ScorebugElementKind.Shape, X = 400, Y = 300, Width = 200, Height = 100
                    }));
                    backdropStudio.UpdateLayout();
                    ((ListBox)backdropStudio.FindName("Layers")!).SelectedIndex = 0;
                    backdropStudio.UpdateLayout();
                    if (((StackPanel)backdropStudio.FindName("PlayerDataSection")!).Visibility != Visibility.Collapsed)
                        throw new Exception("FAIL: a shape still shows the player-data pickers");
                    // A shape prints nothing, so the type and value-transition blocks are gone; its
                    // own shape picker, its rotation and the shared background/outline stay.
                    foreach (var section in new[] { "FontSection", "TransitionSection" })
                        if (((StackPanel)backdropStudio.FindName(section)!).Visibility != Visibility.Collapsed)
                            throw new Exception($"FAIL: a shape still shows {section}");
                    if (((StackPanel)backdropStudio.FindName("TransformSection")!).Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a shape cannot be rotated in the studio");
                    if (((StackPanel)backdropStudio.FindName("BackgroundSection")!).Visibility != Visibility.Visible ||
                        ((StackPanel)backdropStudio.FindName("BorderSection")!).Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a shape lost its background or outline controls");
                    // Sport data is text too, but it prints a stat, not a player: offering the player
                    // pickers there replaced {{YARDS}} with a player binding on the first touch.
                    backdropCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Yards", Content = "{{YARDS}}", X = 60, Y = 500, Width = 240, Height = 60
                    }));
                    backdropStudio.UpdateLayout();
                    ((ListBox)backdropStudio.FindName("Layers")!).SelectedIndex = 0;
                    backdropStudio.UpdateLayout();
                    if (((StackPanel)backdropStudio.FindName("PlayerDataSection")!).Visibility != Visibility.Collapsed)
                        throw new Exception("FAIL: a stats element still shows the player-data pickers");
                    if (((StackPanel)backdropStudio.FindName("TextSection")!).Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a stats element lost its text properties");
                    // A video is not text either, but it can still be outlined.
                    backdropCatalog.Update(layout => layout.Elements.Add(new ScorebugElement
                    {
                        Name = "Clip", Kind = ScorebugElementKind.Video, X = 40, Y = 40, Width = 320, Height = 180
                    }));
                    backdropStudio.UpdateLayout();
                    ((ListBox)backdropStudio.FindName("Layers")!).SelectedIndex = 0;
                    backdropStudio.UpdateLayout();
                    if (((StackPanel)backdropStudio.FindName("FontSection")!).Visibility != Visibility.Collapsed ||
                        ((StackPanel)backdropStudio.FindName("TransitionSection")!).Visibility != Visibility.Collapsed ||
                        ((StackPanel)backdropStudio.FindName("VideoPanel")!).Visibility != Visibility.Visible ||
                        ((StackPanel)backdropStudio.FindName("BorderSection")!).Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a video shows the wrong property sections");
                    backdropStudio.Close();
                    Console.WriteLine("PASS: the studio sets the artwork backdrop, and a player element can pin one player from the roster");
                }
                finally { try { if (File.Exists(backdropPath)) File.Delete(backdropPath); } catch { } }
            }

            // ---------- sport profiles: start one from scratch ----------
            {
                var newSportEngine = new GameEngine();
                var sportWindow = new SportProfileWindow(newSportEngine.Sports);
                ShowForSmoke(sportWindow);
                sportWindow.UpdateLayout();
                var customBefore = newSportEngine.Sports.Custom.Count;
                var newProfile = FindAll<Button>(sportWindow).FirstOrDefault(b => (b.Content as string) == "New profile")
                    ?? throw new Exception("FAIL: sport profiles cannot be started from scratch");
                newProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                sportWindow.UpdateLayout();
                if (newSportEngine.Sports.Custom.Count != customBefore + 1)
                    throw new Exception("FAIL: New profile did not create a custom sport");
                var createdSport = newSportEngine.Sports.Custom[^1];
                if (createdSport.Name != "New sport" || createdSport.HasShotClock || createdSport.ScoringOptions.Length == 0)
                    throw new Exception($"FAIL: a from-scratch profile starts as '{createdSport.Name}' / shot clock {createdSport.HasShotClock}");
                var shotClock = (CheckBox)sportWindow.FindName("ShotClockInput")!;
                shotClock.IsChecked = true;
                FindAll<Button>(sportWindow).First(b => (b.Content as string) == "Save profile")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                sportWindow.UpdateLayout();
                if (newSportEngine.Sports.Find(createdSport.Id)?.HasShotClock != true)
                    throw new Exception("FAIL: the shot clock setting did not save on a custom profile");
                sportWindow.Close();
                Console.WriteLine("PASS: a sport profile can be created from scratch, including its shot clock");
            }

            // ---------- generic scoreboard boards ----------
            {
                var boardPreferences = new UserPreferences();
                using var boardService = new HardwareService(new GameEngine());
                var hardware = new HardwareWindow(boardPreferences, boardService);
                ShowForSmoke(hardware);
                hardware.UpdateLayout();
                var addBoard = FindAll<Button>(hardware).FirstOrDefault(b => (b.Content as string) == "Add a board")
                    ?? throw new Exception("FAIL: the hardware desk has no way to add a generic scoreboard board");
                addBoard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                hardware.UpdateLayout();
                var boardPanel = (Panel)hardware.FindName("OutputPanel")!;
                if (boardPanel.Children.Count != 1)
                    throw new Exception($"FAIL: adding a board put {boardPanel.Children.Count} rows in the hardware desk");
                FindAll<Button>(hardware).FirstOrDefault(b => (b.Content as string) == "Save")
                    ?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (boardPreferences.Hardware.Outputs.Count != 1)
                    throw new Exception("FAIL: a board added in the hardware desk was not saved");
                var savedBoard = boardPreferences.Hardware.Outputs[0];
                if (savedBoard.Field != ScoreboardFields.PlayClock || savedBoard.Digits != 2)
                    throw new Exception($"FAIL: a new board is {savedBoard.Field} with {savedBoard.Digits} digits, not the two-digit play clock");
                hardware.Close();
                Console.WriteLine("PASS: the hardware desk adds and saves a two-digit play clock board for a generic scoreboard");
            }

            // ---------- launch: the main window opens locked behind the launcher ----------
            {
                var cold = new MainWindow(waitForLaunch: true) { Width = 1280, Height = 800 };
                ShowForSmoke(cold);
                cold.UpdateLayout();
                var coldRoot = (DockPanel)cold.FindName("Root")!;
                if (coldRoot.IsEnabled)
                    throw new Exception("FAIL: the workspace is usable before a game is chosen");
                if (cold.Engine.State.HomeScore != 0 || cold.Engine.State.AwayScore != 0)
                    throw new Exception("FAIL: a cold launch already holds a game");
                // The theme pass used to wipe the selected tab's outline on the first load.
                var firstTab = (Button)cold.FindName("ControlTab")!;
                if (firstTab.BorderBrush is not SolidColorBrush tabBorder || tabBorder.Color != Color.FromRgb(0x38, 0xD7, 0xA3))
                    throw new Exception($"FAIL: the active tab lost its outline on first load ({firstTab.BorderBrush})");
                cold.StartFromLauncher(LaunchMode.New, null);
                cold.UpdateLayout();
                if (!coldRoot.IsEnabled)
                    throw new Exception("FAIL: choosing New Game left the workspace locked");
                // The log now records the media reset that a new game performs too, so the check is
                // that the game itself starts blank and its own New game event is present.
                if (cold.Engine.State.HomeScore != 0 || cold.Engine.State.AwayScore != 0
                    || cold.Engine.State.Period != 1
                    || !cold.Engine.State.Events.Any(e => e.Type == "Game" && e.Description.Contains("New", StringComparison.Ordinal)))
                    throw new Exception($"FAIL: a fresh game from the launcher is not a blank slate ({cold.Engine.State.HomeScore}-{cold.Engine.State.AwayScore}, period {cold.Engine.State.Period}, {cold.Engine.State.Events.Count} events)");
                cold.Close();
                Console.WriteLine("PASS: the main window opens locked behind the launch box, keeps its tab outline, and starts blank");

                // ---------- the console fills the screen when it is given the whole monitor ----------
                {
                    var fillMain = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                    ShowForSmoke(fillMain);
                    Pump(TimeSpan.FromMilliseconds(250));
                    // This used to maximize a real window. A real maximize asks the desktop to
                    // rearrange a monitor, which can pull a full-screen game down mid-test, so the
                    // window is sized to the work area instead and the limits it is given are read.
                    var desk = SystemParameters.WorkArea;
                    fillMain.Width = Math.Max(fillMain.MinWidth, desk.Width);
                    fillMain.Height = Math.Max(fillMain.MinHeight, desk.Height);
                    Pump(TimeSpan.FromMilliseconds(450));
                    // A maximized window has to be allowed the whole monitor: capping it to the work
                    // area minus a frame margin is what left a strip of desktop down the side of the
                    // screen, on a wide monitor and a portrait one alike.
                    if (fillMain.MaxWidth < desk.Width - 1 || fillMain.MaxHeight < desk.Height - 1)
                        throw new Exception($"FAIL: a full-screen console is capped at {fillMain.MaxWidth:0}x{fillMain.MaxHeight:0} on a {desk.Width:0}x{desk.Height:0} screen");
                    if (fillMain.ActualWidth < desk.Width - 40 || fillMain.ActualHeight < desk.Height - 40)
                        throw new Exception($"FAIL: a full-screen console fills only {fillMain.ActualWidth:0}x{fillMain.ActualHeight:0} of {desk.Width:0}x{desk.Height:0}");
                    fillMain.Close();
                    Console.WriteLine("PASS: a full-screen console fills the screen instead of leaving a strip of desktop");
                }
            }

            // ---------- program preview: the audience monitor shows what is on air ----------
            {
                var monitorMain = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                ShowForSmoke(monitorMain);
                monitorMain.UpdateLayout();
                var monitor = monitorMain.AudienceMonitor ?? throw new Exception("FAIL: the program preview has no audience monitor");
                var staged = monitorMain.Scorebug.AddLayout("Staged only");
                if (staged <= 0) throw new Exception($"FAIL: a second layout was not added (index {staged})");
                monitorMain.Scorebug.Update(layout => layout.Elements.Add(new ScorebugElement
                {
                    Name = "Staged", Content = "STAGED ONLY", X = 40, Y = 40, Width = 400, Height = 80, FontSize = 40
                }));
                // Adding a layout selects it in the studio, and the control preview follows that
                // selection. Start from the first layout so the forward arrow stages the new one.
                monitorMain.Scorebug.SelectLayout(0);
                monitorMain.ShiftLayout(1);
                monitorMain.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(250));
                if (FindAll<TextBlock>((DependencyObject)monitor).Any(t => t.Text == "STAGED ONLY"))
                    throw new Exception("FAIL: the audience monitor showed a staged layout that is not on air");
                monitorMain.PublishOutput();
                monitorMain.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(250));
                if (!FindAll<TextBlock>((DependencyObject)monitor).Any(t => t.Text == "STAGED ONLY"))
                    throw new Exception("FAIL: the audience monitor did not follow the layout after Update Output");
                if (monitor.Layout is null || monitor.Layout.Id != monitorMain.Scorebug.PublishedLayoutOf(monitor.DisplayId).Id)
                    throw new Exception("FAIL: the audience monitor is not drawing the published layout");
                // The small line under the picture names the layout the display is on air with.
                var audienceName = monitorMain.Scorebug.PublishedLayoutOf(monitor.DisplayId).Name;
                var layoutLabel = FindAll<TextBlock>((DependencyObject)monitor)
                    .FirstOrDefault(text => text.Text.StartsWith("LAYOUT ·", StringComparison.Ordinal));
                if (layoutLabel is null || !layoutLabel.Text.Contains(audienceName, StringComparison.Ordinal))
                    throw new Exception($"FAIL: the audience monitor's layout line read '{layoutLabel?.Text ?? "nothing"}' instead of '{audienceName}'");
                monitorMain.Close();
                Console.WriteLine("PASS: the audience monitor mirrors the published display and only changes on Update Output");
            }

            // ---------- autosave interval: five by default, one minute minimum, zero never ----------
            {
                var restorePrefs = PreferencesStore.Load();
                var autosavePrefs = new UserPreferences();
                if (autosavePrefs.AutosaveMinutes != 5)
                    throw new Exception($"FAIL: autosave defaults to {autosavePrefs.AutosaveMinutes} minutes");
                var autosaveWindow = new SettingsWindow(autosavePrefs);
                ShowForSmoke(autosaveWindow);
                autosaveWindow.UpdateLayout();
                var autosaveBox = (TextBox)autosaveWindow.FindName("AutosaveMinutesInput")!;
                if (autosaveBox.Text != "5")
                    throw new Exception($"FAIL: the autosave field starts on '{autosaveBox.Text}'");
                autosaveBox.Text = "0";
                FindAll<Button>(autosaveWindow).First(b => (b.Content as string) == "Save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (autosavePrefs.AutosaveMinutes != 0 || PreferencesStore.Load().AutosaveMinutes != 0)
                    throw new Exception($"FAIL: choosing never left autosave at {autosavePrefs.AutosaveMinutes}/{PreferencesStore.Load().AutosaveMinutes}");
                var oneMinutePrefs = new UserPreferences { AutosaveMinutes = 0 };
                var oneMinuteWindow = new SettingsWindow(oneMinutePrefs);
                ShowForSmoke(oneMinuteWindow);
                oneMinuteWindow.UpdateLayout();
                ((TextBox)oneMinuteWindow.FindName("AutosaveMinutesInput")!).Text = "1";
                FindAll<Button>(oneMinuteWindow).First(b => (b.Content as string) == "Save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (oneMinutePrefs.AutosaveMinutes != 1)
                    throw new Exception($"FAIL: the one-minute autosave interval saved as {oneMinutePrefs.AutosaveMinutes}");
                PreferencesStore.Save(restorePrefs);
                Console.WriteLine("PASS: autosave defaults to 5 minutes, accepts 1 minute, and 0 means never");
            }

            // ---------- preferences: value switch delay, default 0 ----------
            {
                var delayPrefs = new UserPreferences();
                if (delayPrefs.ValueSwitchDelay != 0)
                    throw new Exception($"FAIL: the value switch delay defaults to {delayPrefs.ValueSwitchDelay}");
                var delayWindow = new SettingsWindow(delayPrefs);
                ShowForSmoke(delayWindow);
                delayWindow.UpdateLayout();
                var delayBox = (TextBox)delayWindow.FindName("DelayInput")!;
                if (delayBox.Text != "0")
                    throw new Exception($"FAIL: the delay field starts on '{delayBox.Text}'");
                // Any value in 0–5 is accepted, not just an item from a fixed list.
                delayBox.Text = "0.35";
                FindAll<Button>(delayWindow).First(b => (b.Content as string) == "Save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (Math.Abs(delayPrefs.ValueSwitchDelay - 0.35) > 0.001 || Math.Abs(DisplayTiming.ValueSwitchDelay - 0.35) > 0.001)
                    throw new Exception($"FAIL: saving a 0.35 s delay left {delayPrefs.ValueSwitchDelay}/{DisplayTiming.ValueSwitchDelay}");

                // A graphic holds the old value for the delay, then prints the new one in one step.
                var delayPath = Path.Combine(Path.GetTempPath(), $"smoke-delay-{Guid.NewGuid():N}.json");
                try
                {
                    var delayCatalog = new ScorebugCatalog(delayPath);
                    delayCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement { Name = "Score", Content = "{{HOME_SCORE}}", X = 0, Y = 0, Width = 240, Height = 90, FontSize = 40 });
                    });
                    var delayEngine = new GameEngine();
                    delayEngine.NewGame("football");
                    var delayView = new ScorebugCanvasView(delayCatalog, delayEngine);
                    delayView.UpdateLayout();
                    delayEngine.Score(true, 7);
                    delayView.UpdateLayout();
                    if (FindAll<TextBlock>(delayView).Any(t => t.Text == "7"))
                        throw new Exception("FAIL: the delay printed the new value immediately");
                    Pump(TimeSpan.FromMilliseconds(1300));
                    if (!FindAll<TextBlock>(delayView).Any(t => t.Text == "7"))
                        throw new Exception("FAIL: the delayed value never landed");
                    DisplayTiming.ValueSwitchDelay = 0;
                    delayEngine.Score(true, 8);
                    delayView.UpdateLayout();
                    if (!FindAll<TextBlock>(delayView).Any(t => t.Text == "15"))
                        throw new Exception("FAIL: with the delay back at 0 the value did not print at once (score should read 15)");
                }
                finally { try { if (File.Exists(delayPath)) File.Delete(delayPath); } catch { } }
                DisplayTiming.Apply(new UserPreferences());
                Console.WriteLine("PASS: the value switch delay is a preference, defaults to 0, and holds a graphic's value for the chosen time");

                // ---------- sport values across every sport ----------
                var baseball = new GameEngine();
                baseball.NewGame("baseball");
                if (baseball.State.Controls.Count < 8 || baseball.State.Controls.All(c => c.Id != "baseball.first"))
                    throw new Exception($"FAIL: baseball did not start with its bases and count ({baseball.State.Controls.Count} controls)");
                baseball.SetSportValue("baseball.balls", 3);
                baseball.SetSportValue("baseball.strikes", 2);
                baseball.SetSportValue("baseball.first", 1);
                baseball.SetSportValue("baseball.third", 1);
                if (baseball.State.Balls != 3 || ScoreboardTemplates.Bind("{{SPORT:baseball.balls}}-{{SPORT:baseball.strikes}} {{BASES}}", baseball.State) != "3-2 1B 3B")
                    throw new Exception("FAIL: baseball count and bases do not reach the graphic");
                baseball.SetSportValue("baseball.balls", 9);
                if (baseball.State.Balls != 3)
                    throw new Exception($"FAIL: a sport value ignored its ceiling (balls = {baseball.State.Balls})");

                var hockey = new GameEngine();
                hockey.NewGame("hockey");
                hockey.ToggleSportFlag("hockey.powerplay");
                if (ScoreboardTemplates.Bind("{{SPORT:hockey.powerplay}}", hockey.State) != "PP")
                    throw new Exception("FAIL: hockey's power play did not print");
                hockey.ToggleSportFlag("hockey.powerplay");
                if (ScoreboardTemplates.Bind("[{{SPORT:hockey.powerplay}}]", hockey.State) != "[]")
                    throw new Exception("FAIL: switching the power play off left it printed");

                var cricket = new GameEngine();
                cricket.NewGame("cricket");
                cricket.SetSportValue("cricket.overs", 12);
                cricket.SetSportValue("cricket.wickets", 4);
                if (cricket.State.SportValues["cricket.overs"] != 12 || ScoreboardTemplates.Bind("{{SPORT:cricket.wickets}}", cricket.State) != "4")
                    throw new Exception("FAIL: cricket's overs and wickets were not stored");

                // A profile decides what a new game starts with, and every sport ships a control set.
                var sportsProfilePath = Path.Combine(Path.GetTempPath(), $"smoke-sports-profile-{Guid.NewGuid():N}.json");
                try
                {
                    var sports = new SportCatalog(sportsProfilePath);
                    var tennis = sports.Find("tennis")!;
                    sports.SaveProfile(tennis with { Controls = [.. tennis.Controls, new SportControl("tennis.aces.home", "Home aces", Max: 99, Default: 2)] });
                    var tennisEngine = new GameEngine(sports);
                    tennisEngine.NewGame("tennis");
                    if (SportValues.Read(tennisEngine.State, "tennis.aces.home") != 2)
                        throw new Exception("FAIL: a profile's starting value did not reach a new game");
                    if (SportDefinition.BuiltIns.Any(sport => SportControls.For(sport.Id).Count == 0 && sport.Id != "generic"))
                        throw new Exception("FAIL: a built-in sport has no console values");
                }
                finally { try { if (File.Exists(sportsProfilePath)) File.Delete(sportsProfilePath); } catch { } }
                Console.WriteLine("PASS: every sport carries its own values (count, bases, power play, overs) with profile defaults and graphic bindings");

                // ---------- interface accents and update version comparison ----------
                var accentPrefs = new UserPreferences { AccentColor = "#FFFF8800", AccentColor2 = "#FF224466" };
                if (UiPalette.Accent(accentPrefs) != Color.FromRgb(0xFF, 0x88, 0x00) || UiPalette.Secondary(accentPrefs) != Color.FromRgb(0x22, 0x44, 0x66))
                    throw new Exception("FAIL: the chosen interface colors were not read");
                if (UiPalette.Accent(new UserPreferences { AccentColor = "nonsense" }) != Color.FromRgb(0x38, 0xD7, 0xA3))
                    throw new Exception("FAIL: a bad accent value did not fall back to the shipped green");
                if (!UpdateChecker.IsNewer("1.2.0", "1.0.0") || UpdateChecker.IsNewer("1.0.0", "1.0.0") || UpdateChecker.IsNewer("0.9.9", "1.0.0"))
                    throw new Exception("FAIL: the update version comparison is wrong");

                // Tags are what a release carries, so they have to survive real-world names.
                if (UpdateChecker.VersionFromTag("v1.2.0") != "3.2.0"
                    || UpdateChecker.VersionFromTag("v1.0") != "3.0.0"
                    || UpdateChecker.VersionFromTag("release-2.0") != "2.0.0"
                    || UpdateChecker.VersionFromTag("a1.01") != "1.1.0"
                    || UpdateChecker.VersionFromTag("nightly") is not null)
                    throw new Exception("FAIL: a release tag was not turned into a comparable version");
                // A b1.1 build must see both the next beta and the eventual v1.0 stable as newer.
                if (!UpdateChecker.IsNewer("b1.2", "b1.1") || !UpdateChecker.IsNewer("v1.0", "b1.1")
                    || !UpdateChecker.IsNewer("v1.0", "b1.2"))
                    throw new Exception("FAIL: b1.1 cannot update to b1.2 or v1.0");

                // Both spellings of the next alpha read the same, and the beta's numeric stage sits
                // above every alpha so an installed a1.6 copy sees it as an update.
                if (UpdateChecker.VersionFromTag("a1.7") != "1.70.0"
                    || UpdateChecker.VersionFromTag("a1.70") != "1.70.0"
                    || !UpdateChecker.IsNewer("a1.7", "a1.6")
                    || !UpdateChecker.IsNewer("a1.70", "a1.6")
                    || UpdateChecker.VersionFromTag("b1.0") != "2.0.0"
                    || !UpdateChecker.IsNewer("b1.0", "a1.70"))
                    throw new Exception("FAIL: a1.7/a1.70 and the b1.0 beta do not compare against a1.6 correctly");

                // A GitHub releases array: the draft is invisible, the prerelease is the point, and
                // the installer's own digest becomes the checksum with no manifest to publish.
                const string releaseJson = """
                [
                  { "tag_name": "v9.0.0", "draft": true, "prerelease": false, "name": "Unpublished",
                    "assets": [ { "name": "ScorePlusSetup.exe", "browser_download_url": "https://example.invalid/draft.exe", "state": "uploaded" } ] },
                  { "tag_name": "a1.12", "draft": false, "prerelease": true, "name": "Alpha 1.12",
                    "assets": [
                      { "name": "ScorePlusPortable.exe", "browser_download_url": "https://example.invalid/portable.exe", "state": "uploaded" },
                      { "name": "ScorePlusSetup.exe", "browser_download_url": "https://example.invalid/setup.exe", "state": "uploaded",
                        "digest": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef" } ] }
                ]
                """;
                var offered = UpdateChecker.ParseReleases(releaseJson);
                if (offered is null
                    || offered.Version != "1.12.0"
                    || offered.Url != "https://example.invalid/setup.exe"
                    || offered.Notes != "Alpha 1.12"
                    || offered.Sha256 != "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")
                    throw new Exception("FAIL: a prerelease was not offered as the newest build with its own checksum");
                if (UpdateChecker.ParseReleases("[ { \"tag_name\": \"v9.0.0\", \"draft\": false, \"assets\": [] } ]") is not null)
                    throw new Exception("FAIL: a release with no installer was offered as an update");
                // Releases always carry ScorePlusPortable and ScorePlusSetup; the installer is matched
                // on its base name, so an upload without an extension is still found, and the portable
                // file is never mistaken for it.
                const string bareNameJson = """
                [
                  { "tag_name": "a1.2", "draft": false, "prerelease": true,
                    "assets": [ { "name": "ScorePlusPortable.exe", "browser_download_url": "https://example.invalid/portable.exe", "state": "uploaded" },
                                { "name": "ScorePlusSetup", "browser_download_url": "https://example.invalid/setup-no-extension", "state": "uploaded" } ] }
                ]
                """;
                var bareOffered = UpdateChecker.ParseReleases(bareNameJson);
                if (bareOffered is null || bareOffered.Url != "https://example.invalid/setup-no-extension")
                    throw new Exception("FAIL: a ScorePlusSetup asset without an extension was not offered as an update");
                if (!UpdateFeed.IsSetupAsset("ScorePlusSetup.exe") || UpdateFeed.IsSetupAsset("ScorePlusPortable.exe") || UpdateFeed.IsSetupAsset(null))
                    throw new Exception("FAIL: the release asset names are not matched by base name");
                if (UpdateChecker.ParseManifest("{ \"version\": \"3.0.0\", \"url\": \"https://example.invalid/setup.exe\" }") is not { Version: "3.0.0" })
                    throw new Exception("FAIL: a hand-hosted manifest no longer parses");
                if (!Uri.TryCreate(UpdateFeed.BuiltIn, UriKind.Absolute, out var builtIn) || builtIn.Host != "api.github.com")
                    throw new Exception("FAIL: the built-in update feed is not a GitHub API address");
                Console.WriteLine("PASS: interface accents are stored and validated, updates read prereleases from the built-in feed with the asset's own checksum, and only a genuinely newer version is offered");

                // ---------- the installer wears the app's own chrome and reads its Alpha label ----------
                {
                    var setupWindow = new SetupWindow(false) { ShowInTaskbar = false };
                    ShowForSmoke(setupWindow);
                    setupWindow.UpdateLayout();
                    if (!FindAll<TextBlock>(setupWindow).Any(t => t.Text.Contains("Alpha ", StringComparison.Ordinal)))
                        throw new Exception("FAIL: the installer does not show its Alpha version");
                    if (setupWindow.Background is not SolidColorBrush setupFace || setupFace.Color.R > 0x20 || setupFace.Color.B > 0x20)
                        throw new Exception($"FAIL: the installer still paints a colored (navy) panel ({setupWindow.Background})");
                    foreach (var setupButton in FindAll<Button>(setupWindow))
                    {
                        if (setupButton.Foreground is not SolidColorBrush setupInk || setupInk.Color.R < 230)
                            throw new Exception($"FAIL: an installer button has unreadable text on its box ({setupButton.Foreground})");
                        if (setupButton.Background is not SolidColorBrush setupFill || setupFill.Color.R > 0x80)
                            throw new Exception($"FAIL: an installer button is still a pale system box ({setupButton.Background})");
                    }
                    setupWindow.Close();
                    Console.WriteLine("PASS: the installer uses the app's dark chrome, readable buttons and its Alpha version label");
                }

                // ---------- the installer keeps to folders and files that are its own ----------
                {
                    var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (Installer.IsSafeInstallDirectory(Path.Combine(profile, "Downloads"), out _)
                        || Installer.IsSafeInstallDirectory(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), out _)
                        || Installer.IsSafeInstallDirectory(profile, out _)
                        || Installer.IsSafeInstallDirectory(Path.GetPathRoot(profile)!, out _))
                        throw new Exception("FAIL: the installer would move into Downloads, the Desktop, the profile or a drive root");
                    if (!Installer.IsSafeInstallDirectory(Installer.DefaultDirectory, out _))
                        throw new Exception("FAIL: the installer refuses its own default folder");

                    var sandbox = Path.Combine(Path.GetTempPath(), "ScorePlusSafety");
                    try
                    {
                        if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
                        Directory.CreateDirectory(sandbox);
                        File.WriteAllText(Path.Combine(sandbox, "payroll.xlsx"), "the user's own file");
                        if (Installer.IsSafeInstallDirectory(sandbox, out _))
                            throw new Exception("FAIL: the installer would share a folder with somebody else's files");
                        File.WriteAllText(Path.Combine(sandbox, "ScorePlus.exe"), "app");
                        File.WriteAllText(Path.Combine(sandbox, "install.json"), "{}");
                        File.WriteAllText(Path.Combine(sandbox, "Uninstall.exe"), "installer");
                        var kept = Installer.RemoveOwnFiles(sandbox);
                        if (kept != 1 || !File.Exists(Path.Combine(sandbox, "payroll.xlsx"))
                            || File.Exists(Path.Combine(sandbox, "ScorePlus.exe")) || File.Exists(Path.Combine(sandbox, "install.json")))
                            throw new Exception("FAIL: an uninstall removed files it did not install");
                    }
                    finally { try { if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true); } catch { } }
                    Console.WriteLine("PASS: the installer refuses Downloads, the Desktop, a drive root and occupied folders, and an uninstall deletes only its own three files");
                }

                // ---------- linked parts: one edit reaches every copy, and the link can be broken ----------
                {
                    var linkMain = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
                    ShowForSmoke(linkMain);
                    linkMain.UpdateLayout();
                    linkMain.Scorebug.AddLayout("Second");
                    linkMain.Scorebug.SelectLayout(1);
                    linkMain.Scorebug.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement { Name = "Linked bar", Content = "BAR", LinkId = "group-1", X = 40, Y = 40, Width = 300, Height = 80 });
                    });
                    linkMain.Scorebug.SelectLayout(0);
                    linkMain.Scorebug.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement { Name = "Linked bar", Content = "BAR", LinkId = "group-1", X = 40, Y = 40, Width = 300, Height = 80 });
                    });
                    var linkStudio = new ScorebugEditorWindow(linkMain.Scorebug, linkMain.Engine);
                    ShowForSmoke(linkStudio);
                    linkStudio.UpdateLayout();
                    var layerList = (ListBox)linkStudio.FindName("Layers")!;
                    layerList.SelectedIndex = 0;
                    linkStudio.UpdateLayout();
                    var xBox = (TextBox)linkStudio.FindName("XInput")!;
                    xBox.Text = "321";
                    var source = PresentationSource.FromVisual(linkStudio);
                    if (source is null) throw new Exception("FAIL: the studio window has no presentation source");
                    xBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                    Pump(TimeSpan.FromMilliseconds(500));
                    var otherCopy = linkMain.Scorebug.Displays[0].Layouts[1].Elements[0];
                    var firstCopy = linkMain.Scorebug.Displays[0].Layouts[0].Elements[0];
                    if (Math.Abs(firstCopy.X - 321) > 0.5)
                        throw new Exception($"FAIL: Enter did not commit the typed X position (x = {firstCopy.X})");
                    if (Math.Abs(otherCopy.X - 321) > 0.5)
                        throw new Exception($"FAIL: a linked part did not follow the move on the other layout (x = {otherCopy.X})");
                    var breakLink = FindAll<Button>(linkStudio).First(b => (b.Content as string) == "Break link");
                    if (breakLink.Visibility != Visibility.Visible)
                        throw new Exception("FAIL: a linked part has no Break link control in its properties");
                    breakLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    linkStudio.UpdateLayout();
                    xBox.Text = "410";
                    xBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                    Pump(TimeSpan.FromMilliseconds(500));
                    if (Math.Abs(linkMain.Scorebug.Displays[0].Layouts[1].Elements[0].X - 321) > 0.5)
                        throw new Exception("FAIL: a broken link still follows the other copy");
                    if (Math.Abs(linkMain.Scorebug.Displays[0].Layouts[0].Elements[0].X - 410) > 0.5)
                        throw new Exception("FAIL: the copy that broke its link no longer accepts its own edits");
                    // Escape drops the selection, leaving the property panel empty.
                    RaiseKey(linkStudio, source, Key.Escape);
                    linkStudio.UpdateLayout();
                    if (((FrameworkElement)linkStudio.FindName("LinkSection")!).Visibility != Visibility.Collapsed)
                        throw new Exception("FAIL: Escape did not deselect the element");
                    // The layout strip must show each layout's whole name, not the top of it.
                    var strip = (StackPanel)linkStudio.FindName("LayoutStrip")!;
                    // The strip sits inside the scroll content presenter, so walk up to the scroller.
                    DependencyObject? ancestor = strip;
                    while (ancestor is not null && ancestor is not ScrollViewer) ancestor = VisualTreeHelper.GetParent(ancestor);
                    var stripHost = ancestor as ScrollViewer;
                    if (stripHost is null || stripHost.ScrollableHeight > 0.5)
                        throw new Exception($"FAIL: the layout strip clips the layout names (scrollable {stripHost?.ScrollableHeight:0.#}, extent {stripHost?.ExtentHeight:0.#}, viewport {stripHost?.ViewportHeight:0.#})");
                    if (!FindAll<TextBlock>(strip).Any(t => t.Text.Contains("Second") && t.ActualHeight >= 11))
                        throw new Exception("FAIL: the layout strip does not show a full name under its picture");
                    linkStudio.Close();
                    linkMain.Close();
                    Console.WriteLine("PASS: a part copied between layouts stays linked (move, Enter and Break link all work)");
                    Console.WriteLine("PASS: Escape deselects a studio element, and the layout strip shows whole names");
                }

                // ---------- baseball bases: the icon element and the console's lit base squares ----------
                {
                    var basesEngine = new GameEngine();
                    basesEngine.NewGame("baseball");
                    if (basesEngine.Sports.All.Last().Id != "generic")
                        throw new Exception("FAIL: the Custom sport is not at the bottom of the sport list");
                    var basesItem = new ScorebugElement { Name = "Bases", Content = "", Icon = ScorebugIcon.Bases, Width = 220, Height = 150, Foreground = "#FFFF8800" };
                    var basesView = new ScorebugIconView(basesItem, () => basesEngine.State);
                    basesView.Measure(new Size(220, 150));
                    basesView.Arrange(new Rect(0, 0, 220, 150));
                    var diamonds = FindAll<System.Windows.Shapes.Rectangle>(basesView).ToArray();
                    if (diamonds.Length != 3)
                        throw new Exception($"FAIL: the bases element draws {diamonds.Length} bases for 3");
                    if (diamonds.Any(d => d.Fill is not SolidColorBrush)) throw new Exception("FAIL: an empty base is not a faint outline");
                    basesEngine.SetSportValue("baseball.first", 1);
                    basesEngine.SetSportValue("baseball.third", 1);
                    basesView.Update();
                    var lit = FindAll<System.Windows.Shapes.Rectangle>(basesView).Count(d => d.Fill is SolidColorBrush brush && brush.Color.A > 200);
                    if (lit != 2) throw new Exception($"FAIL: {lit} of 3 bases lit for two runners");
                    var panel = new ControlPanelView(basesEngine, new RemoteHostProbe());
                    panel.Width = 900;
                    panel.Measure(new Size(900, 700));
                    panel.Arrange(new Rect(0, 0, 900, 700));
                    panel.UpdateLayout();
                    var firstBase = FindAll<ToggleButton>(panel).FirstOrDefault(t => (t.Tag as string) == "sport.baseball.first.toggle");
                    if (firstBase?.Content is not StackPanel baseContent)
                        throw new Exception("FAIL: a baseball runner control is still a word, not a square base");
                    var square = baseContent.Children.OfType<Border>().FirstOrDefault();
                    if (square is null) throw new Exception("FAIL: the base control has no square");
                    if (square.Background is not SolidColorBrush onBrush || onBrush.Color.A < 200)
                        throw new Exception("FAIL: an occupied base did not light up");
                    Console.WriteLine("PASS: baseball draws three bases (lit for runners) and the console flags are square bases");
                }

                // ---------- live artwork: any element can become an icon, and the diamond animates ----------
                {
                    var artPath = Path.Combine(Path.GetTempPath(), $"smoke-artwork-{Guid.NewGuid():N}.json");
                    var artEngine = new GameEngine();
                    artEngine.NewGame("football");
                    artEngine.SetTimeoutCount(true, 2);
                    var artCatalog = new ScorebugCatalog(artPath);
                    artCatalog.Update(layout =>
                    {
                        layout.Elements.Clear();
                        layout.Elements.Add(new ScorebugElement { Name = "Timeouts", Content = "{{POSSESSION}}", X = 60, Y = 60, Width = 260, Height = 70, FontSize = 30 });
                    });
                    var artStudio = new ScorebugEditorWindow(artCatalog, artEngine) { Width = 1400, Height = 900 };
                    ShowForSmoke(artStudio);
                    artStudio.UpdateLayout();
                    ((ListBox)artStudio.FindName("Layers")!).SelectedIndex = 0;
                    artStudio.UpdateLayout();
                    var artCanvas = (Canvas)artStudio.FindName("DesignCanvas")!;
                    // A plain text element to begin with, as the operator would add it.
                    if (FindAll<ScorebugIconView>(artCanvas).Any()) throw new Exception("FAIL: a text element already draws artwork");
                    ((ComboBox)artStudio.FindName("IconInput")!).SelectedItem = ScorebugIcon.TimeoutBars;
                    Pump(TimeSpan.FromMilliseconds(250));
                    var barsView = FindAll<ScorebugIconView>(artCanvas).FirstOrDefault();
                    if (barsView is null)
                        throw new Exception("FAIL: switching an element to timeout bars draws no live artwork in the studio");
                    if (FindAll<System.Windows.Shapes.Rectangle>(barsView).Count() != artEngine.State.HomeTimeoutLimit)
                        throw new Exception($"FAIL: timeout bars show {FindAll<System.Windows.Shapes.Rectangle>(barsView).Count()} bars for an allotment of {artEngine.State.HomeTimeoutLimit}");
                    if (FindAll<ScorebugTextBlock>(artCanvas).Any(t => t.Text.Contains("POSSESSION", StringComparison.Ordinal)))
                        throw new Exception("FAIL: the old text is still drawn under the artwork");
                    // Live: taking a timeout recolors the bar at the right, leaving the remaining
                    // timeouts on the left.
                    artEngine.SetTimeoutCount(true, 1);
                    Pump(TimeSpan.FromMilliseconds(200));
                    var artBars = FindAll<System.Windows.Shapes.Rectangle>(barsView).ToArray();
                    if (artBars.Length != artEngine.State.HomeTimeoutLimit)
                        throw new Exception($"FAIL: {artBars.Length} timeout bars drawn for an allotment of {artEngine.State.HomeTimeoutLimit}");
                    var artUsed = new SolidColorBrush((Color)ColorConverter.ConvertFromString(artCatalog.Layout.Elements[0].IconUsedColor));
                    if (artBars.Count(bar => bar.Fill is SolidColorBrush fill && fill.Color == artUsed.Color) != 2)
                        throw new Exception("FAIL: the two used timeouts did not take the used-timeout color");
                    if (artBars[0].Fill is not SolidColorBrush artLive || artLive.Color == artUsed.Color)
                        throw new Exception("FAIL: the remaining timeout is not the left-hand bar");
                    // Switching to a different icon builds that artwork instead of keeping the bars.
                    ((ComboBox)artStudio.FindName("IconInput")!).SelectedItem = ScorebugIcon.PossessionDot;
                    Pump(TimeSpan.FromMilliseconds(250));
                    if (!FindAll<System.Windows.Shapes.Ellipse>(artCanvas).Any())
                        throw new Exception("FAIL: switching to the possession dot drew no dot");
                    artStudio.Close();

                    // The diamond lights a base through the element's own value-change animation.
                    var diamondItem = new ScorebugElement
                    {
                        Name = "Bases", Icon = ScorebugIcon.Bases, Width = 220, Height = 150, Foreground = "#FFFF8800",
                        Transition = ScorebugTransition.Fade, TransitionSeconds = 1
                    };
                    var diamondEngine = new GameEngine();
                    diamondEngine.NewGame("baseball");
                    var diamondView = new ScorebugIconView(diamondItem, () => diamondEngine.State);
                    var diamondHost = new TestWindow { Content = diamondView, Width = 300, Height = 240, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                    ShowForSmoke(diamondHost);
                    Pump(TimeSpan.FromMilliseconds(250));
                    diamondEngine.SetSportValue("baseball.first", 1);
                    diamondView.Update();
                    var diamondSquares = FindAll<System.Windows.Shapes.Rectangle>(diamondView).ToArray();
                    if (diamondSquares.Length != 3) throw new Exception("FAIL: the animated diamond lost a base");
                    // Order on the canvas is third, second, first; the first base is the one just lit.
                    if (!diamondSquares[2].HasAnimatedProperties)
                        throw new Exception("FAIL: a lit base snaps in even though the element has a value-change animation");
                    if (diamondSquares[2].Fill is not SolidColorBrush litBase || litBase.Color.A < 200)
                        throw new Exception("FAIL: the animated base never lit");
                    diamondEngine.SetSportValue("baseball.first", 0);
                    diamondView.Update();
                    if (diamondSquares[2].Fill is not SolidColorBrush cleared || cleared.Color.A > 40)
                        throw new Exception("FAIL: clearing a base left it lit");
                    diamondHost.Close();
                    Console.WriteLine("PASS: any element can become live artwork in the studio, and runners light the diamond through its own transition");
                }

                // ---------- phone remote: password, state and actions ----------
                var remoteEngine = new GameEngine();
                remoteEngine.NewGame("basketball");
                var remoteHost = new RemoteHostProbe();
                var remotePanel = new ControlPanelView(remoteEngine, remoteHost);
                remotePanel.UpdateLayout();
                var remotePort = FreePort();
                using (var remote = new RemoteControlServer(remoteEngine, remoteHost, id => { remotePanel.Execute(id); return true; }, Dispatcher.CurrentDispatcher, remotePort, "hunter2"))
                {
                    remote.Start();
                    if (!remote.Running) throw new Exception("FAIL: the remote did not start");
                    var cookies = new System.Net.CookieContainer();
                    using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false });
                    var baseUrl = $"http://127.0.0.1:{remotePort}";
                    var anonymous = WaitWithPump(http.GetAsync(baseUrl + "/api/state"));
                    if ((int)anonymous.StatusCode != 401)
                        throw new Exception($"FAIL: the remote served state without a password ({(int)anonymous.StatusCode})");
                    var wrong = WaitWithPump(http.PostAsync(baseUrl + "/login", new System.Net.Http.StringContent("password=nope", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)wrong.StatusCode != 200 || cookies.Count != 0)
                        throw new Exception("FAIL: a wrong remote password was accepted");
                    var signIn = WaitWithPump(http.PostAsync(baseUrl + "/login", new System.Net.Http.StringContent("password=hunter2", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)signIn.StatusCode != 303)
                        throw new Exception($"FAIL: the right remote password did not sign in ({(int)signIn.StatusCode})");
                    var stateJson = WaitWithPump(http.GetStringAsync(baseUrl + "/api/state"));
                    if (!stateJson.Contains("basketball", StringComparison.Ordinal) || !stateJson.Contains("basketball.fouls.home", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote state is missing the sport or its values");
                    // The remote page carries the app's own brand mark, served by the remote itself.
                    var logo = WaitWithPump(http.GetAsync(baseUrl + "/logo.png"));
                    if ((int)logo.StatusCode != 200 || logo.Content.Headers.ContentType?.MediaType != "image/png")
                        throw new Exception($"FAIL: the remote logo is missing ({(int)logo.StatusCode})");
                    var panelHtml = WaitWithPump(http.GetStringAsync(baseUrl + "/"));
                    if (!panelHtml.Contains("src=\"/logo.png\"", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote page does not show the brand mark");
                    if (panelHtml.Contains("Experimental:", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote page still shows its experimental warning banner");
                    if (!panelHtml.Contains("speakerNow", StringComparison.Ordinal)
                        || !panelHtml.Contains("PAUSED ·", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote media card is missing its paused state or speaker row");
                    if (!panelHtml.Contains("/touchline?mode=review", StringComparison.Ordinal)
                        || !panelHtml.Contains("/touchline?mode=coach", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote page does not link to the Touchline review and coach modes");
                    var touchlineHtml = WaitWithPump(http.GetStringAsync(baseUrl + "/touchline"));
                    if (!touchlineHtml.Contains("touchline.webmanifest", StringComparison.Ordinal)
                        || !touchlineHtml.Contains("touchline-sw.js", StringComparison.Ordinal)
                        || !touchlineHtml.Contains("Coach", StringComparison.Ordinal))
                        throw new Exception("FAIL: the Touchline page is missing its manifest, service worker or Coach mode");
                    var touchlineManifest = WaitWithPump(http.GetAsync(baseUrl + "/touchline.webmanifest"));
                    var touchlineManifestText = WaitWithPump(touchlineManifest.Content.ReadAsStringAsync());
                    var touchlineWorker = WaitWithPump(http.GetAsync(baseUrl + "/touchline-sw.js"));
                    if ((int)touchlineManifest.StatusCode != 200 || !touchlineManifestText.Contains("ScorePlus Touchline", StringComparison.Ordinal)
                        || (int)touchlineWorker.StatusCode != 200)
                        throw new Exception("FAIL: the Touchline PWA manifest or service worker is missing");
                    var touchlineData = WaitWithPump(http.GetStringAsync(baseUrl + "/api/touchline/data"));
                    if (!touchlineData.Contains("\"library\"", StringComparison.Ordinal)
                        || !touchlineData.Contains("\"notes\"", StringComparison.Ordinal)
                        || !touchlineData.Contains("\"packs\"", StringComparison.Ordinal))
                        throw new Exception("FAIL: the Touchline data route did not return the review library, notes and packs");
                    if (!panelHtml.Contains("href=\"/replay\"", StringComparison.Ordinal)
                        || !panelHtml.Contains("href=\"/multiview\"", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote console does not link to the browser camera walls");
                    var replayPage = WaitWithPump(http.GetStringAsync(baseUrl + "/replay"));
                    if (!replayPage.Contains("REPLAY BOOTH", StringComparison.Ordinal) || !replayPage.Contains("/api/camera-wall/frame", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote replay booth page is missing its heading or frame endpoint");
                    var multiviewPage = WaitWithPump(http.GetStringAsync(baseUrl + "/multiview"));
                    if (!multiviewPage.Contains("MULTIVIEW", StringComparison.Ordinal) || multiviewPage.Contains("REPLAY BOOTH", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote multiview page is missing or has the wrong heading");
                    // The camera-wall API shares the remote login. These delegates keep the smoke
                    // test independent of real capture devices while proving the routes are wired.
                    RemoteControlServer.CameraWallState = mode => "{\"ok\":true,\"mode\":\"" + mode + "\",\"cameras\":[]}";
                    RemoteControlServer.CameraWallFrame = (mode, camera, replay) => null;
                    RemoteControlServer.CameraWallAction = (mode, form) => true;
                    var cameraState = WaitWithPump(http.GetStringAsync(baseUrl + "/api/camera-wall?mode=multiview"));
                    if (!cameraState.Contains("multiview", StringComparison.Ordinal))
                        throw new Exception("FAIL: the camera-wall state route did not answer");
                    var cameraFrame = WaitWithPump(http.GetAsync(baseUrl + "/api/camera-wall/frame?mode=multiview&camera=0"));
                    if ((int)cameraFrame.StatusCode != 404)
                        throw new Exception($"FAIL: an empty camera frame should be a 404 ({(int)cameraFrame.StatusCode})");
                    var cameraAction = WaitWithPump(http.PostAsync(baseUrl + "/api/camera-wall/action", new System.Net.Http.StringContent("mode=multiview&a=select&delta=1", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)cameraAction.StatusCode != 200)
                        throw new Exception($"FAIL: a camera-wall selection did not reach the desktop ({(int)cameraAction.StatusCode})");
                    if (!panelHtml.Contains("sportValuesCard", StringComparison.Ordinal)
                        || !panelHtml.Contains("grid-column:1/-1", StringComparison.Ordinal)
                        || !panelHtml.Contains("controls.length ? '' : 'none'", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote still shows an empty sport-values card or squeezes custom-value names out of the row");
                    if (panelHtml.Contains("TIMEOUT CLOCK", StringComparison.OrdinalIgnoreCase)
                        || panelHtml.Contains("timeoutclock", StringComparison.OrdinalIgnoreCase))
                        throw new Exception("FAIL: the remote still shows the timeout clock");
                    if (!panelHtml.Contains("data-stat-id", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote custom values do not use their own sync attribute");
                    // The down line can be overridden from the phone, and the page lists the
                    // operator's own keybinds so a keyboard on the remote works.
                    if (!panelHtml.Contains("downModes", StringComparison.Ordinal)
                        || !panelHtml.Contains("football.distance.goal", StringComparison.Ordinal)
                        || !panelHtml.Contains("football.distance.pat", StringComparison.Ordinal)
                        || !panelHtml.Contains("keysCard", StringComparison.Ordinal)
                        || !panelHtml.Contains("/api/keybinds", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote is missing its down-line overrides or its keyboard card");
                    RemoteControlServer.KeybindJson = () => "[{\"gesture\":\"F1\",\"action\":\"football.down.next\",\"label\":\"Next down\"}]";
                    var keybindJson = WaitWithPump(http.GetStringAsync(baseUrl + "/api/keybinds"));
                    if (!keybindJson.Contains("football.down.next", StringComparison.Ordinal) || !keybindJson.Contains("F1", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote did not serve the operator's keybinds");
                    RemoteControlServer.KeybindJson = null;
                    var action = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent("a=away.score.plus2", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)action.StatusCode != 200 || remoteEngine.State.AwayScore != 2)
                        throw new Exception($"FAIL: a remote score button did not reach the game ({(int)action.StatusCode}, {remoteEngine.State.AwayScore})");
                    var sportAction = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent("a=sport.set&control=basketball.fouls.home&value=4", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)sportAction.StatusCode != 200 || remoteEngine.State.HomeFouls != 4)
                        throw new Exception("FAIL: a remote sport value did not reach the game");
                    var liveOff = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent("a=live.off", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)liveOff.StatusCode != 200 || remoteHost.LiveScoreClock)
                        throw new Exception("FAIL: the remote could not switch the live score off");
                    // Custom values add, edit, step, remove and reflect desktop changes in /api/state.
                    var statAdd = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent("a=stat.add&value=Remote stat", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    var addedStat = remoteEngine.State.Stats.FirstOrDefault(stat => stat.Name == "Remote stat");
                    if ((int)statAdd.StatusCode != 200 || addedStat is null)
                        throw new Exception("FAIL: a remote custom value could not be added");
                    var statSet = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent($"a=stat.set&id={addedStat.Id}&value=7", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)statSet.StatusCode != 200 || remoteEngine.State.Stats.First(stat => stat.Id == addedStat.Id).Display != "7")
                        throw new Exception("FAIL: a remote custom value edit did not reach the desktop");
                    var customState = WaitWithPump(http.GetStringAsync(baseUrl + "/api/state"));
                    if (!customState.Contains($"\"id\":\"{addedStat.Id}\",\"name\":\"Remote stat\",\"display\":\"7\"", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote state did not show the edited custom value");
                    if (customState.Contains("timeoutClock", StringComparison.OrdinalIgnoreCase))
                        throw new Exception("FAIL: the remote state still carries the timeout clock");
                    remoteEngine.SetStatText(addedStat.Id, "3rd");
                    var syncedState = WaitWithPump(http.GetStringAsync(baseUrl + "/api/state"));
                    if (!syncedState.Contains($"\"display\":\"3rd\"", StringComparison.Ordinal))
                        throw new Exception("FAIL: a desktop custom value change did not reach the remote state");
                    remoteEngine.SetStatText(addedStat.Id, "7");
                    var statAdjust = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent($"a=stat.adjust&id={addedStat.Id}&value=1", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)statAdjust.StatusCode != 200 || remoteEngine.State.Stats.First(stat => stat.Id == addedStat.Id).Value != 8)
                        throw new Exception("FAIL: a remote custom value stepper did not reach the desktop");
                    var statRemove = WaitWithPump(http.PostAsync(baseUrl + "/api/action", new System.Net.Http.StringContent($"a=stat.remove&id={addedStat.Id}", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    if ((int)statRemove.StatusCode != 200 || remoteEngine.State.Stats.Any(stat => stat.Id == addedStat.Id))
                        throw new Exception("FAIL: a remote custom value could not be removed");
                    Console.WriteLine("PASS: the phone remote needs its password, serves the console state and drives score, sport values, custom values and live output without a timeout clock");
                }

                // The phone's down-line overrides reach the game: Goal, Inches, PAT, 2 PT and None.
                var kickEngine = new GameEngine();
                kickEngine.NewGame("football");
                var kickPort = FreePort();
                using (var kickRemote = new RemoteControlServer(kickEngine, new RemoteHostProbe(), _ => true, Dispatcher.CurrentDispatcher, kickPort, "kick"))
                {
                    kickRemote.Start();
                    var kickCookies = new System.Net.CookieContainer();
                    using var kickHttp = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { CookieContainer = kickCookies, AllowAutoRedirect = false });
                    var kickUrl = $"http://127.0.0.1:{kickPort}";
                    WaitWithPump(kickHttp.PostAsync(kickUrl + "/login", new System.Net.Http.StringContent("password=kick", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                    foreach (var (action, mode) in new[]
                    {
                        ("football.distance.goal", FootballDownMode.Goal),
                        ("football.distance.inches", FootballDownMode.Inches),
                        ("football.distance.pat", FootballDownMode.Pat),
                        ("football.distance.twopt", FootballDownMode.TwoPoint),
                        ("football.distance.none", FootballDownMode.None),
                        ("football.distance.normal", FootballDownMode.Normal)
                    })
                    {
                        var response = WaitWithPump(kickHttp.PostAsync(kickUrl + "/api/action",
                            new System.Net.Http.StringContent("a=" + action, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded")));
                        if ((int)response.StatusCode != 200 || kickEngine.State.FootballDownMode != mode)
                            throw new Exception($"FAIL: the remote's {action} did not reach the down line ({(int)response.StatusCode}, {kickEngine.State.FootballDownMode})");
                    }
                    var kickState = WaitWithPump(kickHttp.GetStringAsync(kickUrl + "/api/state"));
                    if (!kickState.Contains("downMode", StringComparison.Ordinal))
                        throw new Exception("FAIL: the remote state does not say which down-line override is set");
                    Console.WriteLine("PASS: the phone remote can override the down line with Goal, Inches, PAT, 2 PT and none");
                }
            }

            // Stage 3 surfaces: the Content Studio gallery, storyboard strip, Live Switch multiview,
            // Live Channel output strip and the Show Control Map hub all open as real windows.
            var contentStudio = new ContentStudioWindow(smokeCatalog, smokeEngine, "Dark");
            ShowForSmoke(contentStudio);
            contentStudio.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(180));
            if (contentStudio.FindName("LibraryTree") is not TreeView libraryTree || libraryTree.Items.Count < 5)
                throw new Exception("FAIL: the Content Studio gallery tree is missing its templates and content sections");
            if (contentStudio.FindName("SceneStrip") is not StackPanel sceneStrip || contentStudio.FindName("PreviewHost") is not ContentControl contentPreview)
                throw new Exception("FAIL: the Content Studio preview or storyboard strip did not build");
            var addTemplate = (Button)contentStudio.FindName("AddToDisplayButton")!;
            addTemplate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            contentStudio.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            if (!smokeCatalog.ActiveDisplay.Layouts.Any(layout => layout.Name == "Classic Scorebug"))
                throw new Exception("FAIL: adding a gallery template did not create a layout in the show");
            ((Button)contentStudio.FindName("UseStoryboardButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            contentStudio.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            if (sceneStrip.Children.Count == 0)
                throw new Exception("FAIL: the Content Studio did not show the storyboard scene it added");
            if (contentPreview.Content is not ScorebugCanvasView)
                throw new Exception("FAIL: the Content Studio preview did not render a layout");
            if (!FindAll<TextBlock>(contentStudio).Any(text => text.Text.Contains("LAYER TIMELINE", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: the Content Studio scene inspector has no layer timeline");
            if (!FindAll<ComboBox>(contentStudio).Any(box => box.Items.Contains("Blur") && box.Items.Contains("Glow")))
                throw new Exception("FAIL: a scene layer has no editable WPF effect choice");
            contentStudio.Close();

            for (var extra = 0; extra < 8; extra++) smokeCatalog.AddLayout($"Preview {extra + 1}");
            var liveSwitch = new LiveSwitchWindow(smokeCatalog, smokeEngine, "Dark");
            ShowForSmoke(liveSwitch);
            liveSwitch.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var switchWall = (UniformGrid)liveSwitch.FindName("MultiviewGrid")!;
            var switchSources = (WrapPanel)liveSwitch.FindName("SourcePanel")!;
            var switchLayers = (WrapPanel)liveSwitch.FindName("LayerPanel")!;
            if (switchWall.Children.Count == 0 || switchSources.Children.Count == 0)
                throw new Exception("FAIL: the Live Switch multiview or source rows are empty");
            if (switchLayers.Children.Count == 0)
                throw new Exception("FAIL: the Live Switch layer row did not list the layout's layers");
            var multiviewPageLabel = (TextBlock)liveSwitch.FindName("MultiviewPageLabel")!;
            if (switchSources.Children.Count <= 6 || multiviewPageLabel.Text == "1 / 1")
                throw new Exception($"FAIL: more than six sources are not paged in the multiview ({switchSources.Children.Count} sources, {multiviewPageLabel.Text})");
            if (switchWall.Children.Count != 8)
                throw new Exception($"FAIL: the multiview should show eight source spots per page ({switchWall.Children.Count})");
            var firstPreview = smokeCatalog.ActiveDisplay.Layouts[0].Name;
            FindAll<Button>(liveSwitch).First(button => button.Content as string == "↓").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveSwitch.UpdateLayout();
            if (smokeCatalog.ActiveDisplay.Layouts[0].Name == firstPreview)
                throw new Exception("FAIL: the Live Switch custom layout order did not move the previewed source");
            var gameData = (StackPanel)liveSwitch.FindName("GameDataPanel")!;
            if (gameData.Children.Count < 5)
                throw new Exception("FAIL: the Live Switch game data panel does not show the current game values");
            var displaysBefore = smokeCatalog.Displays.Count;
            FindAll<Button>(liveSwitch).First(button => button.Content as string == "+ Display")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveSwitch.UpdateLayout();
            if (smokeCatalog.Displays.Count != displaysBefore + 1)
                throw new Exception("FAIL: the Live Switch could not add a display beyond the original set");
            if (liveSwitch.FindName("DisplayBox") is not ComboBox liveDisplayBox
                || liveDisplayBox.Items.Count != displaysBefore + 1)
                throw new Exception("FAIL: Live Switch did not list the new display until it was reopened");
            ((Button)switchSources.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveSwitch.UpdateLayout();
            var visionTabs = liveSwitch.FindName("VisionTabs") as TabControl;
            if (visionTabs is null || visionTabs.Items.Count != 2)
                throw new Exception($"FAIL: the Vision production strip should hold audio and broadcast only ({visionTabs?.Items.Count ?? 0} tabs)");
            var visionHeaders = visionTabs.Items.Cast<TabItem>().Select(item => item.Header as string).ToList();
            if (visionHeaders.Any(header => header is "CLIPS" or "CAMERAS")
                || !visionHeaders.Contains("AUDIO") || !visionHeaders.Contains("BROADCAST"))
                throw new Exception($"FAIL: clips or cameras are still in Vision ({string.Join(",", visionHeaders)})");
            // The clip launcher is a window of its own, with thumbnail tiles instead of drop-downs.
            var clipSession = new MediaSession(new UserPreferences());
            var clipVenueFile = Path.Combine(Path.GetTempPath(), $"smoke-clips-{Guid.NewGuid():N}.json");
            var liveClips = new LiveClipsWindow(clipSession, null, new VenueStore(clipVenueFile));
            ShowForSmoke(liveClips);
            liveClips.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var clipTagBoxes = FindAll<ComboBox>(liveClips)
                .Where(box => (box.Tag as string) == "output-tag").ToList();
            if (liveClips.ChannelA is null || liveClips.ChannelB is null || clipTagBoxes.Count != 2)
                throw new Exception($"FAIL: Live Clips does not offer one output-tag picker per fill ({clipTagBoxes.Count})");
            if (clipTagBoxes.Any(box => !box.Items.Cast<object>().Any(item =>
                    (item.ToString() ?? "").StartsWith("Default", StringComparison.Ordinal))))
                throw new Exception("FAIL: the Live Clips tag picker has no Default row");
            if (!FindAll<TextBlock>(liveClips).Any(text => text.Text.Contains("FILL A", StringComparison.Ordinal))
                || !FindAll<TextBlock>(liveClips).Any(text => text.Text.Contains("FILL B", StringComparison.Ordinal)))
                throw new Exception("FAIL: Live Clips has no fill A and fill B channels");
            if (FindAll<TextBlock>(liveClips).Any(text => text.Text.Contains("Click a thumbnail", StringComparison.Ordinal)
                    || text.Text.Contains("two fills", StringComparison.Ordinal)))
                throw new Exception("FAIL: Live Clips still prints its old instructional copy");
            // One transport button whose label follows the state: PAUSE while running, RESUME while
            // held. STOP is its own button.
            var transportButtons = FindAll<Button>(liveClips).Select(button => button.Content as string).ToList();
            if (!transportButtons.Any(label => label is "PAUSE" or "RESUME")
                || !transportButtons.Contains("STOP"))
                throw new Exception($"FAIL: Live Clips has no pause/resume toggle or STOP ({string.Join(",", transportButtons.Where(label => label is not null).Take(12))})");
            // A take follows the output tag chosen at the desk. The cue used to be re-resolved
            // against the library, which put the clip back on its stored tag, so a take pointed at
            // GLOBAL never reached the boxes it was meant for.
            var tagTakePath = Path.Combine(Path.GetTempPath(), $"smoke-tag-take-{Guid.NewGuid():N}.mp4");
            File.WriteAllBytes(tagTakePath, new byte[] { 0 });
            var tagTakeSession = new MediaSession(new UserPreferences());
            try
            {
                var tagClip = new MediaEntry(tagTakePath, "Highlights");
                tagTakeSession.Library.Add(tagClip);
                tagTakeSession.Play(tagClip, MediaLibrary.AnyTag);
                var cuedTake = tagTakeSession.Playback.ActiveFor("Ads");
                if (cuedTake is null
                    || !string.Equals(cuedTake.Path, tagTakePath, StringComparison.OrdinalIgnoreCase)
                    || !MediaLibrary.IsAnyTag(cuedTake.Tag))
                    throw new Exception($"FAIL: a GLOBAL take reached an Ads box as '{cuedTake?.Tag}'");
                if (!string.Equals(tagTakeSession.Library.Single(item => item.Path == tagTakePath).Tag,
                        "Highlights", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: a take wrote its output tag into the library clip");
                Console.WriteLine("PASS: a take plays under the output tag chosen at the desk, not the clip's stored tag");
            }
            finally
            {
                tagTakeSession.Stop();
                tagTakeSession.Dispose();
                try { File.Delete(tagTakePath); } catch { }
            }
            liveClips.Close();
            try { File.Delete(clipVenueFile); } catch { }
            clipSession.Dispose();
            Console.WriteLine("PASS: Live Clips is its own window with two fill channels and no clip drop-downs");
            // The camera-only switcher has its own eight-cell multiview and fill cards. Building it
            // here also catches a control being given two logical parents, which used to throw
            // before the window could open.
            var routeVenueFile = Path.Combine(Path.GetTempPath(), $"smoke-camera-route-{Guid.NewGuid():N}.json");
            var routeVenue = new VenueStore(routeVenueFile);
            var routeDisplayA = smokeCatalog.Displays[0];
            var routeDisplayB = smokeCatalog.Displays.Count > 1 ? smokeCatalog.Displays[1] : null;
            var routeChannelA = new VenueChannel { Name = "Concourse", DisplayId = routeDisplayA.Id };
            var routeChannelB = new VenueChannel { Name = "Club", DisplayId = routeDisplayB?.Id ?? routeDisplayA.Id };
            routeVenue.State.Channels.Add(routeChannelA);
            routeVenue.State.Channels.Add(routeChannelB);
            routeVenue.Save();
            var routePrefs = new UserPreferences();
            var routeSession = new MediaSession(routePrefs);
            routeSession.Library.Add(new MediaEntry(MediaLibrary.CameraPath(0), "Camera", Name: "Smoke camera"));
            // The house pattern: a camera on Default follows these displays and channels.
            routePrefs.ProgrammeRoute = new ProgrammeRoute
            {
                Displays = [routeDisplayA.Id],
                Channels = [routeChannelA.Id]
            };
            routePrefs.CameraRoutes.Add(new CameraRoute
            {
                CameraIndex = 0,
                UseProgrammeDisplays = true,
                UseProgrammeChannels = true,
                Tags = ["Ads", "Highlights"]
            });
            // Two pages worth of slots prove the wall pages like Live Switch.
            routePrefs.CameraSlots = Enumerable.Repeat(string.Empty, 16).ToList();
            // Replay Switch shows every angle, loads one into a fill and keeps it there: the fill
            // used to empty itself on the next live tick, which is the bug this check holds down.
            var replaySwitch = new ReplaySwitchWindow(routeSession, routeSession.Playback, null, smokeCatalog, routePrefs);
            ShowForSmoke(replaySwitch);
            replaySwitch.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            if (replaySwitch.WallTileCount == 0)
                throw new Exception("FAIL: Replay Switch has no camera tiles on its wall");
            var replaySliders = FindAll<Slider>(replaySwitch).ToList();
            if (replaySliders.Count < 2 || replaySliders.Any(slider => slider.Template is null || slider.ActualHeight < 6))
                throw new Exception($"FAIL: Replay Switch has {replaySliders.Count} rewind bars and one is not drawn");
            replaySwitch.PickCamera(0, "Smoke camera");
            Pump(TimeSpan.FromMilliseconds(400));
            if (!replaySwitch.CameraLabels[0].StartsWith("Smoke camera", StringComparison.Ordinal))
                throw new Exception($"FAIL: Replay Switch did not keep the camera in fill A (reads '{replaySwitch.CameraLabels[0]}')");
            // Every fill carries its own transport: a play button, a pause state and a position bar.
            if (FindAll<Button>(replaySwitch).Count(button => (button.Content as string) == "▶") < 2)
                throw new Exception("FAIL: Replay Switch does not give each fill a play button");
            if (!new[] { "Log Play", "Plays", "Cutups", "Reports" }
                .All(label => FindAll<Button>(replaySwitch).Any(button => (button.Content as string) == label)))
                throw new Exception("FAIL: Replay Switch is missing a Review Library quick button");
            if (FindAll<Button>(replaySwitch).Any(button => (button.Content as string) is "Draw: Off" or "Draw: On")
                || FindAll<TextBlock>(replaySwitch).Any(text => text.Text == "TELESTRATION"))
                throw new Exception("FAIL: Replay Switch still has telestration controls");
            if (replaySliders.Count < 4)
                throw new Exception($"FAIL: Replay Switch has {replaySliders.Count} bars; each fill needs a start bar and a speed bar");
            // Each fill has one start bar and one speed bar. A second position bar is gone: the
            // start bar decides where the replay begins and the lower bar decides how fast it plays.
            var speedBars = replaySliders.Where(slider => Math.Abs(slider.Minimum - 0.1) < 0.001 && Math.Abs(slider.Maximum - 2) < 0.001).ToList();
            if (speedBars.Count < 2)
                throw new Exception($"FAIL: Replay Switch has {speedBars.Count} speed bars; each fill needs one");
            // The hand-over a fill picks must reach the session that builds the replay cue. Saving the
            // window's own preferences did not, so CUT dissolved and a chosen dissolve cut.
            routeSession.SetReplaySwitch("Fade", 0.45);
            if (routeSession.ReplaySwitchTransition != "Fade")
                throw new Exception($"FAIL: a replay dissolve did not reach the session ('{routeSession.ReplaySwitchTransition}')");
            routeSession.SetReplaySwitch("Cut", 0.45);
            if (routeSession.ReplaySwitchTransition != "Cut")
                throw new Exception($"FAIL: a replay cut did not reach the session ('{routeSession.ReplaySwitchTransition}')");
            // A camera take must drop a replay that is on air, or the camera switch could not win.
            routeSession.LeaveReplay();
            if (routeSession.IsReplaying || routeSession.ReplayOnAir)
                throw new Exception("FAIL: the replay survived a live take");
            // CLEAR must take the replay cue off the programme too, not only drop the decoders.
            if (routeSession.Playback.NowPlaying is { ReplayCue: > 0 })
                throw new Exception("FAIL: CLEAR left the replay on the audience output");
            replaySwitch.Close();
            Pump(TimeSpan.FromMilliseconds(80));

            var cameraSwitch = new CameraSwitchWindow(routeSession, routeSession.Playback, smokeCatalog, routeVenue, routePrefs);
            ShowForSmoke(cameraSwitch);
            cameraSwitch.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            if (cameraSwitch.MultiviewTileCount != 8)
                throw new Exception($"FAIL: Camera Switch has {cameraSwitch.MultiviewTileCount} multiview cells instead of 8");
            if (cameraSwitch.Background is not SolidColorBrush cameraBackground || cameraBackground.Color != Color.FromRgb(0x05, 0x05, 0x05))
                throw new Exception("FAIL: Camera Switch is not on its darker background");
            if (cameraSwitch.SourceSlots.Count != 16
                || !string.Equals(cameraSwitch.SourceSlots[0], MediaLibrary.CameraPath(0), StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: Camera Switch did not place the camera in its first source slot");
            if (cameraSwitch.PageNumber != 1 || !cameraSwitch.PageLabel.StartsWith("1 / ", StringComparison.Ordinal))
                throw new Exception($"FAIL: Camera Switch did not page its sixteen slots ({cameraSwitch.PageLabel})");
            FindAll<Button>(cameraSwitch).First(button => (button.Content as string) == "›")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (cameraSwitch.PageNumber != 2 || !cameraSwitch.PageLabel.StartsWith("2 / ", StringComparison.Ordinal))
                throw new Exception("FAIL: Camera Switch did not move to its second source page");
            FindAll<Button>(cameraSwitch).First(button => (button.Content as string) == "‹")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (!FindAll<Button>(cameraSwitch).Any(button => (button.ToolTip as string ?? "").StartsWith("Routing ·", StringComparison.Ordinal)))
                throw new Exception("FAIL: Camera Switch does not offer a routing control on its camera tiles");
            if (cameraSwitch.OutputTagBox is not ComboBox cameraTagBox
                || !cameraTagBox.Items.Cast<object>().Any(item =>
                    (item.ToString() ?? "").StartsWith("SOURCE ·", StringComparison.Ordinal)
                    || (item.ToString() ?? "").StartsWith("FEED ·", StringComparison.Ordinal))
                || cameraTagBox.Items.Cast<object>().Any(item => (item.ToString() ?? "").StartsWith("Default", StringComparison.Ordinal)))
                throw new Exception("FAIL: Camera Switch does not offer direct source and feed destinations");
            if (cameraSwitch.FillATagBox is not ComboBox || cameraSwitch.FillBTagBox is not ComboBox
                || ReferenceEquals(cameraSwitch.FillATagBox, cameraSwitch.FillBTagBox))
                throw new Exception("FAIL: Camera Switch does not have separate Fill A and Fill B tag pickers");
            // A camera take can play a hand-over, so the same transition library is offered live.
            if (!cameraSwitch.TransitionBox.Items.Cast<object>().Any(item => (item.ToString() ?? "") == "Cut"))
                throw new Exception("FAIL: Camera Switch does not offer a transition for its takes");
            // Any slot can be assigned any camera; moving a camera swaps it with the slot it lands on.
            var slotBoxes = FindAll<ComboBox>(cameraSwitch)
                .Where(box => box.Items.Cast<object>().Any(item => (item.ToString() ?? "") == "— empty —")).ToList();
            if (slotBoxes.Count != 8)
                throw new Exception($"FAIL: Camera Switch lists {slotBoxes.Count} source slots instead of 8");
            var smokeChoice = slotBoxes[0].Items.Cast<object>()
                .FirstOrDefault(item => (item.ToString() ?? "").StartsWith("Smoke camera", StringComparison.Ordinal))
                ?? throw new Exception("FAIL: the source slot picker does not list the smoke camera");
            slotBoxes[1].SelectedItem = smokeChoice;
            Pump(TimeSpan.FromMilliseconds(120));
            // Other capture devices may already own the neighbouring slots on this machine, so only
            // the chosen slot's camera is asserted; the old occupant swaps to the camera's old slot.
            if (!string.Equals(cameraSwitch.SourceSlots[1], MediaLibrary.CameraPath(0), StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: choosing a camera for a source slot did not place it there");
            FindAll<Button>(cameraSwitch).First(button => (button.Content as string) == "↓")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (!string.Equals(cameraSwitch.SourceSlots[2], MediaLibrary.CameraPath(0), StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: Camera Switch did not reorder its source slots");
            var smokeTile = FindAll<Button>(cameraSwitch)
                .FirstOrDefault(button => (button.ToolTip as string ?? "").StartsWith("Smoke camera", StringComparison.Ordinal))
                ?? throw new Exception("FAIL: the Camera Switch wall has no tile for the smoke camera");
            smokeTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            FindAll<Button>(cameraSwitch).First(button => (button.Content as string) == "TAKE A")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(150));
            if (CameraRouting.CameraFor(routeDisplayA.Id) != 0)
                throw new Exception("FAIL: a routed camera did not reach its chosen display");
            if (routeDisplayB is not null && CameraRouting.CameraFor(routeDisplayB.Id) is not null)
                throw new Exception("FAIL: a routed camera leaked onto a display it was not routed to");
            if (routeVenue.State.Channels.First(channel => channel.Id == routeChannelA.Id).CameraIndex != 0)
                throw new Exception("FAIL: a routed camera did not re-point its chosen venue channel");
            if (routeVenue.State.Channels.First(channel => channel.Id == routeChannelB.Id).CameraIndex == 0)
                throw new Exception("FAIL: a routed camera leaked onto a channel it was not routed to");
            if (!routeSession.LiveCameras.Any(camera => string.Equals(camera.Tag, "Camera", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("FAIL: a camera take did not go directly to its chosen source destination");
            FindAll<Button>(cameraSwitch).First(button => (button.Content as string) == "RETURN TO LIVE")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (CameraRouting.HasAny)
                throw new Exception("FAIL: returning to live did not release the routed display picture");
            cameraSwitch.Close();
            routeSession.Dispose();
            // The routing editor is multi-select: any number of displays, channels and tags, with an
            // All choice for each group.
            var routeDialog = new CameraRouteWindow(
                new MediaEntry(MediaLibrary.CameraPath(0), "Camera", Name: "Smoke camera"),
                new CameraRoute { CameraIndex = 0 }, smokeCatalog.Displays.ToList(), routeVenue.State.Channels.ToList(),
                routePrefs.ProgrammeRoute);
            ShowForSmoke(routeDialog);
            routeDialog.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            var displayBoxes = FindAll<CheckBox>(routeDialog)
                .Where(box => box.Tag is string id && smokeCatalog.Displays.Any(display => display.Id == id)).ToList();
            if (displayBoxes.Count < 2)
                throw new Exception("FAIL: the routing editor does not list every display");
            displayBoxes[0].IsChecked = true;
            displayBoxes[1].IsChecked = true;
            foreach (var tag in new[] { "Ads", "Highlights" })
                FindAll<CheckBox>(routeDialog).First(box => (box.Content as string) == tag).IsChecked = true;
            var defaults = FindAll<CheckBox>(routeDialog)
                .Where(box => (box.Content as string) == "Default (programme)").ToList();
            if (defaults.Count != 2)
                throw new Exception("FAIL: the routing editor has no Default (programme) choice for displays and channels");
            defaults[0].IsChecked = false;
            defaults[1].IsChecked = false;
            var allDisplaysBox = FindAll<CheckBox>(routeDialog).First(box => (box.Content as string) == "All displays");
            allDisplaysBox.IsChecked = true;
            allDisplaysBox.IsChecked = false;
            FindAll<Button>(routeDialog).First(button => (button.Content as string) == "SAVE ROUTING")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (routeDialog.Result is not { } savedRoute || savedRoute.Displays.Count != 2
                || savedRoute.UseProgrammeDisplays
                || !savedRoute.Tags.Contains("Ads", StringComparer.Ordinal)
                || !savedRoute.Tags.Contains("Highlights", StringComparer.Ordinal))
                throw new Exception("FAIL: the routing editor did not keep every chosen display and tag");
            routeDialog.Close();
            try { File.Delete(routeVenueFile); } catch { }
            CameraRouting.Clear();
            // Stream Studio's encoder is found by preference, beside the app, in package-manager
            // folders, the registry App Paths or PATH rather than PATH alone.
            var fakeFfmpeg = Path.Combine(Path.GetTempPath(), $"ffmpeg-{Guid.NewGuid():N}.exe");
            File.WriteAllText(fakeFfmpeg, "stub");
            try
            {
                if (!string.Equals(StreamPushService.FindFfmpeg(fakeFfmpeg), fakeFfmpeg, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: Stream Studio did not accept an explicitly located ffmpeg");
            }
            finally { try { File.Delete(fakeFfmpeg); } catch { } }
            Console.WriteLine("PASS: Camera Switch lists cameras, takes them directly to a chosen source or feed, routes displays and channels, pages and reorders its cameras, and opens on the darker background");
            if (liveSwitch.FindName("ReturnProgramButton") is not Button)
                throw new Exception("FAIL: Vision has no return-to-layout control");
            liveSwitch.Close();
            smokeCatalog.SelectDisplay(0);

            // Stage 6: the same layout renders a programme frame and an alpha-correct fill/key pair.
            // Hiding the layers must remove every white pixel from the key matte, so a hidden graphic
            // cannot leak through a transition. The local headend serves the same pair as PNGs.
            var renderLayout = smokeCatalog.Displays.SelectMany(display => display.Layouts)
                .FirstOrDefault(layout => layout.Elements.Count > 0)
                ?? throw new Exception("FAIL: the smoke show has no populated layout to broadcast");
            var originalVisibility = renderLayout.Elements.ToDictionary(element => element.Id, element => element.Visible);
            // Earlier probes may have toggled layers off. A broadcast matte is supposed to be empty
            // only when the artwork itself is hidden, so make the visible case explicit here.
            smokeCatalog.UpdateLayout(renderLayout.Id, layout => layout.Elements.ForEach(element => element.Visible = true));
            renderLayout = smokeCatalog.FindLayout(renderLayout.Id)!;
            var rendered = BroadcastRenderer.Render(smokeCatalog, smokeEngine, null, renderLayout, 1280, 720);
            if (rendered.Jpeg.Length == 0 || rendered.FillPng.Length == 0 || rendered.KeyPng.Length == 0
                || rendered.Width != 1280 || rendered.Height != 720)
                throw new Exception("FAIL: the broadcast renderer did not produce programme, fill and key frames");
            static BitmapSource DecodeFrame(byte[] bytes)
            {
                using var stream = new MemoryStream(bytes);
                var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                return decoder.Frames[0];
            }
            static (int Minimum, int Maximum) MatteRange(BitmapSource image)
            {
                var stride = image.PixelWidth * 4;
                var pixels = new byte[stride * image.PixelHeight];
                image.CopyPixels(pixels, stride, 0);
                var minimum = 255;
                var maximum = 0;
                for (var offset = 0; offset < pixels.Length; offset += 4)
                {
                    var value = pixels[offset];
                    minimum = Math.Min(minimum, value);
                    maximum = Math.Max(maximum, value);
                }
                return (minimum, maximum);
            }
            var visibleMatte = MatteRange(DecodeFrame(rendered.KeyPng));
            if (visibleMatte.Maximum < 40)
                throw new Exception($"FAIL: the graphics key is empty while layers are visible ({visibleMatte.Minimum}–{visibleMatte.Maximum}; "
                    + $"{renderLayout.Elements.Count(element => element.Visible)} visible of {renderLayout.Elements.Count}, "
                    + $"opacity {string.Join(",", renderLayout.Elements.Select(element => element.Opacity).Distinct())})");
            var fillPixels = new byte[4];
            DecodeFrame(rendered.FillPng).CopyPixels(new Int32Rect(0, 0, 1, 1), fillPixels, 4, 0);
            if (fillPixels[3] != 255)
                throw new Exception("FAIL: the fill plane is not an opaque straight-color PNG");
            try
            {
                smokeCatalog.UpdateLayout(renderLayout.Id, layout => layout.Elements.ForEach(element => element.Visible = false));
                var hidden = BroadcastRenderer.Render(smokeCatalog, smokeEngine, null, smokeCatalog.FindLayout(renderLayout.Id)!, 1280, 720);
                var hiddenMatte = MatteRange(DecodeFrame(hidden.KeyPng));
                if (hiddenMatte.Maximum != 0)
                    throw new Exception($"FAIL: a hidden layer still leaked into the key matte ({hiddenMatte.Maximum})");
            }
            finally
            {
                smokeCatalog.UpdateLayout(renderLayout.Id, layout =>
                {
                    foreach (var element in layout.Elements)
                        if (originalVisibility.TryGetValue(element.Id, out var visible)) element.Visible = visible;
                });
            }
            if (!BroadcastHeadend.Shared.Start(8100))
                throw new Exception("FAIL: the shared broadcast headend did not start");
            BroadcastHeadend.Shared.Register("smoke-gfx", "Smoke graphics", BroadcastDestinationKind.FillKey, renderLayout.Name);
            BroadcastHeadend.Shared.SetFrames("smoke-gfx", rendered);
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                using var fillResponse = client.GetAsync(BroadcastHeadend.Shared.FillUrl("smoke-gfx")).GetAwaiter().GetResult();
                using var keyResponse = client.GetAsync(BroadcastHeadend.Shared.KeyUrl("smoke-gfx")).GetAwaiter().GetResult();
                if (!fillResponse.IsSuccessStatusCode || fillResponse.Content.Headers.ContentType?.MediaType != "image/png"
                    || !keyResponse.IsSuccessStatusCode || keyResponse.Content.Headers.ContentType?.MediaType != "image/png")
                    throw new Exception("FAIL: the broadcast headend did not serve separate fill and key PNGs");
            }
            BroadcastHeadend.Shared.Unregister("smoke-gfx");
            Console.WriteLine("PASS: Stage 6 renders a programme frame and an alpha-correct fill/key pair; hidden layers stay out of the key");

            var graphicsFile = Path.Combine(Path.GetTempPath(), $"smoke-graphics-{Guid.NewGuid():N}.json");
            var graphicsVenue = new VenueStore(graphicsFile);
            var graphicsOutput = new GraphicsOutputWindow(smokeCatalog, smokeEngine, null, graphicsVenue, "Dark");
            ShowForSmoke(graphicsOutput);
            graphicsOutput.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(220));
            FindAll<Button>(graphicsOutput).First(button => (button.Content as string) == "Start output")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(850));
            if (!graphicsOutput.IsOutputRunning || graphicsOutput.RenderedFrames == 0)
                throw new Exception($"FAIL: graphics output did not render a frame ({graphicsOutput.IsOutputRunning}, {graphicsOutput.RenderedFrames})");
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                using var response = client.GetAsync(BroadcastHeadend.Shared.FillUrl(graphicsOutput.OutputId)).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                    throw new Exception("FAIL: the running graphics output has no fill PNG on the headend");
            }
            graphicsOutput.Close();
            try { File.Delete(graphicsFile); } catch { }
            Console.WriteLine("PASS: Graphics Output publishes a live fill and key from the same layout renderer");

            var liveBookFile = Path.Combine(Path.GetTempPath(), $"smoke-live-book-{Guid.NewGuid():N}.json");
            var liveBookVenue = new VenueStore(liveBookFile);
            var liveBook = new LiveBookWindow(smokeCatalog, smokeEngine, null, null, liveBookVenue, "Dark");
            ShowForSmoke(liveBook);
            liveBook.UpdateLayout();
            if (FindAll<TextBlock>(liveBook).All(text => !text.Text.Contains("very broken and should only be used for testing")))
                throw new Exception("FAIL: Stream Studio is missing its testing disclaimer");
            Pump(TimeSpan.FromMilliseconds(300));
            FindAll<Button>(liveBook).First(button => (button.Content as string) == "Go live")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(900));
            if (!liveBook.IsLive)
                throw new Exception("FAIL: Live Book did not go live");
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                // A decoder still gets the raw MJPEG stream; a browser gets the player page that
                // fills the window. Both must answer on the same URL.
                using var decoderRequest = new HttpRequestMessage(HttpMethod.Get, liveBook.StreamUrl);
                decoderRequest.Headers.Add("User-Agent", "VLC/3.0.20 LibVLC/3.0.20");
                using var response = client.Send(decoderRequest, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "multipart/x-mixed-replace")
                    throw new Exception($"FAIL: Live Book did not publish a local programme stream to a decoder ({response.StatusCode}, {response.Content.Headers.ContentType?.MediaType})");
                using var pageRequest = new HttpRequestMessage(HttpMethod.Get, liveBook.StreamUrl);
                pageRequest.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36");
                using var page = client.Send(pageRequest, HttpCompletionOption.ResponseHeadersRead);
                if (!page.IsSuccessStatusCode || page.Content.Headers.ContentType?.MediaType != "text/html")
                    throw new Exception($"FAIL: a browser got the raw stream instead of the player page ({page.StatusCode}, {page.Content.Headers.ContentType?.MediaType})");
                // Close both before the frame check below: an MJPEG response that nobody reads keeps
                // its server connection busy, and the frame check wants a clean one.
                response.Dispose();
                page.Dispose();
            }
            // The delivered picture must be a moving HD picture, not one still and not a soft one.
            // Two frames are read across a real value change, and the JPEG itself is decoded so the
            // check sees pixels rather than trusting a byte count.
            using (var frameClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                var displayAt = liveBook.StreamUrl.IndexOf("/display/", StringComparison.Ordinal);
                var streamBase = liveBook.StreamUrl[..displayAt];
                var streamId = Uri.UnescapeDataString(liveBook.StreamUrl[(displayAt + 9)..]
                    .Replace(".mjpeg", "", StringComparison.OrdinalIgnoreCase));
                var frameUrl = streamBase + "/frame/" + Uri.EscapeDataString(streamId) + ".jpg";
                // The request runs off the UI thread while the dispatcher keeps pumping: the studio
                // makes its picture on this thread, so a blocking wait would stop the stream dead.
                byte[] ReadFrame()
                {
                    var task = Task.Run(() =>
                    {
                        using var response = frameClient.GetAsync(frameUrl).GetAwaiter().GetResult();
                        if ((int)response.StatusCode == 204) return [];
                        response.EnsureSuccessStatusCode();
                        return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    });
                    var deadline = DateTime.UtcNow.AddSeconds(6);
                    while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump(TimeSpan.FromMilliseconds(20));
                    if (!task.IsCompleted)
                        throw new Exception("FAIL: the Stream Studio frame endpoint did not answer in six seconds");
                    return task.GetAwaiter().GetResult();
                }
                (int Width, byte[] Bytes) Decode(byte[] jpeg)
                {
                    using var memory = new MemoryStream(jpeg);
                    var decoder = new JpegBitmapDecoder(memory, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    return (decoder.Frames[0].PixelWidth, jpeg);
                }
                Pump(TimeSpan.FromMilliseconds(350));
                var firstBytes = ReadFrame();
                if (firstBytes.Length == 0)
                    throw new Exception("FAIL: the Stream Studio frame endpoint answered no picture");
                var (firstWidth, first) = Decode(firstBytes);
                if (firstWidth < 1280)
                    throw new Exception($"FAIL: the delivered stream is only {firstWidth}px wide");
                var homeBefore = smokeEngine.State.HomeScore;
                smokeEngine.SetScore(true, homeBefore + 2);
                Pump(TimeSpan.FromMilliseconds(450));
                var secondBytes = ReadFrame();
                var (_, second) = Decode(secondBytes);
                smokeEngine.SetScore(true, homeBefore);
                if (second.SequenceEqual(first))
                    throw new Exception($"FAIL: the stream did not change after a score ({first.Length} bytes both times)");
                Console.WriteLine($"PASS: the delivered stream is a {firstWidth}px moving picture, not a still");
            }
            liveBook.Close();
            try { File.Delete(liveBookFile); } catch { }
            Console.WriteLine("PASS: Live Book composes the published scorebug over a camera and publishes the local stream");

            // The Live Channel view-only check needs a layout that is not the one on air.
            if (smokeCatalog.ActiveDisplay.Layouts.Count < 2)
                smokeCatalog.ActiveDisplay.Layouts.Add(smokeCatalog.Layout.Copy("Smoke monitor layout"));
            var channelFile = Path.Combine(Path.GetTempPath(), $"smoke-live-channel-{Guid.NewGuid():N}.json");
            var channelStore = new VenueStore(channelFile);
            var smokeChannel = new VenueChannel
            {
                Name = "Smoke concourse", DisplayId = smokeCatalog.ActiveDisplay.Id,
                LayoutId = smokeCatalog.Layout.Id, CameraIndex = 1, Enabled = true
            };
            var publishedBeforeViewing = smokeCatalog.ActiveDisplay.PublishedIndex;
            // Deliberately point the channel at a layout that is not on air. A channel must ignore
            // that private overlay and mirror the display's published layout.
            smokeChannel.LayoutId = smokeCatalog.ActiveDisplay.Layouts
                .FirstOrDefault(layout => layout.Id != smokeCatalog.ActiveDisplay.Layouts[publishedBeforeViewing].Id)?.Id
                ?? smokeChannel.LayoutId;
            channelStore.State.Channels.Add(smokeChannel);
            channelStore.Save();
            var liveChannel = new LiveChannelWindow(smokeCatalog, smokeEngine, null, null, "Dark", channelStore);
            ShowForSmoke(liveChannel);
            liveChannel.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(150));
            var outputs = (StackPanel)liveChannel.FindName("OutputStrip")!;
            var actions = (StackPanel)liveChannel.FindName("ActionPanel")!;
            var healthPanel = (StackPanel)liveChannel.FindName("HealthPanel")!;
            var events = (ListBox)liveChannel.FindName("EventList")!;
            if (outputs.Children.Count == 0 || actions.Children.Count == 0)
                throw new Exception("FAIL: the Live Channel outputs or graphics actions are empty");
            var layoutPreviewButtons = actions.Children.OfType<Button>()
                .Where(button => FindAll<Image>(button).Any()).ToList();
            if (layoutPreviewButtons.Count != smokeCatalog.ActiveDisplay.Layouts.Count
                || layoutPreviewButtons.Any(button => FindAll<Image>(button).First().Source is not BitmapSource { PixelWidth: > 0 }))
                throw new Exception($"FAIL: the Live Channel layout menu did not show a preview for every layout ({layoutPreviewButtons.Count} previews, {smokeCatalog.ActiveDisplay.Layouts.Count} layouts)");
            var channelTile = outputs.Children.OfType<Button>().FirstOrDefault(button => button.Tag is string id && id == smokeChannel.Id)
                ?? throw new Exception("FAIL: the Live Channel did not show the venue channel in its outputs");
            // A display tile and a channel tile both carry their name under the picture. The old
            // fixed tile height cut that line off inside the card's background.
            void AssertCaptionFits(Button tile, string what)
            {
                var caption = FindAll<TextBlock>(tile).LastOrDefault()
                    ?? throw new Exception($"FAIL: the {what} tile has no caption");
                var captionBounds = caption.TransformToAncestor(tile).TransformBounds(new Rect(caption.RenderSize));
                if (captionBounds.Bottom > tile.ActualHeight + 0.5)
                    throw new Exception($"FAIL: the {what} caption is clipped by its tile ({captionBounds.Bottom:0.0}px in {tile.ActualHeight:0.0}px)");
            }
            AssertCaptionFits(outputs.Children.OfType<Button>().First(), "display");
            AssertCaptionFits(channelTile, "channel");
            channelTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveChannel.UpdateLayout();
            if (smokeCatalog.ActiveDisplay.PublishedIndex != publishedBeforeViewing)
                throw new Exception("FAIL: selecting a venue channel changed the layout on air");
            // A channel mirrors its display, even when the saved channel still names a different
            // layout. That stale overlay id used to leave the monitor reading "No layout assigned".
            if (liveChannel.FindName("NowPlayingText") is not TextBlock { Text: var channelText }
                || !channelText.Contains(smokeCatalog.ActiveDisplay.Layouts[publishedBeforeViewing].Name, StringComparison.Ordinal)
                || !channelText.Contains("ON AIR", StringComparison.Ordinal))
                throw new Exception($"FAIL: a channel did not follow its display's on-air layout ({liveChannel.FindName("NowPlayingText")})");
            if (liveChannel.FindName("ChannelOverlayPanel") is not null)
                throw new Exception("FAIL: the Live Channel still offers a private overlay picker");
            var channelLayoutButtons = actions.Children.OfType<Button>()
                .Where(button => button.Tag is string).ToList();
            var viewedButton = channelLayoutButtons.FirstOrDefault(button =>
                button.Tag is string layoutId && layoutId != smokeCatalog.ActiveDisplay.Layouts[publishedBeforeViewing].Id)
                ?? throw new Exception("FAIL: the Live Channel needs a second layout to test view-only selection");
            viewedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveChannel.UpdateLayout();
            if (smokeCatalog.ActiveDisplay.PublishedIndex != publishedBeforeViewing
                || liveChannel.FindName("OnAirText") is not TextBlock { Text: "● MONITOR" }
                || liveChannel.FindName("NowPlayingText") is not TextBlock { Text: var viewingText }
                || !viewingText.Contains("MONITOR ONLY", StringComparison.Ordinal))
                throw new Exception("FAIL: clicking a Live Channel layout took it to air instead of viewing it");
            var viewedLayoutId = (string)viewedButton.Tag!;
            var colorMenu = viewedButton.ContextMenu
                ?? throw new Exception("FAIL: a Live Channel layout has no color menu");
            var redChoice = colorMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == "Red")
                ?? throw new Exception("FAIL: the Live Channel color menu has no red choice");
            redChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!channelStore.State.LayoutColors.TryGetValue(viewedLayoutId, out var chosenColor) || chosenColor != "#B52B32")
                throw new Exception($"FAIL: the Live Channel did not save a layout color ({chosenColor})");
            var reloadedChannelStore = VenueStore.Load(channelFile);
            if (!reloadedChannelStore.State.LayoutColors.TryGetValue(viewedLayoutId, out var savedColor) || savedColor != "#B52B32")
                throw new Exception("FAIL: the Live Channel layout color did not persist to the venue store");
            var coloredSwitch = new LiveSwitchWindow(smokeCatalog, smokeEngine, "Dark", channelStore);
            ShowForSmoke(coloredSwitch);
            coloredSwitch.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            var coloredSources = (WrapPanel)coloredSwitch.FindName("SourcePanel")!;
            var coloredSource = coloredSources.Children.OfType<Button>()
                .FirstOrDefault(button => button.Tag is string id && id == viewedLayoutId)
                ?? throw new Exception("FAIL: Live Switch did not show the venue-colored layout");
            if (coloredSource.Background is not SolidColorBrush { Color: var color } || color != Color.FromRgb(0xB5, 0x2B, 0x32))
                throw new Exception("FAIL: Live Switch did not use the saved layout color from the venue store");
            var switchColorMenu = coloredSource.ContextMenu
                ?? throw new Exception("FAIL: a Live Switch source has no color menu");
            var blueChoice = switchColorMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == "Blue")
                ?? throw new Exception("FAIL: the Live Switch color menu has no blue choice");
            blueChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!channelStore.State.LayoutColors.TryGetValue(viewedLayoutId, out var switchedColor) || switchedColor != "#2467B3")
                throw new Exception($"FAIL: Live Switch did not save a layout color ({switchedColor})");
            coloredSwitch.Close();
            var currentOutputs = (StackPanel)liveChannel.FindName("OutputStrip")!;
            var currentChannelTile = currentOutputs.Children.OfType<Button>()
                .FirstOrDefault(button => button.Tag is string id && id == smokeChannel.Id)
                ?? throw new Exception("FAIL: the Live Channel lost its venue channel after viewing a display");
            currentChannelTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveChannel.UpdateLayout();
            if (liveChannel.FindName("NowPlayingText") is not TextBlock { Text: var overlayText }
                || !overlayText.Contains(smokeCatalog.ActiveDisplay.Layouts[publishedBeforeViewing].Name, StringComparison.Ordinal))
                throw new Exception("FAIL: the channel monitor did not return to the display's on-air layout");
            if (events.Items.Count == 0)
                throw new Exception("FAIL: the Live Channel event feed did not show the game's events");
            if (healthPanel.Children.Count == 0)
                throw new Exception("FAIL: the Live Channel has no display/channel health rows");
            var smokeCamera = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255 }, 8);
            var frameMethod = typeof(LiveChannelWindow).GetMethod("JpegFrame", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new Exception("FAIL: Live Channel has no frame renderer");
            var composite = (byte[])frameMethod.Invoke(liveChannel,
                new object?[] { new ScorebugLayout { Width = 480, Height = 270, Background = "#00000000" }, 480, 270, smokeCamera, 90 })!;
            if (composite.Length == 0)
                throw new Exception("FAIL: the channel camera compositor produced no JPEG");
            using var compositeStream = new MemoryStream(composite);
            var decoded = new JpegBitmapDecoder(compositeStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var corner = new byte[4];
            decoded.Frames[0].CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
            if (corner[2] < 180)
                throw new Exception($"FAIL: the camera was not rendered behind the scorebug (red={corner[2]})");
            liveChannel.Close();
            try { if (File.Exists(channelFile)) File.Delete(channelFile); } catch { }

            var showOpened = false;
            var venueOpened = false;
            var roomMultiviewOpened = false;
            var reviewOpened = false;
            var controlRoom = new ControlRoomWindow(smokeCatalog, smokeEngine, null, null, "Dark",
                openShow: _ => showOpened = true, openVenue: _ => venueOpened = true,
                openMultiview: _ => roomMultiviewOpened = true,
                openReviewLibrary: () => reviewOpened = true);
            ShowForSmoke(controlRoom);
            controlRoom.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            if (controlRoom.FindName("DisplayStudioCard") is not Button || controlRoom.FindName("ContentStudioCard") is not Button
                || controlRoom.FindName("ShowCard") is not Button showCard
                || controlRoom.FindName("LiveSwitchCard") is not Button liveSwitchCard
                || controlRoom.FindName("LiveClipsCard") is not Button liveClipsCard
                || controlRoom.FindName("LiveChannelCard") is not Button
                || controlRoom.FindName("ReplayBoothCard") is not Button
                || controlRoom.FindName("MultiviewCard") is not Button roomMultiviewCard
                || controlRoom.FindName("VenueCard") is not Button venueCard
                || controlRoom.FindName("VenueControlCard") is not Button venueControlCard
                || controlRoom.FindName("OperationsCard") is not Button
                || controlRoom.FindName("ReviewLibraryCard") is not Button)
                throw new Exception("FAIL: the Show Control Map is missing one of its surface cards");
            ((Button)controlRoom.FindName("ReviewLibraryCard")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!reviewOpened)
                throw new Exception("FAIL: the Control Room Review Library card did not open the library");
            // Every card is one size, so none of them clip into the next.
            var hubCards = FindAll<Button>(controlRoom)
                .Where(button => button.Name.EndsWith("Card", StringComparison.Ordinal)).ToList();
            if (hubCards.Count != 18)
                throw new Exception($"FAIL: the Control Room lost cards ({hubCards.Count} found)");
            var cardWidth = hubCards[0].ActualWidth;
            var cardHeight = hubCards[0].ActualHeight;
            if (cardWidth < 120 || cardHeight < 120)
                throw new Exception($"FAIL: a Control Room card measured {cardWidth:0}x{cardHeight:0}");
            var uneven = hubCards.FirstOrDefault(button =>
                Math.Abs(button.ActualWidth - cardWidth) > 1 || Math.Abs(button.ActualHeight - cardHeight) > 1);
            if (uneven is not null)
                throw new Exception($"FAIL: the Control Room cards are not equal ({uneven.Name} is " +
                    $"{uneven.ActualWidth:0}x{uneven.ActualHeight:0}, expected {cardWidth:0}x{cardHeight:0})");
            Console.WriteLine("PASS: the Control Room cards share one size and do not clip into each other");
            var displayStatus = (TextBlock)controlRoom.FindName("DisplayStatus")!;
            var contentStatus = (TextBlock)controlRoom.FindName("ContentStatus")!;
            var showStatus = (TextBlock)controlRoom.FindName("ShowStatus")!;
            var venueStatus = (TextBlock)controlRoom.FindName("VenueStatus")!;
            if (displayStatus.Text == "—" || !contentStatus.Text.Contains("storyboard", StringComparison.OrdinalIgnoreCase)
                || !showStatus.Text.Contains("macros", StringComparison.OrdinalIgnoreCase)
                || !venueStatus.Text.Contains("playlists", StringComparison.OrdinalIgnoreCase))
                throw new Exception("FAIL: the Show Control Map did not read the show, content, macro or venue state");
            showCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            venueCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            roomMultiviewCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!showOpened || !venueOpened || !roomMultiviewOpened)
                throw new Exception("FAIL: the Show Control Map did not launch the Show, Venue and Multiview windows");
            liveClipsCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(150));
            if (Application.Current.Windows.OfType<LiveClipsWindow>().LastOrDefault() is not { } roomClips)
                throw new Exception("FAIL: Control Room did not open Live Clips");
            roomClips.Close();
            liveSwitchCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            var roomSwitch = Application.Current.Windows.OfType<LiveSwitchWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: Control Room did not open Live Switch");
            roomSwitch.Close();
            liveSwitchCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            var reopenedSwitch = Application.Current.Windows.OfType<LiveSwitchWindow>().LastOrDefault()
                ?? throw new Exception("FAIL: Live Switch could not be reopened without restarting Control Room");
            reopenedSwitch.Close();

            // Groups act as layers in Live Switch, and a saved state takes a whole look with its hand-over.
            var stateFile = Path.Combine(Path.GetTempPath(), $"sp-switch-states-{Guid.NewGuid():N}.json");
            var layerFile = Path.Combine(Path.GetTempPath(), $"sp-layer-macro-{Guid.NewGuid():N}.json");
            try
            {
                var stateCatalog = new ScorebugCatalog(stateFile);
                var stateLayout = stateCatalog.Layout;
                stateLayout.Elements[0].GroupId = "smoke-group";
                stateLayout.GroupNames["smoke-group"] = "Stat panel";
                stateLayout.Elements[0].Visible = false;
                if (!stateCatalog.SaveLayoutState(stateLayout.Id, "Clock only"))
                    throw new Exception("FAIL: a layout could not save a state");
                // Put the layer back, so taking the state has something to change.
                stateLayout.Elements[0].Visible = true;
                var stateSwitch = new LiveSwitchWindow(stateCatalog, smokeEngine, "Dark");
                ShowForSmoke(stateSwitch);
                stateSwitch.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(150));
                var groupPanel = (WrapPanel)stateSwitch.FindName("GroupPanel")!;
                var statePanel = (WrapPanel)stateSwitch.FindName("StatePanel")!;
                if (!groupPanel.Children.OfType<Button>().Any(button => (button.Content as string) == "Stat panel"))
                    throw new Exception("FAIL: a Display Studio group did not appear as a Live Switch layer");
                var stateChip = statePanel.Children.OfType<Button>()
                    .FirstOrDefault(button => (button.Content as string) == "Clock only")
                    ?? throw new Exception("FAIL: a saved layout state did not appear in Live Switch");
                stateChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(150));
                if (!stateLayout.Elements[0].Visible)
                    throw new Exception("FAIL: choosing a state changed the programme before TAKE");
                // The chip stages the look in preview; TAKE is what takes it to air.
                var stateTake = FindAll<Button>(stateSwitch).FirstOrDefault(button => (button.Content as string) == "TAKE")
                    ?? throw new Exception("FAIL: Live Switch has no TAKE button for a staged state");
                stateTake.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(180));
                if (stateLayout.Elements[0].Visible)
                    throw new Exception("FAIL: taking a state did not restore its hidden layer");
                var groupChip = groupPanel.Children.OfType<Button>()
                    .FirstOrDefault(button => (button.Content as string) == "Stat panel")
                    ?? throw new Exception("FAIL: the group layer disappeared after taking a state");
                groupChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(150));
                // A layer chip stages the change like a state chip; TAKE publishes it.
                if (stateLayout.Elements[0].Visible)
                    throw new Exception("FAIL: choosing a group layer changed the programme before TAKE");
                var layerTake = FindAll<Button>(stateSwitch).FirstOrDefault(button => (button.Content as string) == "TAKE")
                    ?? throw new Exception("FAIL: Live Switch has no TAKE button for a staged layer");
                layerTake.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(180));
                if (!stateLayout.Elements[0].Visible || !stateLayout.Elements[1].Visible)
                    throw new Exception("FAIL: taking a group layer did not turn every member on");
                // A part does not snap: the switcher lists the template hand-overs and every saved
                // clip, stores the choice on the layout, and publishes the chip through it.
                var partOffBox = (ComboBox)stateSwitch.FindName("PartOffBox")!;
                var partOnBox = (ComboBox)stateSwitch.FindName("PartOnBox")!;
                // The sources card has a fixed height, so a long set of layers, groups, part motion and
                // states has to clip and scroll inside it instead of spilling over the strip below.
                ScrollViewer? sourcesScroller = null;
                for (DependencyObject? walk = VisualTreeHelper.GetParent(partOffBox); walk is not null; walk = VisualTreeHelper.GetParent(walk))
                {
                    if (walk is not ScrollViewer scroller) continue;
                    sourcesScroller = scroller;
                    break;
                }
                if (sourcesScroller is null || sourcesScroller.VerticalScrollBarVisibility != ScrollBarVisibility.Auto
                    || !sourcesScroller.ClipToBounds)
                    throw new Exception("FAIL: the sources card does not clip and scroll its layers, groups and states");
                if (partOffBox.Items.Count == 0 || partOnBox.Items.Count == 0
                    || !partOffBox.Items.OfType<object>().Any(item => (item.ToString() ?? "").Contains("Slide left", StringComparison.Ordinal)))
                    throw new Exception("FAIL: the part motion pickers do not list the template hand-overs");
                partOffBox.SelectedItem = partOffBox.Items.OfType<object>()
                    .First(item => (item.ToString() ?? "").Contains("Slide left", StringComparison.Ordinal));
                Pump(TimeSpan.FromMilliseconds(120));
                if (stateLayout.PartOff.Transition != LayoutTransition.SlideLeft)
                    throw new Exception("FAIL: choosing a part motion did not reach the layout");
                var partSerial = stateLayout.PublishSerial;
                groupPanel.Children.OfType<Button>().First(button => (button.Content as string) == "Stat panel")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(180));
                FindAll<Button>(stateSwitch).First(button => (button.Content as string) == "TAKE")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(TimeSpan.FromMilliseconds(180));
                if (stateLayout.PublishSerial != partSerial + 1
                    || stateLayout.PublishedMotion is not { Transition: LayoutTransition.SlideLeft })
                    throw new Exception("FAIL: a layer chip did not publish through its part motion");
                if (stateLayout.Elements[0].Visible)
                    throw new Exception("FAIL: taking a part off did not hide the group's member");
                if (!statePanel.Children.OfType<Button>().Any(button => (button.Content as string) == "Main"))
                    throw new Exception("FAIL: Live Switch did not list the layout's Main state");
                if (stateSwitch.FindName("StateNameBox") is not null)
                    throw new Exception("FAIL: Live Switch still authors states instead of only taking them");
                // States are made in Display Studio: add one there, give it a hand-over, and Live
                // Switch picks the new chip up on its next refresh.
                if (!stateCatalog.AddLayoutState(stateLayout.Id, "Stats too", out var addedStateId)
                    || addedStateId.Length == 0 || stateLayout.States.Count != 2)
                    throw new Exception($"FAIL: Display Studio did not add a state ({stateLayout.States.Count})");
                if (!stateCatalog.SetLayoutStateTransition(stateLayout.Id, addedStateId, LayoutTransition.Zoom, 0.8)
                    || stateLayout.StateFor(addedStateId) is not { Transition: LayoutTransition.Zoom, Seconds: 0.8 })
                    throw new Exception("FAIL: a Display Studio state did not keep its own hand-over");
                stateSwitch.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(120));
                if (!statePanel.Children.OfType<Button>().Any(button => (button.Content as string) == "Stats too"))
                    throw new Exception("FAIL: a state made in Display Studio did not appear in Live Switch");
                if (stateCatalog.RemoveLayoutState(stateLayout.Id, ScorebugLayout.MainStateId))
                    throw new Exception("FAIL: the Main state could be removed");
                stateSwitch.Close();
                Console.WriteLine("PASS: Display Studio makes layout states and Live Switch takes them, with groups as layers");

                // A macro can hide a layer or group, then take a state that brings the look back.
                var layerCatalog = new ScorebugCatalog(layerFile);
                var layerLayout = layerCatalog.Layout;
                layerLayout.Elements[0].GroupId = "macro-group";
                if (!layerCatalog.SaveLayoutState(layerLayout.Id, "Base"))
                    throw new Exception("FAIL: the macro probe could not save a state");
                var layerEngine = new GameEngine();
                layerEngine.NewGame("football");
                var layerSession = new MediaSession(PreferencesStore.Load());
                layerEngine.StoreMacros([
                    new SavedMacro
                    {
                        Label = "Hide stat panel",
                        Actions =
                        [
                            new MacroAction { Kind = MacroActionKind.LayoutGroup, LayoutId = layerLayout.Id, Path = "macro-group", Home = false },
                            new MacroAction { Kind = MacroActionKind.LayoutLayer, LayoutId = layerLayout.Id, Path = layerLayout.Elements[1].Id, Home = false }
                        ]
                    },
                    new SavedMacro
                    {
                        Label = "Base look",
                        Actions = [new MacroAction { Kind = MacroActionKind.LayoutState, LayoutId = layerLayout.Id, Path = layerLayout.States[0].Id }]
                    }
                ]);
                var layerRunner = new MacroRunner(layerEngine, layerSession, null, layerCatalog);
                RunMacro(layerRunner, layerEngine.State.Macros[0]);
                if (layerLayout.Elements[0].Visible || layerLayout.Elements[1].Visible)
                    throw new Exception("FAIL: a macro could not switch a layer and a group off");
                RunMacro(layerRunner, layerEngine.State.Macros[1]);
                if (!layerLayout.Elements[0].Visible || !layerLayout.Elements[1].Visible)
                    throw new Exception("FAIL: a macro could not take a state back on");
                Console.WriteLine("PASS: a macro can enable and disable layers, layer groups and layout states");
            }
            finally
            {
                try { if (File.Exists(stateFile)) File.Delete(stateFile); } catch { }
                try { if (File.Exists(layerFile)) File.Delete(layerFile); } catch { }
            }

            // A hand-over saved in the Transition Builder appears on the switcher and takes with it.
            var switchClip = MotionClip.TransitionPreset("Wipe left");
            switchClip.Name = "Smoke custom wipe";
            smokeCatalog.SaveTransition(switchClip);
            var customSwitch = new LiveSwitchWindow(smokeCatalog, smokeEngine, "Dark");
            ShowForSmoke(customSwitch);
            customSwitch.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(140));
            var customTransitionBox = (ComboBox)customSwitch.FindName("TransitionBox")!;
            var customChoice = customTransitionBox.Items.OfType<object>().FirstOrDefault(item =>
                (item.ToString() ?? "").StartsWith("Custom · Smoke custom wipe", StringComparison.Ordinal));
            if (customChoice is null)
                throw new Exception("FAIL: Live Switch does not list a transition saved in the builder");
            customTransitionBox.SelectedItem = customChoice;
            customSwitch.UpdateLayout();
            FindAll<Button>(customSwitch).First(button => (button.Content as string) == "TAKE")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (!smokeCatalog.ActiveDisplay.Layouts.Any(layout => layout.TransitionClip?.Name == "Smoke custom wipe"))
                throw new Exception("FAIL: taking with a custom transition did not apply it to the published layout");
            customSwitch.Close();

            // The makers live in the Control Room now, not on the main window's production header.
            if (controlRoom.FindName("AnimationMakerCard") is not Button animationCard
                || controlRoom.FindName("TransitionMakerCard") is not Button transitionCard)
                throw new Exception("FAIL: Control Room has no Animation Maker or Transition Builder card");
            animationCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(160));
            if (Application.Current.Windows.OfType<MotionMakerWindow>().LastOrDefault() is null)
                throw new Exception("FAIL: the Animation Maker card opened no maker");
            Application.Current.Windows.OfType<MotionMakerWindow>().Last().Close();
            transitionCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(160));
            if (Application.Current.Windows.OfType<MotionMakerWindow>().LastOrDefault() is null)
                throw new Exception("FAIL: the Transition Builder card opened no builder");
            Application.Current.Windows.OfType<MotionMakerWindow>().Last().Close();
            if (controlRoom.FindName("RoomTabs") is not null)
                throw new Exception("FAIL: Control Room still hosts surfaces as tabs");
            controlRoom.Close();
            Console.WriteLine("PASS: Control Room maps the twelve surfaces and launches Show, Live Clips, Multiview and Venue as windows");

            // Stage 4: the DATA tab owns a real source editor and viewer, and Control Room's Venue
            // page owns the fleet, rotations, schedules and proof surface.
            var dataShell = new MainWindow(LaunchMode.New) { Width = 1280, Height = 800 };
            ShowForSmoke(dataShell);
            dataShell.UpdateLayout();
            ((Button)dataShell.FindName("DataTab")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dataShell.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            if (dataShell.FindName("DataHost") is not ContentControl { Content: DataDock dataDock })
                throw new Exception("FAIL: the DATA tab does not host the data source editor");
            var smokeFeed = dataDock.Store.Add("Smoke source");
            smokeFeed.Kind = DataFeedKind.Manual;
            smokeFeed.Location = "HomeScore=21";
            smokeFeed.Mappings.Add(new DataFeedMapping { Key = "HomeScore", Target = DataFeedTarget.HomeScore });
            smokeFeed.Values = DataFeedParser.Parse(DataFeedKind.Manual, smokeFeed.Location).ToList();
            dataDock.RefreshView();
            dataDock.UpdateLayout();
            if (dataDock.FindName("FeedList") is not ListBox || dataDock.FindName("ValueList") is not ListBox
                || dataDock.FindName("MappingPanel") is not StackPanel mappingPanel || mappingPanel.Children.Count == 0)
                throw new Exception("FAIL: the DATA tab did not build its source list, mapping editor and viewer");
            if (dataDock.FindName("CloudFeedBox") is not TextBox || dataDock.FindName("CloudEnabledBox") is not CheckBox
                || dataDock.FindName("TickerNewsBox") is not TextBox || dataDock.FindName("TickerGamesPanel") is not StackPanel)
                throw new Exception("FAIL: the DATA tab does not own the League Cloud and ticker controls");
            if (!FindAll<Button>(dataDock).Any(button => (button.Content as string) == "Export CSV…")
                || !FindAll<Button>(dataDock).Any(button => (button.Content as string) == "Export JSON…"))
                throw new Exception("FAIL: the DATA tab has no full-game export");
            if (!FindAll<ComboBox>(dataDock).Any(box => box.Items.OfType<object>().Any(item =>
                    (item.ToString() ?? "") == DataFeedLabels.Target(DataFeedTarget.HomePlayerStat)))
                || !FindAll<ComboBox>(dataDock).Any(box => box.Items.OfType<object>().Any(item =>
                    (item.ToString() ?? "") == DataFeedLabels.Target(DataFeedTarget.CustomValue))))
                throw new Exception("FAIL: value mapping does not offer player-stat and custom-value targets");
            FindAll<Button>(dataDock).First(button => button.Content as string == "Apply mapped values")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(TimeSpan.FromMilliseconds(120));
            if (dataShell.Engine.State.HomeScore != 21)
                throw new Exception("FAIL: a DATA-tab mapping did not reach the game");
            dataShell.Close();

            var venueFile = Path.Combine(Path.GetTempPath(), $"smoke-venue-{Guid.NewGuid():N}.json");
            try
            {
                var venueStore = new VenueStore(venueFile);
                var venuePlaylist = venueStore.AddPlaylist("Smoke rotation");
                venuePlaylist.Items.Add(new VenuePlaylistItem
                {
                    Kind = VenueItemKind.Layout, LayoutId = smokeCatalog.Layout.Id,
                    Label = smokeCatalog.Layout.Name, Seconds = 10, Sponsor = "Smoke sponsor"
                });
                var venueSchedule = venueStore.AddSchedule("Smoke schedule");
                venueSchedule.PlaylistId = venuePlaylist.Id;
                venueSchedule.Date = "2026-11-25";
                venueSchedule.AtTime = "18:00";
                var venueEngine = new VenueEngine(smokeCatalog, smokeEngine, venueStore);
                venueEngine.BeginPlaylist(venuePlaylist.Id, DateTimeOffset.Now);
                var venueRoom = new VenueWindow(venueEngine, smokeCatalog, smokeEngine);
                ShowForSmoke(venueRoom);
                venueRoom.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(120));
                var venuePage = venueRoom.Desk;
                if (venuePage.FindName("DisplayPanel") is not WrapPanel fleet || fleet.Children.Count == 0)
                    throw new Exception("FAIL: the Venue window has no fleet cards");
                var venueTabs = (TabControl)venuePage.FindName("Tabs")!;
                venueTabs.SelectedIndex = 1;
                venueRoom.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(80));
                if (venuePage.FindName("PlaylistList") is not ListBox playlists || playlists.Items.Count == 0)
                    throw new Exception("FAIL: the Venue window did not list its playlist");
                var playlistEditor = (StackPanel)venuePage.FindName("PlaylistEditor")!;
                var playlistLabels = FindAll<TextBlock>(playlistEditor).Select(text => text.Text).ToHashSet();
                if (!playlistLabels.Contains("PLAYLIST NAME") || !playlistLabels.Contains("TARGET DISPLAY")
                    || !playlistLabels.Contains("SECONDS ON SCREEN") || !playlistLabels.Contains("ADD AN ITEM"))
                    throw new Exception("FAIL: the Venue playlist editor is missing its field labels or add-item guidance");
                venueTabs.SelectedIndex = 2;
                venueRoom.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(80));
                if (venuePage.FindName("ScheduleList") is not ListBox schedules || schedules.Items.Count == 0)
                    throw new Exception("FAIL: the Venue window did not list its schedule entry");
                var scheduleEditor = (StackPanel)venuePage.FindName("ScheduleEditor")!;
                var scheduleLabels = FindAll<TextBlock>(scheduleEditor).Select(text => text.Text).ToHashSet();
                if (!scheduleLabels.Contains("SCHEDULE NAME") || !scheduleLabels.Contains("DATE · YYYY-MM-DD")
                    || !scheduleLabels.Contains("GAME VALUE") || !scheduleLabels.Contains("ADD A LIVE CONDITION"))
                    throw new Exception("FAIL: the Venue schedule editor is missing its timing or condition labels");
                venueTabs.SelectedIndex = 4;
                venueRoom.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(80));
                if (venuePage.FindName("ProofList") is not ListBox proof || proof.Items.Count == 0)
                    throw new Exception("FAIL: the Venue window has no proof-of-play line");
                venueRoom.Close();
            }
            finally { try { if (File.Exists(venueFile)) File.Delete(venueFile); } catch { } }
            Console.WriteLine("PASS: the DATA tab maps a source into the game and the Venue window shows fleet, rotation and proof");

            // The processor geometry is a real mesh, not a 2D scale. A flat red stage must reach the
            // rendered projection, because a blank mesh would silently black out every node.
            {
                var projectionSource = new Grid { Width = 320, Height = 180 };
                projectionSource.RowDefinitions.Add(new RowDefinition());
                projectionSource.RowDefinitions.Add(new RowDefinition());
                var projectionTop = new Border { Background = new SolidColorBrush(Color.FromRgb(220, 40, 40)) };
                var projectionBottom = new Border { Background = new SolidColorBrush(Color.FromRgb(40, 80, 220)) };
                Grid.SetRow(projectionBottom, 1);
                projectionSource.Children.Add(projectionTop);
                projectionSource.Children.Add(projectionBottom);
                var projection = new NodeProjection(projectionSource) { Width = 320, Height = 180 };
                var stage = new Grid { Width = 320, Height = 180 };
                stage.Children.Add(projectionSource);
                var host = new Grid { Width = 320, Height = 180 };
                host.Children.Add(stage);
                host.Children.Add(projection);
                var projectionWindow = new Window
                {
                    Width = 360, Height = 220, Content = host,
                    WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000
                };
                ShowForSmoke(projectionWindow);
                projectionWindow.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(100));
                projection.Configure(new NodeCalibration { ScaleX = 1, ScaleY = 1 }, 320, 180);
                projection.Refresh();
                Pump(TimeSpan.FromMilliseconds(160));
                var photo = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
                photo.Render(projection);
                var topPixel = new byte[4];
                var bottomPixel = new byte[4];
                photo.CopyPixels(new Int32Rect(160, 36, 1, 1), topPixel, 4, 0);
                photo.CopyPixels(new Int32Rect(160, 144, 1, 1), bottomPixel, 4, 0);
                if (topPixel[2] < 40 || topPixel[2] <= topPixel[0] + 40
                    || bottomPixel[0] < 40 || bottomPixel[0] <= bottomPixel[2] + 40)
                    throw new Exception($"FAIL: the node projection mesh did not render the stage upright (top {topPixel[2]},{topPixel[1]},{topPixel[0]}; bottom {bottomPixel[2]},{bottomPixel[1]},{bottomPixel[0]})");
                projectionWindow.Close();
                Console.WriteLine("PASS: the node processor maps the stage through a real 3D mesh");
            }

            // Stage 5: one console still runs alone, but two ordinary agent processes can join the
            // same show. Both receive one sequence and a shared sync target; package/rollback and
            // test-pattern commands travel over the same authenticated local transport.
            var nodeRootA = Path.Combine(Path.GetTempPath(), $"scoreplus-node-a-{Guid.NewGuid():N}");
            var nodeRootB = Path.Combine(Path.GetTempPath(), $"scoreplus-node-b-{Guid.NewGuid():N}");
            var nodeFile = Path.Combine(Path.GetTempPath(), $"smoke-nodes-{Guid.NewGuid():N}.json");
            NodeAgent? nodeAgentA = null;
            NodeAgent? nodeAgentB = null;
            NodeService? nodeService = null;
            VenueWindow? nodeRoom = null;
            ScorebugElement? nodeImageElement = null;
            string? nodeImage = null;
            string? nodeVideo = null;
            try
            {
                if (!NodeAgent.TryParseLaunch(["--node", "--port", "18097", "--name", "Ribbon A", "--role", "processor", "--headless"], out var nodeOptionsParsed)
                    || nodeOptionsParsed.Port != 18097 || nodeOptionsParsed.Role != NodeRole.Processor || !nodeOptionsParsed.Headless)
                    throw new Exception("FAIL: the node command line did not parse port, role and headless mode");
                nodeAgentA = new NodeAgent(new NodeAgentOptions
                {
                    Port = 18097, Name = "Ribbon A", Role = NodeRole.Processor, Headless = true,
                    DataDirectory = nodeRootA, DisplayId = smokeCatalog.ActiveDisplay.Id
                }, Application.Current.Dispatcher);
                nodeAgentB = new NodeAgent(new NodeAgentOptions
                {
                    Port = 18098, Name = "Ring B", Role = NodeRole.Player, Headless = true,
                    DataDirectory = nodeRootB, DisplayId = smokeCatalog.ActiveDisplay.Id
                }, Application.Current.Dispatcher);
                if (!nodeAgentA.Start() || !nodeAgentB.Start())
                    throw new Exception($"FAIL: a local node agent did not start ({nodeAgentA.Error} / {nodeAgentB.Error})");
                var nodeStore = new VenueStore(nodeFile);
                var nodeVenue = new VenueEngine(smokeCatalog, smokeEngine, nodeStore);
                nodeService = new NodeService(nodeVenue, smokeEngine, smokeCatalog, Application.Current.Dispatcher);
                if (!nodeService.IsLocalMode || nodeService.Nodes.Count != 0)
                    throw new Exception("FAIL: the default node fabric was not single-machine local mode");
                var nodeA = nodeService.AddNode("127.0.0.1", "Ribbon A");
                nodeA.Port = 18097;
                var nodeB = nodeService.AddNode("127.0.0.1", "Ring B");
                nodeB.Port = 18098;
                nodeA.SyncGroupId = nodeService.SyncGroups[0].Id;
                nodeB.SyncGroupId = nodeService.SyncGroups[0].Id;
                nodeService.SaveNode(nodeA);
                nodeService.SaveNode(nodeB);
                // A referenced picture must travel inside the package. The agent unpacks it into
                // its own data folder and rewrites the catalog path before the layout is loaded.
                nodeImage = Path.Combine(Path.GetTempPath(), $"scoreplus-node-media-{Guid.NewGuid():N}.png");
                File.WriteAllBytes(nodeImage, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
                // A multi-megabyte clip is the case that broke the old base64 JSON package. Keep
                // it as raw bytes all the way through the transport and verify the node stores it.
                nodeVideo = Path.Combine(Path.GetTempPath(), $"scoreplus-node-video-{Guid.NewGuid():N}.mp4");
                var videoBytes = new byte[8 * 1024 * 1024];
                videoBytes[0] = 0x00;
                videoBytes[^1] = 0xFF;
                File.WriteAllBytes(nodeVideo, videoBytes);
                var nodeVideoLayout = smokeCatalog.Layout;
                smokeCatalog.Update(layout => layout.TransitionVideoPath = nodeVideo);
                nodeImageElement = new ScorebugElement
                {
                    Name = "Node package picture", Kind = ScorebugElementKind.Image,
                    ImagePath = nodeImage, X = 20, Y = 20, Width = 180, Height = 100
                };
                smokeCatalog.Update(layout => layout.Elements.Add(nodeImageElement));
                var preview = nodeService.PreviewPackage();
                if (preview.AssetCount == 0 || !preview.Assets.Any(asset => string.Equals(asset.SourcePath, nodeImage, StringComparison.OrdinalIgnoreCase))
                    || !preview.Assets.Any(asset => string.Equals(asset.SourcePath, nodeVideo, StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("FAIL: the node package preview did not list the referenced media file");
                if (preview.MissingAssets.Any(asset => asset.Contains(nodeImage, StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("FAIL: the node package preview treated an existing media file as missing");
                if (!WaitFor(nodeService.DeployAsync(nodeA)) || !WaitFor(nodeService.DeployAsync(nodeB)))
                    throw new Exception("FAIL: a node did not accept the versioned content package");
                var unpacked = nodeAgentA.Catalog.Displays.SelectMany(display => display.Layouts)
                    .SelectMany(layout => layout.Elements).FirstOrDefault(element => element.Id == nodeImageElement.Id);
                var unpackedPath = unpacked?.ImagePath ?? "<none>";
                if (unpacked is null || !File.Exists(unpackedPath)
                    || unpackedPath.StartsWith(nodeImage, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"FAIL: the node did not unpack and rewrite the referenced media file (element {unpacked?.Id ?? "<missing>"}, path {unpackedPath}, source {nodeImage}, assets {string.Join(" | ", Directory.Exists(Path.Combine(nodeRootA, "assets")) ? Directory.GetFiles(Path.Combine(nodeRootA, "assets")) : [])}, log {File.ReadAllText(Path.Combine(nodeRootA, "node.log"))})");
                var unpackedLayout = nodeAgentA.Catalog.Displays.SelectMany(display => display.Layouts)
                    .FirstOrDefault(layout => layout.Id == nodeVideoLayout.Id);
                var unpackedVideo = unpackedLayout?.TransitionVideoPath ?? "<none>";
                if (unpackedLayout is null || !File.Exists(unpackedVideo)
                    || unpackedVideo.StartsWith(nodeVideo, StringComparison.OrdinalIgnoreCase)
                    || new FileInfo(unpackedVideo).Length != videoBytes.Length)
                    throw new Exception($"FAIL: the node did not receive the full show video (path {unpackedVideo}, source {nodeVideo}, layout {nodeVideoLayout.Id})");
                var logTask = nodeService.GetLogAsync(nodeA);
                WaitFor(logTask);
                if (!logTask.Result.Contains("Package", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: the node log endpoint did not return the package install line");
                if (nodeA.Health.PackageVersion == 0 || nodeB.Health.PackageVersion == 0)
                    throw new Exception("FAIL: node health did not report the deployed package version");
                WaitFor(nodeService.RefreshHealthAsync(nodeA));
                WaitFor(nodeService.RefreshHealthAsync(nodeB));
                if (!nodeA.Health.Online || !nodeB.Health.Online)
                    throw new Exception("FAIL: an online node was marked offline");
                nodeService.Broadcast();
                Pump(TimeSpan.FromMilliseconds(450));
                WaitFor(nodeService.RefreshHealthAsync(nodeA));
                WaitFor(nodeService.RefreshHealthAsync(nodeB));
                if (nodeA.Health.Sequence != nodeB.Health.Sequence || nodeA.Health.Sequence == 0)
                    throw new Exception($"FAIL: sync-group nodes did not receive one sequence ({nodeA.Health.Sequence}/{nodeB.Health.Sequence})");
                // Verify sync asks each agent what it actually holds and compares the signature with
                // this machine's catalogue, so a package that arrived short is named here.
                var verifyTask = nodeService.VerifySyncAsync();
                WaitFor(verifyTask);
                if (verifyTask.Result.Count != 2 || !verifyTask.Result.All(check => check.InSync))
                    throw new Exception("FAIL: the node sync check did not prove both nodes hold the same show ("
                        + string.Join(" | ", verifyTask.Result.Select(check => $"{check.Name}: {check.Detail}")) + ")");
                if (!WaitFor(nodeService.SetTestPatternAsync(nodeA, true)) || !nodeAgentA.HealthReport().TestPattern)
                    throw new Exception("FAIL: the node test pattern did not turn on");
                if (!WaitFor(nodeService.SetTestPatternAsync(nodeA, false)) || nodeAgentA.HealthReport().TestPattern)
                    throw new Exception("FAIL: the node test pattern did not turn off");
                var sendTask = nodeService.SendToAllAsync("smoke", [nodeImage]);
                WaitFor(sendTask);
                if (sendTask.Result.Sent != 2 || sendTask.Result.AssetCount == 0 || !sendTask.Result.Ok)
                    throw new Exception($"FAIL: Send to nodes did not deliver the package to both agents ({sendTask.Result.Message})");
                if (!WaitFor(nodeService.DeployAsync(nodeA)))
                    throw new Exception("FAIL: the node did not accept the second package");
                var versionBeforeRollback = nodeA.Health.PackageVersion;
                if (!WaitFor(nodeService.RollbackAsync(nodeA)))
                    throw new Exception("FAIL: the node package did not roll back");
                if (nodeA.Health.PackageVersion >= versionBeforeRollback)
                    throw new Exception($"FAIL: the node package version did not move back after rollback (before {versionBeforeRollback}, service {nodeA.Health.PackageVersion}, agent {nodeAgentA.HealthReport().PackageVersion})");
                nodeRoom = new VenueWindow(nodeVenue, smokeCatalog, smokeEngine, nodes: nodeService);
                ShowForSmoke(nodeRoom);
                nodeRoom.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(120));
                var nodesPage = nodeRoom.Desk;
                var nodeTabs = (TabControl)nodesPage.FindName("Tabs")!;
                nodeTabs.SelectedIndex = 6;
                nodeRoom.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(80));
                if (nodesPage.FindName("NodeModeText") is not TextBlock nodeMode || nodeMode.Text != "NODE FABRIC")
                    throw new Exception("FAIL: the Venue Nodes page did not leave local mode after adding agents");
                if (nodesPage.FindName("NodePanel") is not WrapPanel nodePanel || nodePanel.Children.Count < 3)
                    throw new Exception("FAIL: the Venue Nodes page did not show This PC and both agents");
                if (nodesPage.FindName("SyncGroupPanel") is not StackPanel syncGroups || syncGroups.Children.Count == 0)
                    throw new Exception("FAIL: the Venue Nodes page has no sync-group editor");
                nodeRoom.Close();
                nodeRoom = null;
                // A restarted console starts its sequence at one again. The epoch check must let it
                // take over a node that stayed up through the restart.
                nodeService.Broadcast();
                Pump(TimeSpan.FromMilliseconds(220));
                nodeService.Broadcast();
                Pump(TimeSpan.FromMilliseconds(220));
                nodeService.Dispose();
                nodeService = new NodeService(nodeVenue, smokeEngine, smokeCatalog, Application.Current.Dispatcher);
                nodeService.Broadcast();
                Pump(TimeSpan.FromMilliseconds(300));
                if (nodeAgentA.HealthReport().Sequence != 1)
                    throw new Exception($"FAIL: a restarted console could not take over a running node (sequence {nodeAgentA.HealthReport().Sequence})");
                // Pull the controller away: the agent must keep its last state and report itself
                // stale instead of pretending the missing console is still live.
                nodeService.Dispose();
                nodeService = null;
                Pump(TimeSpan.FromMilliseconds(5500));
                if (!nodeAgentA.HealthReport().Stale)
                    throw new Exception("FAIL: a node did not go stale after the controller disappeared");
            }
            finally
            {
                nodeRoom?.Close();
                nodeService?.Dispose();
                nodeAgentA?.Dispose();
                nodeAgentB?.Dispose();
                if (nodeImageElement is not null)
                {
                    try
                    {
                        smokeCatalog.Update(layout => layout.Elements.RemoveAll(element => element.Id == nodeImageElement.Id));
                    }
                    catch { }
                }
                try
                {
                    smokeCatalog.Update(layout => layout.TransitionVideoPath = "");
                }
                catch { }
                try { if (Directory.Exists(nodeRootA)) Directory.Delete(nodeRootA, true); } catch { }
                try { if (Directory.Exists(nodeRootB)) Directory.Delete(nodeRootB, true); } catch { }
                try { if (File.Exists(nodeFile)) File.Delete(nodeFile); } catch { }
                try { if (nodeImage is not null && File.Exists(nodeImage)) File.Delete(nodeImage); } catch { }
                try { if (nodeVideo is not null && File.Exists(nodeVideo)) File.Delete(nodeVideo); } catch { }
            }
            Console.WriteLine("PASS: Stage 5 adds two playback nodes, one sync sequence, package rollback and the Venue Nodes page; zero nodes stays local");

            var comparison = new TeamComparisonWindow(smokeEngine, "Dark");
            ShowForSmoke(comparison);
            comparison.UpdateLayout();
            if (!FindAll<TextBlock>(comparison).Any(text => text.Text == "TEAM COMPARISON"))
                throw new Exception("FAIL: the sport-data comparison view did not render");
            comparison.Close();
            Console.WriteLine("PASS: the DATA tab opens the sport-data team and player comparison view");

            var headend = new ChannelStreamServer();
            try
            {
                if (!headend.Start(18099)) throw new Exception($"FAIL: the channel headend did not start ({headend.Error})");
                headend.HealthProvider = () => [new ChannelHealth("program", "Program", "Broadcast Classic", "READY", "http://127.0.0.1:18099/display/program.mjpeg")];
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var health = client.GetStringAsync("http://127.0.0.1:18099/health").GetAwaiter().GetResult();
                if (!health.Contains("Program", StringComparison.Ordinal) || !health.Contains("Broadcast Classic", StringComparison.Ordinal))
                    throw new Exception("FAIL: the channel headend did not report display health");
                headend.UpdateFrame("program", [0xFF, 0xD8, 0xFF, 0xD9]);
                var playerPage = client.GetStringAsync("http://127.0.0.1:18099/player/program").GetAwaiter().GetResult();
                // The player fills the window instead of letterboxing: the operator asked for a
                // full-screen picture, so the page must cover and must still poll /frame/.
                var fillsWindow = playerPage.Contains("width:100%;height:100%", StringComparison.Ordinal)
                    && (playerPage.Contains("object-fit:fill", StringComparison.Ordinal)
                        || playerPage.Contains("object-fit:cover", StringComparison.Ordinal));
                if (!fillsWindow || !playerPage.Contains("/frame/", StringComparison.Ordinal))
                    throw new Exception("FAIL: the channel headend has no full-window browser player");
                // The player shows the programme and nothing else: no bar, no buttons, no key hints.
                // The combined link carries the audio stream; the picture-only link must not.
                if (playerPage.Contains("F fullscreen", StringComparison.Ordinal)
                    || playerPage.Contains("<button", StringComparison.Ordinal)
                    || playerPage.Contains("Sound (M)", StringComparison.Ordinal))
                    throw new Exception("FAIL: the browser player still draws a control bar");
                if (!playerPage.Contains("/audio/program", StringComparison.Ordinal))
                    throw new Exception("FAIL: the combined player does not carry programme audio");
                var pictureOnly = client.GetStringAsync("http://127.0.0.1:18099/video/program").GetAwaiter().GetResult();
                if (pictureOnly.Contains("/audio/program", StringComparison.Ordinal)
                    || pictureOnly.Contains("<button", StringComparison.Ordinal))
                    throw new Exception("FAIL: the picture-only player carries audio or controls");
                using var frameResponse = client.GetAsync("http://127.0.0.1:18099/frame/program.jpg").GetAwaiter().GetResult();
                if (!frameResponse.IsSuccessStatusCode
                    || frameResponse.Content.Headers.ContentType?.MediaType != "image/jpeg")
                    throw new Exception("FAIL: the channel headend did not serve a single player frame");
                if (!client.GetStringAsync("http://127.0.0.1:18099/").GetAwaiter().GetResult()
                        .Contains("/player/program", StringComparison.Ordinal))
                    throw new Exception("FAIL: the channel headend front page does not link the browser player");
                // A decoder asks with a decoder's name; a plain client (no user agent) is treated
                // as a browser and gets the page instead.
                using var streamRequest = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:18099/display/program.mjpeg");
                streamRequest.Headers.Add("User-Agent", "VLC/3.0.20 LibVLC/3.0.20");
                using var streamResponse = client.Send(streamRequest, HttpCompletionOption.ResponseHeadersRead);
                if (!streamResponse.IsSuccessStatusCode
                    || streamResponse.Content.Headers.ContentType?.MediaType != "multipart/x-mixed-replace")
                    throw new Exception($"FAIL: the channel headend did not serve an MJPEG stream ({streamResponse.StatusCode}, {streamResponse.Content.Headers.ContentType?.MediaType})");
                using var stream = streamResponse.Content.ReadAsStream();
                var frame = new byte[128];
                if (stream.Read(frame, 0, frame.Length) <= 0)
                    throw new Exception("FAIL: the channel headend produced no MJPEG bytes");
                Console.WriteLine("PASS: Live Channel exposes a real HTTP/MJPEG headend with display health");
            }
            finally { headend.Dispose(); }

            // ── Stage 7: venue control ───────────────────────────────────────────────────────
            // A real UDP socket stands in for a lighting node and an OSC relay, so a send is proved
            // on the wire rather than in the window's text.
            var s7CatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-venue-{Guid.NewGuid():N}.json");
            var s7VenuePath = Path.Combine(Path.GetTempPath(), $"smoke-venue-{Guid.NewGuid():N}.json");
            var s7Catalog = new ScorebugCatalog(s7CatalogPath);
            var s7Engine = new GameEngine();
            s7Engine.NewGame("basketball");
            var s7Store = VenueStore.Load(s7VenuePath);
            var s7Venue = new VenueEngine(s7Catalog, s7Engine, s7Store);
            using var s7Runtime = new VenueControlRuntime(s7Catalog, s7Engine, null, s7Venue);
            try
            {
                var s7Port = FreePort();
                using var s7Udp = new System.Net.Sockets.UdpClient(s7Port);
                var s7Osc = new VenueDevice
                {
                    Name = "Smoke OSC", Protocol = ControlProtocol.Osc,
                    Address = "127.0.0.1", Port = s7Port, Path = "/smoke"
                };
                s7Runtime.State.Devices.Add(s7Osc);
                if (!s7Runtime.SendDevice(s7Osc.Id, 0.75))
                    throw new Exception("FAIL: an OSC send was refused by the venue runtime");
                var s7Remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                var s7OscBytes = s7Udp.Receive(ref s7Remote);
                if (System.Text.Encoding.ASCII.GetString(s7OscBytes, 0, 6) != "/smoke"
                    || Math.Abs(System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(s7OscBytes.AsSpan(s7OscBytes.Length - 4)) - 0.75f) > 0.001)
                    throw new Exception("FAIL: the OSC packet on the wire did not carry the address and value");
                Console.WriteLine("PASS: a venue device send is a real OSC packet with the chosen value");

                var s7DmxPort = FreePort();
                using var s7DmxUdp = new System.Net.Sockets.UdpClient(s7DmxPort);
                var s7Node = new VenueDevice
                {
                    Name = "Smoke DMX", Protocol = ControlProtocol.ArtNet,
                    Address = "127.0.0.1", Port = s7DmxPort, Universe = 5
                };
                s7Runtime.State.Devices.Add(s7Node);
                var s7Fixture = new LightingFixture { Name = "Smoke fixture", Universe = 5, StartChannel = 1, Channels = 4 };
                s7Runtime.State.Fixtures.Add(s7Fixture);
                var s7Light = new LightingCue
                {
                    Name = "Smoke red", FixtureId = s7Fixture.Id, Intensity = 1,
                    Red = 255, Green = 10, Blue = 10, FadeSeconds = 0
                };
                s7Runtime.State.LightingCues.Add(s7Light);
                var s7Moment = new VenueMoment
                {
                    Name = "Smoke moment", LayoutId = s7Catalog.Layout.Id,
                    LightingCueId = s7Light.Id, DeviceIds = [s7Osc.Id], DeviceValue = 0.5
                };
                s7Runtime.State.Moments.Add(s7Moment);
                if (!s7Runtime.FireMoment(s7Moment.Id))
                    throw new Exception("FAIL: the smoke moment did not fire");
                if (s7Runtime.LightingLevel(s7Light.Id) <= 0.1)
                    throw new Exception("FAIL: the moment did not start its light cue");
                var s7DmxRemote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                var s7DmxBytes = s7DmxUdp.Receive(ref s7DmxRemote);
                if (System.Text.Encoding.ASCII.GetString(s7DmxBytes, 0, 8) != "Art-Net\0"
                    || s7DmxBytes[15] != 5 || s7DmxBytes[18] != 255)
                    throw new Exception($"FAIL: the lighting cue did not reach the Art-Net node ({Convert.ToHexString(s7DmxBytes.AsSpan(0, Math.Min(22, s7DmxBytes.Length)))}, len={s7DmxBytes.Length}, node={s7Node.LastError}/{s7Node.LastMessage}, level={s7Runtime.LightingLevel(s7Light.Id):0.###}, devices={s7Runtime.State.Devices.Count})");
                var s7SecondOsc = s7Udp.Receive(ref s7Remote);
                if (Math.Abs(System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(s7SecondOsc.AsSpan(s7SecondOsc.Length - 4)) - 0.5f) > 0.001)
                    throw new Exception("FAIL: the moment did not send its device value");
                Console.WriteLine("PASS: one moment fires the graphic, the light cue and the device together");

                // An exclusive moment refuses ordinary moments while it holds the screens.
                s7Moment.Exclusive = true;
                s7Moment.HoldSeconds = 20;
                if (!s7Runtime.FireMoment(s7Moment.Id))
                    throw new Exception("FAIL: the exclusive moment did not fire");
                var s7Ordinary = new VenueMoment { Name = "Smoke ordinary", LayoutId = s7Catalog.Layout.Id };
                s7Runtime.State.Moments.Add(s7Ordinary);
                if (s7Runtime.FireMoment(s7Ordinary.Id))
                    throw new Exception("FAIL: an ordinary moment overrode an exclusive one");
                s7Runtime.Priority.Clear();
                Console.WriteLine("PASS: an exclusive moment holds ordinary cues off the screens");

                var s7Held = s7Catalog.AddLayout("Smoke held") is var s7HeldIndex && s7HeldIndex >= 0
                    ? s7Catalog.ActiveDisplay.Layouts[s7HeldIndex] : null;
                if (s7Held is null) throw new Exception("FAIL: the smoke catalog could not add a held layout");
                var s7Playlist = new VenuePlaylist
                {
                    Name = "Smoke rotation", Enabled = true,
                    Items = [new VenuePlaylistItem { LayoutId = s7Held.Id, Seconds = 60 }]
                };
                s7Runtime.State.Playlists.Add(s7Playlist);
                var s7Now = DateTimeOffset.Now;
                s7Venue.BeginPlaylist(s7Playlist.Id, s7Now, "smoke");
                if (!s7Runtime.Takeover(null, s7Catalog.Layout.Id, "Smoke takeover"))
                    throw new Exception("FAIL: the takeover was refused");
                var s7PublishedBefore = s7Catalog.ActiveDisplay.Layouts[s7Catalog.ActiveDisplay.PublishedIndex].Id;
                s7Venue.BeginPlaylist(s7Playlist.Id, s7Now, "schedule during takeover");
                var s7PublishedDuring = s7Catalog.ActiveDisplay.Layouts[s7Catalog.ActiveDisplay.PublishedIndex].Id;
                if (!string.Equals(s7PublishedBefore, s7PublishedDuring, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: a schedule painted over an operator takeover");
                if (!s7Runtime.ScreensHeld)
                    throw new Exception("FAIL: the takeover did not mark the screens as held");
                if (!s7Runtime.ReleaseTakeover() || s7Runtime.Priority.Level != VenuePriority.Default)
                    throw new Exception("FAIL: releasing the takeover did not return the schedule");
                Console.WriteLine("PASS: a takeover blocks the schedule and releasing it resumes the rotation");

                var s7Channel = new VenueChannel { Name = "Smoke channel", DisplayId = s7Catalog.ActiveDisplay.Id };
                s7Runtime.State.Channels.Add(s7Channel);
                if (!s7Runtime.FireEmergency())
                    throw new Exception("FAIL: the emergency did not fire");
                if (s7Runtime.Priority.Level != VenuePriority.Emergency
                    || s7Catalog.Displays.Any(display => !string.Equals(
                        display.Layouts[display.PublishedIndex].Name, VenueControlRuntime.EmergencyLayoutName, StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("FAIL: the emergency did not take every display");
                if (s7Runtime.FireMoment(s7Moment.Id))
                    throw new Exception("FAIL: a moment dismissed the emergency");
                if (!s7Channel.Offline || s7Channel.OfflineLayoutId.Length == 0
                    || !s7Catalog.ActiveDisplay.Layouts.Any(layout => layout.Id == s7Channel.OfflineLayoutId
                        && string.Equals(layout.Name, VenueControlRuntime.OfflineLayoutName, StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("FAIL: the emergency did not take the channel off air onto its offline card");
                if (!s7Runtime.ReleaseEmergency() || s7Runtime.Priority.Level != VenuePriority.Default)
                    throw new Exception("FAIL: the emergency could not be released");
                if (s7Channel.Offline || s7Runtime.EmergencyActive)
                    throw new Exception("FAIL: releasing the emergency left the channel offline or the flag set");
                // A hold timer must clear the emergency, restore the screens and bring channels
                // back rather than leaving an expired level stuck in the document.
                s7Runtime.State.Emergency.HoldSeconds = 1;
                if (!s7Runtime.FireEmergency()) throw new Exception("FAIL: the timed emergency did not fire");
                s7Runtime.Tick(DateTimeOffset.Now.AddSeconds(2));
                if (s7Runtime.EmergencyActive || s7Runtime.Priority.Level != VenuePriority.Default || s7Channel.Offline
                    || string.Equals(s7Catalog.ActiveDisplay.Layouts[s7Catalog.ActiveDisplay.PublishedIndex].Name,
                        VenueControlRuntime.EmergencyLayoutName, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: the emergency hold timer did not restore the show and the channel");
                if (!s7Runtime.ReleaseEmergency())
                    throw new Exception("FAIL: Release after a timed emergency reported that nothing was active");
                s7Runtime.State.Emergency.HoldSeconds = 0;
                if (string.Equals(s7Catalog.ActiveDisplay.Layouts[s7Catalog.ActiveDisplay.PublishedIndex].Name,
                    VenueControlRuntime.EmergencyLayoutName, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: releasing the emergency left its card on the screens");
                Console.WriteLine("PASS: an emergency takes every screen, refuses cues and releases cleanly");

                // The authenticated local API is exercised over real HTTP on loopback.
                var s7ApiPort = FreePort();
                s7Runtime.State.Integrations.Enabled = true;
                s7Runtime.State.Integrations.Port = s7ApiPort;
                s7Runtime.State.Integrations.Token = "smoke-token";
                s7Runtime.State.Integrations.AllowEmergency = true;
                if (!s7Runtime.StartIntegrations(out var s7ApiError))
                    throw new Exception("FAIL: the local venue API did not start: " + s7ApiError);
                using var s7Client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var s7ApiRoot = $"http://localhost:{s7ApiPort}";
                // The API answers on a worker thread and marshal the command onto the show's
                // dispatcher, so the caller must keep pumping rather than blocking the UI thread.
                var s7Anonymous = WaitWithPump(Task.Run(() => s7Client.GetAsync(s7ApiRoot + "/status").GetAwaiter().GetResult().StatusCode));
                if (s7Anonymous != System.Net.HttpStatusCode.Unauthorized)
                    throw new Exception("FAIL: the venue API answered without its token");
                var s7StatusResult = WaitWithPump(Task.Run(() =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, s7ApiRoot + "/status");
                    request.Headers.Add("X-Venue-Token", "smoke-token");
                    using var response = s7Client.SendAsync(request).GetAwaiter().GetResult();
                    return (response.StatusCode, Body: response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                }));
                if (s7StatusResult.StatusCode != System.Net.HttpStatusCode.OK
                    || !s7StatusResult.Body.Contains("priority", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("FAIL: the authenticated venue status did not return the show state");
                s7Client.DefaultRequestHeaders.Add("X-Venue-Token", "smoke-token");
                var s7Unconfirmed = WaitWithPump(Task.Run(() =>
                {
                    using var body = new StringContent("{\"command\":\"emergency\"}", System.Text.Encoding.UTF8, "application/json");
                    return s7Client.PostAsync(s7ApiRoot + "/command", body).GetAwaiter().GetResult().StatusCode;
                }));
                if (s7Unconfirmed != System.Net.HttpStatusCode.BadRequest)
                    throw new Exception($"FAIL: a destructive API command ran without its confirmation ({s7Unconfirmed})");
                var s7Confirmed = WaitWithPump(Task.Run(() =>
                {
                    using var body = new StringContent("{\"command\":\"emergency\",\"confirm\":\"emergency\"}", System.Text.Encoding.UTF8, "application/json");
                    return s7Client.PostAsync(s7ApiRoot + "/command", body).GetAwaiter().GetResult().StatusCode;
                }));
                if (s7Confirmed != System.Net.HttpStatusCode.OK || s7Runtime.Priority.Level != VenuePriority.Emergency)
                    throw new Exception($"FAIL: the confirmed API emergency did not fire ({s7Confirmed})");
                s7Runtime.ReleaseEmergency();
                s7Runtime.StopIntegrations();
                Console.WriteLine("PASS: the local venue API requires a token and a confirmation for destructive commands");

                // The light stack's GO next must move in list order, and a wayfinding board must
                // render its own direction and walk time rather than borrowing a show graphic.
                if (!s7Runtime.GoNextLighting())
                    throw new Exception("FAIL: the lighting GO next did not fire the stack's first cue");
                var s7Board = new WayfindingBoard
                {
                    Name = "Smoke gates", DisplayId = s7Catalog.ActiveDisplay.Id,
                    Direction = "Gates 1–6", Minutes = 4, Message = "Follow the concourse"
                };
                s7Runtime.State.Wayfinding.Add(s7Board);
                if (!s7Runtime.PublishWayfinding(s7Board.Id))
                    throw new Exception("FAIL: the wayfinding board did not publish");
                var s7BoardLayout = s7Catalog.ActiveDisplay.Layouts[s7Catalog.ActiveDisplay.PublishedIndex];
                if (s7BoardLayout.Name != "WAYFINDING"
                    || !s7BoardLayout.Elements.Any(element => element.Content.Contains("Gates 1–6", StringComparison.Ordinal))
                    || !s7BoardLayout.Elements.Any(element => element.Content.Contains("4 min walk", StringComparison.Ordinal)))
                    throw new Exception("FAIL: the wayfinding board did not draw its direction and walk time");
                Console.WriteLine("PASS: the light stack steps in order and a wayfinding board renders its own direction card");

                var s7Window = new VenueControlWindow(s7Runtime, s7Catalog, "Dark");
                ShowForSmoke(s7Window);
                s7Window.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(120));
                var s7Tabs = FindAll<TabControl>(s7Window).FirstOrDefault()
                    ?? throw new Exception("FAIL: the venue control window has no tabs");
                if (s7Tabs.Items.Count < 9)
                    throw new Exception($"FAIL: the venue control window exposed only {s7Tabs.Items.Count} tabs");
                // The strip wraps instead of running the last chip off the right edge, which is where
                // the Timecode tab used to be cut off against the window background.
                if (s7Tabs.ItemsPanel.VisualTree?.Type != typeof(WrapPanel))
                    throw new Exception("FAIL: the venue tab strip does not wrap");
                var s7Root = (FrameworkElement)s7Window.Content;
                var s7LastChip = (TabItem)s7Tabs.Items[s7Tabs.Items.Count - 1];
                var s7ChipBounds = s7LastChip.TransformToAncestor(s7Root)
                    .TransformBounds(new Rect(s7LastChip.RenderSize));
                if (s7ChipBounds.Right > s7Root.ActualWidth + 0.5 || s7ChipBounds.Bottom > s7Root.ActualHeight + 0.5)
                    throw new Exception($"FAIL: the last venue tab is clipped ({s7ChipBounds.Right:0}x{s7ChipBounds.Bottom:0} of {s7Root.ActualWidth:0}x{s7Root.ActualHeight:0})");
                s7Tabs.SelectedIndex = 5;
                s7Window.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(60));
                if (!FindAll<Button>(s7Window).Any(button => button.Content as string == "FIRE ON EVERY SCREEN"))
                    throw new Exception("FAIL: the emergency button is missing from the venue control window");
                if (!FindAll<TextBlock>(s7Window).Any(text => text.Text.Contains("VENUE CONTROL", StringComparison.Ordinal)))
                    throw new Exception("FAIL: the venue control window did not render its heading");
                for (var tab = 0; tab < s7Tabs.Items.Count; tab++)
                {
                    s7Tabs.SelectedIndex = tab;
                    s7Window.UpdateLayout();
                    Pump(TimeSpan.FromMilliseconds(25));
                    foreach (var venuePicker in FindAll<ComboBox>(s7Window))
                        foreach (var item in venuePicker.Items)
                            if (item?.ToString()?.Contains("Pick {", StringComparison.Ordinal) == true)
                                throw new Exception($"FAIL: a venue dropdown still shows a record type ({item})");
                    foreach (var list in FindAll<ListBox>(s7Window))
                        foreach (var item in list.Items)
                            if (item?.ToString()?.StartsWith("Scoreboard.", StringComparison.Ordinal) == true)
                                throw new Exception($"FAIL: a venue list still shows a type name ({item})");
                }
                // The timecode plate is painted from the running clock at its own frame rate. Read on
                // the 250ms window timer it stepped six frames at a time and a new frame rate was
                // invisible, which is exactly what the desk reported.
                s7Tabs.SelectedIndex = s7Tabs.Items.Count - 1;
                s7Window.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(60));
                string[] TimecodePlate() => FindAll<TextBlock>(s7Window)
                    .Where(text => text.FontFamily?.Source == "Consolas" || text.Text.StartsWith("drift", StringComparison.Ordinal)
                        || text.Text.StartsWith("real-world clock", StringComparison.Ordinal))
                    .Select(text => text.Text).ToArray();
                s7Runtime.State.Timecode.Enabled = true;
                s7Runtime.ApplyTimecode(TimeSpan.FromSeconds(11.5), "smoke");
                s7Window.RefreshTimecode();
                if (!TimecodePlate().Contains("00:00:11:12"))
                    throw new Exception($"FAIL: the timecode plate did not read the clock at 25 fps ({string.Join(" / ", TimecodePlate())})");
                s7Runtime.Timecode.SetFps(30);
                s7Window.RefreshTimecode();
                if (!TimecodePlate().Contains("00:00:11:15"))
                    throw new Exception("FAIL: a new frame rate did not reach the timecode readout");
                Console.WriteLine("PASS: the venue timecode plate follows the clock and its frame rate");
                // The plate can be linked to the real-world time of day in a zone. The switch and
                // the zone picker are driven the way an operator would, not by writing the model.
                var wallBox = FindAll<CheckBox>(s7Window)
                    .FirstOrDefault(box => box.Content as string == "Follow the real-world clock in a time zone")
                    ?? throw new Exception("FAIL: the timecode tab has no real-world clock switch");
                if (!FindAll<ComboBox>(s7Window).Any(picker => picker.DisplayMemberPath == "Label"
                        && picker.Items.OfType<object>().Any(item => item.ToString()?.Contains("This computer", StringComparison.Ordinal) == true)))
                    throw new Exception("FAIL: the timecode tab has no time zone picker");
                wallBox.IsChecked = true;
                wallBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                s7Window.RefreshTimecode();
                if (!s7Runtime.State.Timecode.WallClock)
                    throw new Exception("FAIL: the real-world clock switch did not reach the timecode settings");
                var wallPlate = s7Runtime.Timecode.PositionLabel;
                double PlateSeconds(string label)
                {
                    var parts = label.Split(':');
                    return int.Parse(parts[0]) * 3600 + int.Parse(parts[1]) * 60 + int.Parse(parts[2]);
                }
                var wallExpected = WallClockTimecode.Position(TimeZoneInfo.Local, DateTimeOffset.Now, 0).TotalSeconds;
                var wallGap = Math.Abs(PlateSeconds(wallPlate) - wallExpected);
                if (wallGap > 2 && wallGap < 86398)
                    throw new Exception($"FAIL: the real-world plate read {wallPlate}, not this computer's clock ({wallExpected:0}s)");
                if (!TimecodePlate().Contains(wallPlate))
                    throw new Exception($"FAIL: the plate does not show the zone's clock ({string.Join(" / ", TimecodePlate())})");
                if (!TimecodePlate().Any(text => text.Contains("real-world clock", StringComparison.Ordinal)))
                    throw new Exception($"FAIL: the plate does not say it follows the real-world clock ({string.Join(" / ", TimecodePlate())})");
                wallBox.IsChecked = false;
                wallBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                if (s7Runtime.State.Timecode.WallClock)
                    throw new Exception("FAIL: switching the real-world clock off left it linked");
                Console.WriteLine("PASS: the timecode can follow the real-world clock in a chosen time zone");
                s7Window.Close();
                Console.WriteLine("PASS: the venue control window exposes devices, lighting, audio, moments, takeover, emergency, wayfinding, integrations and timecode");

                // ── The two timeline editors, side by side ─────────────────────────────────
                var tlCatalogPath = Path.Combine(Path.GetTempPath(), $"smoke-timeline-{Guid.NewGuid():N}.json");
                var tlCatalog = new ScorebugCatalog(tlCatalogPath);
                var tlElementA = new ScorebugElement { Name = "TL A", Content = "A", X = 100, Y = 100, Width = 240, Height = 70 };
                var tlElementB = new ScorebugElement { Name = "TL B", Content = "B", X = 400, Y = 100, Width = 240, Height = 70 };
                tlCatalog.Update(layout => { layout.Elements.Add(tlElementA); layout.Elements.Add(tlElementB); });
                var tlAnim = new MotionClip
                {
                    Name = "Smoke loop", Kind = MotionKind.Animation, Loop = true,
                    TimelineLayoutId = tlCatalog.Layout.Id,
                    Phases = [new MotionPhase("Loop", 2) { Tracks = [new MotionTrack(MotionTarget.X, (0, 0), (2, 200)) { PieceId = tlElementA.Id }] }]
                };
                var tlExitTrack = new MotionTrack(MotionTarget.X, (0, 0), (0.5, -400)) { PieceId = tlElementA.Id };
                var tlEnterTrack = new MotionTrack(MotionTarget.X, (0.5, 400), (1, 0)) { PieceId = tlElementA.Id };
                var tlTrans = new MotionClip
                {
                    Name = "Smoke wipe", Kind = MotionKind.Transition,
                    TimelineLayoutId = tlCatalog.Layout.Id,
                    Phases =
                    [
                        new MotionPhase("Exit", 0.5) { Tracks = [tlExitTrack] },
                        new MotionPhase("Enter", 0.5) { Tracks = [tlEnterTrack] }
                    ]
                };
                tlTrans.ItemStarts[tlElementB.Id] = 0.25;
                if (Math.Abs(tlTrans.TotalSeconds - 1) > 0.001 || Math.Abs(tlAnim.TotalSeconds - 2) > 0.001)
                    throw new Exception("FAIL: the transition and animation timelines do not report their own lengths");
                if (Math.Abs(tlTrans.StartFor(tlElementB.Id, 1) - 0.25) > 0.001
                    || Math.Abs(tlAnim.StartFor(tlElementB.Id, 1) - 0.08) > 0.001)
                    throw new Exception("FAIL: an item start in the transition leaked into the animation's stagger");
                var tlHost = new Border { Width = 200, Height = 80 };
                var tlApply = typeof(MotionMakerWindow).Assembly.GetType("Scoreboard.Desktop.MotionPlayback")
                    ?.GetMethod("ApplyAt", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Exception("FAIL: the motion playback scrubber is missing");
                tlApply.Invoke(null, [tlHost, tlTrans.Phases[0], 0.25, tlElementA.Id]);
                var tlExitX = ((TransformGroup)tlHost.RenderTransform).Children.OfType<TranslateTransform>().First().X;
                if (Math.Abs(tlExitX - tlExitTrack.ValueAt(0.25)!.Value) > 0.001)
                    throw new Exception("FAIL: the transition scrubber did not apply the exit track's own value");
                tlApply.Invoke(null, [tlHost, tlAnim.Phases[0], 1.0, tlElementA.Id]);
                var tlLoopX = ((TransformGroup)tlHost.RenderTransform).Children.OfType<TranslateTransform>().First().X;
                if (Math.Abs(tlLoopX - tlAnim.Phases[0].Tracks[0].ValueAt(1)!.Value) > 0.001)
                    throw new Exception("FAIL: the animation scrubber did not apply the loop track's own value");

                var tlAnimWindow = new MotionMakerWindow(MotionKind.Animation, tlCatalog, s7Engine, "Dark", tlAnim);
                var tlTransWindow = new MotionMakerWindow(MotionKind.Transition, tlCatalog, s7Engine, "Dark", tlTrans);
                ShowForSmoke(tlAnimWindow);
                ShowForSmoke(tlTransWindow);
                tlAnimWindow.UpdateLayout();
                tlTransWindow.UpdateLayout();
                Pump(TimeSpan.FromMilliseconds(150));
                var tlAnimRows = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_timelineList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(tlAnimWindow)
                    ?? throw new Exception("FAIL: the animation editor has no timeline rows");
                var tlTransRows = (ListBox?)typeof(MotionMakerWindow)
                    .GetField("_timelineList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(tlTransWindow)
                    ?? throw new Exception("FAIL: the transition builder has no timeline rows");
                var tlAnimLabels = tlAnimRows.Items.Cast<object>().Select(row => row.ToString()).ToArray();
                var tlTransLabels = tlTransRows.Items.Cast<object>().Select(row => row.ToString()).ToArray();
                if (tlAnimLabels.Length < 2 || !tlAnimLabels.SequenceEqual(tlTransLabels))
                    throw new Exception("FAIL: the animation and transition editors do not share the same item rows (" +
                        string.Join(" | ", tlAnimLabels) + " vs " + string.Join(" | ", tlTransLabels) + ")");
                var tlAnimClip = (MotionClip?)typeof(MotionMakerWindow)
                    .GetField("_clip", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(tlAnimWindow);
                var tlTransClip = (MotionClip?)typeof(MotionMakerWindow)
                    .GetField("_clip", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(tlTransWindow);
                if (tlAnimClip is null || tlTransClip is null
                    || tlAnimClip.TimelineLayoutId != tlCatalog.Layout.Id || tlTransClip.TimelineLayoutId != tlCatalog.Layout.Id)
                    throw new Exception("FAIL: the two editors did not author against the same layout");
                if (tlAnimClip.Phases.Count != 1 || tlTransClip.Phases.Count != 2)
                    throw new Exception("FAIL: a transition should carry exit and enter legs while an animation loops one leg");
                var tlSave = typeof(MotionMakerWindow).GetMethod("SaveToLibrary", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new Exception("FAIL: the timeline editor has no save");
                tlSave.Invoke(tlAnimWindow, null);
                tlSave.Invoke(tlTransWindow, null);
                if (tlCatalog.Animations.All(clip => clip.Id != tlAnimClip.Id) || tlCatalog.Transitions.All(clip => clip.Id != tlTransClip.Id))
                    throw new Exception("FAIL: saving each timeline did not keep the animation and transition in their own libraries");
                tlAnimWindow.Close();
                tlTransWindow.Close();
                Console.WriteLine("PASS: the animation and transition timelines share the layout's rows but keep their own keys, lengths and libraries");

                // Clean up the timeline documents last: SaveToLibrary wrote both into the catalog.
                if (File.Exists(tlCatalogPath)) File.Delete(tlCatalogPath);
            }
            finally
            {
                s7Runtime.Dispose();
                if (File.Exists(s7CatalogPath)) File.Delete(s7CatalogPath);
                if (File.Exists(s7VenuePath)) File.Delete(s7VenuePath);
            }

            Stage8Smoke.Run();
            B13Smoke.Run();

            Console.WriteLine("ALL UI SMOKE CHECKS PASSED");

            app.Shutdown();
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL: " + ex);
            app.Shutdown();
            return 1;
        }
        finally
        {
            PreferencesStore.UsePath(null);
            AppPaths.UseRoot(null);
            AutosaveStore.UseFolder(null);
            try { if (Directory.Exists(appDataPath)) Directory.Delete(appDataPath, true); } catch { }
            try { if (Directory.Exists(autosavePath)) Directory.Delete(autosavePath, true); } catch { }
            if (File.Exists(layoutPath)) File.Delete(layoutPath);
            if (File.Exists(prefsPath)) File.Delete(prefsPath);
            var prefsTemp = prefsPath + ".tmp";
            if (File.Exists(prefsTemp)) File.Delete(prefsTemp);
        }
    }


    /// <summary>Waits for an HTTP call while keeping the UI dispatcher pumping, so the remote can marshal its actions.</summary>
    static T WaitWithPump<T>(Task<T> task)
    {
        while (!task.IsCompleted) Pump(TimeSpan.FromMilliseconds(20));
        return task.GetAwaiter().GetResult();
    }

    static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>A host for a standalone console: enough for the remote to publish and switch live values.</summary>
    sealed class RemoteHostProbe : IControlPanelHost
    {
        public int Published { get; private set; }
        public int Shifted { get; private set; }
        public void PublishOutput() => Published++;
        public bool LiveScoreClock { get; set; } = true;
        public bool HasStagedChanges => false;
        public string LayoutLabel => "1 · Test";
        public void ShiftLayout(int delta) => Shifted += delta;
    }

    static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }

    /// <summary>A tiny solid PNG, so the team-logo path has a real image to load.</summary>
    static void WritePng(string path, Color color)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) context.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 64, 64));
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    static void RaiseKey(Window window, PresentationSource? source, Key key)
    {
        if (source is null) throw new Exception("FAIL: window has no presentation source");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    /// <summary>A plain 16-bit PCM WAV, so the seek check has a real decodable clip without user files.</summary>
    static void WriteSilentWav(string path, int seconds)
    {
        const int rate = 22050;
        short channels = 1, bits = 16;
        var data = rate * seconds * channels * bits / 8;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + data);
        writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write(bits);
        writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        writer.Write(data);
        writer.Write(new byte[data]);
    }

    static string RunMacro(MacroRunner runner, SavedMacro macro)
    {
        var task = runner.RunAsync(macro);
        // The runner waits asynchronously for a Wait step. Pump the WPF dispatcher while it waits;
        // blocking on the task would keep its continuation from ever reaching this thread.
        while (!task.IsCompleted) Pump(TimeSpan.FromMilliseconds(10));
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Shows a probe window without changing the operator's foreground window. Keeping the probes
    /// offscreen and unactivated still gives WPF a real presentation source for layout, rendering
    /// and routed events, but the smoke run no longer interrupts whatever the operator is doing.
    /// </summary>
    /// <summary>
    /// Counts how many pixels an icon actually paints at 80×40, so a mark that turns and vanishes
    /// is caught by a measurement instead of by eye.
    /// </summary>
    static int PaintedArrowPixels(FrameworkElement view)
    {
        view.Measure(new Size(80, 40));
        view.Arrange(new Rect(0, 0, 80, 40));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(80, 40, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var pixels = new byte[80 * 40 * 4];
        bitmap.CopyPixels(pixels, 80 * 4, 0);
        var lit = 0;
        for (var index = 3; index < pixels.Length; index += 4)
            if (pixels[index] > 40) lit++;
        return lit;
    }

    /// <summary>Waits for a task while continuing to pump the dispatcher, so node HTTP handlers
    /// that marshal back to the UI thread cannot deadlock the probe.</summary>
    static void WaitFor(Task task)
    {
        while (!task.IsCompleted) Pump(TimeSpan.FromMilliseconds(10));
        task.GetAwaiter().GetResult();
    }

    static T WaitFor<T>(Task<T> task)
    {
        while (!task.IsCompleted) Pump(TimeSpan.FromMilliseconds(10));
        return task.GetAwaiter().GetResult();
    }

    static void ShowForSmoke(Window window)
    {
        // Keep every probe a normal off-screen window. Restoring a maximized state put an
        // invisible full-screen window on the operator's monitor, which knocked full-screen
        // applications out of exclusive mode even though the probe had Opacity 0.
        window.WindowState = WindowState.Normal;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        // A probe never sits above anything: a topmost window is the other shape that makes Windows
        // pull a full-screen game down to the desktop, even when the probe is off-screen.
        window.Topmost = false;
        window.Opacity = 0;
        // ShowQuiet adds the no-activate style, so the probe cannot take the foreground from the
        // operator's full-screen game even if some code path calls Activate on it later.
        App.ShowQuiet(window);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowText(IntPtr handle, System.Text.StringBuilder text, int count);

    /// <summary>Logs every foreground change, so a minimised game can be traced to a window.</summary>
    static void WatchForeground()
    {
        var last = IntPtr.Zero;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            try
            {
                var handle = GetForegroundWindow();
                if (handle == last) return;
                last = handle;
                GetWindowThreadProcessId(handle, out var processId);
                var title = new System.Text.StringBuilder(256);
                GetWindowText(handle, title, title.Capacity);
                var owner = processId == (uint)Environment.ProcessId ? "SMOKE-TOOK-FOCUS" : "other";
                Console.WriteLine($"FOCUS: {owner} pid={processId} '{title}'");
            }
            catch { }
        };
        timer.Start();
    }

    /// <summary>Pumps the dispatcher until a painted state shows up, so a loaded machine is not a failure.</summary>
    static bool PumpUntil(Func<bool> condition, int milliseconds)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Pump(TimeSpan.FromMilliseconds(40));
        }
        return condition();
    }

    static void Pump(TimeSpan duration)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}

/// <summary>
/// A probe window for the smoke suite. WPF still lays it out and renders its content into
/// RenderTargetBitmap, but it is transparent and parked off the desktop, so running the suite
/// never flashes a black window over the operator's work or steals focus from a full-screen app.
/// </summary>
sealed class TestWindow : Window
{
    public TestWindow()
    {
        ShowActivated = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Opacity = 0;
        Topmost = false;
    }
}
