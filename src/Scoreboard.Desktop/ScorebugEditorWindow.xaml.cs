using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Names the value-change presets in the two pickers. An enum prints “HoldSwap”, which tells an
/// operator nothing; the picker says what the crossing does. A saved motion clip carries its own
/// name and falls through untouched.
/// </summary>
public sealed class TransitionLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ScorebugTransition transition
            ? transition switch
            {
                ScorebugTransition.Cut => "Cut — instant",
                ScorebugTransition.Fade => "Dissolve",
                ScorebugTransition.FadeScale => "Dissolve + scale",
                ScorebugTransition.SlideUp => "Slide up",
                ScorebugTransition.SlideDown => "Slide down",
                ScorebugTransition.SlideLeft => "Swing left",
                ScorebugTransition.SlideRight => "Swing right",
                ScorebugTransition.WheelUp => "Wheel up",
                ScorebugTransition.WheelDown => "Wheel down",
                ScorebugTransition.Flip => "Flip",
                ScorebugTransition.Zoom => "Zoom",
                ScorebugTransition.Pop => "Pop",
                ScorebugTransition.Drop => "Drop",
                ScorebugTransition.ShrinkWheel => "Shrink + count",
                ScorebugTransition.JumpFlip => "Jump + flip",
                ScorebugTransition.HoldSwap => "Fade out, hold, reappear",
                ScorebugTransition.HoldCut => "Disappear, hold, reappear",
                _ => transition.ToString()
            }
            : value?.ToString() ?? "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public partial class ScorebugEditorWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly MediaPlayback? _playback;
    readonly string _theme;
    readonly AutomationRuntime? _automation;
    readonly NodeService? _nodes;
    AutomationWindow? _conditionals;
    string? _conditionalsDisplayId;
    string? _conditionalsLayoutId;
    // Keyed by element id: a rebuild reuses the surface so a playing clip is never restarted.
    readonly Dictionary<string, VideoSurface> _videoSurfaces = [];
    // Property edits save through the catalog; the resulting Changed event must not rebuild the
    // whole canvas (and the video surfaces with it). RefreshAllVisuals repaints in place instead.
    bool _skipRebuild;
    readonly System.Windows.Threading.DispatcherTimer _wallClock = new() { Interval=TimeSpan.FromSeconds(1) };
    // The last time/date/timecode text written for each element, so the 25 fps timecode tick
    // only touches the elements that print it and only writes words that actually changed.
    readonly Dictionary<string,string> _wallText = [];
    // The game values (excluding moving clocks) the preview last bound. A once-a-second clock tick
    // must not re-apply every icon, logo and shape on the studio canvas.
    string _boundStateSignature = "";
    bool _canvasLoading;
    bool _layoutLoading;
    // Layout pictures for the strip above the canvas, keyed by layout: the signature is the
    // artwork they were drawn from, so a thumbnail is only re-rendered when that artwork changed.
    readonly Dictionary<string,(string Signature,ImageSource Image)> _layoutThumbs = [];
    bool _displayLoading;
    bool _scoreAnimationLoading;
    string _scoreAnimationSignature="";
    // View-only downscale preview settings: a named preset or exact dimensions typed by the operator.
    bool _downscaleLoading;
    string _downscalePreset="Auto";
    int _downscaleWidth=1920, _downscaleHeight=1080;
    bool _linkLoading;
    // The transitions and celebrations bar is parked in a separate window while it is open.
    Window? _motionWindow;
    Panel? _motionParent;
    int _motionIndex;
    // The score-video empty-state line is a tip, not a control, so it follows Preferences → tips.
    bool _showHints;
    // Set while the player-data pickers are being filled for an element, so the sync is not
    // mistaken for the operator choosing a different player or value.
    bool _bindingLoading;

    /// <summary>The side, player and stat an element prints. Null player = follow the desk's selection.</summary>
    sealed record PlayerSideOption(bool Home, string Label) { public override string ToString() => Label; }
    sealed record PlayerChoice(string? Id, string Label) { public override string ToString() => Label; }
    sealed record PlayerFieldOption(string Field, string Label) { public override string ToString() => Label; }
    /// <summary>Readable label for a player field: calculated rows are marked and lose the "calc:" prefix.</summary>
    static string PlayerFieldLabel(string field) => field.StartsWith("calc:",StringComparison.OrdinalIgnoreCase) ? field[5..]+" (calculated)" : field;

    static readonly Regex PlayerToken = new(@"\{\{PLAYER:(?<side>HOME|AWAY):(?<field>[^}]+)\}\}", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // A marker in the Add sport data menu: not a token, it means "add the bases artwork".
    const string BasesMarker = "!bases";
    // Speakers are listed once per studio window; asking WASAPI per keystroke would be wasteful.
    readonly IReadOnlyList<AudioOption> _audioOptions;
    readonly System.Windows.Threading.DispatcherTimer _propertySave = new() { Interval=TimeSpan.FromMilliseconds(350) };
    readonly Dictionary<string,(Border Host, FrameworkElement Content, Border Handle, ScorebugElementKind Kind)> _visuals = [];
    readonly Dictionary<string,(ScorebugElementKind Kind, ScorebugShape Shape, string? Image, ScorebugAnimation Animation, double Opacity, double Rotation)> _applied = [];
    string _motionSignature = "";
    bool _loading;
    bool _syncingLayers;
    // Everything selected, in the order it was picked; the primary is the one the property panel
    // edits and the one whose resize handle is shown.
    readonly List<string> _selectedIds = [];
    // A real object clipboard shared by every studio window: copy one item or a whole selection,
    // then paste independent copies into this layout or another display's layout.
    static readonly List<ScorebugElement> _clipboardElements = [];
    static int _pasteCount;
    // Snapshots of the active layout, oldest to newest. A catalog change captures the previous
    // baseline, so every property edit, move, add, remove and paste can be undone.
    readonly List<string> _undoHistory = [];
    readonly List<string> _redoHistory = [];
    string _historyBaseline = "";
    string _historyLayoutId = "";
    bool _historyApplying;
    // What the operator last copied off another item. It lives for the editing session, like a
    // clipboard, so a size or a placement can be repeated exactly instead of eyeballed.
    Size? _copiedSize;
    (double X,double Y,double Rotation)? _copiedPlacement;
    string? _selectedId;
    // Custom logo file for the selected logo element. Kept here while the panel is being edited,
    // so the normal property save can write it with the rest of the element.
    string? _logoImagePath;
    ScorebugElement? _dragElement;
    // True once the pointer has really moved past click jitter, so selecting an off-grid item
    // never snaps it; only a drag or resize snaps it to the grid.
    bool _dragStarted;
    // Where each selected element started, so dragging one object carries the whole selection.
    readonly Dictionary<string,(double X, double Y)> _dragOrigins = [];
    // The same idea for resize: a single item grows by the drag delta, while a multi-selection
    // scales the whole group around its outer box.
    readonly Dictionary<string,(double X,double Y,double Width,double Height,double FontSize,double TextScaleX,double TextScaleY)> _resizeOrigins = [];
    Point _dragStartPoint;
    bool _resizing;
    // A property-panel save must not land inside a resize gesture (or the instant after it), or a
    // rounded panel value can be written back over every selected element's finished geometry.
    bool _resizeSettling;
    bool _groupResize;
    Rect _resizeGroupBounds;
    double _resizeStartX, _resizeStartY, _resizeStartWidth, _resizeStartHeight;
    Point _listStart;
    // The canvas is fitted to the studio panel by default. Scrolling changes this multiplier.
    double _canvasFit = 1;
    double _canvasZoom = 1;
    // Live previews follow a drag or resize while it is still under the mouse. The clock keeps the
    // work to a readable frame rate instead of rebuilding content on every mouse move.
    readonly System.Diagnostics.Stopwatch _livePreviewClock = System.Diagnostics.Stopwatch.StartNew();
    long _lastLivePreviewMs;
    const double GridStep = 20;
    bool _gridSnap;
    // The drawn grid divides the canvas into a whole number of cells, so the margin at the right
    // and bottom edges matches the left and top ones instead of leaving a short last cell. Snapping
    // uses those same two steps, so a drag always lands on a line the operator can see.
    double _snapX = GridStep;
    double _snapY = GridStep;
    // True while a state chip is loading a look: that change must not be captured straight back.
    bool _applyingState;
    bool _stateAutoSaving;
    // Local canvas edits bump this so auto-save knows the change came from this studio, not from
    // another window taking a state, an automation rule or a preview paint.
    int _localArtworkEdit;
    // A state command (add, rename, remove, hand-over edit) must not look like an external edit.
    bool _stateCommand;
    // Holding Shift while editing one state makes every saved state follow the new look.
    string _observedActiveStateId = ScorebugLayout.MainStateId;
    KeybindSettings _keybinds = KeybindStore.Current;

    /// <summary>How long a timecode element's clock prints: the full time of day, or to the second, or to the minute.</summary>
    sealed record TimecodeOption(string? Key, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record PeriodOption(string? Key, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record GameClockFinalOption(GameClockFinalStyle Style, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record ColorSourceOption(ScorebugColorSource Source, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LogoOption(ScorebugLogoSide Side, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record PlayerPhotoSideOption(ScorebugPlayerPhotoSide Side, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>A speaker offered in the element's audio picker.</summary>
    sealed record AudioOption(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record DisplayOption(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record NestedLayoutChoice(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LinkDisplayOption(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LinkLayoutOption(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>How a layout change lands on air, offered on the display bar.</summary>
    sealed record LayoutTransitionOption(LayoutTransition Transition, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>A saved transition or animation, offered by name beside the built-in presets.</summary>
    sealed class MotionClipChoice(MotionClip clip, string label)
    {
        public MotionClip Clip => clip;
        public override string ToString() => label;
    }

    /// <summary>A built-in animation-maker preset, offered beside the simple ambient presets.</summary>
    sealed class AnimationPresetChoice(string name)
    {
        public string Name => name;
        public override string ToString() => $"Preset · {name}";
    }

    static readonly LayoutTransitionOption[] LayoutTransitions =
    [
        new(LayoutTransition.Cut, "Cut — instant"),
        new(LayoutTransition.Fade, "Dissolve"),
        new(LayoutTransition.SlideLeft, "Swing left"),
        new(LayoutTransition.SlideRight, "Swing right"),
        new(LayoutTransition.SlideUp, "Slide up"),
        new(LayoutTransition.SlideDown, "Slide down"),
        new(LayoutTransition.Zoom, "Zoom"),
        new(LayoutTransition.Move, "Move items"),
        new(LayoutTransition.CrossFade, "Cross fade"),
        new(LayoutTransition.DoorOpen, "Door opening"),
        new(LayoutTransition.DoorClose, "Door closing"),
        new(LayoutTransition.Flip, "Flip"),
        new(LayoutTransition.Wipe, "Wipe")
    ];

    /// <summary>
    /// Opens this display's conditionals in a separate window. The Display Studio stays focused on
    /// artwork; rules are a screen-level concern and get their own resizable workspace.
    /// </summary>
    void Conditionals_Click(object sender,RoutedEventArgs e)
    {
        var displayId=_catalog.ActiveDisplay.Id;
        var layoutId=_catalog.Layout.Id;
        if(_conditionals is {IsVisible:true}
            &&string.Equals(_conditionalsDisplayId,displayId,StringComparison.OrdinalIgnoreCase)
            &&string.Equals(_conditionalsLayoutId,layoutId,StringComparison.OrdinalIgnoreCase))
        {
            App.ActivateQuiet(_conditionals);
            return;
        }
        _conditionals?.Close();
        _conditionals=new AutomationWindow(_catalog,_engine,_theme,displayId,_automation,_engine,layoutId:layoutId){Owner=this};
        _conditionalsDisplayId=displayId;
        _conditionalsLayoutId=layoutId;
        _conditionals.Closed+=(_,_)=>_conditionals=null;
        App.ShowQuiet(_conditionals);
    }

    /// <summary>
    /// Opens the transition and score-celebration controls in their own window. The existing bar
    /// is reparented, not copied, so every handler and every live status update keeps working.
    /// </summary>
    void MotionWindow_Click(object sender,RoutedEventArgs e)
    {
        if(_motionWindow is { IsVisible:true })
        {
            App.ActivateQuiet(_motionWindow);
            return;
        }
        if(_motionParent is null&&MotionRows.Parent is Panel owner)
        {
            _motionParent=owner;
            _motionIndex=owner.Children.IndexOf(MotionRows);
        }
        if(MotionRows.Parent is Panel current) current.Children.Remove(MotionRows);
        MotionRows.Visibility=Visibility.Visible;
        var host=new ScrollViewer
        {
            Content=MotionRows,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Padding=new Thickness(14,10,14,10)
        };
        var window=new Window
        {
            Owner=this,
            Title="Layout settings — transitions, score motions, sounds",
            Width=1160,
            Height=520,
            MinWidth=780,
            MinHeight=320,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=new SolidColorBrush(Color.FromRgb(14,18,24)),
            Foreground=Brushes.White,
            FontFamily=new FontFamily("Segoe UI"),
            Content=host
        };
        window.Closed+=(_,_)=>{
            host.Content=null;
            MotionRows.Visibility=Visibility.Collapsed;
            if(_motionParent is not null)
                _motionParent.Children.Insert(Math.Min(_motionIndex,_motionParent.Children.Count),MotionRows);
            _motionWindow=null;
        };
        _motionWindow=window;
        ThemeManager.Apply(window,_theme);
        App.ShowQuiet(window);
    }

    /// <summary>Chooses a video file to play as this layout's hand-over.</summary>
    void TransitionVideo_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog
        {
            Title="Choose a transition video",
            Filter="Video (*.mp4;*.wmv;*.avi;*.mov;*.mkv;*.webm)|*.mp4;*.wmv;*.avi;*.mov;*.mkv;*.webm|All files (*.*)|*.*"
        };
        if(dialog.ShowDialog(this)!=true)return;
        var path=dialog.FileName;
        EditLayout(layout=>
        {
            layout.TransitionVideoPath=path;
            layout.TransitionVideoAttachment=VideoAttachmentKind.FullFrame;
            layout.TransitionVideoTargetLayoutId="";
            layout.TransitionVideoTargetElementId="";
            layout.TransitionVideoTargetTag="";
        });
        SyncTransitionVideo();
        LoadProperties();
    }

    /// <summary>
    /// The show's saved video hand-overs in one list: use one for this layout, edit it, or delete
    /// it. This is where a custom video transition is removed.
    /// </summary>
    void TransitionVideoLibrary_Click(object sender,RoutedEventArgs e)
    {
        VideoTransitionWindow.Manage(this,_catalog,transition=>
        {
            LocalCatalogEdit(()=>_catalog.ApplyVideoTransitionToLayout(_catalog.Layout.Id,transition));
            SyncTransitionVideo();
            LoadProperties();
        });
    }

    void TransitionVideoClear_Click(object sender,RoutedEventArgs e)
    {
        EditLayout(layout=>{layout.TransitionVideoPath="";layout.TransitionVideoStartSeconds=0;layout.TransitionVideoCutSeconds=0;layout.TransitionVideoChromaKeyColor="";layout.TransitionVideoChromaKeys?.Clear();layout.TransitionVideoAttachment=VideoAttachmentKind.FullFrame;layout.TransitionVideoTargetLayoutId="";layout.TransitionVideoTargetElementId="";layout.TransitionVideoTargetTag="";});
        SyncTransitionVideo();
        LoadProperties();
    }

    /// <summary>Chooses the backdrop color removed from the video hand-over.</summary>
    void TransitionChromaKey_Click(object sender,RoutedEventArgs e)
    {
        var current=_catalog.Layout.TransitionVideoChromaKeyColor;
        var chosen=ColorPickerWindow.Pick(this,string.IsNullOrWhiteSpace(current)?"#FF00B140":current);
        if(chosen is null)return;
        EditLayout(layout=>
        {
            // The button edits the first key. Writing only the legacy field left the old key in
            // the list, so the clip was keyed on both colors and the change read as ignored.
            layout.TransitionVideoChromaKeyColor=chosen;
            layout.TransitionVideoChromaKeys??=[];
            if(layout.TransitionVideoChromaKeys.Count==0)
                layout.TransitionVideoChromaKeys.Add(new ChromaKeySpec{Color=chosen,Tolerance=layout.TransitionVideoChromaKeyTolerance});
            else
                layout.TransitionVideoChromaKeys[0]=new ChromaKeySpec{Color=chosen,Tolerance=layout.TransitionVideoChromaKeys[0].Tolerance};
        });
        SyncTransitionVideo();
        LoadProperties();
    }

    void TransitionChromaKeyClear_Click(object sender,RoutedEventArgs e)
    {
        EditLayout(layout=>
        {
            layout.TransitionVideoChromaKeyColor="";
            layout.TransitionVideoChromaKeys?.Clear();
        });
        SyncTransitionVideo();
        LoadProperties();
    }

    void TransitionChromaTolerance_Changed(object sender,TextChangedEventArgs e)
    {
        if(_loading)return;
        if(!double.TryParse(TransitionKeyToleranceInput.Text,out var tolerance))return;
        EditLayout(layout=>layout.TransitionVideoChromaKeyTolerance=Math.Clamp(tolerance,0,1));
    }

    /// <summary>
    /// The two boxes above the row list edit the first key. Without this the old first color stayed
    /// in the list, the picture was keyed on both colors, and changing the color looked like it
    /// did nothing.
    /// </summary>
    static void SetPrimaryChromaKey(ScorebugElement target,string color,double tolerance)
    {
        target.ChromaKeyColor=(color??"").Trim();
        target.ChromaKeyTolerance=Math.Clamp(double.IsFinite(tolerance)?tolerance:0.16,0,1);
        target.ChromaKeys??=[];
        if(target.ChromaKeys.Count==0)
        {
            if(target.ChromaKeyColor.Length>0)
                target.ChromaKeys.Add(new ChromaKeySpec{Color=target.ChromaKeyColor,Tolerance=target.ChromaKeyTolerance});
            return;
        }
        target.ChromaKeys[0]=new ChromaKeySpec{Color=target.ChromaKeyColor,Tolerance=target.ChromaKeyTolerance};
    }

    /// <summary>Adds one more key color to every selected video box.</summary>
    void ChromaKeyAdd_Click(object sender,RoutedEventArgs e)
    {
        var ids=_selectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(ids.Count==0){CanvasInfo.Text="Select a video box first";return;}
        var any=false;
        EditLayout(layout=>
        {
            foreach(var target in layout.Elements.Where(x=>ids.Contains(x.Id)&&x.Kind==ScorebugElementKind.Video))
            {
                target.ChromaKeys??=[];
                if(target.ChromaKeys.Count>=ChromaKeySpec.Max)continue;
                // A second key starts on blue, so a newly added row is never a duplicate of the
                // first and is visible in the picture straight away.
                target.ChromaKeys.Add(new ChromaKeySpec{Color="#FF0000FF",Tolerance=0.16});
                any=true;
            }
        });
        CanvasInfo.Text=any?"Extra key added — choose its color in the row below the key fields":$"A picture carries up to "+ChromaKeySpec.Max+" keys";
        LoadProperties();
        Render();
    }

    /// <summary>One editable row for an extra key: swatch, color picker, tolerance and remove.</summary>
    FrameworkElement ChromaKeyRow(ChromaKeySpec key,int slot,Action<ChromaKeySpec> changed,Action removed)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,3)};
        var remove=new Button{Content="×",Width=24,Height=24,FontSize=12,Padding=new Thickness(0),ToolTip="Remove this key color"};
        remove.Click+=(_,_)=>removed();
        DockPanel.SetDock(remove,Dock.Right);
        row.Children.Add(remove);
        var tolerance=new TextBox{Width=50,Text=key.Tolerance.ToString("0.00"),Margin=new Thickness(6,0,4,0),ToolTip="How far a pixel may be from this color and still disappear (0–1)"};
        tolerance.LostFocus+=(_,_)=>{
            if(!double.TryParse(tolerance.Text,out var value))return;
            changed(new ChromaKeySpec{Color=key.Color,Tolerance=Math.Clamp(value,0,1)});
        };
        DockPanel.SetDock(tolerance,Dock.Right);
        row.Children.Add(tolerance);
        var choose=new Button{Content=string.IsNullOrWhiteSpace(key.Color)?"Choose…":key.Color,MinWidth=86,FontSize=10,Padding=new Thickness(8,2,8,2),Margin=new Thickness(0,0,6,0),ToolTip="Pick the color this row removes"};
        choose.Click+=(_,_)=>{
            var chosen=ColorPickerWindow.Pick(this,string.IsNullOrWhiteSpace(key.Color)?"#FF0000FF":key.Color);
            if(chosen is null)return;
            changed(new ChromaKeySpec{Color=chosen,Tolerance=key.Tolerance});
        };
        DockPanel.SetDock(choose,Dock.Left);
        row.Children.Add(choose);
        var swatch=new Border{Width=18,Height=18,CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1),
            Margin=new Thickness(0,0,6,0),
            Background=TryColor(key.Color,out var color)?new SolidColorBrush(color):Brushes.Transparent};
        DockPanel.SetDock(swatch,Dock.Left);
        row.Children.Add(swatch);
        return row;
    }

    /// <summary>Extra keys on the selected video box. The first one is the pair of fields above.</summary>
    void RefreshChromaKeyRows()
    {
        if(ChromaKeyRows is null)return;
        ChromaKeyRows.Children.Clear();
        var element=Selected;
        if(element is null)return;
        var keys=element.ChromaKeys??[];
        for(var index=1;index<keys.Count;index++)
        {
            var slot=index;
            ChromaKeyRows.Children.Add(ChromaKeyRow(keys[slot],slot,
                key=>ApplyElementChromaKey(slot,key),
                ()=>RemoveElementChromaKey(slot)));
        }
        ChromaKeyRows.Visibility=keys.Count>1?Visibility.Visible:Visibility.Collapsed;
    }

    void ApplyElementChromaKey(int slot,ChromaKeySpec key)
    {
        var ids=_selectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        EditLayout(layout=>
        {
            foreach(var target in layout.Elements.Where(x=>ids.Contains(x.Id)))
            {
                if(target.ChromaKeys.Count<=slot)continue;
                target.ChromaKeys[slot]=key;
            }
        });
        LoadProperties();
        Render();
    }

    void RemoveElementChromaKey(int slot)
    {
        var ids=_selectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        EditLayout(layout=>
        {
            foreach(var target in layout.Elements.Where(x=>ids.Contains(x.Id)))
            {
                if(target.ChromaKeys.Count<=slot)continue;
                target.ChromaKeys.RemoveAt(slot);
            }
        });
        LoadProperties();
        Render();
    }

    /// <summary>Adds one more key color to this layout's hand-over video.</summary>
    void TransitionKeyAdd_Click(object sender,RoutedEventArgs e)
    {
        EditLayout(layout=>
        {
            layout.TransitionVideoChromaKeys??=[];
            if(layout.TransitionVideoChromaKeys.Count>=ChromaKeySpec.Max)return;
            layout.TransitionVideoChromaKeys.Add(new ChromaKeySpec{Color="#FF0000FF",Tolerance=0.16});
        });
        SyncTransitionVideo();
    }

    /// <summary>Extra keys on the hand-over video. The KEY… color edits the first one.</summary>
    void RefreshTransitionKeyRows()
    {
        if(TransitionKeyRows is null)return;
        TransitionKeyRows.Children.Clear();
        var layout=_catalog.Layout;
        var keys=layout.TransitionVideoChromaKeys??[];
        for(var index=1;index<keys.Count;index++)
        {
            var slot=index;
            TransitionKeyRows.Children.Add(ChromaKeyRow(keys[slot],slot,
                key=>{
                    EditLayout(edit=>{
                        if(edit.TransitionVideoChromaKeys.Count<=slot)return;
                        edit.TransitionVideoChromaKeys[slot]=key;
                    });
                    SyncTransitionVideo();
                },
                ()=>{
                    EditLayout(edit=>{
                        if(edit.TransitionVideoChromaKeys.Count<=slot)return;
                        edit.TransitionVideoChromaKeys.RemoveAt(slot);
                    });
                    SyncTransitionVideo();
                }));
        }
        var hasVideo=!string.IsNullOrWhiteSpace(layout.TransitionVideoPath);
        TransitionKeyPanel.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        // The add button stays reachable until the cap is met; the cap is enforced on the click.
        TransitionKeyAddButton.Visibility=hasVideo&&keys.Count<ChromaKeySpec.Max?Visibility.Visible:Visibility.Collapsed;
    }

    /// <summary>The beat after the video starts before the incoming layout is revealed.</summary>
    void TransitionVideoCut_Changed(object sender,TextChangedEventArgs e)
    {
        if(_loading||_canvasLoading)return;
        if(!double.TryParse(TransitionVideoCutInput.Text,out var seconds))return;
        EditLayout(layout=>layout.TransitionVideoCutSeconds=Math.Clamp(seconds,0,30));
    }

    /// <summary>Names the chosen hand-over video and its optional chroma key.</summary>
    void SyncTransitionVideo()
    {
        if(TransitionVideoClearButton is null||TransitionCaption is null)return;
        var path=_catalog.Layout.TransitionVideoPath;
        var hasVideo=!string.IsNullOrWhiteSpace(path);
        var hasKey=hasVideo&&!string.IsNullOrWhiteSpace(_catalog.Layout.TransitionVideoChromaKeyColor);
        TransitionVideoClearButton.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        TransitionVideoCutLabel.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        TransitionVideoCutInput.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        TransitionVideoCutUnit.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        TransitionKeyButton.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        TransitionKeyClearButton.Visibility=hasKey?Visibility.Visible:Visibility.Collapsed;
        TransitionKeyToleranceLabel.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        TransitionKeyToleranceInput.Visibility=hasVideo?Visibility.Visible:Visibility.Collapsed;
        var cut=_catalog.Layout.TransitionVideoCutSeconds.ToString("0.##");
        if(TransitionVideoCutInput.Text!=cut)TransitionVideoCutInput.Text=cut;
        var tolerance=_catalog.Layout.TransitionVideoChromaKeyTolerance.ToString("0.00");
        if(TransitionKeyToleranceInput.Text!=tolerance)TransitionKeyToleranceInput.Text=tolerance;
        var keyCount=_catalog.Layout.TransitionVideoChromaKeys?.Count(key=>key.IsKeyed)??0;
        TransitionCaption.Text=!hasVideo
            ? "  Saved with this layout — every layout can arrive differently."
            : hasKey
                ? $"  Video hand-over · {System.IO.Path.GetFileName(path)} · {keyCount} key{(keyCount==1?"":"s")}"
                : $"  Video hand-over · {System.IO.Path.GetFileName(path)}";
        RefreshTransitionKeyRows();
    }

    // ---------- layout states ----------

    string _stateSelectionId = ScorebugLayout.MainStateId;
    // States selected in the STATES strip. Clicking a chip toggles it in or out, so several
    // states (and Main) can be edited together without holding Shift.
    readonly HashSet<string> _stateSelectedIds = new(StringComparer.OrdinalIgnoreCase) { ScorebugLayout.MainStateId };
    bool _stateLoading;
    string _stateSignature = "";

    LayoutState? SelectedLayoutState => _catalog.Layout.StateFor(_stateSelectionId);

    /// <summary>Makes one state the only selected chip and the look loaded in the studio.</summary>
    void SelectOnlyState(string id)
    {
        _stateSelectedIds.Clear();
        _stateSelectedIds.Add(id);
        _stateSelectionId = id;
    }

    /// <summary>Drops selected states that no longer exist and keeps the active chip selected.</summary>
    void PruneStateSelection(ScorebugLayout layout)
    {
        _stateSelectedIds.RemoveWhere(id =>
            !string.Equals(id, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
            && layout.StateFor(id) is null);
        if (_stateSelectedIds.Count == 0) _stateSelectedIds.Add(ScorebugLayout.MainStateId);
        if (!_stateSelectedIds.Contains(_stateSelectionId)) _stateSelectionId = _stateSelectedIds.First();
    }

    /// <summary>Loads a state's saved look into the studio canvas without publishing it.</summary>
    void LoadStateLook(string id)
    {
        _applyingState = true;
        try { _catalog.ApplyLayoutState(_catalog.Layout.Id, id, publish: false); }
        finally { _applyingState = false; }
    }

    /// <summary>
    /// The STATES strip: Main first, then every saved look. A chip only chooses which state the
    /// buttons and the hand-over row edit; Take applies its look in the studio so it can be checked.
    /// </summary>
    void RefreshStates()
    {
        if (StateStrip is null || StateTransitionBox is null) return;
        var layout = _catalog.Layout;
        // A state take from Live Switch changes ActiveStateId and restores that look onto the
        // layout. Follow it here so the studio edits the state that is really showing. A take of
        // another state must never be captured into the chip that happened to be selected before.
        if (!_applyingState && !_stateCommand && !_stateLoading)
        {
            var active = string.IsNullOrWhiteSpace(layout.ActiveStateId) ? ScorebugLayout.MainStateId : layout.ActiveStateId;
            if (!string.Equals(active, _observedActiveStateId, StringComparison.OrdinalIgnoreCase)
                && layout.StateFor(active) is not null)
            {
                _observedActiveStateId = active;
                SelectOnlyState(active);
                _stateSignature = "";
            }
        }
                    if (layout.StateFor(_stateSelectionId) is null)
            {
                _stateSelectionId = ScorebugLayout.MainStateId;
                SelectOnlyState(_stateSelectionId);
            }
            PruneStateSelection(layout);
            var signature = layout.Id + "|" + _stateSelectionId + "|" + (layout.MainState is { } main
                ? $"{main.Name}:{main.Transition}:{main.Seconds:0.##}"
                : "-") + "|" + string.Join(";", layout.States.Select(state =>
                    $"{state.Id}:{state.Name}:{state.Transition}:{state.Seconds:0.##}"))
                + "|" + string.Join(",", _stateSelectedIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
        if (!string.Equals(signature, _stateSignature))
        {
            _stateSignature = signature;
            StateStrip.Children.Clear();
            StateStrip.Children.Add(StateChip(ScorebugLayout.MainStateId, "Main"));
            foreach (var state in layout.States) StateStrip.Children.Add(StateChip(state.Id, state.Name));
            if (layout.States.Count == 0)
                StateStrip.Children.Add(new TextBlock
                {
                    Text = "no saved looks yet", FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0x7E)),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
                });
        }
        _stateLoading = true;
        try
        {
            if (StateTransitionBox.Items.Count == 0)
                StateTransitionBox.ItemsSource = LayoutTransitions.Cast<object>()
                    .Concat(_catalog.Transitions.Select(clip => new MotionClipChoice(clip, "Saved · " + clip.Name))).ToArray();
            var state = SelectedLayoutState;
            var transition = state?.Transition ?? layout.Transition;
            StateTransitionBox.SelectedItem = state?.TransitionClip is { } custom
                ? (object)MotionChoice(StateTransitionBox, custom)
                : LayoutTransitions.FirstOrDefault(option => option.Transition == transition) ?? LayoutTransitions[1];
            if (!StateTransitionSecondsInput.IsKeyboardFocusWithin)
                StateTransitionSecondsInput.Text = (state?.Seconds ?? layout.TransitionSeconds).ToString("0.##");
            var selectedName = string.Equals(_stateSelectionId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
                ? "Main" : state?.Name ?? "Main";
            var editingCount = _stateSelectedIds.Count;
            var editingNames = new[] { ScorebugLayout.MainStateId }.Concat(layout.States.Select(item => item.Id))
                .Where(id => _stateSelectedIds.Contains(id))
                .Select(id => string.Equals(id, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
                    ? "Main" : layout.StateFor(id)?.Name ?? "Main");
            StateHintText.Text = (string.Equals(_stateSelectionId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
                ? $"  Main is the layout as designed · arrives on {transition} over {(state?.Seconds ?? layout.TransitionSeconds):0.##}s. Edits save automatically."
                : $"  {selectedName} · loaded in the studio · arrives on {transition} over {(state?.Seconds ?? layout.TransitionSeconds):0.##}s · edits save to this state automatically.")
                + (editingCount > 1
                    ? $" Editing {editingCount} selected states together: {string.Join(", ", editingNames)}."
                    : " Click another state chip to edit both together.");
        }
        finally { _stateLoading = false; }
    }

    Button StateChip(string id, string label)
    {
        var selected = _stateSelectedIds.Contains(id);
        var active = string.Equals(id, _stateSelectionId, StringComparison.OrdinalIgnoreCase);
        var button = new Button
        {
            Content = selected ? $"✓ {label}" : label, FontSize = 10, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 4, 0),
            MinHeight = 26, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            BorderThickness = new Thickness(selected ? 2 : 1),
            ToolTip = selected
                ? $"{label} — selected{(active ? " and loaded in the studio" : "")} · click to remove it from the selection"
                : $"Click {label} to select and edit it · click another state to edit both together"
        };
        if (selected) button.SetResourceReference(Control.BorderBrushProperty, "Accent");
        else button.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x3B, 0x4A));
        button.Click += (_, _) =>
        {
            // Flush a pending property edit into the states or design being left before the canvas
            // loads the next look. Otherwise the old state's debounced values landed on the newly
            // selected state and appeared to change every state at once.
            _propertySave.Stop();
            SaveProperties();
            var wasSelected = _stateSelectedIds.Contains(id);
            if (wasSelected)
            {
                // Clicking a selected chip takes it out of a multi-selection. The last selected
                // chip stays selected so there is always something to edit.
                if (_stateSelectedIds.Count <= 1) return;
                _stateSelectedIds.Remove(id);
                if (active)
                {
                    // The loaded state left the selection: load another selected state.
                    _stateSelectionId = _stateSelectedIds.First();
                    LoadStateLook(_stateSelectionId);
                    CueSounds.Play(SelectedLayoutState?.SoundPath);
                }
            }
            else
            {
                // Clicking another chip adds it to the selection and loads its look in the studio.
                _stateSelectedIds.Add(id);
                _stateSelectionId = id;
                LoadStateLook(id);
                CueSounds.Play(SelectedLayoutState?.SoundPath);
            }
            _stateSignature = "";
            Render();
            RefreshStates();
            SyncScoreSettings();
        };
        return button;
    }

    /// <summary>Collapses the states block so the layer list gets the full column.</summary>
    void StateCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (StateBody is null || StateChevron is null) return;
        var show = StateBody.Visibility != Visibility.Visible;
        StateBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        StateChevron.Text = show ? "▾" : "▸";
        StateCollapseButton.ToolTip = show ? "Collapse the layout states" : "Show the layout states";
    }

    void StateAdd_Click(object sender, RoutedEventArgs e)
    {
        var name = TextPromptWindow.Ask(this, "Layout state",
            "Name this look (for example: Clock only)", $"State {_catalog.Layout.States.Count + 1}");
        if (name is null) return;
        _propertySave.Stop();
        SaveProperties();
        _stateCommand = true;
        bool added;
        string id;
        try { added = _catalog.AddLayoutState(_catalog.Layout.Id, name, out id); }
        finally { _stateCommand = false; }
        if (!added) return;
        SelectOnlyState(id);
        _stateSignature = "";
        Render();
        RefreshStates();
        StateHintText.Text = $"  {name} saved from the canvas · every change you make now saves to it automatically.";
    }

    void StateRename_Click(object sender, RoutedEventArgs e)
    {
        if (string.Equals(_stateSelectionId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase))
        {
            StateHintText.Text = "  Main is the designed look; rename a saved state instead.";
            return;
        }
        var state = SelectedLayoutState;
        if (state is null) return;
        var name = TextPromptWindow.Ask(this, "Rename state", "New name", state.Name);
        if (name is null) return;
        _stateCommand = true;
        bool renamed;
        try { renamed = _catalog.RenameLayoutState(_catalog.Layout.Id, _stateSelectionId, name); }
        finally { _stateCommand = false; }
        if (!renamed) return;
        _stateSignature = "";
        Render();
        RefreshStates();
    }

    void StateRemove_Click(object sender, RoutedEventArgs e)
    {
        if (string.Equals(_stateSelectionId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase))
        {
            StateHintText.Text = "  Main cannot be removed — it is the layout as designed.";
            return;
        }
        _propertySave.Stop();
        SaveProperties();
        _stateCommand = true;
        bool removed;
        try { removed = _catalog.RemoveLayoutState(_catalog.Layout.Id, _stateSelectionId); }
        finally { _stateCommand = false; }
        if (!removed) return;
        SelectOnlyState(ScorebugLayout.MainStateId);
        _stateSignature = "";
        _applyingState = true;
        try { _catalog.ApplyLayoutState(_catalog.Layout.Id, ScorebugLayout.MainStateId, publish: false); }
        finally { _applyingState = false; }
        Render();
        RefreshStates();
    }

    /// <summary>
    /// A saved look is edited on its own. Every change made while a state is selected is written
    /// back into that state, so switching chips never carries one look's text, color or position
    /// into another and the states stay individual without pressing Update after each edit.
    /// </summary>
    // True while a state hand-over picker writes the layout: that is not an artwork edit, so the
    // selected state's look must not be captured back at the same time.
    bool _stateTransitionEditing;

    /// <summary>Writes the current canvas into the selected non-Main state. Called only after a
    /// local edit made in this studio: an external state take or automation change must never be
    /// captured into whichever state chip happens to be selected.</summary>
    void SaveSelectedState()
    {
        if (_applyingState || _historyApplying || _stateCommand || _stateAutoSaving || _stateLoading || _loading || _stateTransitionEditing) return;
        var layout = _catalog.Layout;
        PruneStateSelection(layout);
        var ids = _stateSelectedIds.ToList();
        var singleMain = ids.Count == 1 && string.Equals(ids[0], ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase);
        // Main is the designed look; once any state exists its Main snapshot must follow design edits
        // or taking Main later would restore an older design. Before the first state there is no
        // Main snapshot to keep in sync.
        if (singleMain && layout.MainState is null) return;
        if (!singleMain && ids.All(id => !string.Equals(id, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
                && layout.StateFor(id) is null)) return;
        _stateAutoSaving = true;
        var saved = false;
        try
        {
            // The look is written into every selected chip: one state behaves as before, several
            // selected states follow the edit together while keeping their own hand-over and sound.
            saved = singleMain
                ? _catalog.UpdateLayoutState(layout.Id, ScorebugLayout.MainStateId)
                : _catalog.UpdateLayoutStates(layout.Id, ids);
        }
        finally { _stateAutoSaving = false; }
        // The state snapshot belongs in the undo baseline too. Otherwise the next edit records
        // the old state look as its undo target, and undo after two edits brings back a stale state.
        if (saved && string.Equals(_historyLayoutId, _catalog.Layout.Id, StringComparison.OrdinalIgnoreCase))
            _historyBaseline = JsonSerializer.Serialize(_catalog.Layout);
        _stateSignature = "";
    }

    /// <summary>Runs one local canvas/artwork edit inside the studio, then saves the selected state.
    /// Replaces direct _catalog.Update calls in this window so auto-save cannot react to edits made
    /// by Live Switch, a macro or another window.</summary>
    void EditLayout(Action<ScorebugLayout> edit)
    {
        _localArtworkEdit++;
        try { _catalog.Update(edit); }
        finally { _localArtworkEdit--; }
        SaveSelectedState();
    }

    /// <summary>Runs a local catalog command (transition, score motion, link) without letting the
    /// external-change guard think another window changed the layout.</summary>
    void LocalCatalogEdit(Action action)
    {
        _localArtworkEdit++;
        try { action(); }
        finally { _localArtworkEdit--; }
    }

    /// <summary>Keeps the state chips honest when the layout is changed outside this window. A
    /// state take is followed; any other external edit returns the editor to Main so the next save
    /// cannot overwrite a saved state with somebody else's look.</summary>
    void TrackExternalStateChange()
    {
        if (_localArtworkEdit > 0 || _applyingState || _stateCommand || _stateAutoSaving || _stateLoading || _stateTransitionEditing) return;
        var layout = _catalog.Layout;
        var active = string.IsNullOrWhiteSpace(layout.ActiveStateId) ? ScorebugLayout.MainStateId : layout.ActiveStateId;
        if (!string.Equals(active, _observedActiveStateId, StringComparison.OrdinalIgnoreCase))
        {
            _observedActiveStateId = active;
            return;
        }
        if (string.Equals(_stateSelectionId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
            && _stateSelectedIds.Count == 1) return;
        if (!string.Equals(_stateSelectionId, ScorebugLayout.MainStateId, StringComparison.OrdinalIgnoreCase)
            && layout.StateFor(_stateSelectionId) is null) return;
        SelectOnlyState(ScorebugLayout.MainStateId);
        _stateSignature = "";
        RefreshStates();
    }

    void StateTransition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_stateLoading || _loading) return;
        var layout = _catalog.Layout;
        var state = SelectedLayoutState;
        var transition = state?.Transition ?? layout.Transition;
        MotionClip? clip = null;
        switch (StateTransitionBox.SelectedItem)
        {
            case MotionClipChoice choice:
                clip = choice.Clip;
                break;
            case LayoutTransitionOption option:
                transition = option.Transition;
                break;
            default:
                return;
        }
        // Choosing the hand-over must never look like an artwork edit and autosave the look back
        // over the state, or the state's own hand-over and its saved look fight each other.
        _stateTransitionEditing = true;
        try { _catalog.SetLayoutStateTransition(layout.Id, _stateSelectionId, transition,
            state?.Seconds ?? layout.TransitionSeconds, clip); }
        finally { _stateTransitionEditing = false; }
        _stateSignature = "";
        RefreshStates();
    }

    void StateTransitionSeconds_Changed(object sender, TextChangedEventArgs e)
    {
        if (_stateLoading || _loading) return;
        if (!double.TryParse(StateTransitionSecondsInput.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return;
        var layout = _catalog.Layout;
        var state = SelectedLayoutState;
        _stateTransitionEditing = true;
        try { _catalog.SetLayoutStateTransition(layout.Id, _stateSelectionId,
            state?.Transition ?? layout.Transition, seconds, state?.TransitionClip); }
        finally { _stateTransitionEditing = false; }
        _stateSignature = "";
    }

    /// <summary>
    /// Fills the score-animation rows for this layout. Each row is one exact signed score change,
    /// so +3 can shrink the wheel while +6 fades out, and the same row serves either team.
    /// </summary>
    void SyncScoreAnimations()
    {
        if(ScoreAnimationRows is null)return;
        var layout=_catalog.Layout;
        var rules=(layout.ScoreAnimations??[]).Where(rule=>!rule.IsEmpty).ToArray();
        var signature=layout.Id+"|"+string.Join(";",_catalog.Animations.Select(clip=>clip.Id+":"+clip.Name))
            +"|"+string.Join(";",rules.Select(rule=>
            $"{rule.Amount}:{rule.Clip?.Id}:{rule.Clip?.Name}:{rule.TargetId}:{rule.Seconds?.ToString("0.###",CultureInfo.InvariantCulture) ?? "auto"}:{rule.JumpHeight.ToString("0.###",CultureInfo.InvariantCulture)}"));
        _scoreAnimationLoading=true;
        try
        {
            if(!string.Equals(signature,_scoreAnimationSignature))
            {
                _scoreAnimationSignature=signature;
                ScoreAnimationRows.Children.Clear();
                foreach(var rule in rules)AddScoreAnimationRow(rule);
            }
            ScoreAnimationEmptyText.Visibility=_showHints&&rules.Length==0?Visibility.Visible:Visibility.Collapsed;
            ScoreAnimationHintText.Text=rules.Length==0
                ? "The motion each score change plays: +3 can shrink the wheel while +6 fades in."
                : "These motions play for the exact score change, whichever team scores.";
        }
        finally { _scoreAnimationLoading=false; }
        SyncScoreSettings();
    }

    void AddScoreAnimationRow(ScoreAnimationRule rule)
    {
        var amount=rule.Amount;
        // The row and its label read the window's theme brushes, so the box follows the theme
        // instead of keeping one hard-coded navy shade in every theme.
        var row=new Border
        {
            BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(6),
            Padding=new Thickness(8,5,8,5),
            Margin=new Thickness(0,0,0,5)
        };
        row.SetResourceReference(Border.BackgroundProperty,"OperatorSurfaceBrush");
        row.SetResourceReference(Border.BorderBrushProperty,"OperatorBorderBrush");
        var line=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var amountLabel=new TextBlock
        {
            Text=FormatScoreAmount(amount),Width=42,FontSize=12,FontWeight=FontWeights.Bold,
            VerticalAlignment=VerticalAlignment.Center
        };
        amountLabel.SetResourceReference(TextBlock.ForegroundProperty,"OperatorTextBrush");
        line.Children.Add(amountLabel);
        var picker=new ComboBox
        {
            Width=230,FontSize=10,MinHeight=26,Margin=new Thickness(0,0,6,0),Tag=amount,
            ToolTip="The motion this score change plays"
        };
        var choices=ScoreAnimationChoices().ToList();
        picker.ItemsSource=choices;
        // Match the stored motion exactly: by clip id first, then the saved clip or ready-made preset
        // of that name. A motion the library no longer holds is listed as Current instead of the row
        // silently falling back to None or to a preset that looks similar.
        var selected=FindScoreAnimationChoice(choices,rule.Clip)
            ??new ScoreAnimationChoice($"Current · {(string.IsNullOrWhiteSpace(rule.Clip?.Name)?"Motion":rule.Clip!.Name)}",rule.Clip?.Snapshot());
        if(!choices.Contains(selected))
        {
            choices.Add(selected);
            picker.ItemsSource=null;
            picker.ItemsSource=choices;
        }
        picker.SelectedItem=selected;
        picker.SelectionChanged+=ScoreAnimationChoice_Changed;
        line.Children.Add(picker);
        // Which layer the motion moves. Whole frame keeps the automatic choice: the layer that
        // printed the score, or every score layer when the value does not name one.
        var target=new ComboBox
        {
            Width=160,FontSize=10,MinHeight=26,Margin=new Thickness(0,0,6,0),Tag=amount,
            ToolTip="The layer this score motion moves"
        };
        SyncLayerChoices(target,rule.TargetId);
        target.SelectionChanged+=ScoreAnimationTarget_Changed;
        line.Children.Add(target);
        // How long this score change's motion runs. Auto keeps the clip's authored length; a
        // number overrides it, so +3 can be a quick pop while +6 takes its time.
        var time=new TextBox
        {
            Text=rule.Seconds?.ToString("0.##",CultureInfo.InvariantCulture)??"Auto",
            Width=54,FontSize=10,MinHeight=26,Margin=new Thickness(0,0,3,0),Tag=amount,
            TextAlignment=TextAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
            ToolTip="Seconds this score motion runs, or Auto for the clip's own length"
        };
        time.LostKeyboardFocus+=(_,_)=>CommitScoreAnimationTime(time,amount);
        time.KeyDown+=(_,e)=>{
            if(e.Key!=Key.Enter)return;
            CommitScoreAnimationTime(time,amount);
            e.Handled=true;
        };
        line.Children.Add(time);
        var secondsLabel=new TextBlock{Text="s",FontSize=10,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,4,0)};
        secondsLabel.SetResourceReference(TextBlock.ForegroundProperty,"OperatorTextBrush");
        line.Children.Add(secondsLabel);
        // Spin flip jump height: only the Spin flip motion uses it, so the field is hidden for
        // every other motion and cannot look like an option that does nothing.
        var jumpPanel=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,
            Visibility=IsSpinFlipScoreMotion(rule.Clip)?Visibility.Visible:Visibility.Collapsed};
        var jumpLabel=new TextBlock{Text="Jump",FontSize=10,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,0,3,0)};
        jumpLabel.SetResourceReference(TextBlock.ForegroundProperty,"OperatorTextBrush");
        jumpPanel.Children.Add(jumpLabel);
        var jump=new TextBox
        {
            Text=Math.Clamp(rule.JumpHeight,0,300).ToString("0.#",CultureInfo.InvariantCulture),
            Width=46,FontSize=10,MinHeight=26,Margin=new Thickness(0,0,2,0),Tag=amount,
            TextAlignment=TextAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
            ToolTip="How high Spin flip jumps, in design pixels (0–300)"
        };
        jump.LostKeyboardFocus+=(_,_)=>CommitScoreAnimationJumpHeight(jump,amount);
        jump.KeyDown+=(_,e)=>{
            if(e.Key!=Key.Enter)return;
            CommitScoreAnimationJumpHeight(jump,amount);
            e.Handled=true;
        };
        jumpPanel.Children.Add(jump);
        var jumpPx=new TextBlock{Text="px",FontSize=10,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,4,0)};
        jumpPx.SetResourceReference(TextBlock.ForegroundProperty,"OperatorTextBrush");
        jumpPanel.Children.Add(jumpPx);
        line.Children.Add(jumpPanel);
        line.Children.Add(SmallScoreVideoButton("Remove",amount,ScoreAnimationRemove_Click,
            "Remove this score animation"));
        row.Child=line;
        ScoreAnimationRows.Children.Add(row);
    }

    /// <summary>The motions a score value can play, then the show's saved animations by name.</summary>
    IEnumerable<ScoreAnimationChoice> ScoreAnimationChoices()
    {
        yield return new ScoreAnimationChoice("None",null);
        // Score changes roll a wheel, fade or slide a value. Ambient loops such as Bob and Sway
        // belong on a layer's own animation, so they are not offered here.
        foreach(var name in MotionClip.ScoreAnimationPresets)
            yield return new ScoreAnimationChoice($"Score · {name}",MotionClip.ScoreAnimationPreset(name));
        foreach(var clip in _catalog.Animations)
            yield return new ScoreAnimationChoice($"Saved · {clip.Name}",clip.Snapshot());
    }

    /// <summary>
    /// The choice that shows one stored score motion: its exact clip id first, then the saved
    /// library clip of that name, then the ready-made preset of that name (older saves carried a
    /// random id on a preset). Null when the motion is not in the list any more.
    /// </summary>
    static ScoreAnimationChoice? FindScoreAnimationChoice(IEnumerable<ScoreAnimationChoice> choices,MotionClip? clip)
    {
        if(clip is null||clip.IsEmpty)return null;
        var list=choices.ToList();
        return list.FirstOrDefault(choice=>choice.Clip is not null
                &&string.Equals(choice.Clip.Id,clip.Id,StringComparison.OrdinalIgnoreCase))
            ??list.FirstOrDefault(choice=>choice.Clip is not null
                &&choice.Label.StartsWith("Saved · ",StringComparison.Ordinal)
                &&string.Equals(choice.Clip.Name,clip.Name,StringComparison.OrdinalIgnoreCase))
            ??list.FirstOrDefault(choice=>choice.Clip is not null
                &&choice.Label.StartsWith("Score · ",StringComparison.Ordinal)
                &&string.Equals(choice.Clip.Name,clip.Name,StringComparison.OrdinalIgnoreCase));
    }

    void ScoreAnimationAdd_Click(object sender,RoutedEventArgs e)
    {
        var raw=TextPromptWindow.Ask(this,"Score animation","Score change (for example +3, +6 or -3)","+3");
        if(raw is null)return;
        if(!int.TryParse(raw.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out var amount)||amount==0)
        {
            ScoreAnimationHintText.Text="Enter a whole score change such as +6 or -3.";
            return;
        }
        // A new row starts on a ready-made score motion, so the value does something before a pick
        // is made.
        LocalCatalogEdit(()=>_catalog.ApplyScoreAnimationToLayout(amount,MotionClip.ScoreAnimationPreset("Pop")));
        SyncScoreAnimations();
    }

    void ScoreAnimationChoice_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_scoreAnimationLoading)return;
        if(sender is not ComboBox{Tag:int amount} picker)return;
        // A transient null while the list is rebuilt must never write "None" over a live rule.
        if(picker.SelectedIndex<0||picker.SelectedItem is not ScoreAnimationChoice choice)return;
        LocalCatalogEdit(()=>_catalog.ApplyScoreAnimationToLayout(amount,choice.Clip));
        SyncScoreAnimations();
    }

    void ScoreAnimationRemove_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{Tag:int amount})return;
        LocalCatalogEdit(()=>_catalog.ApplyScoreAnimationToLayout(amount,null));
        SyncScoreAnimations();
    }

    /// <summary>Commits the per-row time box. Auto or an empty box keeps the clip's own length.</summary>
    void CommitScoreAnimationTime(TextBox box,int amount)
    {
        if(_loading||_scoreAnimationLoading)return;
        var text=(box.Text??"").Trim();
        double? seconds=null;
        if(text.Length>0&&!string.Equals(text,"Auto",StringComparison.OrdinalIgnoreCase))
        {
            if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var parsed)
                ||!double.IsFinite(parsed)||parsed<=0)
            {
                var current=_catalog.Layout.ScoreAnimations?.FirstOrDefault(rule=>rule.Amount==amount);
                box.Text=current?.Seconds?.ToString("0.##",CultureInfo.InvariantCulture)??"Auto";
                return;
            }
            seconds=Math.Clamp(parsed,0.05,30);
        }
        var existing=_catalog.Layout.ScoreAnimations?.FirstOrDefault(rule=>rule.Amount==amount);
        if(existing?.Seconds==seconds)return;
        LocalCatalogEdit(()=>_catalog.ApplyScoreAnimationSecondsToLayout(amount,seconds));
        _scoreAnimationSignature="";
        SyncScoreAnimations();
    }

    /// <summary>True only for the Spin flip (Jump + flip) score motion: jump height means nothing on other motions.</summary>
    static bool IsSpinFlipScoreMotion(MotionClip? clip)
    {
        if (clip is null) return false;
        if (string.Equals(clip.Id, MotionClip.ScoreAnimationPreset("Spin flip").Id, StringComparison.OrdinalIgnoreCase)) return true;
        return clip.Name.Contains("Spin flip", StringComparison.OrdinalIgnoreCase)
            || clip.Name.Contains("Jump flip", StringComparison.OrdinalIgnoreCase)
            || clip.Name.Contains("Jump + flip", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Commits the per-row jump height box for a Spin flip score motion (0–300 design px).</summary>
    void CommitScoreAnimationJumpHeight(TextBox box,int amount)
    {
        if(_loading||_scoreAnimationLoading)return;
        var text=(box.Text??"").Trim();
        if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var parsed)
            ||!double.IsFinite(parsed)||parsed<0)
        {
            var current=_catalog.Layout.ScoreAnimations?.FirstOrDefault(rule=>rule.Amount==amount);
            box.Text=Math.Clamp(current?.JumpHeight??20,0,300).ToString("0.#",CultureInfo.InvariantCulture);
            return;
        }
        var jump=Math.Clamp(parsed,0,300);
        var existing=_catalog.Layout.ScoreAnimations?.FirstOrDefault(rule=>rule.Amount==amount);
        if(existing is not null&&Math.Abs(existing.JumpHeight-jump)<0.001)return;
        LocalCatalogEdit(()=>_catalog.ApplyScoreAnimationJumpHeightToLayout(amount,jump));
        _scoreAnimationSignature="";
        SyncScoreAnimations();
    }

    /// <summary>One layer a score motion can be aimed at. An empty id is the automatic choice.</summary>
    sealed record LayerChoice(string Id,string Label){public override string ToString()=>Label;}

    string _layerChoiceSignature="";

    /// <summary>Every layer of this layout, with its group names, plus the automatic choice.</summary>
    List<LayerChoice> LayerChoices()
    {
        var layout=_catalog.Layout;
        var choices=new List<LayerChoice>{new("","Whole frame (automatic)")};
        foreach(var element in layout.Elements)
        {
            var groups=element.AllGroups.Select(layout.GroupNameOf)
                .Where(name=>!string.IsNullOrWhiteSpace(name)).ToArray();
            choices.Add(new LayerChoice(element.Id,groups.Length==0
                ?element.Name
                :$"{element.Name} · {string.Join(", ",groups)}"));
        }
        return choices;
    }

    /// <summary>
    /// Fills a layer picker without rebuilding it on every sync, so an open list is not closed under
    /// the operator's hand. The stored id is selected, or the automatic choice when it is gone.
    /// </summary>
    void SyncLayerChoices(ComboBox box,string? selectedId)
    {
        var layout=_catalog.Layout;
        var signature=layout.Id+"|"+string.Join(";",layout.Elements.Select(element=>
            $"{element.Id}:{element.Name}:{string.Join(",",element.AllGroups)}"));
        if(!string.Equals(signature,_layerChoiceSignature)||box.ItemsSource is null)
        {
            _layerChoiceSignature=signature;
            box.ItemsSource=LayerChoices();
        }
        var layers=(List<LayerChoice>)box.ItemsSource;
        box.SelectedItem=layers.FirstOrDefault(choice=>
            string.Equals(choice.Id,(selectedId??"").Trim(),StringComparison.OrdinalIgnoreCase))??layers[0];
    }

    void ScoreAnimationTarget_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_scoreAnimationLoading)return;
        if(sender is not ComboBox{Tag:int amount} picker)return;
        if(picker.SelectedIndex<0||picker.SelectedItem is not LayerChoice choice)return;
        LocalCatalogEdit(()=>_catalog.ApplyScoreAnimationTargetToLayout(amount,choice.Id));
        _scoreAnimationSignature="";
        SyncScoreAnimations();
    }

    Button SmallScoreVideoButton(string text,int amount,RoutedEventHandler handler,string tip)
    {
        var button=new Button
        {
            Content=text,FontSize=10,Padding=new Thickness(8,3,8,3),Margin=new Thickness(5,0,0,0),
            MinHeight=26,Tag=amount,ToolTip=tip
        };
        button.Click+=handler;
        return button;
    }

    static string FormatScoreAmount(int amount)=>amount>0?$"+{amount}":amount.ToString();

    // ---------- default score motion, sound cues and state-to-state hand-overs ----------

    bool _defaultScoreLoading;
    string _defaultChoiceLabels="";

    /// <summary>
    /// Fills the default score motion, the three sound pickers and the saved state hand-overs. It
    /// runs whenever the rows are rebuilt or the studio selection changes, so a new saved clip or
    /// state appears here without reopening the window.
    /// </summary>
    void SyncScoreSettings()
    {
        if(DefaultScoreAnimationBox is null||StateTransitionRows is null)return;
        var layout=_catalog.Layout;
        SyncDefaultScoreAnimation(layout);
        SyncSoundCues(layout);
        SyncStateTransitions(layout);
    }

    void SyncDefaultScoreAnimation(ScorebugLayout layout)
    {
        if(DefaultScoreAnimationBox is null)return;
        _defaultScoreLoading=true;
        try
        {
            var choices=ScoreAnimationChoices().ToList();
            var current=layout.DefaultScoreAnimation;
            var selected=FindScoreAnimationChoice(choices,current);
            if(current is not null&&!current.IsEmpty&&selected is null)
            {
                selected=new ScoreAnimationChoice($"Current · {current.Name}",current.Snapshot());
                choices.Add(selected);
            }
            var labels=string.Join("|",choices.Select(choice=>choice.Label));
            if(!string.Equals(labels,_defaultChoiceLabels)||DefaultScoreAnimationBox.ItemsSource is not IEnumerable<ScoreAnimationChoice>)
            {
                _defaultChoiceLabels=labels;
                DefaultScoreAnimationBox.ItemsSource=choices;
            }
            // Select the instance inside the box's own list: a freshly built choice is a different
            // object, and WPF clears the selection when it cannot find the item it was handed.
            var boxChoices=(DefaultScoreAnimationBox.ItemsSource as IEnumerable<ScoreAnimationChoice>)?.ToList()??choices;
            var boxSelected=FindScoreAnimationChoice(boxChoices,current)??boxChoices[0];
            DefaultScoreAnimationBox.SelectedItem=current is null||current.IsEmpty
                ?boxChoices[0]
                :boxSelected;
            if(DefaultScoreAnimationTargetBox is not null)
                SyncLayerChoices(DefaultScoreAnimationTargetBox,layout.DefaultScoreAnimationTargetId);
            if(DefaultScoreJumpHeightInput is not null)
                DefaultScoreJumpHeightInput.Text=Math.Clamp(layout.DefaultScoreAnimationJumpHeight,0,300).ToString("0.#",CultureInfo.InvariantCulture);
            if(DefaultScoreJumpPanel is not null)
                DefaultScoreJumpPanel.Visibility=IsSpinFlipScoreMotion(current)?Visibility.Visible:Visibility.Collapsed;
            if(DefaultScoreAnimationHintText is not null)
                DefaultScoreAnimationHintText.Text=current is null
                    ?"Any score change with no row of its own prints with no motion."
                    :$"Any score change with no row of its own plays {current.Name}.";
        }
        finally{_defaultScoreLoading=false;}
    }

    void DefaultScoreAnimation_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_defaultScoreLoading)return;
        if(DefaultScoreAnimationBox.SelectedIndex<0||DefaultScoreAnimationBox.SelectedItem is not ScoreAnimationChoice choice)return;
        // The layer the default motion was aimed at is kept when only the motion changes.
        var target=_catalog.Layout.DefaultScoreAnimationTargetId;
        EditLayout(layout=>layout.SetDefaultScoreAnimation(choice.Clip,target));
        if(DefaultScoreJumpPanel is not null)
            DefaultScoreJumpPanel.Visibility=IsSpinFlipScoreMotion(choice.Clip)?Visibility.Visible:Visibility.Collapsed;
        if(DefaultScoreAnimationHintText is not null)
            DefaultScoreAnimationHintText.Text=choice.Clip is null
                ?"Any score change with no row of its own prints with no motion."
                :$"Any score change with no row of its own plays {choice.Label}.";
    }

    void DefaultScoreAnimationTarget_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_defaultScoreLoading)return;
        if(DefaultScoreAnimationTargetBox?.SelectedItem is not LayerChoice choice)return;
        LocalCatalogEdit(()=>_catalog.ApplyDefaultScoreAnimationTargetToLayout(choice.Id));
        if(DefaultScoreAnimationHintText is not null)
            DefaultScoreAnimationHintText.Text=choice.Id.Length==0
                ?"Any score change with no row of its own plays on the layer that changed."
                :$"Any score change with no row of its own plays on {choice.Label}.";
    }

    /// <summary>Commits the default Spin flip jump height box.</summary>
    void CommitDefaultScoreJumpHeight()
    {
        if(_loading||_defaultScoreLoading||DefaultScoreJumpHeightInput is null)return;
        if(!double.TryParse(DefaultScoreJumpHeightInput.Text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var parsed)
            ||!double.IsFinite(parsed)||parsed<0)
        {
            DefaultScoreJumpHeightInput.Text=Math.Clamp(_catalog.Layout.DefaultScoreAnimationJumpHeight,0,300).ToString("0.#",CultureInfo.InvariantCulture);
            return;
        }
        var jump=Math.Clamp(parsed,0,300);
        if(Math.Abs(_catalog.Layout.DefaultScoreAnimationJumpHeight-jump)<0.001)return;
        LocalCatalogEdit(()=>_catalog.ApplyDefaultScoreAnimationJumpHeightToLayout(jump));
        DefaultScoreJumpHeightInput.Text=jump.ToString("0.#",CultureInfo.InvariantCulture);
    }

    void DefaultScoreJumpHeight_Commit(object sender,KeyboardFocusChangedEventArgs e)=>CommitDefaultScoreJumpHeight();

    void DefaultScoreJumpHeight_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;
        CommitDefaultScoreJumpHeight();
        e.Handled=true;
    }

    static string SoundLabel(string? path)=>
        string.IsNullOrWhiteSpace(path)?"none":System.IO.Path.GetFileName(path.Trim());

    void SyncSoundCues(ScorebugLayout layout)
    {
        if(SwitchSoundText is null)return;
        SwitchSoundText.Text=SoundLabel(layout.SwitchSoundPath);
        SwitchSoundText.ToolTip=layout.SwitchSoundPath;
        SwitchSoundClearButton.IsEnabled=!string.IsNullOrWhiteSpace(layout.SwitchSoundPath);
        var state=SelectedLayoutState;
        StateSoundText.Text=SoundLabel(state?.SoundPath);
        StateSoundText.ToolTip=state?.SoundPath;
        StateSoundButton.IsEnabled=state is not null;
        StateSoundClearButton.IsEnabled=state is not null&&!string.IsNullOrWhiteSpace(state.SoundPath);
        var element=Selected;
        LayerSoundText.Text=SoundLabel(element?.LayerOffSoundPath);
        LayerSoundText.ToolTip=element?.LayerOffSoundPath;
        LayerSoundButton.IsEnabled=element is not null;
        LayerSoundClearButton.IsEnabled=element is not null&&!string.IsNullOrWhiteSpace(element.LayerOffSoundPath);
    }

    string? PickSoundFile(string title)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog
        {
            Title=title,
            Filter="Sound (*.wav;*.mp3;*.wma;*.m4a;*.aac)|*.wav;*.mp3;*.wma;*.m4a;*.aac|All files (*.*)|*.*"
        };
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    }

    void SwitchSound_Click(object sender,RoutedEventArgs e)
    {
        var path=PickSoundFile("Choose the sound for this layout going on air");
        if(path is null)return;
        EditLayout(layout=>layout.SwitchSoundPath=path);
        CueSounds.Play(path);
        SyncScoreSettings();
    }

    void SwitchSoundClear_Click(object sender,RoutedEventArgs e)
    {
        EditLayout(layout=>layout.SwitchSoundPath="");
        SyncScoreSettings();
    }

    void StateSound_Click(object sender,RoutedEventArgs e)
    {
        var state=SelectedLayoutState;
        if(state is null)return;
        var path=PickSoundFile($"Choose the sound for {state.Name}");
        if(path is null)return;
        var id=state.Id;
        EditLayout(layout=>
        {
            var target=layout.StateFor(id);
            if(target is not null)target.SoundPath=path;
        });
        CueSounds.Play(path);
        SyncScoreSettings();
    }

    void StateSoundClear_Click(object sender,RoutedEventArgs e)
    {
        var state=SelectedLayoutState;
        if(state is null)return;
        var id=state.Id;
        EditLayout(layout=>
        {
            var target=layout.StateFor(id);
            if(target is not null)target.SoundPath="";
        });
        SyncScoreSettings();
    }

    void LayerSound_Click(object sender,RoutedEventArgs e)
    {
        var element=Selected;
        if(element is null)return;
        var path=PickSoundFile($"Choose the sound for {element.Name} switching off");
        if(path is null)return;
        var id=element.Id;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(item=>string.Equals(item.Id,id,StringComparison.OrdinalIgnoreCase));
            if(target is not null)target.LayerOffSoundPath=path;
        });
        CueSounds.Play(path);
        SyncScoreSettings();
    }

    void LayerSoundClear_Click(object sender,RoutedEventArgs e)
    {
        var element=Selected;
        if(element is null)return;
        var id=element.Id;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(item=>string.Equals(item.Id,id,StringComparison.OrdinalIgnoreCase));
            if(target is not null)target.LayerOffSoundPath="";
        });
        SyncScoreSettings();
    }

    sealed record StatePick(string Id,string Label){public override string ToString()=>Label;}
    sealed record StatePair(string From,string To);

    static string StateNameOf(ScorebugLayout layout,string? id)=>
        string.Equals(id,ScorebugLayout.MainStateId,StringComparison.OrdinalIgnoreCase)
            ?"Main"
            :layout.StateFor(id)?.Name??"removed state";

    List<StatePick> StatePicks()
    {
        var layout=_catalog.Layout;
        var picks=new List<StatePick>{new(ScorebugLayout.MainStateId,"Main")};
        foreach(var state in layout.States) picks.Add(new StatePick(state.Id,state.Name));
        return picks;
    }

    void SyncStateTransitions(ScorebugLayout layout)
    {
        if(StateFromBox is null||StateToBox is null||StateTransitionRows is null)return;
        var picks=StatePicks();
        var from=(StateFromBox.SelectedItem as StatePick)?.Id;
        var to=(StateToBox.SelectedItem as StatePick)?.Id;
        StateFromBox.ItemsSource=picks;
        StateToBox.ItemsSource=picks.ToList();
        StateFromBox.SelectedItem=picks.FirstOrDefault(pick=>string.Equals(pick.Id,from,StringComparison.OrdinalIgnoreCase))??picks[0];
        StateToBox.SelectedItem=picks.FirstOrDefault(pick=>string.Equals(pick.Id,to,StringComparison.OrdinalIgnoreCase))
            ??picks[Math.Min(1,picks.Count-1)];
        var rules=layout.StateTransitions??[];
        StateTransitionRows.Children.Clear();
        // Building a row selects its clip, which must not be read back as a new choice.
        _stateClipLoading=true;
        try
        {
        foreach(var rule in rules)
        {
            var pair=new StatePair(rule.FromStateId,rule.ToStateId);
            var row=new DockPanel{Margin=new Thickness(0,0,0,3)};
            var remove=new Button{Content="Remove",FontSize=10,Padding=new Thickness(8,2,8,2),Margin=new Thickness(6,0,0,0),Tag=pair,
                ToolTip="Remove this state hand-over"};
            remove.Click+=StateTransitionRemove_Click;
            DockPanel.SetDock(remove,Dock.Right);
            row.Children.Add(remove);
            var build=new Button{Content="Design…",FontSize=10,Padding=new Thickness(8,2,8,2),Margin=new Thickness(6,0,0,0),Tag=pair,
                ToolTip="Open this pair's clip in the Transition Builder"};
            build.Click+=StateTransitionBuild_Click;
            DockPanel.SetDock(build,Dock.Right);
            row.Children.Add(build);
            // Which animation this pair plays: a built-in hand-over, a clip saved in the Transition
            // Builder, or the arriving state's own hand-over.
            var clipPicker=new ComboBox
            {
                Width=230,FontSize=10,MinHeight=26,Margin=new Thickness(6,0,0,0),Tag=pair,
                ToolTip="Which animation this state change plays"
            };
            var options=StateTransitionChoices(rule.Clip);
            clipPicker.ItemsSource=options;
            clipPicker.SelectedItem=options.FirstOrDefault(option=>option.Matches(rule.Clip))??options[0];
            clipPicker.SelectionChanged+=StateTransitionClip_Changed;
            DockPanel.SetDock(clipPicker,Dock.Right);
            row.Children.Add(clipPicker);
            row.Children.Add(new TextBlock
            {
                Text=$"{StateNameOf(layout,rule.FromStateId)}  →  {StateNameOf(layout,rule.ToStateId)}   ·   {rule.Clip?.Name??"no clip"}",
                FontSize=10,Foreground=new SolidColorBrush(Color.FromRgb(0x93,0xA0,0xB2)),
                VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis
            });
            StateTransitionRows.Children.Add(row);
        }
        }
        finally{_stateClipLoading=false;}
        if(StateTransitionEmptyText is not null)
            StateTransitionEmptyText.Visibility=rules.Count==0&&_showHints?Visibility.Visible:Visibility.Collapsed;
    }

    bool _stateClipLoading;

    void StateTransitionAdd_Click(object sender,RoutedEventArgs e)
    {
        if(StateFromBox.SelectedItem is not StatePick from||StateToBox.SelectedItem is not StatePick to)return;
        if(string.Equals(from.Id,to.Id,StringComparison.OrdinalIgnoreCase))
        {
            StateTransitionHintText.Text="Pick two different states — a state cannot transition to itself.";
            return;
        }
        _stateTransitionEditing = true;
        try { EditLayout(layout=>layout.SetStateTransition(from.Id,to.Id,MotionClip.TransitionPreset("Dissolve"))); }
        finally { _stateTransitionEditing = false; }
        StateTransitionHintText.Text=$"Saved {from.Label} → {to.Label}. Design its clip or pick a saved one.";
        SyncScoreSettings();
    }

    void StateTransitionRemove_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{Tag:StatePair pair})return;
        _stateTransitionEditing = true;
        try { EditLayout(layout=>layout.SetStateTransition(pair.From,pair.To,null)); }
        finally { _stateTransitionEditing = false; }
        StateTransitionHintText.Text="Removed. The state's own hand-over is used again for that change.";
        SyncScoreSettings();
    }

    void StateTransitionBuild_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{Tag:StatePair pair})return;
        var layout=_catalog.Layout;
        var existing=layout.StateTransitionFor(pair.From,pair.To);
        var known=_catalog.Transitions.Select(clip=>clip.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var maker=new MotionMakerWindow(MotionKind.Transition,_catalog,_engine,PreferencesStore.Load().Theme,
            existing?.Snapshot(),layout.Id){Owner=this};
        maker.ShowDialog();
        // The maker saves into the library. An edit keeps its id; a brand new clip is the one that
        // did not exist before the window opened.
        MotionClip? made=existing is null
            ?null
            :_catalog.Transitions.FirstOrDefault(clip=>string.Equals(clip.Id,existing.Id,StringComparison.OrdinalIgnoreCase));
        made??=_catalog.Transitions.LastOrDefault(clip=>!known.Contains(clip.Id));
        if(made is null)return;
        _stateTransitionEditing = true;
        try { EditLayout(edit=>edit.SetStateTransition(pair.From,pair.To,made)); }
        finally { _stateTransitionEditing = false; }
        var current=_catalog.Layout;
        StateTransitionHintText.Text=$"Saved · {made.Name} joins {StateNameOf(current,pair.From)} → {StateNameOf(current,pair.To)}.";
        SyncScoreSettings();
    }

    /// <summary>One animation a state pair can play. A null clip means the state's own hand-over.</summary>
    sealed record StateClipChoice(string Label,MotionClip? Clip)
    {
        public override string ToString()=>Label;

        public bool Matches(MotionClip? clip)=>clip is null
            ?Clip is null
            :Clip is not null&&(string.Equals(Clip.Id,clip.Id,StringComparison.OrdinalIgnoreCase)
                ||string.Equals(Clip.Name,clip.Name,StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The animations a state pair can be given: the built-in hand-overs, every clip saved in the
    /// Transition Builder and every saved animation. A clip the pair already holds is listed too, so
    /// a designed hand-over is never shown as "none".
    /// </summary>
    List<StateClipChoice> StateTransitionChoices(MotionClip? current)
    {
        var options=new List<StateClipChoice>{new("State's own hand-over",null)};
        foreach(var name in MotionClip.TransitionPresets)
            options.Add(new StateClipChoice($"Preset · {name}",MotionClip.TransitionPreset(name)));
        foreach(var clip in _catalog.Transitions)
            if(clip is not null&&!clip.IsEmpty)options.Add(new StateClipChoice($"Saved · {clip.Name}",clip.Snapshot()));
        foreach(var clip in _catalog.Animations)
            if(clip is not null&&!clip.IsEmpty)options.Add(new StateClipChoice($"Animation · {clip.Name}",clip.Snapshot()));
        if(current is not null&&!options.Any(option=>option.Matches(current)))
            options.Add(new StateClipChoice($"Current · {current.Name}",current.Snapshot()));
        return options;
    }

    void StateTransitionClip_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_stateLoading||_stateClipLoading)return;
        if(sender is not ComboBox{Tag:StatePair pair} picker)return;
        if(picker.SelectedItem is not StateClipChoice choice)return;
        _stateTransitionEditing = true;
        try { EditLayout(layout=>layout.SetStateTransition(pair.From,pair.To,choice.Clip)); }
        finally { _stateTransitionEditing = false; }
        var current=_catalog.Layout;
        StateTransitionHintText.Text=choice.Clip is null
            ?$"Cleared. {StateNameOf(current,pair.From)} → {StateNameOf(current,pair.To)} uses the arriving state's own hand-over."
            :$"Saved · {choice.Label} joins {StateNameOf(current,pair.From)} → {StateNameOf(current,pair.To)}.";
        SyncScoreSettings();
    }

    /// <summary>Where the value sits inside its box, offered beside the text content.</summary>
        sealed record AlignOption(ScorebugTextAlign Align, string Label) { public override string ToString() => Label; }
    sealed record ScoreAnimationChoice(string Label, MotionClip? Clip) { public override string ToString() => Label; }
    sealed record LogicFieldChoice(AutomationField Field, string Label) { public override string ToString() => Label; }
    sealed record LogicOperatorChoice(AutomationOperator Operator, string Label) { public override string ToString() => Label; }
    sealed record LogicActionChoice(ElementLogicAction Action, string Label) { public override string ToString() => Label; }

    static readonly AlignOption[] AlignOptions =
    [
        new(ScorebugTextAlign.Left, "Left"),
        new(ScorebugTextAlign.Center, "Center"),
        new(ScorebugTextAlign.Right, "Right")
    ];

    static readonly PeriodOption[] PeriodOptions =
    [
        new(null, "Follow game default"),
        new("Full", "Quarter 1"),
        new("Short", "Q1"),
        new("BeforeQ", "1Q (2Q, 3Q…)"),
        new("Number", "1"),
        new("Ordinal", "1st")
    ];

    static readonly GameClockFinalOption[] GameClockFinalOptions =
    [
        new(GameClockFinalStyle.Final, "Always Final (even with OT)"),
        new(GameClockFinalStyle.FinalOT, "Final/OT"),
        new(GameClockFinalStyle.FinalOTCount, "Final/2OT (count overtimes)")
    ];

    static readonly TimecodeOption[] TimecodeOptions =
    [
        new("Seconds", "HH:MM:SS"),
        new("Minutes", "HH:MM"),
        new(null, "HH:MM:SS:MS"),
        new("TwelveSeconds", "HH:MM:SS AM/PM"),
        new("TwelveMinutes", "HH:MM AM/PM"),
        new("Twelve", "HH:MM:SS:MS AM/PM")
    ];

    static readonly ColorSourceOption[] ColorSources =
    [
        new(ScorebugColorSource.Custom, "Custom color"),
        new(ScorebugColorSource.HomePrimary, "Home · primary"),
        new(ScorebugColorSource.HomeSecondary, "Home · secondary"),
        new(ScorebugColorSource.AwayPrimary, "Visitors · primary"),
        new(ScorebugColorSource.AwaySecondary, "Visitors · secondary")
    ];

    static readonly LogoOption[] Logos =
    [
        new(ScorebugLogoSide.Home, "Home team logo"),
        new(ScorebugLogoSide.Away, "Visitors team logo"),
        new(ScorebugLogoSide.None, "Custom image")
    ];

    static readonly PlayerPhotoSideOption[] PlayerPhotoSides =
    [
        new(ScorebugPlayerPhotoSide.None, "Fixed image / no player"),
        new(ScorebugPlayerPhotoSide.Home, "Selected home player"),
        new(ScorebugPlayerPhotoSide.Away, "Selected visitors player")
    ];

    static readonly string[] JumpDirectionLabels =
    [
        "360° left to right (default)",
        "360° right to left",
        "360° down to up",
        "360° up to down"
    ];

    sealed record DownscalePreset(string Label,string Key,int Width,int Height);
    static readonly DownscalePreset[] DownscalePresets =
    [
        new("Auto · next smaller","Auto",0,0),
        new("4K UHD · 3840 × 2160","4K",3840,2160),
        new("QHD · 2560 × 1440","QHD",2560,1440),
        new("1080p · 1920 × 1080","1080p",1920,1080),
        new("720p · 1280 × 720","720p",1280,720),
        new("480p · 854 × 480","480p",854,480),
        new("Custom","Custom",0,0)
    ];

    public ScorebugEditorWindow(ScorebugCatalog catalog, GameEngine engine, MediaPlayback? playback=null, string theme="Dark", AutomationRuntime? automation=null, NodeService? nodes=null)
    {
        InitializeComponent(); _catalog=catalog; _engine=engine; _playback=playback; _theme=theme; _automation=automation; _nodes=nodes;
        _observedActiveStateId = string.IsNullOrWhiteSpace(catalog.Layout.ActiveStateId) ? ScorebugLayout.MainStateId : catalog.Layout.ActiveStateId;
        if (catalog.Layout.StateFor(_observedActiveStateId) is not null) _stateSelectionId = _observedActiveStateId;
        SendToNodesButton.Visibility = nodes is null ? Visibility.Collapsed : Visibility.Visible;
        GroupResizeHandle.PreviewMouseLeftButtonDown+=Resize_MouseDown;
        GroupResizeHandle.PreviewMouseMove+=Resize_MouseMove;
        GroupResizeHandle.PreviewMouseLeftButtonUp+=Resize_MouseUp;
        ThemeManager.Apply(this,theme);
        ApplyTipVisibility(PreferencesStore.Load().ShowHeadingHints);
        _canvasResizeItemsLoading=true;
        try { CanvasResizeItemsInput.IsChecked=PreferencesStore.Load().LayoutResizeItems; }
        finally { _canvasResizeItemsLoading=false; }
        // The studio opens filling the desktop (windowed, so the title bar and taskbar stay), and it
        // can never be sized past the working area: a window that runs off the bottom of the screen
        // hides the lower edge of the artwork, which read as a canvas you could not drag into.
        var work=SystemParameters.WorkArea;
        MinWidth=Math.Min(MinWidth,Math.Max(720,work.Width-40));
        MinHeight=Math.Min(MinHeight,Math.Max(480,work.Height-40));
        MaxWidth=work.Width; MaxHeight=work.Height;
        Width=MaxWidth; Height=MaxHeight;
        WindowState=WindowState.Maximized;
        // Follow it onto a portrait or higher-DPI monitor without running off the screen.
        ScreenFit.Track(this);
        RefreshMotionLists();
        BuildLogicPanel();
        RefreshLogicPanel();
        BuildBlendPanel();
        RefreshBlendPanel();
        BuildEffectPanel();
        RefreshEffectPanel();
        Layers.SelectionChanged += (_, _) => { RefreshLogicPanel(); RefreshBlendPanel(); RefreshEffectPanel(); SyncScoreSettings(); };
        // Saved clips are offered beside the presets by RefreshMotionLists.
        // Built-in arrivals plus the show's named transitions, by RefreshLayoutTransitionChoices.
        ShapeInput.ItemsSource=Enum.GetValues<ScorebugShape>();
        DownscalePresetInput.ItemsSource=DownscalePresets.Select(p=>p.Label).ToArray();
        DownscalePresetInput.SelectedIndex=0;
        IconInput.ItemsSource=Enum.GetValues<ScorebugIcon>();
        RefreshIconChoices();
        // Choosing a made icon sets both halves of the choice at once, so an element can never be
        // left asking for a made icon with nothing chosen.
        IconCustomInput.SelectionChanged += (_, _) =>
        {
            if(_loading||IconCustomInput.SelectedItem is not CustomIconChoice choice||Selected is null)return;
            var id=Selected.Id;
            EditLayout(layout=>
            {
                var target=layout.Elements.FirstOrDefault(z=>z.Id==id);
                if(target is null)return;
                target.Icon=ScorebugIcon.Custom;
                target.CustomIconId=choice.Icon.Id;
            });
            IconInput.SelectedItem=ScorebugIcon.Custom;
            RefreshAllVisuals(); Render(); UpdatePropertyVisibility();
        };
        PeriodFormatInput.ItemsSource=PeriodOptions;
        GameClockFinalInput.ItemsSource=GameClockFinalOptions;
        TimecodeFormatInput.ItemsSource=TimecodeOptions;
        TransitionJumpDirectionInput.ItemsSource=JumpDirectionLabels;
        TextAlignInput.ItemsSource=AlignOptions;
        ForegroundSourceInput.ItemsSource=ColorSources;
        BackgroundSourceInput.ItemsSource=ColorSources;
        GradientSourceInput.ItemsSource=ColorSources;
        BorderSourceInput.ItemsSource=ColorSources;
        LogoInput.ItemsSource=Logos;
        PlayerPhotoSideInput.ItemsSource=PlayerPhotoSides;
        FontInput.ItemsSource=FontCatalog.All;
        _audioOptions=new[]{new AudioOption(null,"Default output")}
            .Concat(AudioRouter.Devices().Select(device=>new AudioOption(device.Id,device.Name))).ToArray();
        AudioDeviceInput.ItemsSource=_audioOptions;
        // The guard goes on before the list is filled: a ComboBox with SelectedIndex in its XAML
        // picks row 0 the moment it receives items, and that fake selection used to resize every
        // starting template to 1280 × 720 as the studio opened — which is why a 1920 × 1080 board
        // could never keep its size and looked squashed and uneditable.
        _canvasLoading=true;
        CanvasPreset.ItemsSource=ScorebugLayout.SizePresets.Select(p=>p.Name).ToArray();
        CanvasPreset.SelectedIndex=PresetIndex(catalog.Layout.Width,catalog.Layout.Height);
        CanvasWidthInput.Text=catalog.Layout.Width.ToString();
        CanvasHeightInput.Text=catalog.Layout.Height.ToString();
        _canvasLoading=false;
        PlayerSideInput.ItemsSource=new[]{new PlayerSideOption(true,"Home"),new PlayerSideOption(false,"Visitors")};
        PlayerSideInput.SelectedIndex=0;
        PlayerPickInput.ItemsSource=new[]{new PlayerChoice(null,"Selected player — whoever is on the graphic")};
        PlayerFieldInput.ItemsSource=PlayerFields.All(null,_engine.State.SportId).Select(field=>new PlayerFieldOption(field,PlayerFieldLabel(field))).ToArray();
        _propertySave.Tick+=(_,_)=>{_propertySave.Stop();if(_resizing||_resizeSettling)return;SaveProperties();RefreshAllVisuals();};
        _catalog.Changed += Render;
        _catalog.Changed += CaptureLayoutHistory;
        _catalog.Changed += TrackExternalStateChange;
        _engine.Changed += RefreshBoundText;
        // A timecode changes 25 times a second; plain time and date text needs one tick a second.
        // The old one-second tick made a timecode in the studio jump once a second.
        _wallClock.Tick+=(_,_)=>{
            var wanted=UsesTimecode()?TimeSpan.FromMilliseconds(40):TimeSpan.FromSeconds(1);
            if(Math.Abs((_wallClock.Interval-wanted).TotalMilliseconds)>0.5)_wallClock.Interval=wanted;
            if(UsesTimecode()||UsesWallClock())RefreshWallClockText();};
        _wallClock.Start();
        // Every text field in the property panel commits on Enter. The window handler below also
        // covers Enter, but wiring the boxes themselves means a field always settles even when it
        // lives inside a template the window-level preview never sees.
        foreach(var box in Descendants<TextBox>(PropertyPanel))
            box.KeyDown+=(_,e)=>
            {
                // A multi-line box (the content field) keeps Enter: it inserts a line instead of
                // leaving the value the operator is writing.
                if(e.Key!=Key.Enter||box.AcceptsReturn)return;
                _propertySave.Stop(); SaveProperties(); RefreshAllVisuals();
                e.Handled=true;
                ReleaseFocus();
            };
        Render();
        ResetHistory();
    }

    /// <summary>A fresh copy of a linked part follows the original; a fresh copy of anything else
    /// starts its own link group so the two can be edited as one.</summary>
    static void LinkCopies(ScorebugElement original,ScorebugElement copy)
    {
        if(string.IsNullOrWhiteSpace(original.LinkId))original.LinkId=original.Id;
        copy.LinkId=original.LinkId;
    }

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T match)yield return match;
            foreach(var nested in Descendants<T>(child))yield return nested;
        }
    }

    /// <summary>True when any element prints the date or the time of day.</summary>
    bool UsesWallClock()
    {
        foreach(var item in _catalog.Layout.Elements)
            if(item.Content.Contains("{{TIME}}",StringComparison.OrdinalIgnoreCase)||item.Content.Contains("{{DATE}}",StringComparison.OrdinalIgnoreCase)||item.Content.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    /// <summary>True when any element prints a timecode, which changes 25 times a second.</summary>
    bool UsesTimecode()
    {
        foreach(var item in _catalog.Layout.Elements)
            if(item.Content.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    /// <summary>Writes only the time, date and timecode text, and only when the words changed, so
    /// a timecode in the studio preview never redraws the whole layout 25 times a second.</summary>
    void RefreshWallClockText()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(RefreshWallClockText);return;}
        if(_dragElement is not null)return;
        foreach(var item in _catalog.Layout.Elements)
        {
            if(!item.Content.Contains("{{",StringComparison.Ordinal))continue;
            if(!item.Content.Contains("{{TIME}}",StringComparison.OrdinalIgnoreCase)
                &&!item.Content.Contains("{{DATE}}",StringComparison.OrdinalIgnoreCase)
                &&!item.Content.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase))continue;
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            var text=ScoreboardTemplates.Bind(item.Content,_engine.State,item.PeriodFormat,item.DownCaps,item.PlayClockColon,item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle);
            if(_wallText.TryGetValue(item.Id,out var written)&&string.Equals(written,text,StringComparison.Ordinal))continue;
            _wallText[item.Id]=text;
            if(visual.Content is ScorebugTextBlock block)block.UpdateText(text,ScorebugTransition.Cut,0);
            else ScorebugRender.ApplyToContent(visual.Content,item,_engine.State,text);
        }
    }

    // The Logic page lives below the element properties: one list of rules, plus the controls that
    // add a condition. It edits the selected element only, so it can never leak across a selection.
    ListBox? _logicList;
    ComboBox? _logicField;
    ComboBox? _logicOperator;
    ComboBox? _logicEnter;
    ComboBox? _logicExit;
    TextBox? _logicValue;
    ComboBox? _blendBox;
    bool _blendSync;
    ComboBox? _effectBox;
    Slider? _effectAmount;
    TextBlock? _effectReadout;
    bool _effectSync;
    // A glow layer's own light: color and strength, edited here instead of in a text panel.


    ScorebugElement? Selected => _selectedId is null ? null : _catalog.Layout.Elements.FirstOrDefault(x=>x.Id==_selectedId);

    bool IsSelected(string id) => _selectedIds.Contains(id);

    /// <summary>The outer box around every selected element, in artwork pixels.</summary>
    Rect SelectionBounds()
    {
        var selected=_catalog.Layout.Elements.Where(item=>_selectedIds.Contains(item.Id)).ToArray();
        if(selected.Length==0)return Rect.Empty;
        var left=selected.Min(item=>item.X);
        var top=selected.Min(item=>item.Y);
        var right=selected.Max(item=>item.X+item.Width);
        var bottom=selected.Max(item=>item.Y+item.Height);
        return new Rect(left,top,Math.Max(1,right-left),Math.Max(1,bottom-top));
    }

    /// <summary>
    /// Draws one frame around a multi-selection and puts its single resize handle at the
    /// bottom-right. The individual boxes keep their blue outline but lose their own handles, so
    /// there is only one gesture and it applies to the group.
    /// </summary>
    void UpdateGroupSelectionAdorners()
    {
        if(GroupSelectionBox is null||GroupResizeHandle is null||_catalog?.Layout is null)return;
        // One frame for the whole selection, whether it is one object or many. It lives on the
        // overlay above the artwork, so selecting something never lifts it over its neighbours and
        // the resize handle is never buried under a layer that happens to sit in front.
        var any=_selectedIds.Count>0;
        GroupSelectionBox.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        GroupResizeHandle.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        foreach(var visual in _visuals.Values)
            visual.Handle.Visibility=Visibility.Collapsed;
        if(!any)return;
        var bounds=SelectionBounds();
        if(bounds.IsEmpty)return;
        GroupSelectionBox.Width=bounds.Width;
        GroupSelectionBox.Height=bounds.Height;
        Canvas.SetLeft(GroupSelectionBox,bounds.Left);
        Canvas.SetTop(GroupSelectionBox,bounds.Top);
        Canvas.SetLeft(GroupResizeHandle,Math.Max(0,bounds.Right-GroupResizeHandle.Width));
        Canvas.SetTop(GroupResizeHandle,Math.Max(0,bounds.Bottom-GroupResizeHandle.Height));
        GroupResizeHandle.Tag=Selected??_catalog.Layout.Elements.FirstOrDefault(item=>_selectedIds.Contains(item.Id));
    }

    /// <summary>Drops the selection entirely, for when the layout underneath it goes away.</summary>
    void ClearSelection()
    {
        _selectedIds.Clear();
        _selectedId=null;
        UpdateGroupSelectionAdorners();
    }

    /// <summary>
    /// Mirrors the canvas selection onto the layer list without treating it as the operator's click.
    /// The list runs in Extended mode, so Ctrl and Shift give range and toggle selection for free.
    /// </summary>
    void SyncLayersFromSelection()
    {
        _syncingLayers=true;
        try
        {
            Layers.SelectedItems.Clear();
            foreach(var item in Layers.Items.OfType<LayerItem>().Where(x=>_selectedIds.Contains(x.Element.Id)))
                Layers.SelectedItems.Add(item);
        }
        finally { _syncingLayers=false; }
    }

    void Render()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(Render);return;}
        if(_skipRebuild)return;
        if(_dragElement is not null)return; // never rebuild under an active gesture
        // Say plainly when this design is not the one on air. Materials, colors and words edited
        // here only reach the audience once this layout is published.
        var display=_catalog.FindDisplay(_catalog.ActiveDisplay.Id);
        var onAir=display is null||_catalog.IsPublished(display.Id,display.ActiveIndex);
        HeaderHint.Text=onAir
            ? "   Arrange audience graphics · edits save automatically"
            : "   NOT ON AIR · press Update Output to show this layout to the audience";
        _selectedIds.RemoveAll(id=>_catalog.Layout.Elements.All(x=>x.Id!=id));
        // A locked layer can never stay selected, even when the click that locked it came from a
        // multi-selection. This is what makes a finished part of the artwork feel pinned down.
        _selectedIds.RemoveAll(id=>_catalog.Layout.Elements.Any(x=>x.Id==id&&x.Locked));
        if(_selectedId is not null && !_selectedIds.Contains(_selectedId))_selectedId=_selectedIds.LastOrDefault();
        _loading=true;
        _syncingLayers=true;
        // Top of the list is the front of the picture, the opposite of the canvas' back-to-front order.
        var ordered=_catalog.Layout.Elements.AsEnumerable().Reverse().Select(e=>new LayerItem(e)).ToArray();
        Layers.ItemsSource=ordered;
        foreach(var item in ordered.Where(x=>_selectedIds.Contains(x.Element.Id)))Layers.SelectedItems.Add(item);
        LayerCount.Text=ordered.Length==0?"no elements":$"{ordered.Length} element{(ordered.Length==1?"":"s")}";
        _syncingLayers=false;
        RefreshMotionLists();
        RefreshLogicPanel();
        RefreshBlendPanel();
        RefreshEffectPanel();
        SyncLayoutPicker();
        SyncDisplayPicker();
        SyncScoreAnimations();
        RefreshStates();
        SyncLinkPicker();
        var previousVideos=new Dictionary<string,VideoSurface>(_videoSurfaces);
        var previousVisuals=new Dictionary<string,(Border Host, FrameworkElement Content, Border Handle, ScorebugElementKind Kind)>(_visuals);
        _videoSurfaces.Clear();
        DesignCanvas.Width=_catalog.Layout.Width; DesignCanvas.Height=_catalog.Layout.Height;
        GridCanvas.Width=_catalog.Layout.Width; GridCanvas.Height=_catalog.Layout.Height;
        SelectionCanvas.Width=_catalog.Layout.Width; SelectionCanvas.Height=_catalog.Layout.Height;
        // Elements (video especially) must never paint outside the artwork they belong to.
        DesignCanvas.ClipToBounds=true;
        CanvasInfo.Text=$"{_catalog.Layout.Name} · {_catalog.Layout.Width} × {_catalog.Layout.Height} · drag elements to reposition";
        // The artwork backdrop is the layout's own color, and it is exactly what the preview and
        // every audience window paint behind the graphic.
        var backdrop=ScorebugRender.ParseBrush(_catalog.Layout.Background);
        // Only the artwork takes the backdrop: the letterbox around it stays the panel color, so
        // the canvas edge is unmistakable at the top and the bottom.
        DesignCanvas.Background=backdrop;
        RefreshCanvasGrid();
        if(!_canvasLoading)
        {
            _canvasLoading=true;
            CanvasWidthInput.Text=_catalog.Layout.Width.ToString();
            CanvasHeightInput.Text=_catalog.Layout.Height.ToString();
            CanvasPreset.SelectedIndex=PresetIndex(_catalog.Layout.Width,_catalog.Layout.Height);
            CanvasBackgroundInput.Text=_catalog.Layout.Background;
            SyncTransitionVideo();
            _canvasLoading=false;
            CanvasBackgroundSwatch.Background=backdrop;
            CanvasBackgroundSwatch.ToolTip=$"Backdrop color: {_catalog.Layout.Background}";
        }
        // Reuse the visual for every element that still exists instead of clearing the canvas. Taking
        // a MediaElement out of the visual tree stops its decoder, so a full rebuild on each edit
        // restarted every video and left the dock's playhead behind it.
        _visuals.Clear(); _applied.Clear();
        var zIndex=0;
        foreach(var item in _catalog.Layout.Elements)
        {
            Border host;
            if(previousVisuals.TryGetValue(item.Id,out var prior)&&CanReuseVisual(item,prior))
            {
                host=prior.Host;
                if(prior.Content is VideoSurface video)video.SetElement(item);
                _visuals[item.Id]=(host,prior.Content,prior.Handle,item.Kind);
                if(prior.Content is VideoSurface kept)_videoSurfaces[item.Id]=kept;
            }
            else host=CreateVisual(item,previousVideos);
            // A locked layer is a picture, not a handle: clicks fall through to whatever is behind it.
            host.IsHitTestVisible=!item.Locked;
            // A new visual is added here; a reused one is already on the canvas and must stay put,
            // because removing it would take a playing video out of the tree.
            if(!DesignCanvas.Children.Contains(host))DesignCanvas.Children.Add(host);
            Panel.SetZIndex(host,zIndex++);
        }
        foreach(var child in DesignCanvas.Children.OfType<UIElement>().ToList())
            if(!_visuals.Values.Any(visual=>ReferenceEquals(visual.Host,child)))DesignCanvas.Children.Remove(child);
        foreach(var (id,surface) in previousVideos)
            if(!_videoSurfaces.ContainsKey(id))surface.Dispose();
        foreach(var (id,prior) in previousVisuals)
            if((!_visuals.TryGetValue(id,out var current)||!ReferenceEquals(current.Content,prior.Content))
                &&prior.Content is ScorebugLayoutFeed oldFeed)
                oldFeed.Dispose();
        RefreshAllVisuals();
        _loading=false;
        FitCanvas();
        LoadProperties();
    }

    /// <summary>
    /// Fills the layout strip: every layout on this display as a picture with its name beneath, so
    /// switching layouts is a click on the one the operator can see rather than a name in a list.
    /// </summary>
    void SyncLayoutPicker()
    {
        _layoutLoading=true;
        try
        {
            LayoutStrip.Children.Clear();
            var display=_catalog.ActiveDisplay;
            var layouts=display.Layouts;
            for(var index=0;index<layouts.Count;index++)
            {
                var layout=layouts[index];
                var active=index==_catalog.ActiveIndex;
                var tile=new Button
                {
                    Padding=new Thickness(4),
                    Margin=new Thickness(0,0,6,0),
                    MinWidth=0,
                    Background=Brushes.Transparent,
                    BorderThickness=new Thickness(active?2:1),
                    BorderBrush=active?null:new SolidColorBrush(Color.FromRgb(0x2E,0x3B,0x4A)),
                    Cursor=Cursors.Hand,
                    ToolTip=active?$"{layout.Name} — being designed now":$"Switch the studio to {layout.Name}"
                };
                var image=new Image
                {
                    Source=ThumbnailFor(layout),
                    Width=122,
                    Height=68,
                    Stretch=Stretch.Uniform,
                    SnapsToDevicePixels=true
                };
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                var label=new TextBlock
                {
                    Text=$"{index+1}. {layout.Name}",
                    FontSize=10,
                    Margin=new Thickness(2,3,2,0),
                    TextAlignment=TextAlignment.Center,
                    TextTrimming=TextTrimming.CharacterEllipsis,
                    MaxWidth=140,
                    Foreground=active?null:new SolidColorBrush(Color.FromRgb(0x93,0xA0,0xB2))
                };
                if(active)
                {
                    // Resolved against this window, not the application: the operator's accent lives
                    // in the window's resources, so reading the app's copy always returned the stock
                    // green around the layout being designed. A resource reference also follows a
                    // later Preferences change instead of freezing the color of the moment.
                    tile.SetResourceReference(Control.BorderBrushProperty,"Accent");
                    label.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                }
                var stack=new StackPanel();
                stack.Children.Add(image);
                stack.Children.Add(label);
                var target=index;
                tile.Content=stack;
                // The theme pass repaints every button it meets; these tiles carry their own colors.
                ThemeManager.SetSkipTheme(tile,true);
                tile.Click+=(_,_)=>SelectLayoutFromStrip(target);
                LayoutStrip.Children.Add(tile);
            }
            var onAir=_catalog.PublishedLayoutsOf(display.Id).Count;
            var thisOnAir=_catalog.ActiveIndex==_catalog.PublishedIndex||_catalog.IsLayoutPinned(display.Id,_catalog.Layout.Id);
            LayoutHintText.Text=thisOnAir
                ? onAir>1 ? $"This layout is on air with {onAir-1} other layered layout{(onAir==2?"":"s")}." : "This layout is on air."
                : "Preview only — press Update Output in the control panel to put it on air.";
        }
        finally { _layoutLoading=false; }
    }

    void SelectLayoutFromStrip(int index)
    {
        if(_layoutLoading||index<0||index>=_catalog.Layouts.Count||index==_catalog.ActiveIndex)return;
        ClearSelection();
        _catalog.SelectLayout(index);
    }

    /// <summary>A small picture of one layout, cached until its artwork changes.</summary>
    ImageSource ThumbnailFor(ScorebugLayout layout)
    {
        var signature=ThumbSignature(layout);
        if(_layoutThumbs.TryGetValue(layout.Id,out var cached)&&cached.Signature==signature)return cached.Image;
        ImageSource image;
        try
        {
            // A throwaway view of the same artwork, rendered once: no media plays in a thumbnail.
            var view=new ScorebugCanvasView(_catalog,_engine,stateProvider:()=>_engine.State,playback:null,layoutProvider:()=>layout)
            {
                Width=264,
                Height=148
            };
            view.ShowAllLayers();
            view.Measure(new Size(264,148));
            view.Arrange(new Rect(0,0,264,148));
            view.UpdateLayout();
            var bitmap=new RenderTargetBitmap(264,148,96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            bitmap.Freeze();
            view.Dispose();
            image=bitmap;
        }
        catch
        {
            image=new DrawingImage();
        }
        _layoutThumbs[layout.Id]=(signature,image);
        return image;
    }

    static string ThumbSignature(ScorebugLayout layout) =>
        $"{layout.Width}x{layout.Height}|{layout.Background}|"+
        string.Join(";",layout.Elements.Select(item=>
            $"{item.Id}:{item.Kind}:{item.X},{item.Y},{item.Width},{item.Height}:{item.Content}:{item.FontSize}:"
            +$"{item.Foreground}:{item.ForegroundSource}:{item.Background}:{item.BackgroundSource}:"
            +$"{item.BackgroundColor2}:{item.BackgroundSource2}:{item.BackgroundGradient}:{item.TransparentBackground}:"
            +$"{item.Opacity}:{item.TextOpacity}:{item.BackgroundOpacity}:{item.BorderOpacity}:"
            +$"{item.BorderThickness}:{item.BorderColor}:{item.BorderSource}:{item.Icon}:{item.IconScale}:{item.IconGap}:{item.IconVertical}:{item.IconRounded}:{item.IconTimeoutFromRight}:{item.PeriodFormat}:{item.PeriodLowercase}:{item.TimecodeFormat}:{item.GameClockFinalStyle}:{item.IconRotation}:"
            +$"{item.IconFillColor}:{item.IconFillSource}:{item.IconBorderThickness}:{item.IconBorderColor}:{item.IconBackground}:{item.IconOpacity}:{item.IconUsedColor}:{item.GameClockLeadingZero}:{item.ClockDecimals}:"
            +$"{item.Animation}:{item.MotionAnimation?.Id}:{item.MotionTransition?.Id}:{item.TransitionShrink}:{item.TransitionJumpHeight}:{item.TransitionJumpDirection}:"
            +$"{item.Shape}:{item.CornerRadius}:{item.Visible}:{item.LogoSide}:{item.ImagePath}:"
            +$"{item.NestedLayoutId}:{item.NestedPreserveAspect}:{item.NestedCropLeft:0.####}:{item.NestedCropTop:0.####}:{item.NestedCropRight:0.####}:{item.NestedCropBottom:0.####}"));

    /// <summary>Fills the display picker from the catalog without treating the sync as a choice.</summary>
    void SyncDisplayPicker()
    {
        _displayLoading=true;
        try
        {
            var options=_catalog.Displays.Select((display,index)=>new DisplayOption(display.Id,$"{index+1} · {display.Name}")).ToArray();
            if(DisplayBox.ItemsSource is not IEnumerable<DisplayOption> existing||!existing.Select(x=>x.Label).SequenceEqual(options.Select(x=>x.Label)))
                DisplayBox.ItemsSource=options;
            DisplayBox.SelectedIndex=_catalog.ActiveDisplayIndex;
            if(MasterFullFrameInput is not null)MasterFullFrameInput.IsChecked=_catalog.ActiveDisplay.MasterFullFrame;
            // The hand-over belongs to the layout being designed, so every layout can arrive
            // differently; the pickers follow both the display and the layout selection.
            var layout=_catalog.Layout;
            TransitionBox.SelectedItem=layout.TransitionClip is { } handover
                ? (object)MotionChoice(TransitionBox,handover)
                : LayoutTransitions.FirstOrDefault(option=>option.Transition==layout.Transition)??LayoutTransitions[1];
            TransitionSecondsInput.Text=layout.TransitionSeconds.ToString("0.##");
            OnlyChangesInput.IsChecked=layout.OnlyAnimateChanges;
            TransitionCaption.Text=layout.TransitionClip is { } custom
                ? $"  Custom “{custom.Name}” — the transition maker's hand-over, saved with {layout.Name}."
                : $"  Saved with {layout.Name} — every layout can arrive differently.";
            SyncDisplayStrip();
        }
        finally { _displayLoading=false; }
    }

    /// <summary>
    /// The display wall above the artwork: a picture of each output, its name and an on-air dot.
    /// Clicking a tile moves the studio to that display without changing what is on air.
    /// </summary>
    void SyncDisplayStrip()
    {
        if (DisplayStrip is null) return;
        DisplayStrip.Children.Clear();
        for (var index = 0; index < _catalog.Displays.Count; index++)
        {
            var display = _catalog.Displays[index];
            var active = index == _catalog.ActiveDisplayIndex;
            var layout = display.Layouts[Math.Clamp(display.ActiveIndex, 0, Math.Max(0, display.Layouts.Count - 1))];
            var tile = new Button
            {
                Width = 154, Height = 108, Padding = new Thickness(4), Margin = new Thickness(0, 0, 6, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                BorderThickness = new Thickness(active ? 2 : 1),
                BorderBrush = active ? null : new SolidColorBrush(Color.FromRgb(0x2E, 0x3B, 0x4A)),
                ToolTip = active ? $"{display.Name} — being designed now" : $"Move the studio to {display.Name}"
            };
            if (active) tile.SetResourceReference(Control.BorderBrushProperty, "Accent");
            var image = new Image
            {
                Source = layout is null ? null : ThumbnailFor(layout),
                Width = 142, Height = 80, Stretch = Stretch.UniformToFill
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var nameRow = new DockPanel { Margin = new Thickness(2, 3, 2, 0) };
            var onAir = display.PublishedIndex == display.ActiveIndex;
            var dot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0),
                Background = new SolidColorBrush(onAir ? Color.FromRgb(0xFF, 0x5D, 0x5D) : Color.FromRgb(0x5C, 0x6B, 0x7E)),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(dot, Dock.Left);
            nameRow.Children.Add(dot);
            nameRow.Children.Add(new TextBlock
            {
                Text = $"{index + 1}. {display.Name}", FontSize = 10, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = active
                    ? new SolidColorBrush(Color.FromRgb(0x38, 0xD7, 0xA3))
                    : new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB2))
            });
            var stack = new StackPanel();
            stack.Children.Add(new Border { Height = 80, ClipToBounds = true, Background = new SolidColorBrush(Color.FromRgb(7, 11, 16)), Child = image });
            stack.Children.Add(nameRow);
            tile.Content = stack;
            ThemeManager.SetSkipTheme(tile, true);
            var target = index;
            tile.Click += (_, _) =>
            {
                if (_catalog.ActiveDisplayIndex == target) return;
                ClearSelection();
                _catalog.SelectDisplay(target);
                Render();
            };
            DisplayStrip.Children.Add(tile);
        }
    }

    async void SendToNodes_Click(object sender, RoutedEventArgs e)
    {
        if (_nodes is null) return;
        SendToNodesButton.IsEnabled = false;
        HeaderHint.Text = "   Building the node package with every referenced media file…";
        try
        {
            var result = await _nodes.SendToAllAsync("layouts");
            HeaderHint.Text = "   " + result.Message;
        }
        finally
        {
            SendToNodesButton.IsEnabled = true;
        }
    }

    void ContentStudio_Click(object sender, RoutedEventArgs e)
    {
        var studio = new ContentStudioWindow(_catalog, _engine, _theme, _nodes) { Owner = this };
        studio.ShowDialog();
        Render();
    }

    void Transition_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_displayLoading)return;
        if(TransitionBox.SelectedItem is MotionClipChoice clip){ LocalCatalogEdit(()=>_catalog.ApplyTransitionToLayout(clip.Clip)); return; }
        if(TransitionBox.SelectedItem is not LayoutTransitionOption option)return;
        LocalCatalogEdit(()=>_catalog.SetTransitionPreset(option.Transition,_catalog.Layout.TransitionSeconds));
    }

    void TransitionSeconds_Changed(object sender,TextChangedEventArgs e)
    {
        if(_displayLoading)return;
        // Half-typed text ("", "0.") leaves the setting alone instead of snapping it to zero.
        if(!double.TryParse(TransitionSecondsInput.Text,out var seconds))return;
        LocalCatalogEdit(()=>_catalog.SetTransition(_catalog.Layout.Transition,seconds));
    }

    void OnlyChanges_Changed(object sender,RoutedEventArgs e)
    {
        if(_displayLoading||_layoutLoading)return;
        EditLayout(layout=>layout.OnlyAnimateChanges=OnlyChangesInput.IsChecked==true);
    }

    /// <summary>Shows this layout's link to another display, if it has one that still resolves.</summary>
    void SyncLinkPicker()
    {
        _linkLoading=true;
        try
        {
            var layout=_catalog.Layout;
            var targets=new List<LinkDisplayOption>{new(null,"No link")};
            foreach(var display in _catalog.Displays)
            {
                if(string.Equals(display.Id,_catalog.ActiveDisplay.Id,StringComparison.OrdinalIgnoreCase))continue;
                var number=_catalog.Displays.IndexOf(display)+1;
                targets.Add(new LinkDisplayOption(display.Id,$"{number} · {display.Name}"));
            }
            LinkDisplayBox.ItemsSource=targets;
            var selected=targets.FirstOrDefault(option=>string.Equals(option.Id,layout.LinkDisplayId,StringComparison.OrdinalIgnoreCase))??targets[0];
            LinkDisplayBox.SelectedItem=selected;
            FillLinkLayouts(selected.Id,layout.LinkLayoutId);
            // Ticked exactly when the layout on the other side already points back at this one.
            LinkBothWaysInput.IsChecked=HasReciprocal(layout);
        }
        finally { _linkLoading=false; }
    }

    /// <summary>True when the layout this one links to links straight back to it.</summary>
    bool HasReciprocal(ScorebugLayout layout)
    {
        if(string.IsNullOrWhiteSpace(layout.LinkDisplayId)||string.IsNullOrWhiteSpace(layout.LinkLayoutId))return false;
        var target=_catalog.FindDisplay(layout.LinkDisplayId);
        var counterpart=target?.Layouts.FirstOrDefault(x=>string.Equals(x.Id,layout.LinkLayoutId,StringComparison.OrdinalIgnoreCase));
        return counterpart is not null
            &&string.Equals(counterpart.LinkDisplayId,_catalog.ActiveDisplay.Id,StringComparison.OrdinalIgnoreCase)
            &&string.Equals(counterpart.LinkLayoutId,layout.Id,StringComparison.OrdinalIgnoreCase);
    }

    void LinkBothWays_Changed(object sender,RoutedEventArgs e)
    {
        if(_linkLoading)return;
        ApplyReciprocal(LinkBothWaysInput.IsChecked==true);
    }

    /// <summary>
    /// Writes (or removes) the link coming back from the other display's layout, so a link can work
    /// in both directions. Only ever touches the exact layout this one points at.
    /// </summary>
    void ApplyReciprocal(bool enabled)
    {
        var layout=_catalog.Layout;
        var display=_catalog.ActiveDisplay;
        if(string.IsNullOrWhiteSpace(layout.LinkDisplayId)||string.IsNullOrWhiteSpace(layout.LinkLayoutId))return;
        var target=_catalog.FindDisplay(layout.LinkDisplayId);
        if(target is null)return;
        var index=target.Layouts.FindIndex(x=>string.Equals(x.Id,layout.LinkLayoutId,StringComparison.OrdinalIgnoreCase));
        if(index<0)return;
        var back=target.Layouts[index];
        var pointsBack=string.Equals(back.LinkDisplayId,display.Id,StringComparison.OrdinalIgnoreCase)
            &&string.Equals(back.LinkLayoutId,layout.Id,StringComparison.OrdinalIgnoreCase);
        if(enabled&&!pointsBack)LocalCatalogEdit(()=>_catalog.SetLink(target.Id,index,display.Id,layout.Id));
        else if(!enabled&&pointsBack)LocalCatalogEdit(()=>_catalog.SetLink(target.Id,index,null,null));
    }

    void FillLinkLayouts(string? displayId,string? selectedLayoutId)
    {
        var target=_catalog.FindDisplay(displayId);
        var options=new List<LinkLayoutOption>{new(null,target is null?"—":"Choose a layout")};
        if(target is not null)
            options.AddRange(target.Layouts.Select((layout,index)=>new LinkLayoutOption(layout.Id,$"{index+1}. {layout.Name}")));
        LinkLayoutBox.ItemsSource=options;
        LinkLayoutBox.IsEnabled=target is not null;
        LinkLayoutBox.SelectedItem=options.FirstOrDefault(option=>string.Equals(option.Id,selectedLayoutId,StringComparison.OrdinalIgnoreCase))??options[0];
    }

    /// <summary>
    /// True when an existing visual still draws what this element now asks for. Live artwork (the
    /// timeout bars, the possession dot, the bases) is its own kind of content, so switching an
    /// element to an icon — or from one icon to another — has to build it instead of reusing the
    /// text block that was there before, which is why icons never appeared in the studio.
    /// </summary>
    static bool CanReuseVisual(ScorebugElement item,(Border Host, FrameworkElement Content, Border Handle, ScorebugElementKind Kind) prior)
    {
        if(prior.Kind!=item.Kind)return false;
        if(item.Kind==ScorebugElementKind.Shape&&!ShapeMatchesContent(item,prior.Content))return false;
        var wantsIcon=item.Kind==ScorebugElementKind.Text&&item.Icon!=ScorebugIcon.None;
        var hasIcon=prior.Content is ScorebugIconView;
        if(wantsIcon!=hasIcon)return false;
        return !hasIcon||((ScorebugIconView)prior.Content).Icon==item.Icon;
    }

    /// <summary>True when the shape object draws the silhouette this element now asks for.
    /// Rectangle uses the per-corner geometry whenever only some corners are rounded, so switching
    /// between all-rounded and per-corner needs a fresh shape instead of repainting the old one.</summary>
    static bool ShapeMatchesContent(ScorebugElement item,FrameworkElement content)
    {
        if(item.Kind!=ScorebugElementKind.Shape)return true;
        return item.Shape switch
        {
            ScorebugShape.Rectangle=>ScorebugRender.UsesPerCornerCorners(item)
                ?content is PerCornerRectangleShape
                :content is Rectangle,
            ScorebugShape.Circle=>content is Ellipse,
            ScorebugShape.Triangle or ScorebugShape.Parallelogram=>content is Polygon,
            ScorebugShape.Line=>content is Line,
            _=>false
        };
    }

    Border CreateVisual(ScorebugElement item,Dictionary<string,VideoSurface>? previous=null)
    {
        FrameworkElement content;
        if(previous is not null&&previous.TryGetValue(item.Id,out var kept))
        {
            // Detach from the old host and re-point at the edited element: the picture keeps running.
            if(kept.Parent is Border oldClip)oldClip.Child=null;
            kept.SetElement(item);
            content=kept;
        }
        else content=ScorebugRender.CreateContent(item,()=>_engine.State,_playback,true,showVideoPlaceholder:true,
            catalog:_catalog,engine:_engine,displayId:_catalog.ActiveDisplay.Id,
            layoutChain:new HashSet<string>(StringComparer.OrdinalIgnoreCase){_catalog.Layout.Id});
        if(content is VideoSurface videoSurface)_videoSurfaces[item.Id]=videoSurface;
        var handle=new Border
        {
            Width=16, Height=16, Background=Brushes.DeepSkyBlue, BorderBrush=Brushes.White,
            BorderThickness=new Thickness(1), Cursor=Cursors.SizeNWSE, Tag=item,
            HorizontalAlignment=HorizontalAlignment.Right, VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(0,0,1,1),
            Visibility=Visibility.Collapsed,
            ToolTip="Drag to resize"
        };
        handle.PreviewMouseLeftButtonDown+=Resize_MouseDown;
        handle.PreviewMouseMove+=Resize_MouseMove;
        handle.PreviewMouseLeftButtonUp+=Resize_MouseUp;
        // Clip video and plate artwork to its own box so it cannot bleed over neighbouring elements.
        // Text is deliberately unclipped: Jump Flip lifts the glyphs above their box, and a clipped
        // text host chopped the top off against the artwork background.
        var clipContent=content is not ScorebugTextBlock;
        var clipped=new Border{Child=content,ClipToBounds=clipContent};
        var stack=new Grid();
        stack.Children.Add(clipped);
        stack.Children.Add(handle);
        var shapeHost=item.Kind==ScorebugElementKind.Shape;
        var host=new Border
        {
            Width=item.Width, Height=item.Height, Background=ScorebugRender.HostBackground(item,_engine.State),
            ClipToBounds=clipContent,
            Opacity=item.Opacity, Cursor=Cursors.SizeAll, Tag=item, Child=stack,
            // A shape draws its own outline; a square host border around a rounded rectangle was
            // what made the corner setting look like it did nothing.
            BorderBrush=shapeHost?Brushes.Transparent:ScorebugRender.HostBorder(item,_engine.State),
            BorderThickness=new Thickness(shapeHost?0:Math.Max(1,item.BorderThickness)),
            CornerRadius=HostCornerRadius(item)
        };
        Canvas.SetLeft(host,item.X); Canvas.SetTop(host,item.Y);
        var layer=_catalog.Layout.Elements.IndexOf(item);
        // Selection lives on its own overlay: the artwork keeps the exact layer order it had before
        // the click, so picking an item never brings it temporarily to the front.
        Panel.SetZIndex(host,layer);
        host.MouseLeftButtonDown+=Element_MouseDown; host.MouseMove+=Element_MouseMove; host.MouseLeftButtonUp+=Element_MouseUp;
        MotionPlayback.SetDesignRotation(host,content is ScorebugTextBlock?0:item.Rotation);
        _visuals[item.Id]=(host,content,handle,item.Kind);
        ApplyAnimation(item,host);
        return host;
    }

    static CornerRadius HostCornerRadius(ScorebugElement item) =>
        item.Kind==ScorebugElementKind.Shape&&item.Shape==ScorebugShape.Rectangle
        &&item.CornerRadius>0.01&&item.RoundTopLeft&&item.RoundTopRight&&item.RoundBottomRight&&item.RoundBottomLeft
            ?new CornerRadius(Math.Max(0,item.CornerRadius)):new CornerRadius(0);

    void ApplyAnimation(ScorebugElement item,FrameworkElement host)
    {
        if(_applied.TryGetValue(item.Id,out var applied)&&applied.Animation==item.Animation&&Math.Abs(applied.Opacity-item.Opacity)<0.0001&&Math.Abs(applied.Rotation-item.Rotation)<0.001)return;
        host.BeginAnimation(UIElement.OpacityProperty,null);
        var hostRotation=item.Kind==ScorebugElementKind.Text?0:item.Rotation;
        MotionPlayback.SetBaseRotation(host,hostRotation);
        if(host.RenderTransform is TranslateTransform previous){previous.BeginAnimation(TranslateTransform.XProperty,null);previous.BeginAnimation(TranslateTransform.YProperty,null);host.RenderTransform=Transform.Identity;}
        MotionPlayback.SetDesignRotation(host,hostRotation);
        switch(item.Animation)
        {
            case ScorebugAnimation.Pulse:
                host.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(item.Opacity*0.72,item.Opacity,TimeSpan.FromSeconds(1.1)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
                break;
            case ScorebugAnimation.Drift:
                // Animate the transform, not the host: the old call animated X on the Border itself,
                // which moved nothing, so Drift looked broken. Keep the design rotation in the group.
                var drift=new TranslateTransform();
                if(Math.Abs(hostRotation)>0.001)
                {
                    var group=new TransformGroup();
                    group.Children.Add(drift);
                    group.Children.Add(new RotateTransform(hostRotation));
                    host.RenderTransform=group;
                }
                else host.RenderTransform=drift;
                drift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,14,TimeSpan.FromSeconds(3.2)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
                drift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,7,TimeSpan.FromSeconds(2.1)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
                break;
        }
        _applied[item.Id]=(item.Kind,item.Shape,item.ImagePath,item.Animation,item.Opacity,item.Rotation);
    }

    /// <summary>Updates every visual in place. Used while typing so focus and selection are never lost.</summary>
    void RefreshAllVisuals()
    {
        foreach(var item in _catalog.Layout.Elements)
        {
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            // Rectangle corner edits can move between the uniform Rectangle and the per-corner
            // geometry. Repainting the old shape meant the new corner choices never appeared in
            // the studio; swap the shape object in place so the edit shows immediately without
            // rebuilding every video on the canvas.
            if(item.Kind==ScorebugElementKind.Shape&&visual.Content is Shape
                &&!ShapeMatchesContent(item,visual.Content))
            {
                var replacement=ScorebugRender.CreateContent(item,()=>_engine.State);
                if(replacement is Shape&&visual.Host.Child is Grid stack
                    &&stack.Children.OfType<Border>().FirstOrDefault() is { } clip)
                {
                    clip.Child=replacement;
                    visual=(visual.Host,replacement,visual.Handle,item.Kind);
                    _visuals[item.Id]=visual;
                }
            }
            if(visual.Content is ScorebugTextBlock block)
                ScorebugRender.ApplyToContent(block,item,_engine.State,ScoreboardTemplates.Bind(item.Content,_engine.State,item.PeriodFormat,item.DownCaps,item.PlayClockColon,item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle));
            else if(visual.Content is ScorebugIconView iconView)
                iconView.Update();
            else if(visual.Content is VideoSurface videoSurface)
            {
                // Apply a chroma-key or tag edit in place, without rebuilding the decoder.
                videoSurface.SetElement(item);
            }
            else
                ScorebugRender.ApplyToContent(visual.Content,item,_engine.State);
            visual.Host.Width=item.Width; visual.Host.Height=item.Height;
            visual.Host.IsHitTestVisible=!item.Locked;
            visual.Host.Background=ScorebugRender.HostBackground(item,_engine.State);
            if(item.Animation!=ScorebugAnimation.Pulse)visual.Host.Opacity=item.Opacity;
            Canvas.SetLeft(visual.Host,item.X); Canvas.SetTop(visual.Host,item.Y);
            var layer=_catalog.Layout.Elements.IndexOf(item);
            Panel.SetZIndex(visual.Host,layer);
            visual.Handle.Visibility=Visibility.Collapsed;
            var shapeHost=item.Kind==ScorebugElementKind.Shape;
            visual.Host.BorderBrush=shapeHost?Brushes.Transparent:ScorebugRender.HostBorder(item,_engine.State);
            visual.Host.BorderThickness=new Thickness(shapeHost?0:Math.Max(1,item.BorderThickness));
            visual.Host.CornerRadius=HostCornerRadius(item);
            ApplyAnimation(item,visual.Host);
        }
        // The property panel's color previews follow the typed colors in place, since an edit no
        // longer rebuilds the canvas and therefore no longer reloads the panel.
        RefreshColorSwatches();
        UpdateGroupSelectionAdorners();
        // Any edit, canvas resize or state change repaints the other-size preview only after the
        // artwork visuals above have their new values and positions.
        RefreshDownscalePreview();
    }

    static bool MentionsClock(string? content) =>
        !string.IsNullOrEmpty(content)
        && (content.Contains("{{GAME_CLOCK}}",StringComparison.OrdinalIgnoreCase)
            || content.Contains("{{PLAY_CLOCK}}",StringComparison.OrdinalIgnoreCase)
            || content.Contains("{{STOPPAGE}}",StringComparison.OrdinalIgnoreCase)
            || content.Contains("{{TIMEOUT_CLOCK}}",StringComparison.OrdinalIgnoreCase)
            || content.Contains("{{SHOT_CLOCK}}",StringComparison.OrdinalIgnoreCase));

    void RefreshBoundText()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(RefreshBoundText);return;}
        if(_dragElement is not null)return;
        var state=_engine.State;
        var stateSignature=ScorebugRender.StateSignature(state);
        var stateChanged=!string.Equals(stateSignature,_boundStateSignature,StringComparison.Ordinal);
        _boundStateSignature=stateSignature;
        foreach(var item in _catalog.Layout.Elements)
        {
            if(!_visuals.TryGetValue(item.Id,out var visual))continue;
            if(visual.Content is ScorebugIconView iconView)
            {
                if(stateChanged||MentionsClock(item.IconToken)) iconView.Update();
            }
            else if(visual.Content is ScorebugTextBlock block)
            {
                var styleChanged=block.ApplyStyle(item,state);
                var bound=ScoreboardTemplates.Bind(item.Content,state,item.PeriodFormat,item.DownCaps,item.PlayClockColon,item.GameClockLeadingZero,item.ClockDecimals,item.RecordIncludesDivision,item.PlayClockLeadingZero,item.PeriodLowercase,item.TimecodeFormat,item.GameClockFinalStyle);
                var textChanged=!_wallText.TryGetValue(item.Id,out var written)||!string.Equals(written,bound,StringComparison.Ordinal);
                if(!styleChanged&&!textChanged)continue;
                _wallText[item.Id]=bound;
                block.UpdateText(bound,item.Transition,item.TransitionSeconds);
            }
            else if(visual.Content is TickerView tickerView)
            {
                if(stateChanged||MentionsClock(item.Content)) tickerView.Update(item,state);
            }
            else if(stateChanged&&(visual.Content is Image || visual.Content is ScorebugLogoView || visual.Content is System.Windows.Shapes.Shape))
                ScorebugRender.ApplyToContent(visual.Content,item,state);
        }
        if(stateChanged)
        {
            RefreshColorSwatches();
            if(Selected is {Kind:ScorebugElementKind.Text}) UpdatePlayerHint();
        }
    }

    // ---------- player data ----------

    /// <summary>Reads the selected element's player token into the team / player / value pickers.</summary>
    void LoadPlayerBinding(ScorebugElement element)
    {
        _bindingLoading=true;
        try
        {
            var home=true; string? playerId=null; var field="Name";
            var match=PlayerToken.Match(element.Content);
            if(match.Success)
            {
                home=match.Groups["side"].Value.Equals("HOME",StringComparison.OrdinalIgnoreCase);
                var raw=match.Groups["field"].Value.Trim();
                if(raw.StartsWith("id:",StringComparison.OrdinalIgnoreCase))
                {
                    var rest=raw[3..];
                    var split=rest.IndexOf(':');
                    if(split>0){playerId=rest[..split].Trim();field=rest[(split+1)..].Trim();}
                }
                else field=raw;
            }
            PlayerSideInput.SelectedItem=(PlayerSideInput.ItemsSource as IEnumerable<PlayerSideOption>)?.FirstOrDefault(option=>option.Home==home);
            FillPlayerChoices(home,playerId);
            FillFieldChoices(home,field);
            UpdatePlayerHint();
        }
        finally { _bindingLoading=false; }
    }

    /// <summary>The roster one side of the game draws from, if it has one.</summary>
    Roster? RosterFor(bool home) =>
        RosterStore.Book.Find(home?_engine.State.HomeRosterId:_engine.State.AwayRosterId);

    /// <summary>Lists "selected player" first, then every player on that side's roster by name.</summary>
    void FillPlayerChoices(bool home,string? playerId)
    {
        var roster=RosterFor(home);
        var options=new List<PlayerChoice>{new(null,"Selected player — whoever is on the graphic")};
        if(roster is not null)
            options.AddRange(roster.Players.Select(player=>new PlayerChoice(player.Id,
                $"#{player.Number} {player.Name}{(player.Position.Length>0?$" · {player.Position}":"")}".Trim())));
        PlayerPickInput.ItemsSource=options;
        PlayerPickInput.SelectedItem=options.FirstOrDefault(option=>string.Equals(option.Id??"",playerId??"",StringComparison.OrdinalIgnoreCase))??options[0];
        PlayerPickInput.IsEnabled=roster is not null;
        PlayerPickInput.ToolTip=roster is null
            ? "No roster is assigned to this side yet — pick one in the Rosters tab"
            : $"{roster.Name} · choose one player to pin, or follow whoever the desk selects";
    }

    /// <summary>Lists name, number, position and every stat column that roster tracks.</summary>
    void FillFieldChoices(bool home,string field)
    {
        var options=PlayerFields.All(RosterFor(home),_engine.State.SportId).Select(name=>new PlayerFieldOption(name,PlayerFieldLabel(name))).ToArray();
        PlayerFieldInput.ItemsSource=options;
        PlayerFieldInput.SelectedItem=options.FirstOrDefault(option=>string.Equals(option.Field,field,StringComparison.OrdinalIgnoreCase))??options[0];
    }

    /// <summary>Writes the pickers back into the element's CONTENT as a {{PLAYER:…}} binding.</summary>
    void PlayerBinding_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_bindingLoading||Selected is null)return;
        if(sender==PlayerSideInput)
        {
            _bindingLoading=true;
            try
            {
                var home=(PlayerSideInput.SelectedItem as PlayerSideOption)?.Home??true;
                FillPlayerChoices(home,null);
                FillFieldChoices(home,(PlayerFieldInput.SelectedItem as PlayerFieldOption)?.Field??"Name");
            }
            finally { _bindingLoading=false; }
        }
        var side=(PlayerSideInput.SelectedItem as PlayerSideOption)?.Home??true;
        var player=(PlayerPickInput.SelectedItem as PlayerChoice)?.Id;
        var field=(PlayerFieldInput.SelectedItem as PlayerFieldOption)?.Field??"Name";
        var token=player is null
            ? $"{{{{PLAYER:{(side?"HOME":"AWAY")}:{field}}}}}"
            : $"{{{{PLAYER:{(side?"HOME":"AWAY")}:id:{player}:{field}}}}}";
        if(ContentInput.Text==token){UpdatePlayerHint();return;}
        ContentInput.Text=token;
        UpdatePlayerHint();
    }

    /// <summary>Shows what the binding prints right now, so the operator never has to guess.</summary>
    void UpdatePlayerHint()
    {
        if(PlayerBindingHint is null)return;
        if(ContentInput.Text.Length==0||!PlayerToken.IsMatch(ContentInput.Text))
        {
            PlayerBindingHint.Text="This text is not tied to a player yet. Pick a team, player and value above, or type any binding in CONTENT.";
            return;
        }
        var printed=ScoreboardTemplates.Bind(ContentInput.Text,_engine.State,Selected?.PeriodFormat,DownCapsInput.IsChecked==true,PlayClockColonInput.IsChecked==true,GameClockLeadingZeroInput.IsChecked==true,Math.Max(0,ClockDecimalsInput.SelectedIndex),Selected?.RecordIncludesDivision==true,PlayClockLeadingZeroInput.IsChecked==true,PeriodLowercaseInput.IsChecked==true,Selected?.TimecodeFormat,Selected?.GameClockFinalStyle??GameClockFinalStyle.Final);
        PlayerBindingHint.Text=printed.Length==0
            ? "Prints nothing: that player or value is empty right now."
            : $"Prints now: \"{printed}\"";
    }

    void FlushPendingPropertyEdit()
    {
        _propertySave.Stop();
        if(_loading||_resizing||_resizeSettling)return;
        SaveProperties();
    }

    void Layers_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_syncingLayers)return;
        // Commit an edit still waiting on the debounce timer to the item being left before the
        // panel reloads for the new selection.
        FlushPendingPropertyEdit();
        // Extended mode hands over the whole range: Ctrl adds rows one at a time, Shift takes every
        // row between the anchor and the click. A locked row is refused, and a grouped row brings
        // its whole group along so the two can never be separated by a Shift-click.
        var picked=Layers.SelectedItems.OfType<LayerItem>().Where(x=>!x.Element.Locked).Select(x=>x.Element.Id).ToArray();
        var ids=ExpandGroups(picked).ToArray();
        _selectedIds.Clear();
        _selectedIds.AddRange(ids);
        // Keep editing the element the panel already held while it is still selected, so adding a
        // row to the selection does not shuffle the property fields.
        _selectedId=_selectedId is not null&&_selectedIds.Contains(_selectedId) ? _selectedId : ids.LastOrDefault();
        // A locked row clicked in the list must not stay highlighted as though it were editable, and
        // picking one member of a group must show the whole group as selected.
        if(ids.Length!=picked.Length||Layers.SelectedItems.OfType<LayerItem>().Any(x=>x.Element.Locked))
            SyncLayersFromSelection();
        RefreshAllVisuals();
        LoadProperties();
    }

    /// <summary>Every unlocked element that shares a group with one of the given ids, each once.</summary>
    IEnumerable<string> ExpandGroups(IEnumerable<string> ids)
    {
        var layout=_catalog.Layout;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var id in ids)
        {
            var element=layout.Elements.FirstOrDefault(x=>x.Id==id);
            if(element is null||seen.Contains(element.Id))continue;
            foreach(var member in GroupOf(layout,element))
                if(!member.Locked&&seen.Add(member.Id))yield return member.Id;
        }
    }

    /// <summary>The element itself, or every element it is grouped with (any of its groups).</summary>
    static IEnumerable<ScorebugElement> GroupOf(ScorebugLayout layout,ScorebugElement element)
    {
        var groups=element.AllGroups;
        return groups.Count==0
            ? [element]
            : layout.Elements.Where(x=>groups.Any(group=>x.InGroup(group)));
    }

    void LayerLock_Click(object sender,RoutedEventArgs e)
    {
        if((sender as FrameworkElement)?.DataContext is not LayerItem row)return;
        SetLocked([row.Element],!row.Element.Locked);
    }

    /// <summary>Locks or unlocks whole groups, so a plate and its labels always move (or rest) together.</summary>
    void SetLocked(IEnumerable<ScorebugElement> targets,bool locked)
    {
        var layout=_catalog.Layout;
        var ids=targets.SelectMany(x=>GroupOf(layout,x)).Select(x=>x.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(ids.Count==0)return;
        EditLayout(l=>
        {
            foreach(var target in l.Elements.Where(x=>ids.Contains(x.Id)))target.Locked=locked;
        });
        if(locked)_selectedIds.RemoveAll(id=>ids.Contains(id));
        SyncLayersFromSelection();
        RefreshAllVisuals();
        LoadProperties();
        CanvasInfo.Text=locked?$"{ids.Count} layer{(ids.Count==1?"":"s")} locked · cannot be selected or moved"
            :$"{ids.Count} layer{(ids.Count==1?"":"s")} unlocked";
    }

    /// <summary>
    /// Adds the selection to a new group. An element can belong to several, so pressing Group on
    /// everything makes the whole scorebug a group while an earlier scores-and-names group stays
    /// inside it. Picking any member afterwards selects all of its groups, so a plate, its labels
    /// and its logo move, resize and lock as one object.
    /// </summary>
    void Group_Click(object sender,RoutedEventArgs e)
    {
        var ids=_selectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(ids.Count<2)
        {
            CanvasInfo.Text="Select two or more layers, then press Group";
            return;
        }
        var groupId=Guid.NewGuid().ToString("N");
        EditLayout(l=>
        {
            foreach(var target in l.Elements.Where(x=>ids.Contains(x.Id)))target.AddGroup(groupId);
        });
        var depth=_catalog.Layout.Elements.Where(x=>ids.Contains(x.Id)).Max(x=>x.AllGroups.Count);
        CanvasInfo.Text=$"{ids.Count} layers added to a group"+(depth>1?$" (each layer is now in {depth} groups)":"");
    }

    /// <summary>Takes the selected layers out of every group they belong to.</summary>
    void Ungroup_Click(object sender,RoutedEventArgs e)
    {
        var layout=_catalog.Layout;
        var ids=_selectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!layout.Elements.Any(x=>ids.Contains(x.Id)&&x.AllGroups.Count>0))
        {
            CanvasInfo.Text="The selection is not grouped";
            return;
        }
        EditLayout(l=>
        {
            foreach(var target in l.Elements.Where(x=>ids.Contains(x.Id)))
            {
                target.GroupId=null;
                target.GroupIds.Clear();
            }
        });
        CanvasInfo.Text="Layers ungrouped";
    }

    void LoadProperties()
    {
        _loading=true;
        var e=Selected; var has=e is not null;
        foreach(var control in new Control[]{NameInput,ContentInput,XInput,YInput,WidthInput,HeightInput,FontInput,FontInputSize,TextScaleXInput,TextScaleYInput,RotationInput,ColorInput,BackgroundInput,BorderWidthInput,BorderColorInput,BorderSourceInput,AnimationInput,TransitionInput,TransitionSpeedInput,ShapeInput,RoundedCornersInput,RoundTopLeftInput,RoundTopRightInput,RoundBottomRightInput,RoundBottomLeftInput,CornerRadiusInput,VisibleInput,TransparentBackgroundInput,MediaTagInput,PeriodFormatInput,PeriodLowercaseInput,TimecodeFormatInput,GameClockFinalInput,RecordDivisionInput,        DownCapsInput,PlayClockColonInput,PlayClockLeadingZeroInput,GameClockLeadingZeroInput,ClockDecimalsInput,IconInput,IconCustomInput,IconTokenInput,IconOffsetXInput,IconOffsetYInput,IconColorInput,IconVisitorsInput,IconFlipInput,IconRotationInput,IconScaleInput,IconGapInput,IconVerticalInput,IconRoundedInput,IconTimeoutFromRightInput,IconFillInput,IconFillSourceInput,IconBorderWidthInput,IconBorderColorInput,IconBackgroundInput,IconUsedColorInput,IconOpacitySlider,TransitionShrinkInput,TransitionHoldInput,TransitionJumpHeightInput,TransitionJumpDirectionInput,ForegroundSourceInput,BackgroundSourceInput,LogoInput,PlayerPhotoSideInput,BoldInput,ItalicInput,UnderlineInput,StrikeInput,PreserveAspectInput,AspectInput,VideoCropLeftInput,VideoCropTopInput,VideoCropRightInput,VideoCropBottomInput,ChromaKeyInput,ChromaKeyToleranceInput,AudioDeviceInput,GradientInput,GradientSourceInput,GradientColorInput,GradientAngleInput,OpacitySlider,TextOpacitySlider,BackgroundOpacitySlider,BorderOpacitySlider,TextShadowInput,TextShadowColorInput,TextShadowOffsetInput,TextShadowSoftnessInput,TextShadowAngleInput,TextAlignInput,NestedLayoutInput,NestedAspectInput,NestedTransparentInput,NestedCropLeftInput,NestedCropTopInput,NestedCropRightInput,NestedCropBottomInput,TickerInput,TickerSpeedInput,TickerReverseInput})
            control.IsEnabled=has;
        if(has)
        {
            NameInput.Text=e!.Name; ContentInput.Text=e.Content; XInput.Text=e.X.ToString("0.##"); YInput.Text=e.Y.ToString("0.##");
            WidthInput.Text=e.Width.ToString("0.##"); HeightInput.Text=e.Height.ToString("0.##");
            FontInputSize.Text=e.FontSize.ToString("0.##");
            TextScaleXInput.Text=Math.Clamp(double.IsFinite(e.TextScaleX)&&e.TextScaleX>0?e.TextScaleX:1,0.05,8).ToString("0.###",CultureInfo.InvariantCulture);
            TextScaleYInput.Text=Math.Clamp(double.IsFinite(e.TextScaleY)&&e.TextScaleY>0?e.TextScaleY:1,0.05,8).ToString("0.###",CultureInfo.InvariantCulture);
            RotationInput.Text=e.Rotation.ToString("0");
            var font=FontCatalog.ChoiceFor(e.FontFamily);
            FontInput.SelectedItem=FontCatalog.All.FirstOrDefault(c=>string.Equals(c.Source,font.Source,StringComparison.OrdinalIgnoreCase))??font;
            BoldInput.IsChecked=e.Bold; ItalicInput.IsChecked=e.Italic;
            UnderlineInput.IsChecked=e.Underline; StrikeInput.IsChecked=e.StrikeThrough;
            // Show the color that actually paints, so a palette slot is never an empty box.
            ColorInput.Text=string.IsNullOrWhiteSpace(e.Foreground)?ScorebugRender.ResolveForeground(e,_engine.State):e.Foreground;
            BackgroundInput.Text=string.IsNullOrWhiteSpace(e.Background)?ScorebugRender.ResolveBackground(e,_engine.State):e.Background;
            BorderColorInput.Text=e.BorderColor; BorderWidthInput.Text=e.BorderThickness.ToString("0.#");
            TransitionSpeedInput.Text=e.TransitionSeconds.ToString("0.00");
            TransitionDownInput.ItemsSource??=Enum.GetValues<ScorebugTransition>();
            TransitionDownInput.SelectedItem=e.TransitionDown??ScorebugTransition.Fade;
            DownTransitionInput.IsChecked=e.TransitionDown is not null;
            TransitionDownSpeedInput.Text=(e.TransitionDownSeconds??e.TransitionSeconds).ToString("0.00");
            DownCapsInput.IsChecked=e.DownCaps;
            PlayClockColonInput.IsChecked=e.PlayClockColon;
            PlayClockLeadingZeroInput.IsChecked=e.PlayClockLeadingZero;
            GameClockLeadingZeroInput.IsChecked=e.GameClockLeadingZero;
            ClockDecimalsInput.SelectedIndex=Math.Clamp(e.ClockDecimals,0,2);
            RecordDivisionInput.SelectedIndex=e.RecordIncludesDivision?1:0;
            TransitionShrinkInput.Text=Math.Clamp(e.TransitionShrink,0.2,1).ToString("0.##");
            TransitionJumpHeightInput.Text=Math.Clamp(e.TransitionJumpHeight,0,300).ToString("0.#");
            TransitionJumpDirectionInput.SelectedIndex=(int)Math.Clamp((int)e.TransitionJumpDirection,0,JumpDirectionLabels.Length-1);
            TransitionHoldInput.Text=Math.Clamp(e.TransitionHoldSeconds,0,30).ToString("0.##");
            GradientInput.IsChecked=e.BackgroundGradient;
            GradientColorInput.Text=e.BackgroundColor2;
            GradientAngleInput.Text=e.GradientAngle.ToString("0");
            OpacityInput.Text=e.Opacity.ToString("0.00");
            OpacitySlider.Value=Math.Clamp(e.Opacity,0,1)*100;
            TextOpacitySlider.Value=Math.Clamp(e.TextOpacity,0,1)*100;
            BackgroundOpacitySlider.Value=Math.Clamp(e.BackgroundOpacity,0,1)*100;
            BorderOpacitySlider.Value=Math.Clamp(e.BorderOpacity,0,1)*100;
            OpacityReadout.Text=$"{OpacitySlider.Value:0}%";
            TextOpacityReadout.Text=$"{TextOpacitySlider.Value:0}%";
            BackgroundOpacityReadout.Text=$"{BackgroundOpacitySlider.Value:0}%";
            BorderOpacityReadout.Text=$"{BorderOpacitySlider.Value:0}%";
            ForegroundSourceInput.SelectedItem=ColorSources.FirstOrDefault(c=>c.Source==e.ForegroundSource)??ColorSources[0];
            BackgroundSourceInput.SelectedItem=ColorSources.FirstOrDefault(c=>c.Source==e.BackgroundSource)??ColorSources[0];
            GradientSourceInput.SelectedItem=ColorSources.FirstOrDefault(c=>c.Source==e.BackgroundSource2)??ColorSources[0];
            BorderSourceInput.SelectedItem=ColorSources.FirstOrDefault(c=>c.Source==e.BorderSource)??ColorSources[0];
            UpdateColorAvailability();
            AnimationInput.SelectedItem=e.MotionAnimation is { } motion
                ? MotionChoice(AnimationInput,motion)
                : (object)e.Animation;
            TransitionInput.SelectedItem=e.MotionTransition is { } handover
                ? MotionChoice(TransitionInput,handover)
                : (object)e.Transition;
            ShapeInput.SelectedItem=e.Shape;
            var rectangleShape=e.Kind==ScorebugElementKind.Shape&&e.Shape==ScorebugShape.Rectangle;
            var radiusActive=rectangleShape&&e.CornerRadius>0.01;
            RoundedCornersInput.IsChecked=radiusActive&&e.RoundTopLeft&&e.RoundTopRight&&e.RoundBottomRight&&e.RoundBottomLeft;
            RoundTopLeftInput.IsChecked=radiusActive&&e.RoundTopLeft;
            RoundTopRightInput.IsChecked=radiusActive&&e.RoundTopRight;
            RoundBottomRightInput.IsChecked=radiusActive&&e.RoundBottomRight;
            RoundBottomLeftInput.IsChecked=radiusActive&&e.RoundBottomLeft;
            CornerRadiusInput.Text=Math.Clamp(e.CornerRadius,0,200).ToString("0.#");
            VisibleInput.IsChecked=e.Visible; TransparentBackgroundInput.IsChecked=e.TransparentBackground;
            NestedTransparentInput.IsChecked=e.TransparentBackground;
            MediaTagInput.Text=e.MediaTag;
            VideoTagHintText.Text=VideoTagHint();
            PreserveAspectInput.IsChecked=e.PreserveVideoAspect;
            AspectInput.Text=e.VideoAspect.ToString("0.###");
            VideoCropLeftInput.Text=(Math.Clamp(e.VideoCropLeft,0,0.49)*100).ToString("0.#");
            VideoCropTopInput.Text=(Math.Clamp(e.VideoCropTop,0,0.49)*100).ToString("0.#");
            VideoCropRightInput.Text=(Math.Clamp(e.VideoCropRight,0,0.49)*100).ToString("0.#");
            VideoCropBottomInput.Text=(Math.Clamp(e.VideoCropBottom,0,0.49)*100).ToString("0.#");
            ChromaKeyInput.Text=e.ChromaKeyColor;
            ChromaKeyToleranceInput.Text=e.ChromaKeyTolerance.ToString("0.00");
            AudioDeviceInput.SelectedItem=_audioOptions.FirstOrDefault(option=>string.Equals(option.Id??"",e.AudioDevice??"",StringComparison.OrdinalIgnoreCase))??_audioOptions[0];
            LogoInput.SelectedItem=Logos.FirstOrDefault(l=>l.Side==e.LogoSide)??Logos[0];
            _logoImagePath=e.ImagePath;
            LogoImagePathText.Text=string.IsNullOrWhiteSpace(e.ImagePath)
                ? e.LogoSide==ScorebugLogoSide.None?"No custom image":"Using the team logo"
                : System.IO.Path.GetFileName(e.ImagePath);
            LogoImagePathText.ToolTip=string.IsNullOrWhiteSpace(e.ImagePath)?null:e.ImagePath;
            PlayerPhotoSideInput.SelectedItem=PlayerPhotoSides.FirstOrDefault(o=>o.Side==e.PlayerPhotoSide)??PlayerPhotoSides[0];
            PeriodFormatInput.SelectedItem=PeriodOptions.FirstOrDefault(o=>o.Key==e.PeriodFormat)??PeriodOptions[0];
            GameClockFinalInput.SelectedItem=GameClockFinalOptions.FirstOrDefault(o=>o.Style==e.GameClockFinalStyle)??GameClockFinalOptions[0];
            TimecodeFormatInput.SelectedItem=TimecodeOptions.FirstOrDefault(o=>o.Key==e.TimecodeFormat)??TimecodeOptions[0];
            PeriodLowercaseInput.IsChecked=e.PeriodLowercase;
            IconInput.SelectedItem=e.Icon; IconVisitorsInput.IsChecked=e.IconVisitors; IconFlipInput.IsChecked=e.IconFlipped;
            IconRotationInput.Text=e.IconRotation.ToString("0.#");
            IconVerticalInput.IsChecked=e.IconVertical;
            IconRoundedInput.IsChecked=e.IconRounded;
            IconTimeoutFromRightInput.IsChecked=e.IconTimeoutFromRight;
            IconBorderWidthInput.Text=Math.Clamp(e.IconBorderThickness,0,40).ToString("0.#");
            IconBorderColorInput.Text=e.IconBorderColor;
            IconBackgroundInput.Text=e.IconBackground;
            IconUsedColorInput.Text=e.IconUsedColor;
            IconOpacitySlider.Value=Math.Clamp(e.IconOpacity,0,1)*100;
            IconOpacityReadout.Text=$"{IconOpacitySlider.Value:0}%";
            IconCustomInput.SelectedItem=(IconCustomInput.ItemsSource as List<CustomIconChoice>)
                ?.FirstOrDefault(choice=>string.Equals(choice.Icon.Id,e.CustomIconId,StringComparison.OrdinalIgnoreCase));
            IconTokenInput.Text=e.IconToken;
            IconOffsetXInput.Text=e.IconOffsetX.ToString("0.##");
            IconOffsetYInput.Text=e.IconOffsetY.ToString("0.##");
            IconColorInput.Text=e.IconColor;
            IconScaleInput.Text=Math.Clamp(e.IconScale,0.25,3).ToString("0.##");
            IconGapInput.Text=Math.Clamp(double.IsFinite(e.IconGap)?e.IconGap:0,0,64).ToString("0.##");
            IconFillInput.Text=e.IconFillColor;
            IconFillSourceInput.SelectedItem=ColorSources.FirstOrDefault(c=>c.Source==e.IconFillSource)??ColorSources[0];
            TextShadowInput.IsChecked=e.TextShadow;
            TextShadowColorInput.Text=e.TextShadowColor;
            TextShadowOffsetInput.Text=e.TextShadowOffset.ToString("0.#");
            TextShadowSoftnessInput.Text=e.TextShadowSoftness.ToString("0.#");
            TextShadowAngleInput.Text=e.TextShadowAngle.ToString("0");
            TextAlignInput.SelectedItem=AlignOptions.FirstOrDefault(o=>o.Align==e.TextAlign)??AlignOptions[1];
            TickerInput.IsChecked=e.Ticker;
            TickerSpeedInput.Text=e.TickerSpeed.ToString("0.#");
            TickerReverseInput.IsChecked=e.TickerReverse;
            NestedAspectInput.IsChecked=e.NestedPreserveAspect;
            NestedCropLeftInput.Text=(Math.Clamp(e.NestedCropLeft,0,0.49)*100).ToString("0.#");
            NestedCropTopInput.Text=(Math.Clamp(e.NestedCropTop,0,0.49)*100).ToString("0.#");
            NestedCropRightInput.Text=(Math.Clamp(e.NestedCropRight,0,0.49)*100).ToString("0.#");
            NestedCropBottomInput.Text=(Math.Clamp(e.NestedCropBottom,0,0.49)*100).ToString("0.#");
            RefreshNestedLayoutChoices();
            var source=_catalog.FindLayout(e.NestedLayoutId);
            NestedLayoutHint.Text=source is null
                ? (string.IsNullOrWhiteSpace(e.NestedLayoutId)
                    ? "Choose a layout. The feed follows its artwork and values and can be resized like any other element."
                    : "That source layout is gone. Choose another layout for this feed.")
                : $"{source.Name} · {source.Width} × {source.Height} · live feed; edits to the source redraw here.";
        }
        if(e is not null&&e.Kind==ScorebugElementKind.Text) LoadPlayerBinding(e);
        _loading=false;
        UpdatePropertyVisibility();
        RefreshColorSwatches();
        // The key rows are model state, not boxes the property writer owns, so they are rebuilt
        // with the panel and after every change made through them.
        RefreshChromaKeyRows();
        RefreshTransitionKeyRows();
        // Picking an element on the canvas does not raise Layers.SelectionChanged (the layer list is
        // synced under a guard), so these two programmatic panels must follow every LoadProperties.
        RefreshBlendPanel();
        RefreshEffectPanel();
    }

    /// <summary>
    /// Paints the color previews in the property panel. A hex box on its own never showed what
    /// an element (or a team palette slot) actually draws; these swatches do.
    /// </summary>
    void RefreshColorSwatches()
    {
        var item=Selected;
        TextColorSwatch.Background=item is null?Brushes.Transparent:ScorebugRender.ParseBrush(ScorebugRender.ResolveForeground(item,_engine.State));
        BackgroundColorSwatch.Background=item is null||item.TransparentBackground?Brushes.Transparent:ScorebugRender.ParseBrush(ScorebugRender.ResolveBackground(item,_engine.State));
        GradientColorSwatch.Background=item is null||item.TransparentBackground||!item.BackgroundGradient?Brushes.Transparent:ScorebugRender.ParseBrush(_engine.State.ColorFor(item.BackgroundSource2)??item.BackgroundColor2);
        // The chosen outline color shows even at width 0: the panel is where the color is picked,
        // and a hidden swatch made a just-chosen color look like it had not taken.
        BorderColorSwatch.Background=item is null?Brushes.Transparent:ScorebugRender.ParseBrush(ScorebugRender.ResolveBorder(item,_engine.State));
        IconColorSwatch.Background=item is null?Brushes.Transparent:ScorebugRender.ParseBrush(ScorebugRender.ResolveIconColor(item,_engine.State));
        IconFillSwatch.Background=item is null||item.Icon!=ScorebugIcon.Bases?Brushes.Transparent:ScorebugRender.ParseBrush(ScorebugRender.ResolveIconFill(item,_engine.State));
        IconBorderColorSwatch.Background=item is null?Brushes.Transparent:ScorebugRender.ParseBrush(item.IconBorderColor);
        IconBackgroundSwatch.Background=item is null||string.IsNullOrWhiteSpace(item.IconBackground)?Brushes.Transparent:ScorebugRender.ParseBrush(item.IconBackground);
        IconUsedSwatch.Background=item is null?Brushes.Transparent:ScorebugRender.ParseBrush(item.IconUsedColor);
        IconBorderColorSwatch.ToolTip=item is null?null:$"Icon outline: {item.IconBorderColor}";
        IconBackgroundSwatch.ToolTip=item is null?null:string.IsNullOrWhiteSpace(item.IconBackground)?"No icon background":$"Icon background: {item.IconBackground}";
        IconUsedSwatch.ToolTip=item is null?null:$"Used timeout: {item.IconUsedColor}";
        ChromaKeySwatch.Background=item is null||!TryColor(item.ChromaKeyColor,out var chromaColor)?Brushes.Transparent:new SolidColorBrush(chromaColor);
        TextColorSwatch.ToolTip=item is null?null:$"Text color: {ScorebugRender.ResolveForeground(item,_engine.State)}";
        BackgroundColorSwatch.ToolTip=item is null?null:item.TransparentBackground?"No background box":$"Background color: {ScorebugRender.ResolveBackground(item,_engine.State)}";
        GradientColorSwatch.ToolTip=item is null||!item.BackgroundGradient?"No gradient":$"Second gradient color: {_engine.State.ColorFor(item.BackgroundSource2)??item.BackgroundColor2}";
        BorderColorSwatch.ToolTip=item is null||item.BorderThickness<=0?"No border":$"Border color: {ScorebugRender.ResolveBorder(item,_engine.State)}";
        IconColorSwatch.ToolTip=item is null?null:$"Icon color: {ScorebugRender.ResolveIconColor(item,_engine.State)}";
        IconFillSwatch.ToolTip=item is null||item.Icon!=ScorebugIcon.Bases?"No bases":$"Base fill: {ScorebugRender.ResolveIconFill(item,_engine.State)}";
        ChromaKeySwatch.ToolTip=item is null||string.IsNullOrWhiteSpace(item.ChromaKeyColor)?"No chroma key":$"Chroma key: {item.ChromaKeyColor}";
    }

    /// <summary>A color box only takes typing when the element uses a fixed color.</summary>
    void UpdateColorAvailability()
    {
        // The hex boxes stay editable even on a palette slot: typing into one switches the element
        // to that fixed color instead of silently writing a value the slot then overrides.
        ColorInput.IsEnabled=Selected is not null;
        BackgroundInput.IsEnabled=Selected is not null;
        var gradientOn=Selected is not null && GradientInput.IsChecked==true;
        GradientColorInput.IsEnabled=gradientOn;
        GradientSourceInput.IsEnabled=gradientOn;
        GradientAngleInput.IsEnabled=gradientOn;
        BorderColorInput.IsEnabled=Selected is not null;
        // The base fill only means something on a diamond, and only when it is not a palette slot.
        IconFillInput.IsEnabled=Selected is not null
            && IconInput.SelectedItem is ScorebugIcon.Bases
            && (IconFillSourceInput.SelectedItem as ColorSourceOption)?.Source==ScorebugColorSource.Custom;
    }

    /// <summary>Shows only the properties that mean something for this kind of element.</summary>
    void UpdatePropertyVisibility()
    {
        var e=Selected;
        var linked=e is not null&&!string.IsNullOrWhiteSpace(e.LinkId);
        LinkSection.Visibility=e is null?Visibility.Collapsed:Visibility.Visible;
        LinkHint.Text=linked
            ? "This part is linked: moving it, resizing it or changing anything here updates every copy of it on every layout."
            : "This element stands on its own. \"Add parts…\" makes a copy that stays linked to its original.";
        BreakLinkButton.Visibility=linked?Visibility.Visible:Visibility.Collapsed;
        var kind=e?.Kind;
        var text=kind==ScorebugElementKind.Text;
        var any=e is not null;
        // An HTML element has no printed value, but its markup is edited in the same content box.
        TextSection.Visibility=text||kind==ScorebugElementKind.Html?Visibility.Visible:Visibility.Collapsed;
        // Type is typography: a logo, shape or video has no text to set a face, weight or color on.
        FontSection.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        // Every kind of element can be turned: text rotates its glyphs, while a logo, image, shape
        // or video turns its whole box. Hiding this for a logo made it look like rotation was
        // missing from the studio altogether.
        TransformSection.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        LogoSection.Visibility=kind==ScorebugElementKind.Logo?Visibility.Visible:Visibility.Collapsed;
        PlayerPhotoSection.Visibility=kind==ScorebugElementKind.Image?Visibility.Visible:Visibility.Collapsed;
        LayoutSection.Visibility=kind==ScorebugElementKind.Layout?Visibility.Visible:Visibility.Collapsed;
        NestedSectionTitle.Text="LIVE LAYOUT";
        ShapePanel.Visibility=kind==ScorebugElementKind.Shape?Visibility.Visible:Visibility.Collapsed;
        var rectangleShape=kind==ScorebugElementKind.Shape&&e?.Shape==ScorebugShape.Rectangle;
        RoundedCornersInput.Visibility=rectangleShape?Visibility:Visibility.Collapsed;
        CornerChoicesPanel.Visibility=rectangleShape?Visibility.Visible:Visibility.Collapsed;
        var roundedCorners=rectangleShape&&(RoundedCornersInput.IsChecked==true
            ||RoundTopLeftInput.IsChecked==true||RoundTopRightInput.IsChecked==true
            ||RoundBottomRightInput.IsChecked==true||RoundBottomLeftInput.IsChecked==true);
        CornerRadiusLabel.Visibility=roundedCorners?Visibility.Visible:Visibility.Collapsed;
        CornerRadiusInput.Visibility=roundedCorners?Visibility.Visible:Visibility.Collapsed;
        VideoPanel.Visibility=kind==ScorebugElementKind.Video?Visibility.Visible:Visibility.Collapsed;
        TickerSection.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        TextStretchSection.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        // Speed and direction only mean something once the text is actually a ticker. Keeping
        // them out of a normal text element's panel avoids offering controls that do nothing.
        TickerOptionsPanel.Visibility=text&&TickerInput.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        // The host paints the backdrop and the outline for every kind, shapes included.
        BackgroundSection.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        BorderSection.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        var boundSource=$"{e?.Content} {e?.IconToken}";
        PeriodSection.Visibility=text&&e!.Content.Contains("{{PERIOD}}",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        TeamRecordSection.Visibility=any&&(boundSource.Contains("{{HOME_RECORD}}",StringComparison.OrdinalIgnoreCase)
            ||boundSource.Contains("{{AWAY_RECORD}}",StringComparison.OrdinalIgnoreCase)
            ||boundSource.Contains("{{HOME_DIVISION_RECORD}}",StringComparison.OrdinalIgnoreCase)
            ||boundSource.Contains("{{AWAY_DIVISION_RECORD}}",StringComparison.OrdinalIgnoreCase))?Visibility.Visible:Visibility.Collapsed;
        // Down caps and the play-clock colon belong to the element, so each one can choose its
        // own typography without changing every other value on every display. Icons and HTML can
        // carry the same tokens as a text block, so their options stay reachable too.
        var downContent=any&&(boundSource.Contains("{{DOWNS}}",StringComparison.OrdinalIgnoreCase)
            ||boundSource.Contains("{{DOWN}}",StringComparison.OrdinalIgnoreCase)
            ||boundSource.Contains("{{TO_GO}}",StringComparison.OrdinalIgnoreCase)
            ||boundSource.Contains("{{YARDS_TO_GO}}",StringComparison.OrdinalIgnoreCase));
        DownFormatSection.Visibility=downContent?Visibility.Visible:Visibility.Collapsed;
        PlayClockFormatSection.Visibility=any&&boundSource.Contains("{{PLAY_CLOCK}}",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        GameClockFormatSection.Visibility=any&&boundSource.Contains("{{GAME_CLOCK}}",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        // A timecode element may drop the finer digits: a clock plate often wants HH:MM only.
        TimecodeFormatSection.Visibility=any&&boundSource.Contains("{{TIMECODE}}",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        // Player data only means something on text that actually prints a player value. On a stats
        // element the pickers would overwrite {{YARDS}} with a player binding, and on a plain label
        // they change nothing at all; unbound text becomes a player element through the studio's
        // "Add player data" button instead, so the pickers stay off every other element.
        PlayerDataSection.Visibility=text&&PlayerToken.IsMatch(e!.Content)?Visibility.Visible:Visibility.Collapsed;
        IconSection.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        // The fill only appears for the diamond: bars and the possession dot have one color.
        BaseFillPanel.Visibility=text&&IconInput.SelectedItem is ScorebugIcon.Bases?Visibility.Visible:Visibility.Collapsed;
        // The made-icon picker only means something once the icon itself is a made one.
        // The Made icon row and its Icon Creator button stay visible for every text element: the
        // maker is where icons are created, so hiding it until one already exists hid the feature.
        IconCustomPanel.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        var icon=text?(e?.Icon??ScorebugIcon.None):ScorebugIcon.None;
        // The made-icon picker only means something while a made icon is chosen. The maker button
        // beside it stays available so a timeout or possession element can still open the maker.
        var customIcon=text&&icon==ScorebugIcon.Custom;
        IconCustomLabel.Visibility=customIcon?Visibility.Visible:Visibility.Collapsed;
        IconCustomInput.Visibility=customIcon?Visibility.Visible:Visibility.Collapsed;
        // Which value the icon follows and where it sits only means something once one is chosen.
        IconValuePanel.Visibility=text&&IconInput.SelectedItem is ScorebugIcon chosen&&chosen!=ScorebugIcon.None
            ?Visibility.Visible:Visibility.Collapsed;
        // A value transition needs a printed value to cross to.
        TransitionSection.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        ShadowSection.Visibility=text?Visibility.Visible:Visibility.Collapsed;
        var countedIcon=icon is ScorebugIcon.TimeoutBars or ScorebugIcon.TimeoutDots;
        IconVisitorsInput.Visibility=text&&(countedIcon||icon==ScorebugIcon.PossessionArrow)?Visibility.Visible:Visibility.Collapsed;
        IconVisitorsInput.Content=countedIcon?"Count the visitors' timeouts":"Mark the visitors' plate";
        IconScalePanel.Visibility=text&&countedIcon?Visibility.Visible:Visibility.Collapsed;
        IconVerticalInput.Visibility=text&&icon==ScorebugIcon.TimeoutBars?Visibility.Visible:Visibility.Collapsed;
        IconRoundedInput.Visibility=text&&icon==ScorebugIcon.TimeoutBars?Visibility.Visible:Visibility.Collapsed;
        IconTimeoutFromRightInput.Visibility=text&&countedIcon?Visibility.Visible:Visibility.Collapsed;
        IconFlipInput.Visibility=text&&icon is ScorebugIcon.PossessionDot or ScorebugIcon.PossessionArrow?Visibility.Visible:Visibility.Collapsed;
        IconRotationPanel.Visibility=text&&icon!=ScorebugIcon.None?Visibility.Visible:Visibility.Collapsed;
        IconLookPanel.Visibility=text&&icon!=ScorebugIcon.None?Visibility.Visible:Visibility.Collapsed;
        // A used timeout keeps its bar or pip in the used-timeout color, so the color stays a
        // real setting for both bars and dots.
        IconUsedPanel.Visibility=text&&countedIcon?Visibility.Visible:Visibility.Collapsed;
        // Only show the extra tuning that the chosen crossings actually use. A plain fade does
        // not need a shrink amount or a jump height on screen.
        // Read the pickers, not just the model: the moment a special crossing is chosen the
        // tuning fields must appear, before the debounced save has run.
        var selectedTransition=TransitionInput.SelectedItem is ScorebugTransition transitionChoice
            ? transitionChoice
            : e?.Transition??ScorebugTransition.Cut;
        var selectedDown=DownTransitionInput.IsChecked==true&&TransitionDownInput.SelectedItem is ScorebugTransition downChoice
            ? downChoice
            : (ScorebugTransition?)null;
        var shrinkActive=any&&(selectedTransition==ScorebugTransition.ShrinkWheel||selectedDown==ScorebugTransition.ShrinkWheel);
        var jumpActive=any&&(selectedTransition==ScorebugTransition.JumpFlip||selectedDown==ScorebugTransition.JumpFlip);
        ShrinkAnimationPanel.Visibility=shrinkActive?Visibility.Visible:Visibility.Collapsed;
        JumpAnimationPanel.Visibility=jumpActive?Visibility.Visible:Visibility.Collapsed;
        var holdActive=any&&(selectedTransition is ScorebugTransition.HoldSwap or ScorebugTransition.HoldCut
            ||selectedDown is ScorebugTransition.HoldSwap or ScorebugTransition.HoldCut);
        HoldAnimationPanel.Visibility=holdActive?Visibility.Visible:Visibility.Collapsed;
    }

    /// <summary>
    /// The four opacity sliders. The element value is written through the hidden box the property
    /// writer already reads, so one save covers all four and a group edit stays a group edit.
    /// </summary>
    void Opacity_Changed(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        // During XAML load the slider's value is set before the readouts exist; saving then would
        // also fire the property writer with half a panel. Wait until the whole row is built.
        if(_loading||OpacitySlider is null||OpacityReadout is null||TextOpacityReadout is null
            ||BackgroundOpacityReadout is null||BorderOpacityReadout is null) return;
        OpacityReadout.Text=$"{OpacitySlider.Value:0}%";
        TextOpacityReadout.Text=$"{TextOpacitySlider.Value:0}%";
        BackgroundOpacityReadout.Text=$"{BackgroundOpacitySlider.Value:0}%";
        BorderOpacityReadout.Text=$"{BorderOpacitySlider.Value:0}%";
        var was=_loading; _loading=true;
        try { OpacityInput.Text=(OpacitySlider.Value/100).ToString("0.00"); } finally { _loading=was; }
        if(Selected is null) return;
        _propertySave.Stop();
        SaveProperties();
        RefreshAllVisuals();
    }

    void IconOpacity_Changed(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(_loading||IconOpacityReadout is null) return;
        IconOpacityReadout.Text=$"{IconOpacitySlider.Value:0}%";
        if(Selected is null) return;
        SaveProperties();
        RefreshAllVisuals();
    }

    void PaintTexture_Click(object sender,RoutedEventArgs e)
    {
        if(Selected is not { } item) return;
        PaintTextureWindow.Edit(this,_catalog,_engine,item,PreferencesStore.Load().Theme);
        Render(); LoadProperties();
    }

    void MotionMakerTransition_Click(object sender,RoutedEventArgs e)=>OpenMotionMaker(MotionKind.Transition);

    void MotionMakerAnimation_Click(object sender,RoutedEventArgs e)=>OpenMotionMaker(MotionKind.Animation);

    /// <summary>
    /// The value-change and motion pickers offer the built-in presets and every clip in the show's
    /// library, so a transition or animation named and applied in a maker can be chosen here by
    /// name. The list is only rebuilt when the library changes, so a rebuild never disturbs the
    /// selection while the operator is editing.
    /// </summary>
    void RefreshMotionLists()
    {
        var signature=string.Join("|",_catalog.Transitions.Select(clip=>clip.Id+":"+clip.Name))
            +"//"+string.Join("|",_catalog.Animations.Select(clip=>clip.Id+":"+clip.Name));
        if(signature==_motionSignature&&AnimationInput.Items.Count>0)return;
        _motionSignature=signature;
        var animation=AnimationInput.SelectedItem;
        var transition=TransitionInput.SelectedItem;
        AnimationInput.ItemsSource=Enum.GetValues<ScorebugAnimation>().Cast<object>()
            .Concat(MotionClip.AnimationPresets.Select(name=>new AnimationPresetChoice(name)))
            .Concat(_catalog.Animations.Select(clip=>new MotionClipChoice(clip,"Saved · "+clip.Name))).ToArray();
        // Value change offers the built-in crossings, every saved transition and every saved
        // animation from the Animation Maker, so a named value animation such as Shrink wheel or
        // Spin flip can be picked straight into the Behaviour picker.
        TransitionInput.ItemsSource=Enum.GetValues<ScorebugTransition>().Cast<object>()
            .Concat(_catalog.Transitions.Select(clip=>new MotionClipChoice(clip,"Saved · "+clip.Name)))
            .Concat(_catalog.Animations.Select(clip=>new MotionClipChoice(clip,"Animation · "+clip.Name))).ToArray();
        AnimationInput.SelectedItem=KeepMotionChoice(AnimationInput,animation);
        TransitionInput.SelectedItem=KeepMotionChoice(TransitionInput,transition);
        RefreshLayoutTransitionChoices();
    }

    static object? KeepMotionChoice(ComboBox box,object? previous)
    {
        if(previous is AnimationPresetChoice preset)
            return box.Items.OfType<AnimationPresetChoice>()
                .FirstOrDefault(candidate=>string.Equals(candidate.Name,preset.Name,StringComparison.OrdinalIgnoreCase))??previous;
        if(previous is not MotionClipChoice choice)return previous;
        return box.Items.OfType<MotionClipChoice>()
            .FirstOrDefault(candidate=>string.Equals(candidate.Clip.Id,choice.Clip.Id,StringComparison.OrdinalIgnoreCase))??previous;
    }

    /// <summary>The combo item for a clip on the element; a clip no longer in the library still shows by name.</summary>
    static MotionClipChoice MotionChoice(ComboBox box,MotionClip clip,string suffix="on this element")
    {
        foreach(var item in box.Items)
            if(item is MotionClipChoice choice&&string.Equals(choice.Clip.Id,clip.Id,StringComparison.OrdinalIgnoreCase))return choice;
        var orphan=new MotionClipChoice(clip,(string.IsNullOrWhiteSpace(clip.Name)?"Untitled":clip.Name)+$" · {suffix}");
        box.ItemsSource=box.Items.Cast<object>().Append(orphan).ToArray();
        return orphan;
    }

    /// <summary>The layout hand-over picker: the built-in arrivals, then the show's named transitions.</summary>
    void RefreshLayoutTransitionChoices()
    {
        var previous=TransitionBox.SelectedItem;
        TransitionBox.ItemsSource=LayoutTransitions.Cast<object>()
            .Concat(_catalog.Transitions.Select(clip=>new MotionClipChoice(clip,"Saved · "+clip.Name))).ToArray();
        if(previous is MotionClipChoice choice)
            TransitionBox.SelectedItem=TransitionBox.Items.OfType<MotionClipChoice>()
                .FirstOrDefault(candidate=>string.Equals(candidate.Clip.Id,choice.Clip.Id,StringComparison.OrdinalIgnoreCase));
        else if(previous is not null)TransitionBox.SelectedItem=previous;
    }

    /// <summary>Opens the maker on the element that is selected here, so its motion applies to it.</summary>
    void OpenMotionMaker(MotionKind kind)
    {
        _propertySave.Stop(); SaveProperties();
        var current=kind==MotionKind.Transition?Selected?.MotionTransition:Selected?.MotionAnimation;
        var maker=new MotionMakerWindow(kind,_catalog,_engine,PreferencesStore.Load().Theme,current,_catalog.Layout.Id){Owner=this};
        maker.ShowDialog();
        // A clip saved in the maker has just joined the library; the pickers must offer it now.
        Render(); RefreshMotionLists(); LoadProperties();
    }

    /// <summary>
    /// Enter commits the value and lets go of the field. Keeping the caret was the old behaviour,
    /// but it left the box live, so the next keystroke silently edited the value that had just
    /// landed instead of reaching the shortcut it was meant for.
    /// </summary>
    static void ReleaseFocus() => Keyboard.ClearFocus();

    void Property_Changed(object sender,RoutedEventArgs e)=>ApplyProperties(sender);
    void Property_Changed(object sender,TextChangedEventArgs e)=>ApplyProperties(sender);
    void Property_Changed(object sender,SelectionChangedEventArgs e)=>ApplyProperties(sender);

    void ApplyProperties(object sender)
    {
        if(_loading||_resizing||_resizeSettling||Selected is null)return;
        // Every Add button creates an element with no background box. The moment a background
        // color, palette slot or gradient is chosen, that flag has to come off — otherwise the
        // new paint is discarded at the last step and the swatch stays blank.
        if(TransparentBackgroundInput is not null&&TransparentBackgroundInput.IsChecked==true
            &&(sender==BackgroundInput||sender==GradientColorInput||sender==BackgroundSourceInput||sender==GradientSourceInput
               ||(sender==GradientInput&&GradientInput.IsChecked==true)))
            TransparentBackgroundInput.IsChecked=false;
        // The LIVE LAYOUT section carries the same transparent switch for a layout object: keep
        // both checkboxes on one model flag so either one edits TransparentBackground.
        if(NestedTransparentInput is not null&&TransparentBackgroundInput is not null)
        {
            var transparentOn=sender==NestedTransparentInput
                ? NestedTransparentInput.IsChecked==true
                : TransparentBackgroundInput.IsChecked==true;
            if(TransparentBackgroundInput.IsChecked!=transparentOn||NestedTransparentInput.IsChecked!=transparentOn)
            {
                var wasLoading=_loading;
                _loading=true;
                try
                {
                    TransparentBackgroundInput.IsChecked=transparentOn;
                    NestedTransparentInput.IsChecked=transparentOn;
                }
                finally { _loading=wasLoading; }
            }
        }
        // Typing a fixed color has to take the element off its palette slot, or the slot keeps
        // overriding the typed value and the change looks like it did nothing.
        if(sender==ColorInput&&(ForegroundSourceInput.SelectedItem as ColorSourceOption)?.Source!=ScorebugColorSource.Custom)ForegroundSourceInput.SelectedItem=ColorSources[0];
        else if(sender==BackgroundInput&&(BackgroundSourceInput.SelectedItem as ColorSourceOption)?.Source!=ScorebugColorSource.Custom)BackgroundSourceInput.SelectedItem=ColorSources[0];
        else if(sender==BorderColorInput&&(BorderSourceInput.SelectedItem as ColorSourceOption)?.Source!=ScorebugColorSource.Custom)BorderSourceInput.SelectedItem=ColorSources[0];
        else if(sender==GradientColorInput&&(GradientSourceInput.SelectedItem as ColorSourceOption)?.Source!=ScorebugColorSource.Custom)GradientSourceInput.SelectedItem=ColorSources[0];
        if(sender==ForegroundSourceInput||sender==BackgroundSourceInput||sender==GradientSourceInput||sender==IconFillSourceInput){UpdateColorAvailability();SaveProperties();RefreshAllVisuals();RefreshColorSwatches();return;}
        // The swatch has to follow the hex box, or a color that did land reads as unchanged.
        if(sender==ColorInput||sender==BackgroundInput||sender==BorderColorInput||sender==GradientColorInput||sender==ChromaKeyInput
            ||sender==IconBorderColorInput||sender==IconBackgroundInput||sender==IconUsedColorInput)RefreshColorSwatches();
        // The down transition is only a stored property: rebuilding the studio here would reload the
        // property panel from the model and snap the just-picked choice back to its old value.
        if(sender==TransitionDownInput)
        {
            if(TransitionDownInput.SelectedItem is ScorebugTransition specialDown
                &&specialDown is ScorebugTransition.ShrinkWheel or ScorebugTransition.JumpFlip or ScorebugTransition.HoldSwap or ScorebugTransition.HoldCut
                &&double.TryParse(TransitionDownSpeedInput.Text,out var configuredDownSpeed)&&configuredDownSpeed<=0.201)
                TransitionDownSpeedInput.Text=ScorebugElement.ReadableSpecialTransitionSeconds.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
            SaveProperties();UpdatePropertyVisibility();RefreshAllVisuals();return;
        }
        if(sender==RoundedCornersInput)
        {
            // "All" is the friendly switch for every corner; the per-corner boxes and radius field
            // still hold the exact choice. Setting them here keeps one save path.
            var was=_loading; _loading=true;
            try
            {
                var on=RoundedCornersInput.IsChecked==true;
                RoundTopLeftInput.IsChecked=on;
                RoundTopRightInput.IsChecked=on;
                RoundBottomRightInput.IsChecked=on;
                RoundBottomLeftInput.IsChecked=on;
                var hasRadius=double.TryParse(CornerRadiusInput.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var radius)&&radius>0.01;
                CornerRadiusInput.Text=on?(hasRadius?radius.ToString("0.#",CultureInfo.InvariantCulture):"8"):"0";
            }
            finally { _loading=was; }
            SaveProperties();
            UpdatePropertyVisibility();
            RefreshAllVisuals();
            return;
        }
        if(sender==RoundTopLeftInput||sender==RoundTopRightInput||sender==RoundBottomRightInput||sender==RoundBottomLeftInput)
        {
            // Rounding one corner turns the rectangle into a per-corner shape. A fresh corner starts
            // at the soft 8 px radius when the field still says 0; clearing every corner squares it.
            var was=_loading; _loading=true;
            try
            {
                var any=RoundTopLeftInput.IsChecked==true||RoundTopRightInput.IsChecked==true
                    ||RoundBottomRightInput.IsChecked==true||RoundBottomLeftInput.IsChecked==true;
                var hasRadius=double.TryParse(CornerRadiusInput.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var radius)&&radius>0.01;
                if(any&&!hasRadius)CornerRadiusInput.Text="8";
                if(!any)CornerRadiusInput.Text="0";
                RoundedCornersInput.IsChecked=any
                    &&RoundTopLeftInput.IsChecked==true&&RoundTopRightInput.IsChecked==true
                    &&RoundBottomRightInput.IsChecked==true&&RoundBottomLeftInput.IsChecked==true;
            }
            finally { _loading=was; }
            SaveProperties();
            UpdatePropertyVisibility();
            RefreshAllVisuals();
            return;
        }
        if(sender==TransitionHoldInput)
        {
            // One number, written straight to the selected elements: the debounced save rewrites
            // dozens of fields and reloading the panel here would fight the typing.
            if(!_loading&&double.TryParse(TransitionHoldInput.Text,out var holdSeconds))
            {
                var holdIds=_selectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
                EditLayout(layout=>
                {
                    foreach(var target in layout.Elements.Where(x=>holdIds.Contains(x.Id)))
                        target.TransitionHoldSeconds=Math.Clamp(holdSeconds,0,30);
                });
                Render();
            }
            return;
        }
        if(sender==RecordDivisionInput)
        {
            // The record option only changes how the value prints; repaint in place instead of
            // rebuilding the canvas and reloading the panel while the operator is choosing.
            SaveProperties();
            RefreshAllVisuals();
            return;
        }
        if(sender is ComboBox)
        {
            // The large presets are much bigger movements than a fade or slide. Leaving
            // them at the generic 0.2-second default made a full 360° jump unreadable, so a newly
            // chosen preset starts at a readable one second. A speed the operator typed earlier is
            // left alone; only the untouched 0.2 default is promoted.
            if(sender==TransitionInput&&TransitionInput.SelectedItem is ScorebugTransition special
                &&special is ScorebugTransition.ShrinkWheel or ScorebugTransition.JumpFlip or ScorebugTransition.HoldSwap or ScorebugTransition.HoldCut
                &&double.TryParse(TransitionSpeedInput.Text,out var configuredSpeed)&&configuredSpeed<=0.201)
                TransitionSpeedInput.Text=ScorebugElement.ReadableSpecialTransitionSeconds.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
            // Shape/font/animation changes need fresh geometry or a new face.
            SaveProperties();
            // Choosing a different icon changes which properties exist (a diamond has a base fill)
            // and whether the fill color can be typed, so the panel is repainted with it.
            if(sender==IconInput){UpdatePropertyVisibility();UpdateColorAvailability();RefreshColorSwatches();}
            if(sender==ShapeInput)UpdatePropertyVisibility();
            if(sender==TransitionInput)UpdatePropertyVisibility();
            Render(); return;
        }
        if(sender is CheckBox)
        {
            UpdateColorAvailability();
            SaveProperties();
            if(sender==TickerInput){UpdatePropertyVisibility();Render();}
            else
            {
                if(sender==DownTransitionInput)UpdatePropertyVisibility();
                RefreshAllVisuals();
            }
            return;
        }
        if(sender==ColorInput||sender==BackgroundInput||sender==GradientColorInput||sender==ChromaKeyInput||sender==IconColorInput
            ||sender==IconBorderColorInput||sender==IconBackgroundInput||sender==IconUsedColorInput){SaveProperties();RefreshAllVisuals();return;}
        if(sender==ContentInput) UpdatePropertyVisibility();
        _propertySave.Stop(); _propertySave.Start();
    }

    /// <summary>
    /// Writes the property panel onto the graphic. With several rows selected every visual property
    /// lands on all of them, so a background, border or color is set once for the whole group; the
    /// name and the content stay with the primary element, because those are what makes it that
    /// element rather than another one.
    /// </summary>
    /// <summary>Lists the icon library in the Made icon picker, keeping the current choice if it survives.</summary>
    void RefreshIconChoices()
    {
        var previous=(IconCustomInput.SelectedItem as CustomIconChoice)?.Icon.Id;
        var choices=CustomIconStore.All().Select(icon=>new CustomIconChoice(icon)).ToList();
        IconCustomInput.ItemsSource=choices;
        IconCustomInput.SelectedItem=choices.FirstOrDefault(choice=>string.Equals(choice.Icon.Id,previous,StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Opens the Icon Creator, then points the selected element at the icon it made.</summary>
    void IconMaker_Click(object sender,RoutedEventArgs e)
    {
        var maker=new IconMakerWindow(PreferencesStore.Load().Theme){Owner=this};
        maker.ShowDialog();
        RefreshIconChoices();
        var madeIconId=maker.SelectedIconId;
        // A newly made or selected icon should be the one the element uses when the maker closes.
        if(madeIconId is not null)
            IconCustomInput.SelectedItem=(IconCustomInput.ItemsSource as List<CustomIconChoice>)
                ?.FirstOrDefault(choice=>string.Equals(choice.Icon.Id,madeIconId,StringComparison.OrdinalIgnoreCase));
        if(Selected is null||IconCustomInput.SelectedItem is not CustomIconChoice choice)return;
        var id=Selected.Id;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(z=>z.Id==id);
            if(target is null)return;
            target.Icon=ScorebugIcon.Custom;
            target.CustomIconId=choice.Icon.Id;
        });
        IconInput.SelectedItem=ScorebugIcon.Custom;
        RefreshAllVisuals();
        Render();
        UpdatePropertyVisibility();
    }

    sealed record CustomIconChoice(CustomIcon Icon)
    {
        public override string ToString()=>Icon.Label;
    }

    void SaveProperties()
    {
        if(_loading||_resizing||_resizeSettling)return;
        var item=Selected; if(item is null)return;
        var ids=_selectedIds.Count>0?_selectedIds.ToArray():[item.Id];
        var name=NameInput.Text; var content=ContentInput.Text;
        var xOk=double.TryParse(XInput.Text,out var x); var yOk=double.TryParse(YInput.Text,out var y);
        var wOk=double.TryParse(WidthInput.Text,out var w); var hOk=double.TryParse(HeightInput.Text,out var h);
        var fOk=double.TryParse(FontInputSize.Text,out var f);
        var foregroundOk=TryColor(ColorInput.Text,out _); var backgroundOk=TryColor(BackgroundInput.Text,out _);
        var rotationOk=double.TryParse(RotationInput.Text,out var rotation);
        var borderWidthOk=double.TryParse(BorderWidthInput.Text,out var borderWidth);
        var borderColorOk=TryColor(BorderColorInput.Text,out _);
        var transitionSpeedOk=double.TryParse(TransitionSpeedInput.Text,out var transitionSpeed);
        var downOn=DownTransitionInput.IsChecked==true;
        var downTransition=TransitionDownInput.SelectedItem is ScorebugTransition downChoice?(ScorebugTransition?)downChoice:null;
        var downSpeedOk=double.TryParse(TransitionDownSpeedInput.Text,out var downSpeed);
        var gradient=GradientInput.IsChecked==true;
        var gradientColorOk=TryColor(GradientColorInput.Text,out _);
        var gradientAngleOk=double.TryParse(GradientAngleInput.Text,out var gradientAngle);
        var opacityOk=double.TryParse(OpacityInput.Text,out var opacity);
        // Each layer fades on its own; the sliders are the authority for these four values.
        var textOpacity=Math.Clamp(TextOpacitySlider.Value/100,0,1);
        var backgroundOpacity=Math.Clamp(BackgroundOpacitySlider.Value/100,0,1);
        var borderOpacity=Math.Clamp(BorderOpacitySlider.Value/100,0,1);
        var gradientSource=(GradientSourceInput.SelectedItem as ColorSourceOption)?.Source;
        var borderSource=(BorderSourceInput.SelectedItem as ColorSourceOption)?.Source;
        var animation=AnimationInput.SelectedItem is ScorebugAnimation a?(ScorebugAnimation?)a:null;
        var animationClip=AnimationInput.SelectedItem as MotionClipChoice;
        var animationPreset=AnimationInput.SelectedItem as AnimationPresetChoice;
        var transition=TransitionInput.SelectedItem is ScorebugTransition t?(ScorebugTransition?)t:null;
        var transitionClip=TransitionInput.SelectedItem as MotionClipChoice;
        var shape=ShapeInput.SelectedItem is ScorebugShape s?(ScorebugShape?)s:null;
        var cornerRadiusOk=double.TryParse(CornerRadiusInput.Text,out var cornerRadiusRaw);
        // Any corner ticked keeps the radius; unticking every corner gives a hard rectangle, and
        // ticking one restores a soft 8 px edge unless a radius was typed.
        var roundedCorners=RoundedCornersInput.IsChecked==true;
        var roundTopLeft=roundedCorners||RoundTopLeftInput.IsChecked==true;
        var roundTopRight=roundedCorners||RoundTopRightInput.IsChecked==true;
        var roundBottomRight=roundedCorners||RoundBottomRightInput.IsChecked==true;
        var roundBottomLeft=roundedCorners||RoundBottomLeftInput.IsChecked==true;
        var anyCorner=roundTopLeft||roundTopRight||roundBottomRight||roundBottomLeft;
        var cornerRadius=anyCorner?Math.Clamp(cornerRadiusOk&&cornerRadiusRaw>0?cornerRadiusRaw:8,0,200):0;
        if(!anyCorner){roundTopLeft=false;roundTopRight=false;roundBottomRight=false;roundBottomLeft=false;}
        var visible=VisibleInput.IsChecked==true; var transparent=TransparentBackgroundInput.IsChecked==true;
        var mediaTag=MediaTagInput.Text.Trim();
        var preserveAspect=PreserveAspectInput.IsChecked==true;
        var aspectOk=double.TryParse(AspectInput.Text,out var aspect)&&aspect>0.05;
        var ticker=TickerInput.IsChecked==true;
        var tickerReverse=TickerReverseInput.IsChecked==true;
        var tickerSpeedOk=double.TryParse(TickerSpeedInput.Text,out var tickerSpeedRaw)&&tickerSpeedRaw>0;
        var tickerSpeed=Math.Clamp(tickerSpeedOk?tickerSpeedRaw:80,10,600);
        var cropLeftOk=double.TryParse(VideoCropLeftInput.Text,out var cropLeftRaw);
        var cropTopOk=double.TryParse(VideoCropTopInput.Text,out var cropTopRaw);
        var cropRightOk=double.TryParse(VideoCropRightInput.Text,out var cropRightRaw);
        var cropBottomOk=double.TryParse(VideoCropBottomInput.Text,out var cropBottomRaw);
        var cropLeft=Math.Clamp(cropLeftOk?cropLeftRaw/100:0,0,0.49);
        var cropTop=Math.Clamp(cropTopOk?cropTopRaw/100:0,0,0.49);
        var cropRight=Math.Clamp(cropRightOk?cropRightRaw/100:0,0,0.49);
        var cropBottom=Math.Clamp(cropBottomOk?cropBottomRaw/100:0,0,0.49);
        if(cropLeft+cropRight>0.9)cropRight=Math.Max(0,0.9-cropLeft);
        if(cropTop+cropBottom>0.9)cropBottom=Math.Max(0,0.9-cropTop);
        var nestedCropLeftOk=double.TryParse(NestedCropLeftInput.Text,out var nestedCropLeftRaw);
        var nestedCropTopOk=double.TryParse(NestedCropTopInput.Text,out var nestedCropTopRaw);
        var nestedCropRightOk=double.TryParse(NestedCropRightInput.Text,out var nestedCropRightRaw);
        var nestedCropBottomOk=double.TryParse(NestedCropBottomInput.Text,out var nestedCropBottomRaw);
        var nestedCropLeft=Math.Clamp(nestedCropLeftOk?nestedCropLeftRaw/100:0,0,0.49);
        var nestedCropTop=Math.Clamp(nestedCropTopOk?nestedCropTopRaw/100:0,0,0.49);
        var nestedCropRight=Math.Clamp(nestedCropRightOk?nestedCropRightRaw/100:0,0,0.49);
        var nestedCropBottom=Math.Clamp(nestedCropBottomOk?nestedCropBottomRaw/100:0,0,0.49);
        if(nestedCropLeft+nestedCropRight>0.9)nestedCropRight=Math.Max(0,0.9-nestedCropLeft);
        if(nestedCropTop+nestedCropBottom>0.9)nestedCropBottom=Math.Max(0,0.9-nestedCropTop);
        var chromaKey=ChromaKeyInput.Text.Trim();
        // Accept a bare hex string, the way an operator usually types one. The model always stores
        // a color the video surface can parse, and the save is immediate for this field.
        if(chromaKey.Length>0&&chromaKey[0]!='#'&&chromaKey.All(Uri.IsHexDigit)
            &&chromaKey.Length is 3 or 4 or 6 or 8)chromaKey="#"+chromaKey;
        var chromaKeyOk=chromaKey.Length==0||TryColor(chromaKey,out _);
        var chromaToleranceOk=double.TryParse(ChromaKeyToleranceInput.Text,out var chromaTolerance);
        chromaTolerance=Math.Clamp(chromaToleranceOk?chromaTolerance:0.16,0,1);
        var audioDevice=(AudioDeviceInput.SelectedItem as AudioOption)?.Id;
        var periodFormat=PeriodFormatInput.SelectedItem is PeriodOption period?(string?)period.Key:null;
        var gameClockFinal=GameClockFinalInput.SelectedItem is GameClockFinalOption finalOption?finalOption.Style:item.GameClockFinalStyle;
        // The timecode clock length travels with the element, like the quarter style.
        var timecodeFormat=TimecodeFormatInput.SelectedItem is TimecodeOption timecode?(string?)timecode.Key:null;
        var downCaps=DownCapsInput.IsChecked==true;
        var playClockColon=PlayClockColonInput.IsChecked==true;
        var playClockLeadingZero=PlayClockLeadingZeroInput.IsChecked==true;
        var gameClockLeadingZero=GameClockLeadingZeroInput.IsChecked==true;
        var clockDecimals=Math.Clamp(ClockDecimalsInput.SelectedIndex,0,2);
        var recordDivision=RecordDivisionInput.SelectedIndex==1;
        var transitionShrinkOk=double.TryParse(TransitionShrinkInput.Text,out var transitionShrinkRaw);
        var transitionShrink=Math.Clamp(transitionShrinkOk?transitionShrinkRaw:0.82,0.2,1);
        var transitionJumpOk=double.TryParse(TransitionJumpHeightInput.Text,out var transitionJumpRaw);
        var transitionJump=Math.Clamp(transitionJumpOk?transitionJumpRaw:40,0,300);
        var transitionJumpDirection=(ScorebugJumpDirection)Math.Clamp(TransitionJumpDirectionInput.SelectedIndex,0,JumpDirectionLabels.Length-1);
        var icon=IconInput.SelectedItem is ScorebugIcon chosenIcon?(ScorebugIcon?)chosenIcon:null;
        var iconToken=IconTokenInput.Text.Trim();
        var iconColor=IconColorInput.Text.Trim();
        var iconColorOk=iconColor.Length==0||TryColor(iconColor,out _);
        var iconOffsetXOk=double.TryParse(IconOffsetXInput.Text,out var iconOffsetX);
        var iconOffsetYOk=double.TryParse(IconOffsetYInput.Text,out var iconOffsetY);
        var iconVisitors=IconVisitorsInput.IsChecked==true; var iconFlipped=IconFlipInput.IsChecked==true;
        var iconRotationOk=double.TryParse(IconRotationInput.Text,out var iconRotation);
        iconRotation=Math.Clamp(iconRotationOk?iconRotation:0,-360,360);
        var iconVertical=IconVerticalInput.IsChecked==true;
        var iconRounded=IconRoundedInput.IsChecked==true;
        var iconTimeoutFromRight=IconTimeoutFromRightInput.IsChecked==true;
        var periodLowercase=PeriodLowercaseInput.IsChecked==true;
        var iconScaleOk=double.TryParse(IconScaleInput.Text,out var iconScale);
        iconScale=Math.Clamp(iconScaleOk?iconScale:1,0.25,3);
        var iconGapOk=double.TryParse(IconGapInput.Text,out var iconGapRaw);
        var iconGap=Math.Clamp(iconGapOk&&double.IsFinite(iconGapRaw)?iconGapRaw:0,0,64);
        var iconBorderWidthOk=double.TryParse(IconBorderWidthInput.Text,out var iconBorderWidthRaw);
        var iconBorderWidth=Math.Clamp(iconBorderWidthOk?iconBorderWidthRaw:0,0,40);
        var iconBorderColor=IconBorderColorInput.Text.Trim();
        var iconBorderColorOk=TryColor(iconBorderColor,out _);
        var iconBackground=IconBackgroundInput.Text.Trim();
        var iconBackgroundOk=iconBackground.Length==0||TryColor(iconBackground,out _);
        var iconUsedColor=IconUsedColorInput.Text.Trim();
        var iconUsedColorOk=TryColor(iconUsedColor,out _);
        var iconOpacity=Math.Clamp(IconOpacitySlider.Value/100,0,1);
        var iconFillText=IconFillInput.Text.Trim();
        var iconFillOk=iconFillText.Length==0||TryColor(iconFillText,out _);
        var iconFillSource=(IconFillSourceInput.SelectedItem as ColorSourceOption)?.Source;
        var shadowOn=TextShadowInput.IsChecked==true;
        var shadowColorOk=TryColor(TextShadowColorInput.Text,out _);
        var shadowOffsetOk=double.TryParse(TextShadowOffsetInput.Text,out var shadowOffset);
        var shadowSoftnessOk=double.TryParse(TextShadowSoftnessInput.Text,out var shadowSoftness);
        var shadowAngleOk=double.TryParse(TextShadowAngleInput.Text,out var shadowAngle);
        var align=(TextAlignInput.SelectedItem as AlignOption)?.Align;
        var textScaleXOk=double.TryParse(TextScaleXInput.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var textScaleXRaw)&&textScaleXRaw>0;
        var textScaleYOk=double.TryParse(TextScaleYInput.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var textScaleYRaw)&&textScaleYRaw>0;
        var textScaleX=textScaleXOk?Math.Clamp(textScaleXRaw,0.05,8):Math.Clamp(item.TextScaleX,0.05,8);
        var textScaleY=textScaleYOk?Math.Clamp(textScaleYRaw,0.05,8):Math.Clamp(item.TextScaleY,0.05,8);
        var font=(FontInput.SelectedItem as FontChoice)?.Source;
        var nestedAspect=NestedAspectInput.IsChecked==true;
        var bold=BoldInput.IsChecked==true; var italic=ItalicInput.IsChecked==true;
        var underline=UnderlineInput.IsChecked==true; var strike=StrikeInput.IsChecked==true;
        var foregroundSource=(ForegroundSourceInput.SelectedItem as ColorSourceOption)?.Source;
        var backgroundSource=(BackgroundSourceInput.SelectedItem as ColorSourceOption)?.Source;
        var logoSide=(LogoInput.SelectedItem as LogoOption)?.Side;
        var playerPhotoSide=(PlayerPhotoSideInput.SelectedItem as PlayerPhotoSideOption)?.Side??ScorebugPlayerPhotoSide.None;
        // One element selected is the common case: leave the file alone when nothing actually changed.
        // With a group selected every field is written, because the group is allowed to differ.
        if(ids.Length==1&&item.Name==name&&item.Content==content&&(!xOk||item.X==x)&&(!yOk||item.Y==y)&&(!wOk||item.Width==w)&&(!hOk||item.Height==h)
            &&item.PreserveVideoAspect==preserveAspect&&(!aspectOk||Math.Abs(item.VideoAspect-aspect)<0.001)
            &&item.Ticker==ticker&&item.TickerReverse==tickerReverse&&(!tickerSpeedOk||Math.Abs(item.TickerSpeed-tickerSpeed)<0.001)
            &&Math.Abs(item.VideoCropLeft-cropLeft)<0.0001&&Math.Abs(item.VideoCropTop-cropTop)<0.0001
            &&Math.Abs(item.VideoCropRight-cropRight)<0.0001&&Math.Abs(item.VideoCropBottom-cropBottom)<0.0001
            &&(!chromaKeyOk||string.Equals(item.ChromaKeyColor,chromaKey,StringComparison.OrdinalIgnoreCase))
            &&(!chromaToleranceOk||Math.Abs(item.ChromaKeyTolerance-chromaTolerance)<0.001)
            &&string.Equals(item.AudioDevice,audioDevice,StringComparison.Ordinal)
            &&(!fOk||item.FontSize==f)&&(!foregroundOk||item.Foreground==ColorInput.Text)&&(!backgroundOk||item.Background==BackgroundInput.Text)
            &&(animation is null||item.Animation==animation)&&(transition is null||item.Transition==transition)
            &&(animationClip is not null
                ? string.Equals(item.MotionAnimation?.Id,animationClip.Clip.Id,StringComparison.OrdinalIgnoreCase)
                : animationPreset is not null
                    ? string.Equals(item.MotionAnimation?.Name,animationPreset.Name,StringComparison.OrdinalIgnoreCase)
                    : (animation is null||item.MotionAnimation is null))
            &&(transitionClip is not null
                ? string.Equals(item.MotionTransition?.Id,transitionClip.Clip.Id,StringComparison.OrdinalIgnoreCase)
                : (transition is null||item.MotionTransition is null))
            &&(shape is null||item.Shape==shape)
            &&(item.Kind!=ScorebugElementKind.Shape||item.Shape!=ScorebugShape.Rectangle
                ||(Math.Abs(item.CornerRadius-cornerRadius)<0.001
                    &&item.RoundTopLeft==roundTopLeft&&item.RoundTopRight==roundTopRight
                    &&item.RoundBottomRight==roundBottomRight&&item.RoundBottomLeft==roundBottomLeft))
            &&item.Visible==visible&&item.TransparentBackground==transparent
            &&item.MediaTag==mediaTag&&(periodFormat is null||item.PeriodFormat==periodFormat)
            &&item.GameClockFinalStyle==gameClockFinal
            &&(timecodeFormat is null||item.TimecodeFormat==timecodeFormat)
            &&item.DownCaps==downCaps&&item.PlayClockColon==playClockColon&&item.PlayClockLeadingZero==playClockLeadingZero&&item.GameClockLeadingZero==gameClockLeadingZero&&item.ClockDecimals==clockDecimals&&item.RecordIncludesDivision==recordDivision
            &&(!transitionShrinkOk||Math.Abs(item.TransitionShrink-transitionShrink)<0.001)
            &&(!transitionJumpOk||Math.Abs(item.TransitionJumpHeight-transitionJump)<0.001)
            &&item.TransitionJumpDirection==transitionJumpDirection
            &&(icon is null||item.Icon==icon)&&item.IconVisitors==iconVisitors&&item.IconFlipped==iconFlipped&&(!iconRotationOk||Math.Abs(item.IconRotation-iconRotation)<0.001)&&item.IconVertical==iconVertical&&item.IconRounded==iconRounded&&item.IconTimeoutFromRight==iconTimeoutFromRight&&item.PeriodLowercase==periodLowercase
            &&(!iconBorderWidthOk||Math.Abs(item.IconBorderThickness-iconBorderWidth)<0.001)
            &&(!iconBorderColorOk||string.Equals(item.IconBorderColor,iconBorderColor,StringComparison.OrdinalIgnoreCase))
            &&(!iconBackgroundOk||string.Equals(item.IconBackground,iconBackground,StringComparison.OrdinalIgnoreCase))
            &&(!iconUsedColorOk||string.Equals(item.IconUsedColor,iconUsedColor,StringComparison.OrdinalIgnoreCase))
            &&Math.Abs(item.IconOpacity-iconOpacity)<0.001
            &&(icon!=ScorebugIcon.Custom||string.Equals(item.CustomIconId,(IconCustomInput.SelectedItem as CustomIconChoice)?.Icon.Id,StringComparison.OrdinalIgnoreCase))
            &&(!iconScaleOk||Math.Abs(item.IconScale-iconScale)<0.001)
            &&(!iconGapOk||Math.Abs(item.IconGap-iconGap)<0.001)
            &&string.Equals(item.IconToken,iconToken,StringComparison.Ordinal)
            &&(!iconColorOk||string.Equals(item.IconColor,iconColor,StringComparison.OrdinalIgnoreCase))
            &&(!iconOffsetXOk||Math.Abs(item.IconOffsetX-iconOffsetX)<0.001)
            &&(!iconOffsetYOk||Math.Abs(item.IconOffsetY-iconOffsetY)<0.001)
            &&(!iconFillOk||string.Equals(item.IconFillColor,iconFillText,StringComparison.OrdinalIgnoreCase))
            &&(iconFillSource is null||item.IconFillSource==iconFillSource)
            &&(font is null||item.FontFamily==font)&&item.Bold==bold&&item.Italic==italic&&item.Underline==underline&&item.StrikeThrough==strike
            &&(foregroundSource is null||item.ForegroundSource==foregroundSource)&&(backgroundSource is null||item.BackgroundSource==backgroundSource)
            &&(logoSide is null||item.LogoSide==logoSide)
            &&(item.Kind!=ScorebugElementKind.Image||item.PlayerPhotoSide==playerPhotoSide)
            &&(!rotationOk||Math.Abs(item.Rotation-rotation)<0.001)&&(!borderWidthOk||Math.Abs(item.BorderThickness-borderWidth)<0.001)
            &&(!borderColorOk||item.BorderColor==BorderColorInput.Text)&&(borderSource is null||item.BorderSource==borderSource)
            &&item.BackgroundGradient==gradient&&(!gradientColorOk||item.BackgroundColor2==GradientColorInput.Text)
            &&(gradientSource is null||item.BackgroundSource2==gradientSource)&&(!gradientAngleOk||Math.Abs(item.GradientAngle-gradientAngle)<0.001)
            &&(!opacityOk||Math.Abs(item.Opacity-opacity)<0.001)
            &&Math.Abs(item.TextOpacity-textOpacity)<0.001
            &&Math.Abs(item.BackgroundOpacity-backgroundOpacity)<0.001
            &&Math.Abs(item.BorderOpacity-borderOpacity)<0.001
            &&(!transitionSpeedOk||Math.Abs(item.TransitionSeconds-transitionSpeed)<0.001)
            &&item.TransitionDown==(downOn?downTransition:null)
            &&(!downOn||!downSpeedOk||item.TransitionDownSeconds is null||Math.Abs(item.TransitionDownSeconds.Value-Math.Clamp(downSpeed,0,5))<0.001)
            &&item.TextShadow==shadowOn&&(!shadowColorOk||item.TextShadowColor==TextShadowColorInput.Text)
            &&(!shadowOffsetOk||Math.Abs(item.TextShadowOffset-shadowOffset)<0.001)
            &&(!shadowSoftnessOk||Math.Abs(item.TextShadowSoftness-shadowSoftness)<0.001)
            &&(!shadowAngleOk||Math.Abs(item.TextShadowAngle-shadowAngle)<0.001)
            &&(align is null||item.TextAlign==align)
            &&item.NestedPreserveAspect==nestedAspect
            &&Math.Abs(item.NestedCropLeft-nestedCropLeft)<0.0001&&Math.Abs(item.NestedCropTop-nestedCropTop)<0.0001
            &&Math.Abs(item.NestedCropRight-nestedCropRight)<0.0001&&Math.Abs(item.NestedCropBottom-nestedCropBottom)<0.0001)return;
        // Everything below follows the same rule: a group edit carries only what this panel edit
        // actually changed, measured against the element being edited.
        var groupEdits=new List<Action<ScorebugElement>>();
        // A timeout gap is added to the element's width (or height when stacked) so the bars keep
        // their size instead of being squeezed. The resize handle and size fields still set the
        // element's size as usual, and the next gap change preserves that size.
        var timeoutIcon=item.Icon is ScorebugIcon.TimeoutBars or ScorebugIcon.TimeoutDots;
        var timeoutGapChanged=iconGapOk&&Math.Abs(item.IconGap-iconGap)>0.001&&timeoutIcon;
        var timeoutVertical=TimeoutBarLayout.IsVertical(item);
        var timeoutSizeEdited=timeoutVertical?(hOk&&Math.Abs(item.Height-h)>0.001):(wOk&&Math.Abs(item.Width-w)>0.001);
        var timeoutGapResized=timeoutGapChanged&&!timeoutSizeEdited;
        void Group(Action<ScorebugElement> edit)=>groupEdits.Add(edit);
        if(xOk&&Math.Abs(item.X-x)>0.001)Group(t=>t.X=x);
        if(yOk&&Math.Abs(item.Y-y)>0.001)Group(t=>t.Y=y);
        if(wOk&&Math.Abs(item.Width-w)>0.001)Group(t=>t.Width=Math.Max(16,w));
        if(hOk&&Math.Abs(item.Height-h)>0.001)Group(t=>t.Height=Math.Max(16,h));
        if(rotationOk&&Math.Abs(item.Rotation-rotation)>0.001)Group(t=>t.Rotation=Math.Clamp(rotation,-360,360));
        if(fOk&&Math.Abs(item.FontSize-f)>0.001)Group(t=>t.FontSize=f);
        if(foregroundOk&&item.Foreground!=ColorInput.Text)Group(t=>t.Foreground=ColorInput.Text);
        if(backgroundOk&&item.Background!=BackgroundInput.Text)Group(t=>t.Background=BackgroundInput.Text);
        if(Math.Abs(item.TextOpacity-textOpacity)>0.001)Group(t=>t.TextOpacity=textOpacity);
        if(Math.Abs(item.BackgroundOpacity-backgroundOpacity)>0.001)Group(t=>t.BackgroundOpacity=backgroundOpacity);
        if(Math.Abs(item.BorderOpacity-borderOpacity)>0.001)Group(t=>t.BorderOpacity=borderOpacity);
        if(opacityOk&&Math.Abs(item.Opacity-opacity)>0.001)Group(t=>t.Opacity=Math.Clamp(opacity,0,1));
        if(animationPreset is not null&&!string.Equals(item.MotionAnimation?.Name,animationPreset.Name,StringComparison.OrdinalIgnoreCase))
            Group(t=>{t.Animation=ScorebugAnimation.None;t.MotionAnimation=MotionClip.AnimationPreset(animationPreset.Name);});
        else if(animationClip is not null&&!string.Equals(item.MotionAnimation?.Id,animationClip.Clip.Id,StringComparison.OrdinalIgnoreCase))
            Group(t=>t.MotionAnimation=animationClip.Clip.Snapshot());
        else if(animation is not null&&item.Animation!=animation)Group(t=>{t.Animation=animation.Value;t.MotionAnimation=null;});
        if(transitionClip is not null&&!string.Equals(item.MotionTransition?.Id,transitionClip.Clip.Id,StringComparison.OrdinalIgnoreCase))
            Group(t=>t.MotionTransition=transitionClip.Clip.Snapshot());
        // Choosing a built-in preset always drops a saved hand-over, even when the preset is the one
        // already stored. A clip picked earlier kept playing otherwise, because the value never
        // changed and the guard skipped the write, so "Fade out, hold, reappear" looked ignored.
        else if(transition is not null&&(item.Transition!=transition||item.MotionTransition is not null))
            Group(t=>{t.Transition=transition.Value;t.MotionTransition=null;});
        if(shape is not null&&item.Shape!=shape)Group(t=>t.Shape=shape.Value);
        if(Math.Abs(item.CornerRadius-cornerRadius)>0.001)
            Group(t=>{if(t.Kind==ScorebugElementKind.Shape&&t.Shape==ScorebugShape.Rectangle)t.CornerRadius=cornerRadius;});
        if(item.RoundTopLeft!=roundTopLeft)Group(t=>{if(t.Kind==ScorebugElementKind.Shape&&t.Shape==ScorebugShape.Rectangle)t.RoundTopLeft=roundTopLeft;});
        if(item.RoundTopRight!=roundTopRight)Group(t=>{if(t.Kind==ScorebugElementKind.Shape&&t.Shape==ScorebugShape.Rectangle)t.RoundTopRight=roundTopRight;});
        if(item.RoundBottomRight!=roundBottomRight)Group(t=>{if(t.Kind==ScorebugElementKind.Shape&&t.Shape==ScorebugShape.Rectangle)t.RoundBottomRight=roundBottomRight;});
        if(item.RoundBottomLeft!=roundBottomLeft)Group(t=>{if(t.Kind==ScorebugElementKind.Shape&&t.Shape==ScorebugShape.Rectangle)t.RoundBottomLeft=roundBottomLeft;});
        if(item.Visible!=visible)Group(t=>t.Visible=visible);
        if(item.Ticker!=ticker)Group(t=>{if(t.Kind==ScorebugElementKind.Text)t.Ticker=ticker;});
        if(item.TickerReverse!=tickerReverse)Group(t=>{if(t.Kind==ScorebugElementKind.Text)t.TickerReverse=tickerReverse;});
        if(tickerSpeedOk&&Math.Abs(item.TickerSpeed-tickerSpeed)>0.001)Group(t=>{if(t.Kind==ScorebugElementKind.Text)t.TickerSpeed=tickerSpeed;});
        if(item.NestedPreserveAspect!=nestedAspect)Group(t=>{if(t.Kind==ScorebugElementKind.Layout)t.NestedPreserveAspect=nestedAspect;});
        if(item.Kind==ScorebugElementKind.Layout&&(Math.Abs(item.NestedCropLeft-nestedCropLeft)>0.0001||Math.Abs(item.NestedCropTop-nestedCropTop)>0.0001
            ||Math.Abs(item.NestedCropRight-nestedCropRight)>0.0001||Math.Abs(item.NestedCropBottom-nestedCropBottom)>0.0001))
            Group(t=>{t.NestedCropLeft=nestedCropLeft;t.NestedCropTop=nestedCropTop;t.NestedCropRight=nestedCropRight;t.NestedCropBottom=nestedCropBottom;});
        if(item.TransparentBackground!=transparent)Group(t=>t.TransparentBackground=transparent);
        if(item.MediaTag!=mediaTag)Group(t=>{if(t.Kind==ScorebugElementKind.Video)t.MediaTag=mediaTag;});
        if(periodFormat is not null&&item.PeriodFormat!=periodFormat)Group(t=>t.PeriodFormat=periodFormat);
        if(item.GameClockFinalStyle!=gameClockFinal)Group(t=>t.GameClockFinalStyle=gameClockFinal);
        if(timecodeFormat is not null&&item.TimecodeFormat!=timecodeFormat)Group(t=>t.TimecodeFormat=timecodeFormat);
        if(item.DownCaps!=downCaps)Group(t=>t.DownCaps=downCaps);
        if(item.PlayClockColon!=playClockColon)Group(t=>t.PlayClockColon=playClockColon);
        if(item.PlayClockLeadingZero!=playClockLeadingZero)Group(t=>t.PlayClockLeadingZero=playClockLeadingZero);
        if(item.GameClockLeadingZero!=gameClockLeadingZero)Group(t=>t.GameClockLeadingZero=gameClockLeadingZero);
        if(item.ClockDecimals!=clockDecimals)Group(t=>t.ClockDecimals=clockDecimals);
        if(item.RecordIncludesDivision!=recordDivision)Group(t=>t.RecordIncludesDivision=recordDivision);
        if(transitionShrinkOk&&Math.Abs(item.TransitionShrink-transitionShrink)>0.001)Group(t=>t.TransitionShrink=transitionShrink);
        if(transitionJumpOk&&Math.Abs(item.TransitionJumpHeight-transitionJump)>0.001)Group(t=>t.TransitionJumpHeight=transitionJump);
        if(item.TransitionJumpDirection!=transitionJumpDirection)Group(t=>t.TransitionJumpDirection=transitionJumpDirection);
        if(item.PreserveVideoAspect!=preserveAspect)Group(t=>t.PreserveVideoAspect=preserveAspect);
        if(aspectOk&&Math.Abs(item.VideoAspect-aspect)>0.001)Group(t=>t.VideoAspect=Math.Clamp(aspect,0.1,10));
        if(item.Kind==ScorebugElementKind.Video&&(Math.Abs(item.VideoCropLeft-cropLeft)>0.0001||Math.Abs(item.VideoCropTop-cropTop)>0.0001
            ||Math.Abs(item.VideoCropRight-cropRight)>0.0001||Math.Abs(item.VideoCropBottom-cropBottom)>0.0001))
            Group(t=>{t.VideoCropLeft=cropLeft;t.VideoCropTop=cropTop;t.VideoCropRight=cropRight;t.VideoCropBottom=cropBottom;});
        if(chromaKeyOk&&!string.Equals(item.ChromaKeyColor,chromaKey,StringComparison.OrdinalIgnoreCase))
            Group(t=>{if(t.Kind==ScorebugElementKind.Video)SetPrimaryChromaKey(t,chromaKey,t.ChromaKeyTolerance);});
        if(chromaToleranceOk&&Math.Abs(item.ChromaKeyTolerance-chromaTolerance)>0.001)
            Group(t=>{if(t.Kind==ScorebugElementKind.Video)SetPrimaryChromaKey(t,t.ChromaKeyColor,chromaTolerance);});
        if(!string.Equals(item.AudioDevice,audioDevice,StringComparison.Ordinal))Group(t=>t.AudioDevice=string.IsNullOrWhiteSpace(audioDevice)?null:audioDevice);
        if(icon is not null&&item.Icon!=icon)Group(t=>t.Icon=icon.Value);
        if(item.IconVisitors!=iconVisitors)Group(t=>t.IconVisitors=iconVisitors);
        if(item.IconFlipped!=iconFlipped)Group(t=>t.IconFlipped=iconFlipped);
        if(iconRotationOk&&Math.Abs(item.IconRotation-iconRotation)>0.001)Group(t=>t.IconRotation=iconRotation);
        if(item.IconVertical!=iconVertical&&item.Kind==ScorebugElementKind.Text)Group(t=>t.IconVertical=iconVertical);
        if(item.IconRounded!=iconRounded&&item.Kind==ScorebugElementKind.Text)Group(t=>t.IconRounded=iconRounded);
        if(item.IconTimeoutFromRight!=iconTimeoutFromRight&&item.Kind==ScorebugElementKind.Text)Group(t=>t.IconTimeoutFromRight=iconTimeoutFromRight);
        if(item.PeriodLowercase!=periodLowercase)Group(t=>t.PeriodLowercase=periodLowercase);
        if(iconBorderWidthOk&&Math.Abs(item.IconBorderThickness-iconBorderWidth)>0.001)Group(t=>t.IconBorderThickness=iconBorderWidth);
        if(iconBorderColorOk&&!string.Equals(item.IconBorderColor,iconBorderColor,StringComparison.OrdinalIgnoreCase))Group(t=>t.IconBorderColor=iconBorderColor);
        if(iconBackgroundOk&&!string.Equals(item.IconBackground,iconBackground,StringComparison.OrdinalIgnoreCase))Group(t=>t.IconBackground=iconBackground);
        if(iconUsedColorOk&&!string.Equals(item.IconUsedColor,iconUsedColor,StringComparison.OrdinalIgnoreCase))Group(t=>t.IconUsedColor=iconUsedColor);
        if(Math.Abs(item.IconOpacity-iconOpacity)>0.001)Group(t=>t.IconOpacity=iconOpacity);
        if(!string.Equals(item.IconToken,iconToken,StringComparison.Ordinal))Group(t=>t.IconToken=iconToken);
        if(iconColorOk&&!string.Equals(item.IconColor,iconColor,StringComparison.OrdinalIgnoreCase))Group(t=>t.IconColor=iconColor);
        if(iconOffsetXOk&&Math.Abs(item.IconOffsetX-iconOffsetX)>0.001)Group(t=>t.IconOffsetX=iconOffsetX);
        if(iconOffsetYOk&&Math.Abs(item.IconOffsetY-iconOffsetY)>0.001)Group(t=>t.IconOffsetY=iconOffsetY);
        if(iconScaleOk&&Math.Abs(item.IconScale-iconScale)>0.001)Group(t=>t.IconScale=iconScale);
        if(timeoutGapChanged)Group(t=>{
            if(timeoutIcon&&(t.Icon is ScorebugIcon.TimeoutBars or ScorebugIcon.TimeoutDots))
            {
                var extra=TimeoutBarLayout.ExtraSizeForGapChange(_engine.State,t,iconGap);
                if(TimeoutBarLayout.IsVertical(t))t.Height=Math.Max(16,Math.Min(_catalog.Layout.Height,t.Height+extra));
                else t.Width=Math.Max(16,Math.Min(_catalog.Layout.Width,t.Width+extra));
            }
            t.IconGap=iconGap;
        });
        if(iconFillOk&&!string.Equals(item.IconFillColor,iconFillText,StringComparison.OrdinalIgnoreCase))Group(t=>t.IconFillColor=iconFillText);
        if(iconFillSource is not null&&item.IconFillSource!=iconFillSource)Group(t=>t.IconFillSource=iconFillSource.Value);
        if(font is not null&&item.FontFamily!=font)Group(t=>t.FontFamily=font);
        if(item.Bold!=bold)Group(t=>t.Bold=bold);
        if(item.Italic!=italic)Group(t=>t.Italic=italic);
        if(item.Underline!=underline)Group(t=>t.Underline=underline);
        if(item.StrikeThrough!=strike)Group(t=>t.StrikeThrough=strike);
        if(foregroundSource is not null&&item.ForegroundSource!=foregroundSource)Group(t=>t.ForegroundSource=foregroundSource.Value);
        if(backgroundSource is not null&&item.BackgroundSource!=backgroundSource)Group(t=>t.BackgroundSource=backgroundSource.Value);
        if(item.BackgroundGradient!=gradient)Group(t=>t.BackgroundGradient=gradient);
        if(gradientSource is not null&&item.BackgroundSource2!=gradientSource)Group(t=>t.BackgroundSource2=gradientSource.Value);
        if(gradientColorOk&&item.BackgroundColor2!=GradientColorInput.Text)Group(t=>t.BackgroundColor2=GradientColorInput.Text);
        if(gradientAngleOk&&Math.Abs(item.GradientAngle-gradientAngle)>0.001)Group(t=>t.GradientAngle=Math.Clamp(gradientAngle,-360,360));
        if(logoSide is not null&&item.LogoSide!=logoSide)Group(t=>t.LogoSide=logoSide.Value);
        if(item.Kind==ScorebugElementKind.Logo&&!string.Equals(item.ImagePath,_logoImagePath,StringComparison.OrdinalIgnoreCase))
            Group(t=>{if(t.Kind==ScorebugElementKind.Logo)t.ImagePath=_logoImagePath;});
        if(item.PlayerPhotoSide!=playerPhotoSide)Group(t=>{if(t.Kind==ScorebugElementKind.Image)t.PlayerPhotoSide=playerPhotoSide;});
        if(borderWidthOk&&Math.Abs(item.BorderThickness-borderWidth)>0.001)Group(t=>t.BorderThickness=Math.Clamp(borderWidth,0,40));
        if(borderColorOk&&item.BorderColor!=BorderColorInput.Text)Group(t=>t.BorderColor=BorderColorInput.Text);
        if(borderSource is not null&&item.BorderSource!=borderSource)Group(t=>t.BorderSource=borderSource.Value);
        if(transitionSpeedOk&&Math.Abs(item.TransitionSeconds-transitionSpeed)>0.001)Group(t=>t.TransitionSeconds=Math.Clamp(transitionSpeed,0,5));
        if(downOn&&downTransition is not null&&item.TransitionDown!=downTransition)
            Group(t=>{t.TransitionDown=downTransition;if(downSpeedOk)t.TransitionDownSeconds=Math.Clamp(downSpeed,0,5);});
        else if(downOn&&downTransition is not null&&downSpeedOk&&item.TransitionDownSeconds is not null&&Math.Abs(item.TransitionDownSeconds.Value-Math.Clamp(downSpeed,0,5))>0.001)
            Group(t=>t.TransitionDownSeconds=Math.Clamp(downSpeed,0,5));
        if(!downOn&&item.TransitionDown is not null)Group(t=>{t.TransitionDown=null;t.TransitionDownSeconds=null;});
        if(item.TextShadow!=shadowOn)Group(t=>t.TextShadow=shadowOn);
        if(shadowColorOk&&item.TextShadowColor!=TextShadowColorInput.Text)Group(t=>t.TextShadowColor=TextShadowColorInput.Text);
        if(shadowOffsetOk&&Math.Abs(item.TextShadowOffset-shadowOffset)>0.001)Group(t=>t.TextShadowOffset=Math.Clamp(shadowOffset,0,40));
        if(shadowSoftnessOk&&Math.Abs(item.TextShadowSoftness-shadowSoftness)>0.001)Group(t=>t.TextShadowSoftness=Math.Clamp(shadowSoftness,0,60));
        if(shadowAngleOk&&Math.Abs(item.TextShadowAngle-shadowAngle)>0.001)Group(t=>t.TextShadowAngle=Math.Clamp(shadowAngle,0,360));
        if(align is not null&&item.TextAlign!=align)Group(t=>t.TextAlign=align.Value);
        if(item.Kind==ScorebugElementKind.Text&&Math.Abs(item.TextScaleX-textScaleX)>0.0005)Group(t=>{if(t.Kind==ScorebugElementKind.Text)t.TextScaleX=textScaleX;});
        if(item.Kind==ScorebugElementKind.Text&&Math.Abs(item.TextScaleY-textScaleY)>0.0005)Group(t=>{if(t.Kind==ScorebugElementKind.Text)t.TextScaleY=textScaleY;});
        var id=item.Id;
        // Switching an element to live artwork changes what it draws, so that one edit has to build
        // the new content rather than paint over the old text.
        var artworkChanged=false;
        // The save raises Changed, which would rebuild the canvas and restart every video; this
        // edit paints in place through RefreshAllVisuals instead.
        _skipRebuild=true;
        try
        {
        EditLayout(layout=>{
            foreach(var target in layout.Elements.Where(z=>ids.Contains(z.Id)))
            {
                // Name and content belong to one element. With a group selected, a secondary element
                // only takes the properties this edit actually changed, so setting a color never
                // rewrites its size, tag, text or position.
                if(target.Id!=id)
                {
                    foreach(var edit in groupEdits)edit(target);
                    // A linked part carries the edit to every copy of it, on every layout and display.
                    _catalog.PropagateLink(target);
                    continue;
                }
                target.Name=name;target.Content=content;
                if(xOk)target.X=x; if(yOk)target.Y=y;
                var targetW=wOk?w:target.Width; var targetH=hOk?h:target.Height;
                if(timeoutGapChanged&&!timeoutSizeEdited)
                {
                    var extra=TimeoutBarLayout.ExtraSizeForGapChange(_engine.State,target,iconGap);
                    if(timeoutVertical)targetH+=extra;
                    else targetW+=extra;
                }
                // A preserved video box follows the picture's shape: moving one side moves the other.
                if(preserveAspect&&aspectOk)
                {
                    var widthChanged=Math.Abs(targetW-target.Width)>0.5;
                    var heightChanged=Math.Abs(targetH-target.Height)>0.5;
                    if(heightChanged&&!widthChanged) targetW=targetH*aspect;
                    else if(widthChanged) targetH=targetW/aspect;
                    // Checking Preserve (or changing the ratio) is itself a resize request. Fit the
                    // box immediately instead of waiting for the operator to drag a handle and
                    // only then watching it snap to the picture's shape.
                    else targetH=targetW/aspect;
                }
                target.Width=Math.Max(16,targetW); target.Height=Math.Max(16,targetH);
                target.TextOpacity=textOpacity;
                target.BackgroundOpacity=backgroundOpacity;
                target.BorderOpacity=borderOpacity;
                if(fOk)target.FontSize=f;
                if(foregroundOk)target.Foreground=ColorInput.Text;
                if(backgroundOk)target.Background=BackgroundInput.Text;
                if(animationPreset is not null){target.Animation=ScorebugAnimation.None;target.MotionAnimation=MotionClip.AnimationPreset(animationPreset.Name);}
                else if(animationClip is not null)target.MotionAnimation=animationClip.Clip.Snapshot();
                else if(animation is not null){target.Animation=animation.Value;target.MotionAnimation=null;}
                if(transitionClip is not null)target.MotionTransition=transitionClip.Clip.Snapshot();
                else if(transition is not null){target.Transition=transition.Value;target.MotionTransition=null;}
                // These live in groupEdits for a multi-selection; the primary element is written
                // field by field, so it needs them too or the checkbox never sticks.
                if(downOn&&downTransition is not null){target.TransitionDown=downTransition;if(downSpeedOk)target.TransitionDownSeconds=Math.Clamp(downSpeed,0,5);}
                if(!downOn){target.TransitionDown=null;target.TransitionDownSeconds=null;}
                if(shape is not null)target.Shape=shape.Value;
                if(target.Kind==ScorebugElementKind.Shape&&target.Shape==ScorebugShape.Rectangle)
                {
                    target.CornerRadius=cornerRadius;
                    target.RoundTopLeft=roundTopLeft;
                    target.RoundTopRight=roundTopRight;
                    target.RoundBottomRight=roundBottomRight;
                    target.RoundBottomLeft=roundBottomLeft;
                }
                target.Visible=visible; target.TransparentBackground=transparent;
                if(target.Kind==ScorebugElementKind.Layout)
                {
                    target.NestedPreserveAspect=nestedAspect;
                    target.NestedCropLeft=nestedCropLeft;target.NestedCropTop=nestedCropTop;
                    target.NestedCropRight=nestedCropRight;target.NestedCropBottom=nestedCropBottom;
                }
                if(target.Kind==ScorebugElementKind.Video)target.MediaTag=mediaTag;
                if(periodFormat is not null||target.PeriodFormat is not null)target.PeriodFormat=periodFormat;
                target.GameClockFinalStyle=gameClockFinal;
                if(timecodeFormat is not null||target.TimecodeFormat is not null)target.TimecodeFormat=timecodeFormat;
                target.DownCaps=downCaps;
                // RecordIncludesDivision lives in groupEdits for a multi-selection; the primary
                // element is written field by field, so without this line the choice never stuck
                // and the checkbox reset the moment the element moved.
                target.RecordIncludesDivision=recordDivision;
                target.PlayClockColon=playClockColon;
                target.PlayClockLeadingZero=playClockLeadingZero;
                target.GameClockLeadingZero=gameClockLeadingZero;
                target.ClockDecimals=clockDecimals;
                if(transitionShrinkOk)target.TransitionShrink=transitionShrink;
                if(transitionJumpOk)target.TransitionJumpHeight=transitionJump;
                target.TransitionJumpDirection=transitionJumpDirection;
                target.PreserveVideoAspect=preserveAspect;
                if(target.Kind==ScorebugElementKind.Text)
                {
                    target.Ticker=ticker;
                    target.TickerReverse=tickerReverse;
                    if(tickerSpeedOk)target.TickerSpeed=tickerSpeed;
                    target.TextScaleX=textScaleX;
                    target.TextScaleY=textScaleY;
                }
                if(aspectOk)target.VideoAspect=Math.Clamp(aspect,0.1,10);
                if(target.Kind==ScorebugElementKind.Video)
                {
                    target.VideoCropLeft=cropLeft;target.VideoCropTop=cropTop;
                    target.VideoCropRight=cropRight;target.VideoCropBottom=cropBottom;
                }
                if(chromaKeyOk&&target.Kind==ScorebugElementKind.Video)SetPrimaryChromaKey(target,chromaKey,target.ChromaKeyTolerance);
                if(chromaToleranceOk&&target.Kind==ScorebugElementKind.Video)SetPrimaryChromaKey(target,target.ChromaKeyColor,chromaTolerance);
                target.AudioDevice=string.IsNullOrWhiteSpace(audioDevice)?null:audioDevice;
                if(icon is not null&&target.Icon!=icon.Value){target.Icon=icon.Value;artworkChanged=true;}
                target.IconVisitors=iconVisitors; target.IconFlipped=iconFlipped;
                if(iconRotationOk)target.IconRotation=iconRotation;
                // This was only written through the group-edit list, so a single selected timeout
                // element appeared to accept the vertical option and then lost it on the next move.
                target.IconVertical=iconVertical;
                target.IconRounded=iconRounded;
                target.IconTimeoutFromRight=iconTimeoutFromRight;
                target.PeriodLowercase=periodLowercase;
                target.IconToken=iconToken;
                if(iconBorderWidthOk)target.IconBorderThickness=iconBorderWidth;
                if(iconBorderColorOk)target.IconBorderColor=iconBorderColor;
                if(iconBackgroundOk)target.IconBackground=iconBackground;
                if(iconUsedColorOk)target.IconUsedColor=iconUsedColor;
                target.IconOpacity=iconOpacity;
                if(iconColorOk)target.IconColor=iconColor;
                if(iconOffsetXOk)target.IconOffsetX=iconOffsetX;
                if(iconOffsetYOk)target.IconOffsetY=iconOffsetY;
                if(iconScaleOk)target.IconScale=iconScale;
                if(iconGapOk)target.IconGap=iconGap;
                if(iconFillOk)target.IconFillColor=iconFillText;
                if(iconFillSource is not null)target.IconFillSource=iconFillSource.Value;
                target.TextShadow=shadowOn;
                if(shadowColorOk)target.TextShadowColor=TextShadowColorInput.Text;
                if(shadowOffsetOk)target.TextShadowOffset=Math.Clamp(shadowOffset,0,40);
                if(shadowSoftnessOk)target.TextShadowSoftness=Math.Clamp(shadowSoftness,0,60);
                if(shadowAngleOk)target.TextShadowAngle=Math.Clamp(shadowAngle,0,360);
                if(align is not null)target.TextAlign=align.Value;
                if(font is not null)target.FontFamily=font;
                target.Bold=bold; target.Italic=italic;
                target.Underline=underline; target.StrikeThrough=strike;
                if(foregroundSource is not null)target.ForegroundSource=foregroundSource.Value;
                if(backgroundSource is not null)target.BackgroundSource=backgroundSource.Value;
                target.BackgroundGradient=gradient;
                if(gradientSource is not null)target.BackgroundSource2=gradientSource.Value;
                if(gradientColorOk)target.BackgroundColor2=GradientColorInput.Text;
                if(gradientAngleOk)target.GradientAngle=Math.Clamp(gradientAngle,-360,360);
                if(opacityOk)target.Opacity=Math.Clamp(opacity,0,1);
                target.TextOpacity=textOpacity;
                target.BackgroundOpacity=backgroundOpacity;
                target.BorderOpacity=borderOpacity;
                if(logoSide is not null)target.LogoSide=logoSide.Value;
                if(target.Kind==ScorebugElementKind.Logo)target.ImagePath=_logoImagePath;
                if(target.Kind==ScorebugElementKind.Image)target.PlayerPhotoSide=playerPhotoSide;
                if(rotationOk)target.Rotation=Math.Clamp(rotation,-360,360);
                if(borderWidthOk)target.BorderThickness=Math.Clamp(borderWidth,0,40);
                if(borderColorOk)target.BorderColor=BorderColorInput.Text;
                if(borderSource is not null)target.BorderSource=borderSource.Value;
                if(transitionSpeedOk)target.TransitionSeconds=Math.Clamp(transitionSpeed,0,5);
                // A linked part carries the edit to every copy of it, on every layout and display.
                _catalog.PropagateLink(target);
            }
        });
        }
                finally { _skipRebuild=false; }
        // Typing {{DOWNS}} or {{PLAY_CLOCK}} changes which per-element options apply. The text
        // handler sees the old model value, so refresh the panel again after the save lands.
        UpdatePropertyVisibility();
        // The layer list is not rebuilt for an in-place property save, so a rename has to refresh
        // the rows itself; otherwise the old name stays on screen until the next move or reorder.
        RefreshLayerLabels();
        if((preserveAspect&&aspectOk)||timeoutGapResized) SyncSizeBoxes();
        if(artworkChanged)Render();
    }

    /// <summary>Returns selected text to its natural proportions after an Alt-resize stretch.</summary>
    void ResetTextStretch_Click(object sender,RoutedEventArgs e)
    {
        var item=Selected;
        if(item is null)return;
        var ids=_selectedIds.Count>0?_selectedIds.ToArray():[item.Id];
        EditLayout(layout=>
        {
            foreach(var target in layout.Elements.Where(x=>ids.Contains(x.Id)&&x.Kind==ScorebugElementKind.Text))
            {
                target.TextScaleX=1;
                target.TextScaleY=1;
                _catalog.PropagateLink(target);
            }
        });
        _loading=true;
        try { TextScaleXInput.Text="1"; TextScaleYInput.Text="1"; }
        finally { _loading=false; }
        RefreshAllVisuals();
        CanvasInfo.Text="Text stretch reset to 1 × 1";
    }

    /// <summary>Repaints every layer row's bound text and glyph after an in-place edit.</summary>
    void RefreshLayerLabels()
    {
        foreach(var row in Layers.Items.OfType<LayerItem>())row.Refresh();
    }

    /// <summary>The source help names the sources the feed manager and media library carry, so the
    /// operator does not have to guess which word makes a clip land in this video box.</summary>
    static string VideoTagHint()
    {
        var preferences = PreferencesStore.Load();
        var sources = FeedManagerStore.Load().AllSourceNames(null, preferences)
            .Where(source => !MediaLibrary.IsAnyTag(source))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(source => source, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var list = sources.Count == 0
            ? "No sources are in the Feed Manager yet."
            : "Known sources: " + string.Join(", ", sources.Take(14)) + (sources.Count > 14 ? "…" : "");
        return $"A clip plays in this box when its media source matches this box's source. GLOBAL plays in every box; leave this empty to accept any cued clip. {list}";
    }

    /// <summary>Shows the fitted box dimensions after Preserve aspect resizes the element.</summary>
    void SyncSizeBoxes()
    {
        if(Selected is not { } item) return;
        _loading=true;
        try
        {
            WidthInput.Text=item.Width.ToString("0.##");
            HeightInput.Text=item.Height.ToString("0.##");
        }
        finally { _loading=false; }
    }

    static bool TryColor(string value,out Color color)
{try{color=(Color)ColorConverter.ConvertFromString(value)!;return true;}catch{color=Colors.White;return false;}}

    // ---------- fonts ----------

    double? _copiedTextSize;

    void CopyTextSize_Click(object sender,RoutedEventArgs e)
    {
        if(Selected is not { } item)return;
        _copiedTextSize=item.FontSize;
        FontInputSize.ToolTip=$"Copied {item.FontSize:0} px — Paste applies it to another element";
    }

    void PasteTextSize_Click(object sender,RoutedEventArgs e)
    {
        if(_copiedTextSize is not { } size||Selected is null)return;
        FontInputSize.Text=size.ToString("0");
        SaveProperties();
        RefreshAllVisuals();
    }

    void ImportFont_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title="Import a font",Filter="Fonts (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc|All files (*.*)|*.*"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var source=FontCatalog.Import(dialog.FileName);
            FontInput.ItemsSource=FontCatalog.All;
            var choice=FontCatalog.ChoiceFor(source);
            FontInput.SelectedItem=FontCatalog.All.FirstOrDefault(c=>string.Equals(c.Source,choice.Source,StringComparison.OrdinalIgnoreCase))??choice;
            SaveProperties();
            Render();
        }
        catch(Exception ex)
        {
            NoticeWindow.Tell(this,"That font could not be imported",ex.Message,warning:true);
        }
    }

    // ---------- displays ----------

    void DisplayBox_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_displayLoading||DisplayBox.SelectedItem is not DisplayOption option)return;
        var index=_catalog.Displays.FindIndex(display=>string.Equals(display.Id,option.Id,StringComparison.OrdinalIgnoreCase));
        if(index<0||index==_catalog.ActiveDisplayIndex)return;
        ClearSelection();
        _catalog.SelectDisplay(index);
    }

    /// <summary>Chooses whether MASTER A/B cover this display's whole screen or need a tagged video box.</summary>
    void MasterFullFrame_Changed(object sender,RoutedEventArgs e)
    {
        if(_displayLoading||_catalog is null)return;
        var want=MasterFullFrameInput?.IsChecked==true;
        _catalog.SetMasterFullFrame(_catalog.ActiveDisplay.Id,want);
    }

    void DisplayNew_Click(object sender,RoutedEventArgs e)
    {
        var name=PromptText("New display","Name this display. It starts with one blank layout and gets its own audience window.",$"Display {_catalog.Displays.Count+1}");
        if(string.IsNullOrWhiteSpace(name))return;
        ClearSelection();
        _catalog.AddDisplay(name);
        Render();
    }

    void DisplayRename_Click(object sender,RoutedEventArgs e)
    {
        var name=PromptText("Rename display","Display name",_catalog.ActiveDisplay.Name);
        if(string.IsNullOrWhiteSpace(name))return;
        _catalog.RenameDisplay(_catalog.ActiveDisplayIndex,name);
        Render();
    }

    void DisplayDelete_Click(object sender,RoutedEventArgs e)
    {
        if(_catalog.Displays.Count<=1)
        {
            NoticeWindow.Tell(this,"A game needs one display","A game needs at least one display, so the last one cannot be deleted.");
            return;
        }
        if(!ConfirmWindow.Ask(this,_theme,"DELETE DISPLAY",$"Delete the display \"{_catalog.ActiveDisplay.Name}\" and its {_catalog.Layouts.Count} layout(s)?","Delete display",destructive:true))return;
        ClearSelection();
        _catalog.RemoveDisplay(_catalog.ActiveDisplayIndex);
        Render();
    }

    /// <summary>Choosing another display only re-aims the link editor; it never writes a link yet.</summary>
    void LinkDisplay_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_linkLoading)return;
        var option=LinkDisplayBox.SelectedItem as LinkDisplayOption;
        _linkLoading=true;
        try { FillLinkLayouts(option?.Id,null); }
        finally { _linkLoading=false; }
        // Clearing the target clears the link, including the coming-back half; picking a layout
        // below sets it again.
        if(option?.Id is null)
        {
            ApplyReciprocal(false);
            LocalCatalogEdit(()=>_catalog.SetLink(_catalog.ActiveDisplay.Id,_catalog.ActiveIndex,null,null));
        }
    }

    void LinkLayout_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_linkLoading)return;
        if(LinkLayoutBox.SelectedItem is not LinkLayoutOption layout||layout.Id is null)return;
        if(LinkDisplayBox.SelectedItem is not LinkDisplayOption display||display.Id is null)return;
        // Read the tick first: clearing the old pair reloads the panel, which would reset it.
        var bothWays=LinkBothWaysInput.IsChecked==true;
        // A fresh target means any previous coming-back link belongs to the old pair.
        ApplyReciprocal(false);
        LocalCatalogEdit(()=>_catalog.SetLink(_catalog.ActiveDisplay.Id,_catalog.ActiveIndex,display.Id,layout.Id));
        if(bothWays)ApplyReciprocal(true);
    }

    void LinkClear_Click(object sender,RoutedEventArgs e)
    {
        ApplyReciprocal(false);
        LocalCatalogEdit(()=>_catalog.SetLink(_catalog.ActiveDisplay.Id,_catalog.ActiveIndex,null,null));
        Render();
    }

    /// <summary>A small themed name prompt, used by the display buttons.</summary>
    string? PromptText(string title,string hint,string initial)
    {
        var dialog=new Window{Title=title,Width=400,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var panel=new StackPanel{Margin=new Thickness(16)};
        panel.Children.Add(new TextBlock{Text=hint,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,0,2,8),Opacity=0.8});
        var input=new TextBox{Text=initial,Margin=new Thickness(2),FontSize=13};
        panel.Children.Add(input);
        var ok=new Button{Content="Save",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(2,10,2,0),MinHeight=34,Padding=new Thickness(14,6,14,6)};
        string? result=null;
        ok.Click+=(_,_)=>{result=input.Text.Trim();dialog.DialogResult=true;dialog.Close();};
        panel.Children.Add(ok);
        dialog.Content=panel;
        dialog.Loaded+=(_,_)=>{input.Focus();input.SelectAll();};
        ThemeManager.Apply(dialog,_theme);
        return dialog.ShowDialog()==true&&!string.IsNullOrWhiteSpace(result)?result:null;
    }

    // ---------- layouts ----------

    void LayoutNew_Click(object sender,RoutedEventArgs e)
    {
        _catalog.AddLayout($"Layout {_catalog.Layouts.Count+1}");
        ClearSelection();
        Render();
    }

    void LayoutDuplicate_Click(object sender,RoutedEventArgs e)
    {
        _catalog.AddLayout($"{_catalog.Layout.Name} copy",copyActive:true);
        ClearSelection();
        Render();
    }

    /// <summary>Sends the layout being edited to another display it should live on instead.</summary>
    void LayoutMove_Click(object sender,RoutedEventArgs e)
    {
        if(!PickLayoutTarget(copy:false)) return;
    }

    /// <summary>Puts a copy of the layout being edited on another display.</summary>
    void LayoutCopy_Click(object sender,RoutedEventArgs e)
    {
        if(!PickLayoutTarget(copy:true)) return;
    }

    bool PickLayoutTarget(bool copy)
    {
        if(_catalog.Displays.Count<=1)
        {
            LayoutHintText.Text="Add a second display to move or copy a layout onto it.";
            return false;
        }
        var index=_catalog.ActiveIndex;
        var target=DisplayPickerWindow.AskLayoutTarget(this,_catalog,_theme,copy);
        if(target is null)return false;
        var name=_catalog.FindDisplay(target)?.Name??"the other display";
        // Move takes the studio to the target so the layout stays in view; copy leaves it here.
        var done=copy
            ? _catalog.CopyLayoutToDisplay(index,target)>=0
            : _catalog.MoveLayoutToDisplay(index,target);
        ClearSelection();
        Render();
        LayoutHintText.Text=done
            ? (copy?$"Copied to {name}. This layout is unchanged.":$"Moved to {name}. This display keeps its other layouts.")
            : "Nothing changed — a display always keeps at least one layout.";
        return done;
    }

    void LayoutDelete_Click(object sender,RoutedEventArgs e)
    {
        if(_catalog.Layouts.Count<=1)
        {
            NoticeWindow.Tell(this,"A game needs one layout","A game needs at least one scorebug layout, so the last one cannot be deleted.");
            return;
        }
        if(!ConfirmWindow.Ask(this,_theme,"DELETE LAYOUT",$"Delete the layout \"{_catalog.Layout.Name}\"?","Delete layout",destructive:true))return;
        ClearSelection();
        _catalog.RemoveLayout(_catalog.ActiveIndex);
        Render();
    }

    void LayoutRename_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Window{Title="Rename layout",Width=380,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(16)};
        panel.Children.Add(new TextBlock{Text="Layout name",Margin=new Thickness(4,0,4,6)});
        var input=new TextBox{Text=_catalog.Layout.Name,Margin=new Thickness(4)};
        panel.Children.Add(input);
        var ok=new Button{Content="Rename",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(4,10,4,0)};
        ok.Click+=(_,_)=>{_catalog.RenameLayout(_catalog.ActiveIndex,input.Text);dialog.DialogResult=true;dialog.Close();};
        panel.Children.Add(ok);
        dialog.Content=panel; ThemeManager.Apply(dialog,_theme);
        dialog.ShowDialog();
        Render();
    }

    // New artwork starts with no background box so it lands clean on the canvas; turn one on in the properties if needed.
    // ---------- files: layouts, displays and the web page ----------

    static string SafeFileName(string? name)
    {
        var text=new string((name??"").Where(ch=>!System.IO.Path.GetInvalidFileNameChars().Contains(ch)).ToArray()).Trim();
        return text.Length==0?"layout":text;
    }

    /// <summary>Writes the layout being designed to a ScorePlus Layout file, artwork and all.</summary>
    void LayoutExport_Click(object sender,RoutedEventArgs e)
    {
        var snapshot=_catalog.SnapshotLayout(_catalog.ActiveIndex);
        if(snapshot is null)return;
        var dialog=new SaveFileDialog
        {
            Title="Export layout",
            Filter=ScorebugFiles.LayoutFilter,
            DefaultExt=ScorebugFiles.LayoutExtension,
            FileName=SafeFileName(snapshot.Name)
        };
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            ScorebugFiles.SaveLayout(dialog.FileName,snapshot);
            NoticeWindow.Tell(this,"LAYOUT EXPORTED",$"\u201c{snapshot.Name}\u201d was written to {dialog.FileName}.");
        }
        catch(Exception ex) { NoticeWindow.Tell(this,"EXPORT FAILED",ex.Message,warning:true); }
    }

    /// <summary>Adds a ScorePlus Layout file to the display being edited, as its own independent layout.</summary>
    void LayoutImport_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title="Import layout",Filter=ScorebugFiles.LayoutFilter,DefaultExt=ScorebugFiles.LayoutExtension};
        if(dialog.ShowDialog(this)!=true)return;
        var layout=ScorebugFiles.LoadLayout(dialog.FileName);
        if(layout is null)
        {
            NoticeWindow.Tell(this,"IMPORT FAILED","That file is not a ScorePlus Layout, so nothing was added.",warning:true);
            return;
        }
        var index=_catalog.ImportLayout(layout);
        NoticeWindow.Tell(this,"LAYOUT IMPORTED",$"\u201c{layout.Name}\u201d is now layout {index+1} on {_catalog.ActiveDisplay.Name}.");
    }

    /// <summary>Writes this display — every layout it holds — to a ScorePlus Display file.</summary>
    void DisplayExport_Click(object sender,RoutedEventArgs e)
    {
        var snapshot=_catalog.SnapshotDisplay(_catalog.ActiveDisplayIndex);
        if(snapshot is null)return;
        var dialog=new SaveFileDialog
        {
            Title="Export display",
            Filter=ScorebugFiles.DisplayFilter,
            DefaultExt=ScorebugFiles.DisplayExtension,
            FileName=SafeFileName(snapshot.Name)
        };
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            ScorebugFiles.SaveDisplay(dialog.FileName,snapshot);
            NoticeWindow.Tell(this,"DISPLAY EXPORTED",$"\u201c{snapshot.Name}\u201d with {snapshot.Layouts.Count} layout{(snapshot.Layouts.Count==1?"":"s")} was written to {dialog.FileName}.");
        }
        catch(Exception ex) { NoticeWindow.Tell(this,"EXPORT FAILED",ex.Message,warning:true); }
    }

    /// <summary>Adds every layout of a ScorePlus Display file as a new display, and edits it.</summary>
    void DisplayImport_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title="Import display",Filter=ScorebugFiles.DisplayFilter,DefaultExt=ScorebugFiles.DisplayExtension};
        if(dialog.ShowDialog(this)!=true)return;
        var display=ScorebugFiles.LoadDisplay(dialog.FileName);
        if(display is null)
        {
            NoticeWindow.Tell(this,"IMPORT FAILED","That file is not a ScorePlus Display, so nothing was added.",warning:true);
            return;
        }
        var index=_catalog.ImportDisplay(display);
        NoticeWindow.Tell(this,"DISPLAY IMPORTED",$"\u201c{_catalog.Displays[index].Name}\u201d now has {_catalog.Displays[index].Layouts.Count} layout{(_catalog.Displays[index].Layouts.Count==1?"":"s")}.");
    }

    void AddText_Click(object sender,RoutedEventArgs e)=>Add(new ScorebugElement{Name="New text",Content="EDIT TEXT",X=480,Y=470,TransparentBackground=true});

    /// <summary>Adds a timecode that ticks every second with its frame number, like a broadcast clock.</summary>
    void AddTimecode_Click(object sender,RoutedEventArgs e)=>Add(new ScorebugElement{
        Name="Timecode",Content="{{TIMECODE}}",X=700,Y=470,Width=420,Height=70,FontSize=46,
        TransparentBackground=true});

    /// <summary>A ready-to-use bottom ribbon; its text separates items with a bar and scrolls itself.</summary>
    void AddTicker_Click(object sender,RoutedEventArgs e)
    {
        var layout=_catalog.Layout;
        Add(new ScorebugElement
        {
            Name="Ticker",
            Content="LATEST NEWS | SCORES | UP NEXT",
            Kind=ScorebugElementKind.Text,
            X=40,
            Y=Math.Max(0,layout.Height-72),
            Width=Math.Max(160,layout.Width-80),
            Height=56,
            FontSize=24,
            Foreground="#FFFFFFFF",
            Background="#D9080B10",
            BorderColor="#00000000",
            TextAlign=ScorebugTextAlign.Left,
            Ticker=true,
            TickerSpeed=90
        });
    }

    /// <summary>The baseball diamond as one element: three bases that light up with a runner on.</summary>
    void AddLogo_Click(object sender,RoutedEventArgs e)=>Add(new ScorebugElement{Name="New logo",Kind=ScorebugElementKind.Logo,LogoSide=ScorebugLogoSide.Home,Content="HOME LOGO",X=520,Y=470,Width=140,Height=90,TransparentBackground=true});

    /// <summary>
    /// Adds a custom picture to the selected logo element. A team logo still wins when one is
    /// configured; this is the fallback for a standalone crest or wordmark that is not tied to a
    /// team identity.
    /// </summary>
    void LogoImage_Click(object sender,RoutedEventArgs e)
    {
        if(Selected is not {Kind:ScorebugElementKind.Logo} item)return;
        var dialog=new OpenFileDialog
        {
            Title="Choose a logo image",
            Filter="Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*"
        };
        if(dialog.ShowDialog()!=true)return;
        var path=dialog.FileName;
        try
        {
            var folder=AppPaths.Combine("Images");
            Directory.CreateDirectory(folder);
            var name=System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
            var extension=System.IO.Path.GetExtension(dialog.FileName);
            var target=System.IO.Path.Combine(folder,$"logo-{name}-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
            File.Copy(dialog.FileName,target,true);
            path=target;
        }
        catch
        {
            // A read-only source still draws from where it is; the design keeps a usable path.
        }
        _logoImagePath=path;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(z=>z.Id==item.Id);
            if(target is null)return;
            target.LogoSide=ScorebugLogoSide.None;
            target.ImagePath=path;
        });
        Render(); LoadProperties();
    }

    void LogoImageClear_Click(object sender,RoutedEventArgs e)
    {
        if(Selected is not {Kind:ScorebugElementKind.Logo} item)return;
        _logoImagePath=null;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(z=>z.Id==item.Id);
            if(target is not null)target.ImagePath=null;
        });
        Render(); LoadProperties();
    }

    /// <summary>
    /// Imports a still picture onto the graphic. The file is copied into the app's Images folder so
    /// the design keeps working after the original is moved, and the element starts at the picture's
    /// own shape instead of a guessed box.
    /// </summary>
    void AddImage_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog
        {
            Title="Add an image to the scorebug",
            Filter="Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp|All files (*.*)|*.*"
        };
        if(dialog.ShowDialog()!=true)return;
        var path=dialog.FileName;
        try
        {
            var folder=AppPaths.Combine("Images");
            Directory.CreateDirectory(folder);
            var name=System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
            var extension=System.IO.Path.GetExtension(dialog.FileName);
            var target=System.IO.Path.Combine(folder,$"{name}-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
            File.Copy(dialog.FileName,target,true);
            path=target;
        }
        catch
        {
            // A read-only source still draws from where it is; the design keeps a usable path.
        }
        var width=Math.Round(_catalog.Layout.Width*0.25);
        var height=width;
        try
        {
            var bitmap=new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad; bitmap.UriSource=new Uri(path); bitmap.EndInit();
            if(bitmap.PixelWidth>0&&bitmap.PixelHeight>0)height=Math.Max(16,Math.Round(width*(double)bitmap.PixelHeight/bitmap.PixelWidth));
        }
        catch
        {
            // An unreadable picture still adds the element so the box can be laid out now.
        }
        Add(new ScorebugElement
        {
            Name=System.IO.Path.GetFileNameWithoutExtension(path),
            Kind=ScorebugElementKind.Image,
            ImagePath=path,
            Content="",
            X=Math.Round((_catalog.Layout.Width-width)/2),
            Y=Math.Round((_catalog.Layout.Height-height)/2),
            Width=width,
            Height=height,
            TransparentBackground=true
        });
    }
    /// <summary>Adds a portrait element that follows the selected player's uploaded photo.</summary>
    void AddPlayerPhoto()
    {
        Add(new ScorebugElement
        {
            Name="Player photo",
            Kind=ScorebugElementKind.Image,
            PlayerPhotoSide=ScorebugPlayerPhotoSide.Home,
            Content="",
            X=Math.Round((_catalog.Layout.Width-240)/2.0),
            Y=Math.Round((_catalog.Layout.Height-300)/2.0),
            Width=240,
            Height=300,
            TransparentBackground=true
        });
    }

    /// <summary>Layouts that can legally sit inside the layout being designed.</summary>
    IEnumerable<NestedLayoutChoice> NestedLayoutCandidates()
    {
        for(var displayIndex=0;displayIndex<_catalog.Displays.Count;displayIndex++)
        {
            var display=_catalog.Displays[displayIndex];
            foreach(var layout in display.Layouts)
            {
                if(string.Equals(layout.Id,_catalog.Layout.Id,StringComparison.OrdinalIgnoreCase))continue;
                if(_catalog.WouldCreateLayoutCycle(_catalog.Layout.Id,layout.Id))continue;
                yield return new NestedLayoutChoice(layout.Id,$"{displayIndex+1} · {display.Name}  /  {layout.Name}");
            }
        }
    }

    /// <summary>Keeps the live-layout source list current and selected without offering a loop.</summary>
    void RefreshNestedLayoutChoices()
    {
        if(NestedLayoutInput is null)return;
        var current=(NestedLayoutInput.SelectedItem as NestedLayoutChoice)?.Id;
        if(current is null&&Selected is { Kind:ScorebugElementKind.Layout } selected)current=selected.NestedLayoutId;
        var choices=new List<NestedLayoutChoice>{new(null,"Choose a layout…")};
        choices.AddRange(NestedLayoutCandidates());
        if(!string.IsNullOrWhiteSpace(current)&&choices.All(choice=>!string.Equals(choice.Id,current,StringComparison.OrdinalIgnoreCase)))
            choices.Add(new NestedLayoutChoice(current,"Source layout unavailable — choose another"));
        NestedLayoutInput.ItemsSource=choices;
        NestedLayoutInput.SelectedItem=choices.FirstOrDefault(choice=>string.Equals(choice.Id??"",current??"",StringComparison.OrdinalIgnoreCase))??choices[0];
    }

    /// <summary>Points a live-layout element at another layout, refusing a feed that would loop.</summary>
    void NestedLayout_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_resizing||Selected is not { Kind:ScorebugElementKind.Layout } item)return;
        var choice=NestedLayoutInput.SelectedItem as NestedLayoutChoice;
        if(choice?.Id is { Length:>0 } target&&_catalog.WouldCreateLayoutCycle(_catalog.Layout.Id,target))
        {
            NoticeWindow.Tell(this,"That would loop","A live layout cannot contain itself, directly or through another layout.",warning:true);
            RefreshNestedLayoutChoices();
            return;
        }
        var id=item.Id;
        _skipRebuild=true;
        try
        {
            EditLayout(layout=>
            {
                var targetItem=layout.Elements.FirstOrDefault(element=>element.Id==id);
                if(targetItem is not null)targetItem.NestedLayoutId=choice?.Id;
            });
        }
        finally { _skipRebuild=false; }
        Render();
        LoadProperties();
    }

    /// <summary>Adds another layout as a resizeable live feed inside this one.</summary>
    void AddLayoutFeed_Click(object sender,RoutedEventArgs e)
    {
        var choices=NestedLayoutCandidates().ToArray();
        if(choices.Length==0)
        {
            NoticeWindow.Tell(this,"No layout to embed","Create another layout first, then add it here as a live feed.");
            return;
        }
        var picker=new Window{Title="Add live layout",Width=430,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var panel=new StackPanel{Margin=new Thickness(16)};
        panel.Children.Add(new TextBlock{Text="Put another layout inside this one. The box is a live feed: it follows the source's artwork and game values, and resizes like any other element.",TextWrapping=TextWrapping.Wrap,FontSize=11,Opacity=0.8,Margin=new Thickness(2,0,2,10)});
        var sourceBox=new ComboBox{ItemsSource=choices,SelectedIndex=0,Margin=new Thickness(2,0,2,10)};
        panel.Children.Add(sourceBox);
        var add=new Button{Content="Add live layout",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,MinWidth=140,Margin=new Thickness(2,6,2,0)};
        add.Click+=(_,_)=>
        {
            if(sourceBox.SelectedItem is not NestedLayoutChoice choice||choice.Id is null)return;
            var source=_catalog.FindLayout(choice.Id);
            if(source is null)return;
            var width=Math.Max(160,Math.Round(_catalog.Layout.Width*0.42));
            var height=Math.Max(90,Math.Round(width*source.Height/Math.Max(1,source.Width)));
            var maxHeight=Math.Max(90,_catalog.Layout.Height*0.68);
            if(height>maxHeight){height=maxHeight;width=Math.Max(160,Math.Round(height*source.Width/Math.Max(1,source.Height)));}
            Add(new ScorebugElement
            {
                Name=$"Live · {source.Name}",Kind=ScorebugElementKind.Layout,Content="",
                NestedLayoutId=source.Id,NestedPreserveAspect=true,
                X=Math.Round((_catalog.Layout.Width-width)/2),Y=Math.Round((_catalog.Layout.Height-height)/2),
                Width=width,Height=height,TransparentBackground=true,BorderThickness=1
            });
            picker.DialogResult=true;picker.Close();
        };
        panel.Children.Add(add);
        picker.Content=panel;
        ThemeManager.Apply(picker,_theme);
        picker.ShowDialog();
    }

    void AddShape_Click(object sender,RoutedEventArgs e)
    {
        var picker=new Window{Title="Add shape",Width=340,Height=190,ResizeMode=ResizeMode.NoResize,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(14)};
        panel.Children.Add(new TextBlock{Text="Shape",Margin=new Thickness(4)});
        var shape=new ComboBox{ItemsSource=Enum.GetValues<ScorebugShape>(),SelectedItem=ScorebugShape.Rectangle,Margin=new Thickness(4)};
        var add=new Button{Content="Add shape",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right};
        add.Click+=(_,_)=>{
            var kind=(ScorebugShape)(shape.SelectedItem??ScorebugShape.Rectangle);
            var line=kind==ScorebugShape.Line;
            var wide=kind is ScorebugShape.Rectangle or ScorebugShape.Parallelogram;
            Add(new ScorebugElement{Name=$"New {kind.ToString().ToLowerInvariant()}",Kind=ScorebugElementKind.Shape,Shape=kind,Content="",X=450,Y=470,
                Width=line?260:wide?200:140,Height=line?24:wide?100:140,TransparentBackground=true,BorderThickness=line?4:2});
            picker.DialogResult=true; picker.Close();
        };
        panel.Children.Add(shape); panel.Children.Add(add); picker.Content=panel; ThemeManager.Apply(picker,_theme); picker.ShowDialog();
    }

    void AddData_Click(object sender,RoutedEventArgs e)
    {
        // Every token the binder understands, so no data is missing from the studio.
        var soccer = string.Equals(_engine.State.SportId, "soccer", StringComparison.OrdinalIgnoreCase);
        var choices=new List<(string,string)>
        {
            ("Team · home name","{{HOME_TEAM}}"),("Team · visitors name","{{AWAY_TEAM}}"),
            ("Team · home abbreviation","{{HOME_ABBR}}"),("Team · visitors abbreviation","{{AWAY_ABBR}}"),
            ("Team · home mascot","{{HOME_MASCOT}}"),("Team · visitors mascot","{{AWAY_MASCOT}}"),
            ("Team · home record","{{HOME_RECORD}}"),("Team · visitors record","{{AWAY_RECORD}}"),
            ("League · cloud ticker","{{LEAGUE_GAMES}}"),
            ("Team · home division record","{{HOME_DIVISION_RECORD}}"),("Team · visitors division record","{{AWAY_DIVISION_RECORD}}"),
            ("Team · home ranking","{{HOME_RANKING}}"),("Team · visitors ranking","{{AWAY_RANKING}}"),
            ("Score · home","{{HOME_SCORE}}"),("Score · visitors","{{AWAY_SCORE}}"),
            ("Period (quarter)","{{PERIOD}}"),("Game Clock","{{GAME_CLOCK}}"),
            (soccer ? "Stoppage" : "Play clock", soccer ? "{{STOPPAGE}}" : "{{PLAY_CLOCK}}"),
            ("Timeout clock","{{TIMEOUT_CLOCK}}"),("Timeouts left","{{TIMEOUTS}}"),("Possession","{{POSSESSION}}"),
            ("Flag · type","{{PENALTY_TYPE}}"),("Flag · team","{{PENALTY_TEAM}}"),("Flag · team and type","{{PENALTY}}"),
            ("Sport name","{{SPORT}}"),("Date","{{DATE}}"),("Time of day","{{TIME}}")
        };
        // Only the sport being played puts its own words in this menu: a hockey game should never
        // offer "Football · down", and a baseball game should never offer soccer corners.
        void Sport(string id,params (string Label,string Token)[] items)
        {
            if(!string.Equals(_engine.State.SportId,id,StringComparison.OrdinalIgnoreCase))return;
            choices.AddRange(items);
        }
        Sport("football",
            ("Football · down","{{DOWN}}"),("Football · to go","{{TO_GO}}"),("Football · down & distance","{{DOWNS}}"),
            ("Football · yards to go","{{YARDS_TO_GO}}"),("Football · ball on (number)","{{BALL_ON}}"),
            ("Football · ball on side","{{BALL_SIDE}}"),("Football · ball on side + number","{{BALL_SIDE_SPOT}}"),
            ("Football · ball side team name","{{BALL_TEAM}}"),("Football · ball spot","{{BALL_SPOT}}"),
            ("Football · team yards","{{YARDS}}"),("Football · home yards","{{HOME_YARDS}}"),("Football · visitors yards","{{AWAY_YARDS}}"),
            ("Football · turnovers","{{TURNOVERS}}"));
        Sport("basketball",("Basketball · shot clock","{{SHOT_CLOCK}}"),("Basketball · fouls","{{BASKETBALL_FOULS}}"),("Basketball · fouls (both)","{{FOULS}}"));
        Sport("baseball",("Baseball · count & outs","{{BASEBALL_COUNT}}"),("Baseball · hits","{{HITS}}"),("Baseball · outs","{{BASEBALL_OUTS}}"),
            ("Baseball · bases (diamond)",BasesMarker));
        Sport("soccer",("Soccer · cards","{{SOCCER_CARDS}}"),("Soccer · cards (short)","{{CARDS}}"),("Soccer · shots","{{SHOTS}}"),("Soccer · corners","{{CORNERS}}"));
        // The sport's own values, first: bases, count, power play, overs and wickets all belong here.
        foreach(var control in _engine.State.Controls)
            choices.Add(($"{_engine.Sport.Name} · {control.Label}",$"{{{{SPORT:{control.Id}}}}}"));
        foreach(var stat in _engine.State.Stats)choices.Add(($"Custom value · {stat.Name}",$"{{{{STAT:{stat.Name}}}}}"));
        choices.Add(("Custom value · any name","{{STAT:Name}}"));
        var picker=new Window{Title="Add sport data",Width=380,Height=470,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var list=new ListBox{ItemsSource=choices.Select(x=>x.Item1).ToArray(),Margin=new Thickness(10)};
        var add=new Button{Content="Add selected data",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right};
        add.Click+=(_,_) =>
        {
            if(list.SelectedIndex<0)return;
            var token=choices[list.SelectedIndex].Item2;
            // The bases diamond is artwork rather than a printed value, so it is added as an
            // icon element instead of a text element holding a token.
            if(token==BasesMarker) Add(new ScorebugElement
            {
                Name="Bases",
                Content="",
                Icon=ScorebugIcon.Bases,
                X=420,
                Y=430,
                Width=220,
                Height=150,
                TransparentBackground=true
            });
            else Add(new ScorebugElement{Name=choices[list.SelectedIndex].Item1,Content=token,X=420,Y=470,TransparentBackground=true});
            picker.DialogResult=true;picker.Close();
        };
        picker.Content=new DockPanel{Children={add,list}}; DockPanel.SetDock(add,Dock.Bottom); ThemeManager.Apply(picker,_theme); picker.ShowDialog();
    }

    /// <summary>
    /// Player data: a value read from whoever is selected for a side in the Rosters tab. Every
    /// element added here follows the selection, so switching players reprints them all.
    /// </summary>
    void AddPlayerData_Click(object sender,RoutedEventArgs e)
    {
        var choices=new List<(string Label,string Token)>();
        void Side(bool home,string label)
        {
            var prefix=home?"HOME":"AWAY";
            var selected=home?_engine.State.HomePlayer:_engine.State.AwayPlayer;
            var roster=RosterStore.Book.Find(home?_engine.State.HomeRosterId:_engine.State.AwayRosterId);
            var who=selected is null?"none on the graphic"
                :selected.Number>0?$"#{selected.Number} {selected.Name}":selected.Name;
            foreach(var field in new[]{"Name","Number","Position"})
                choices.Add(($"{label} · {field}  ({who})",$"{{{{PLAYER:{prefix}:{field}}}}}"));
            var stats=(selected?.Stats.Select(s=>s.Name)??Enumerable.Empty<string>())
                .Concat(roster?.StatNames()??[])
                .Concat(RosterStore.Book.StatNames())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name=>name,StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach(var stat in stats)
                choices.Add(($"{label} · {stat}  ({who})",$"{{{{PLAYER:{prefix}:{stat}}}}}"));
            // Calculated rows are formulas over the stat columns (completion %, yards per catch,
            // passer rating...). The token carries the "calc:" prefix so the binding knows to
            // evaluate the formula instead of reading a raw stat column.
            foreach(var calc in PlayerFields.All(roster,_engine.State.SportId)
                .Where(field=>field.StartsWith("calc:",StringComparison.OrdinalIgnoreCase)))
                choices.Add(($"{label} · {calc[5..]} (calculated)  ({who})",$"{{{{PLAYER:{prefix}:{calc}}}}}"));
        }
        Side(true,"Selected player · home");
        Side(false,"Selected player · visitors");
        choices.Add(("Portrait photo — follows the selected player's uploaded picture",PlayerPhotoToken));

        var picker=new Window{Title="Add player data",Width=470,Height=540,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var list=new ListBox{ItemsSource=choices.Select(x=>x.Label).ToArray(),Margin=new Thickness(10,6,10,4)};
        // The first value is ready to add, so the button never sits there doing nothing.
        if(list.Items.Count>0)list.SelectedIndex=0;
        var add=new Button{Content="Add selected data",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,0,10,10)};
        (string Label,string Token)? chosen=null;
        add.Click+=(_,_)=>{if(list.SelectedIndex<0)return;chosen=choices[list.SelectedIndex];picker.DialogResult=true;picker.Close();};
        var hint=new TextBlock
        {
            Text="These follow the player selected for that side in the Rosters tab, so switching players reprints the element. To pin one exact player instead, add it and choose them under PLAYER DATA in the properties panel.",
            TextWrapping=TextWrapping.Wrap,FontSize=10,Opacity=0.7,Margin=new Thickness(10,0,10,4)
        };
        var note=new TextBlock
        {
            Text="Need a value that is not listed? Add it as a stat column in the ROSTERS tab, or as a custom value on the console — every one of those appears here. Calculated stats are worked out from those columns.",
            TextWrapping=TextWrapping.Wrap,FontSize=10,Opacity=0.7,Margin=new Thickness(10,0,10,8)
        };
        var intro=new TextBlock{Text="Pick the value this element prints. Name, Number and Position come with every roster; the rest are that team's stat columns, followed by its calculated stats (marked 'calculated').",TextWrapping=TextWrapping.Wrap,FontSize=11,Opacity=0.8,Margin=new Thickness(10,10,10,2)};
        var bottom=new StackPanel();
        bottom.Children.Add(hint); bottom.Children.Add(note); bottom.Children.Add(add);
        var dock=new DockPanel{LastChildFill=true};
        DockPanel.SetDock(bottom,Dock.Bottom);
        DockPanel.SetDock(intro,Dock.Top);
        dock.Children.Add(intro); dock.Children.Add(bottom); dock.Children.Add(list);
        picker.Content=dock; ThemeManager.Apply(picker,_theme); picker.ShowDialog();
        if(chosen is not {} pick)return;
        // The portrait lives here rather than on a toolbar button of its own: it is the one player
        // value that is a picture, so it belongs beside Name, Number and the stats.
        if(pick.Token==PlayerPhotoToken){AddPlayerPhoto();return;}
        Add(new ScorebugElement{Name=pick.Label,Content=pick.Token,X=420,Y=470,TransparentBackground=true});
    }

    /// <summary>The marker that makes the player-data picker add a portrait instead of a value.</summary>
    const string PlayerPhotoToken = "__player_photo__";

    /// <summary>A video box that only shows clips carrying its tag.</summary>
    /// <summary>A box the operator fills with HTML/CSS; a browser engine draws it on every screen.</summary>
    void AddHtml_Click(object sender,RoutedEventArgs e)=>Add(new ScorebugElement
    {
        Name="HTML widget",
        Kind=ScorebugElementKind.Html,
        Content="<div style=\"padding:14px 22px;font:600 34px Segoe UI,Arial;color:#38D7A3;background:rgba(9,16,24,.74);border-radius:12px\">HTML</div>",
        X=420,Y=520,Width=440,Height=150,TransparentBackground=true
    });

    void AddVideo_Click(object sender,RoutedEventArgs e)
    {
        var picker=new Window{Title="Add video element",Width=380,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=new SolidColorBrush(Color.FromRgb(23,28,37)),Foreground=Brushes.White};
        var panel=new StackPanel{Margin=new Thickness(14)};
        panel.Children.Add(new TextBlock{Text="Which media source should play inside this element?",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,0,4,8)});
        var sourceNames = FeedManagerStore.Load().AllSourceNames(null, PreferencesStore.Load()).ToArray();
        var tag=new ComboBox{IsEditable=true,Text=MediaLibrary.AnyTag,ItemsSource=sourceNames.Length == 0 ? MediaLibrary.SuggestedSources.ToArray() : sourceNames,Margin=new Thickness(4)};
        panel.Children.Add(tag);
        panel.Children.Add(new TextBlock{Text="GLOBAL plays whatever clip is cued, whatever source it carries. Name a source (Ads, Highlights…) to show only that source's clips.",TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(4,6,4,0)});
        var add=new Button{Content="Add video box",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(4,12,4,0)};
        add.Click+=(_,_) => {
            var width=Math.Round(_catalog.Layout.Width*0.36); var height=Math.Round(width*9/16);
            Add(new ScorebugElement{
                Name=$"Video · {MediaLibrary.NormalizeSource(tag.Text)}",Kind=ScorebugElementKind.Video,Content="",
                MediaTag=MediaLibrary.NormalizeSource(tag.Text),
                X=Math.Round((_catalog.Layout.Width-width)/2),Y=Math.Round((_catalog.Layout.Height-height)/2),
                Width=width,Height=height,TransparentBackground=true});
            picker.DialogResult=true; picker.Close();
        };
        panel.Children.Add(add); picker.Content=panel; ThemeManager.Apply(picker,_theme); picker.ShowDialog();
    }

    static int PresetIndex(int width,int height)
    {
        var index=Array.FindIndex(ScorebugLayout.SizePresets,p=>p.Width==width&&p.Height==height);
        return index<0?0:index;
    }

    void CanvasPreset_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_canvasLoading||CanvasPreset.SelectedIndex<0)return;
        var preset=ScorebugLayout.SizePresets[CanvasPreset.SelectedIndex];
        ApplyCanvasSize(preset.Width,preset.Height);
    }

    void CanvasResize_Click(object sender,RoutedEventArgs e)
    {
        var width=int.TryParse(CanvasWidthInput.Text,out var w)?w:_catalog.Layout.Width;
        var height=int.TryParse(CanvasHeightInput.Text,out var h)?h:_catalog.Layout.Height;
        ApplyCanvasSize(width,height);
    }

    /// <summary>Changing the canvas size scales every element with it, so a 720p layout survives a move to 4K.</summary>
    void ApplyCanvasSize(int width,int height)
    {
        if(width<320||height<240)return;
        _localArtworkEdit++;
        try { _catalog.Resize(width,height,CanvasResizeItemsInput?.IsChecked!=false); }
        finally { _localArtworkEdit--; }
        SaveSelectedState();
        Render();
    }

    // ---------- undo, redo and the object clipboard ----------

    /// <summary>Starts the history at the layout that is open now.</summary>
    void ResetHistory()
    {
        _historyLayoutId=_catalog.Layout.Id;
        _historyBaseline=JsonSerializer.Serialize(_catalog.Layout);
        _undoHistory.Clear(); _redoHistory.Clear();
        UpdateHistoryButtons();
    }

    /// <summary>
    /// Every catalog save first records the snapshot that was on screen before it. The comparison
    /// drops no-op saves, and switching to another layout starts a fresh history for that layout.
    /// </summary>
    void CaptureLayoutHistory()
    {
        if(_historyApplying || _stateAutoSaving)return;
        var layout=_catalog.Layout;
        var current=JsonSerializer.Serialize(layout);
        if(!string.Equals(layout.Id,_historyLayoutId,StringComparison.OrdinalIgnoreCase))
        {
            _historyLayoutId=layout.Id; _historyBaseline=current;
            _undoHistory.Clear(); _redoHistory.Clear(); UpdateHistoryButtons();
            return;
        }
        if(string.Equals(current,_historyBaseline,StringComparison.Ordinal))return;
        _undoHistory.Add(_historyBaseline);
        if(_undoHistory.Count>100)_undoHistory.RemoveAt(0);
        _redoHistory.Clear();
        _historyBaseline=current;
        UpdateHistoryButtons();
    }

    void UpdateHistoryButtons()
    {
        if(UndoButton is not null)UndoButton.IsEnabled=_undoHistory.Count>0;
        if(RedoButton is not null)RedoButton.IsEnabled=_redoHistory.Count>0;
    }

    void Undo_Click(object sender,RoutedEventArgs e)=>Undo();
    void Redo_Click(object sender,RoutedEventArgs e)=>Redo();

    void Undo()
    {
        if(_undoHistory.Count==0){CanvasInfo.Text="nothing to undo";return;}
        var target=_undoHistory[^1];
        _undoHistory.RemoveAt(_undoHistory.Count-1);
        _redoHistory.Add(JsonSerializer.Serialize(_catalog.Layout));
        ApplyHistory(target);
        CanvasInfo.Text="undo";
    }

    void Redo()
    {
        if(_redoHistory.Count==0){CanvasInfo.Text="nothing to redo";return;}
        var target=_redoHistory[^1];
        _redoHistory.RemoveAt(_redoHistory.Count-1);
        _undoHistory.Add(JsonSerializer.Serialize(_catalog.Layout));
        ApplyHistory(target);
        CanvasInfo.Text="redo";
    }

    /// <summary>Restores one snapshot without recording the restore itself as another edit.</summary>
    void ApplyHistory(string snapshot)
    {
        var restored=JsonSerializer.Deserialize<ScorebugLayout>(snapshot);
        if(restored is null)return;
        _historyApplying=true; _skipRebuild=true; _localArtworkEdit++;
        try
        {
            _catalog.Update(layout=>CopyLayout(layout,restored));
            _historyLayoutId=_catalog.Layout.Id;
            _historyBaseline=JsonSerializer.Serialize(_catalog.Layout);
        }
        finally { _localArtworkEdit--; _skipRebuild=false; _historyApplying=false; }
        Render(); LoadProperties(); UpdateHistoryButtons();
    }

    /// <summary>Copies every writable layout property except its identity.</summary>
    static void CopyLayout(ScorebugLayout target,ScorebugLayout source)
    {
        foreach(var property in typeof(ScorebugLayout).GetProperties(BindingFlags.Public|BindingFlags.Instance))
        {
            if(!property.CanRead||!property.CanWrite||property.Name==nameof(ScorebugLayout.Id))continue;
            property.SetValue(target,property.GetValue(source));
        }
    }

    /// <summary>Copies the selected elements into the studio clipboard.</summary>
    void CopySelection()
    {
        var ids=TargetIds();
        if(ids.Length==0){CanvasInfo.Text="nothing selected to copy";return;}
        _clipboardElements.Clear();
        foreach(var id in ids)
        {
            var item=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==id);
            if(item is not null)_clipboardElements.Add(CloneElement(item));
        }
        _pasteCount=0;
        CanvasInfo.Text=_clipboardElements.Count==1?"element copied":$"{_clipboardElements.Count} elements copied";
    }

    /// <summary>Pastes independent copies, nudged clear of the originals so they are easy to grab.</summary>
    void PasteSelection()
    {
        if(_clipboardElements.Count==0){CanvasInfo.Text="nothing on the clipboard";return;}
        _pasteCount++;
        var offset=20*_pasteCount;
        var pastedIds=new List<string>();
        // A pasted group is a new group, not a second handle on the original: sharing a GroupId
        // would make selecting the copy drag the source artwork with it.
        var groups=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        EditLayout(layout=>
        {
            foreach(var source in _clipboardElements)
            {
                var copy=CloneElement(source);
                copy.Id=Guid.NewGuid().ToString("N");
                copy.LinkId=null;
                // Any item can be copied, including one locked into finished artwork. The copy is
                // editable so it can actually be placed.
                copy.Locked=false;
                string Remap(string? id)
                {
                    id=(id??"").Trim();
                    if(id.Length==0)return "";
                    if(!groups.TryGetValue(id,out var pastedGroup))
                    {
                        pastedGroup=Guid.NewGuid().ToString("N");
                        groups[id]=pastedGroup;
                    }
                    return pastedGroup;
                }
                copy.GroupId=string.IsNullOrWhiteSpace(copy.GroupId)?null:Remap(copy.GroupId);
                copy.GroupIds=(copy.GroupIds??[]).Select(Remap).Where(id=>id.Length>0).ToList();
                copy.X=Math.Clamp(copy.X+offset,0,Math.Max(0,layout.Width-copy.Width));
                copy.Y=Math.Clamp(copy.Y+offset,0,Math.Max(0,layout.Height-copy.Height));
                layout.Elements.Add(copy);
                pastedIds.Add(copy.Id);
            }
        });
        ClearSelection();
        foreach(var id in pastedIds){_selectedIds.Add(id);_selectedId=id;}
        SyncLayersFromSelection();
        Render(); LoadProperties();
        CanvasInfo.Text=_clipboardElements.Count==1?"element pasted":$"{_clipboardElements.Count} elements pasted";
    }

    static ScorebugElement CloneElement(ScorebugElement item)=>JsonSerializer.Deserialize<ScorebugElement>(JsonSerializer.Serialize(item))!;

    // ---------- layer blending ----------

    void BuildBlendPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 2, 0, 8) };
        panel.Children.Add(new TextBlock { Text = "LAYER BLEND", Style = (Style)FindResource("SectionTitle") });
        panel.Children.Add(new TextBlock
        {
            Text = "How this layer mixes with the board beneath it. Applies to text, shapes, logos and images; video and HTML stay normal.",
            Foreground = new SolidColorBrush(Color.FromRgb(147, 160, 178)),
            FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 10, 4)
        });
        _blendBox = new ComboBox
        {
            Margin = new Thickness(10, 0, 10, 4),
            ItemsSource = new[] { "Normal", "Multiply", "Screen", "Add", "Overlay" },
            SelectedIndex = 0
        };
        _blendBox.SelectionChanged += (_, _) =>
        {
            if(_blendSync || Selected is not { } element || _blendBox.SelectedItem is not string mode) return;
            var id = element.Id;
            EditLayout(layout =>
            {
                var target = layout.Elements.FirstOrDefault(item => item.Id == id);
                if(target is not null) target.BlendMode = mode;
            });
            RefreshAllVisuals();
            Render();
        };
        panel.Children.Add(_blendBox);
        PropertyPanel.Children.Add(panel);
    }

    void RefreshBlendPanel()
    {
        if(_blendBox is null) return;
        _blendSync = true;
        try
        {
            var mode = Selected?.BlendMode;
            _blendBox.SelectedItem = string.IsNullOrWhiteSpace(mode) ? "Normal" : mode;
            _blendBox.IsEnabled = Selected is not null;
        }
        finally { _blendSync = false; }
    }

    // ---------- per-element logic ----------

    void BuildEffectPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 2, 0, 8) };
        panel.Children.Add(new TextBlock { Text = "EFFECTS BANK", Style = (Style)FindResource("SectionTitle") });
        panel.Children.Add(new TextBlock
        {
            Text = "A real-time effect on this layer. Blur and glow render on the studio and every audience output.",
            Foreground = new SolidColorBrush(Color.FromRgb(147, 160, 178)),
            FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 10, 4)
        });
        _effectBox = new ComboBox
        {
            Margin = new Thickness(10, 0, 10, 4),
            ItemsSource = new[] { "None", "Blur", "Glow" },
            SelectedIndex = 0
        };
        _effectBox.SelectionChanged += (_, _) =>
        {
            if (_effectSync || Selected is not { } element || _effectBox.SelectedItem is not string name) return;
            var kind = name switch { "Blur" => LayerEffectKind.Blur, "Glow" => LayerEffectKind.Glow, _ => LayerEffectKind.None };
            var id = element.Id;
            EditLayout(layout =>
            {
                var target = layout.Elements.FirstOrDefault(item => item.Id == id);
                if (target is not null) target.Effect = kind;
            });
            RefreshAllVisuals();
            Render();
        };
        panel.Children.Add(_effectBox);
        _effectReadout = new TextBlock
        {
            Text = "50%", Foreground = new SolidColorBrush(Color.FromRgb(147, 160, 178)), FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 0, 10, 0)
        };
        panel.Children.Add(_effectReadout);
        _effectAmount = new Slider
        {
            Minimum = 0, Maximum = 100, Value = 50, Margin = new Thickness(10, 0, 10, 4),
            ToolTip = "How strong the effect is on this layer"
        };
        _effectAmount.ValueChanged += (_, _) =>
        {
            if (_effectSync || Selected is not { } element) return;
            var id = element.Id;
            var amount = _effectAmount.Value / 100.0;
            if (_effectReadout is not null) _effectReadout.Text = $"{_effectAmount.Value:0}%";
            EditLayout(layout =>
            {
                var target = layout.Elements.FirstOrDefault(item => item.Id == id);
                if (target is not null) target.EffectAmount = amount;
            });
            RefreshAllVisuals();
            Render();
        };
        panel.Children.Add(_effectAmount);
        PropertyPanel.Children.Add(panel);
    }

    void RefreshEffectPanel()
    {
        if (_effectBox is null || _effectAmount is null) return;
        _effectSync = true;
        try
        {
            var effect = Selected?.Effect ?? LayerEffectKind.None;
            _effectBox.SelectedItem = effect switch
            {
                LayerEffectKind.Blur => "Blur",
                LayerEffectKind.Glow => "Glow",
                _ => "None"
            };
            _effectAmount.Value = Math.Clamp((Selected?.EffectAmount ?? 0.5) * 100, 0, 100);
            _effectBox.IsEnabled = Selected is not null;
            _effectAmount.IsEnabled = Selected is not null && effect != LayerEffectKind.None;
            if (_effectReadout is not null) _effectReadout.Text = $"{_effectAmount.Value:0}%";
        }
        finally { _effectSync = false; }
    }

    void BuildLogicPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 12) };
        panel.Children.Add(new TextBlock { Text = "LOGIC", Style = (Style)FindResource("SectionTitle") });
        panel.Children.Add(new TextBlock
        {
            Text = "While every condition matches, the enter action runs. When it stops matching, the exit action runs once. Pulse, Flash and Shake loop only while matched.",
            Foreground = new SolidColorBrush(Color.FromRgb(147, 160, 178)),
            FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 10, 6)
        });
        _logicList = new ListBox
        {
            Height = 112, Margin = new Thickness(10, 0, 10, 4),
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x15, 0x1D)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF7, 0xFB)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x3B, 0x4A))
        };
        _logicList.PreviewMouseWheel += (_, args) => ScrollNestedList(_logicList, args);
        panel.Children.Add(_logicList);
        // The picker prints the operator label ("Play Clock"), not the enum name ("PlayClock").
        _logicField = Choice(AutomationRules.Fields.Select(field =>
            (object)new LogicFieldChoice(field.Field, field.Label)).ToArray());
        _logicOperator = Choice(Enum.GetValues<AutomationOperator>()
            .Select(op => (object)new LogicOperatorChoice(op, AutomationRules.OperatorLabel(op))).ToArray());
        _logicValue = new TextBox { Margin = new Thickness(10, 0, 10, 4), MinHeight = 28, Padding = new Thickness(8, 4, 8, 4) };
        _logicEnter = Choice(Enum.GetValues<ElementLogicAction>()
            .Select(action => (object)new LogicActionChoice(action, LogicActionLabel(action))).ToArray());
        _logicExit = Choice(Enum.GetValues<ElementLogicAction>()
            .Select(action => (object)new LogicActionChoice(action, LogicActionLabel(action))).ToArray());
        panel.Children.Add(Label("Condition field"));
        panel.Children.Add(_logicField);
        panel.Children.Add(Label("Operator"));
        panel.Children.Add(_logicOperator);
        panel.Children.Add(Label("Value"));
        panel.Children.Add(_logicValue);
        panel.Children.Add(Label("While matched"));
        panel.Children.Add(_logicEnter);
        panel.Children.Add(Label("When cleared"));
        panel.Children.Add(_logicExit);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 4, 10, 0) };
        var add = new Button { Content = "Add rule", Padding = new Thickness(12, 5, 12, 5), FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
        add.Click += (_, _) => AddLogicRule();
        var remove = new Button { Content = "Remove rule", Padding = new Thickness(12, 5, 12, 5), FontSize = 11 };
        remove.Click += (_, _) => RemoveLogicRule();
        buttons.Children.Add(add);
        buttons.Children.Add(remove);
        panel.Children.Add(buttons);
        PropertyPanel.Children.Add(panel);
    }

    ComboBox Choice(IEnumerable<object> values)
    {
        var list = values.ToArray();
        return new ComboBox
        {
            Margin = new Thickness(10, 0, 10, 4),
            ItemsSource = list,
            SelectedIndex = list.Length > 0 ? 0 : -1
        };
    }

    TextBlock Label(string text) => new()
    {
        Text = text, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(124, 138, 156)),
        Margin = new Thickness(10, 4, 0, 2)
    };

    static string DescribeRule(ElementLogicRule rule)
    {
        var condition = rule.Conditions.Count == 0 ? "no condition" : string.Join(" and ", rule.Conditions.Select(c =>
            AutomationRules.IsTextField(c.Field)
                ? $"{AutomationRules.FieldLabel(c.Field)} {AutomationRules.OperatorLabel(c.Operator)} {c.Text}"
                : $"{AutomationRules.FieldLabel(c.Field)} {AutomationRules.OperatorLabel(c.Operator)} {c.Value:0.##}"));
        var label = string.IsNullOrWhiteSpace(rule.Label) ? "" : $"{rule.Label}: ";
        return $"{label}{condition} → {LogicActionLabel(rule.Enter)}, then {LogicActionLabel(rule.Exit)}";
    }

    static string LogicActionLabel(ElementLogicAction action) => action switch
    {
        ElementLogicAction.None => "None",
        ElementLogicAction.Show => "Show",
        ElementLogicAction.Hide => "Hide",
        ElementLogicAction.Pulse => "Pulse",
        ElementLogicAction.Flash => "Flash",
        ElementLogicAction.Shake => "Shake (while matched)",
        _ => action.ToString()
    };

    /// <summary>Wheel over a short rule list moves the property page instead of stopping dead.</summary>
    static void ScrollNestedList(ListBox list, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var own = Descendants<ScrollViewer>(list).FirstOrDefault();
        if (own is not null && own.ScrollableHeight > 0.5) return;
        for (var parent = VisualTreeHelper.GetParent(list); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer scroller || scroller.ScrollableHeight <= 0.5) continue;
            e.Handled = true;
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta / 3.0);
            return;
        }
    }

    void RefreshLogicPanel()
    {
        if (_logicList is null) return;
        var element = Selected;
        _logicList.ItemsSource = element?.Logic.Select(DescribeRule).ToArray() ?? [];
        _logicList.IsEnabled = element is not null;
        _logicList.SelectedIndex = element?.Logic.Count > 0 ? 0 : -1;
    }

    void AddLogicRule()
    {
        if (Selected is not { } element) return;
        if (_logicField?.SelectedItem is not LogicFieldChoice fieldChoice
            || _logicOperator?.SelectedItem is not LogicOperatorChoice operatorChoice) return;
        var field = fieldChoice.Field;
        var op = operatorChoice.Operator;
        var condition = new AutomationCondition { Field = field, Operator = op };
        var text = (_logicValue?.Text ?? "").Trim();
        if (AutomationRules.IsTextField(field)) condition.Text = text;
        else if (double.TryParse(text, out var number)) condition.Value = number;
        var rule = new ElementLogicRule
        {
            Conditions = [condition],
            Enter = _logicEnter?.SelectedItem is LogicActionChoice enter ? enter.Action : ElementLogicAction.Pulse,
            Exit = _logicExit?.SelectedItem is LogicActionChoice exit ? exit.Action : ElementLogicAction.None
        };
        var id = element.Id;
        EditLayout(layout => layout.Elements.FirstOrDefault(item => item.Id == id)?.Logic.Add(rule));
        RefreshLogicPanel();
        RefreshAllVisuals();
      }

    void RemoveLogicRule()
    {
        if (Selected is not { } element || _logicList?.SelectedIndex is not int index || index < 0) return;
        var id = element.Id;
        EditLayout(layout =>
        {
            var target = layout.Elements.FirstOrDefault(item => item.Id == id);
            if (target is not null && index < target.Logic.Count) target.Logic.RemoveAt(index);
        });
        RefreshLogicPanel();
        RefreshAllVisuals();
    }

    void Add(ScorebugElement item)
    {
        EditLayout(layout=>layout.Elements.Add(item));
        ClearSelection();
        _selectedIds.Add(item.Id);
        _selectedId=item.Id;
        Render();
    }

    /// <summary>
    /// Copies elements from another layout into this one. Each copy gets a new identity and is
    /// nudged clear of the original position, so a score bar built once can be reused everywhere
    /// instead of rebuilding a dozen near-identical layouts.
    /// </summary>
    void AddMany(IEnumerable<ScorebugElement> items)
    {
        var source=items.ToArray();
        if(source.Length==0)return;
        EditLayout(layout=>
        {
            foreach(var item in source)
            {
                var copy=JsonSerializer.Deserialize<ScorebugElement>(JsonSerializer.Serialize(item))!;
                copy.Id=Guid.NewGuid().ToString("N");
                // The original and its copy become one part: move or restyle either and the
                // other follows, on any layout. Break the link in the properties to split them.
                LinkCopies(item,copy);
                var original=_catalog.Displays.SelectMany(d=>d.Layouts).SelectMany(l=>l.Elements)
                    .FirstOrDefault(x=>string.Equals(x.Id,item.Id,StringComparison.OrdinalIgnoreCase));
                if(original is not null)original.LinkId=item.LinkId;
                copy.Width=Math.Clamp(copy.Width,24,layout.Width);
                copy.Height=Math.Clamp(copy.Height,24,layout.Height);
                copy.X=Math.Clamp(copy.X+24,0,Math.Max(0,layout.Width-copy.Width));
                copy.Y=Math.Clamp(copy.Y+24,0,Math.Max(0,layout.Height-copy.Height));
                layout.Elements.Add(copy);
            }
        });
        ClearSelection();
        foreach(var element in _catalog.Layout.Elements.TakeLast(source.Length))
        {
            _selectedIds.Add(element.Id);
            _selectedId=element.Id;
        }
        Render();
    }

    /// <summary>Pick another layout, tick the parts worth reusing, and they land on this canvas.</summary>
    void ImportParts_Click(object sender,RoutedEventArgs e)
    {
        var current=_catalog.Layout;
        var sources=_catalog.Displays
            .SelectMany(display=>display.Layouts.Select(layout=>(Display:display.Name,Layout:layout)))
            .Where(entry=>!ReferenceEquals(entry.Layout,current)&&entry.Layout.Elements.Count>0)
            .ToArray();
        if(sources.Length==0)
        {
            NoticeWindow.Tell(this,"NOTHING TO COPY YET","This game has one layout, and it has no artwork to borrow from another. Add elements to this layout, or start a second layout, and its parts appear here.");
            return;
        }
        var dialog=new Window
        {
            Title="Add parts from another layout",Width=560,Height=560,MinWidth=460,MinHeight=420,
            Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=new SolidColorBrush(Color.FromRgb(0x17,0x1C,0x25)),Foreground=Brushes.White,
            FontFamily=new FontFamily("Segoe UI")
        };
        var panel=new DockPanel{Margin=new Thickness(14)};
        var intro=new TextBlock
        {
            Text="Copy artwork from any layout in this game. The copies are independent — editing them here never touches the layout they came from.",
            TextWrapping=TextWrapping.Wrap,FontSize=11,Opacity=0.75,Margin=new Thickness(2,0,2,8)
        };
        var sourceBox=new ComboBox{ItemsSource=sources.Select(s=>$"{s.Display}  ·  {s.Layout.Name}").ToArray(),SelectedIndex=0,Margin=new Thickness(0,0,0,8)};
        var list=new ListBox{SelectionMode=SelectionMode.Extended,Margin=new Thickness(0,0,0,8)};
        var count=new TextBlock{FontSize=11,Opacity=0.6,Margin=new Thickness(2,0,2,0)};
        void Fill()
        {
            var chosen=sources[Math.Max(0,sourceBox.SelectedIndex)];
            list.ItemsSource=chosen.Layout.Elements.AsEnumerable().Reverse().Select(item=>new PartItem(item,$"{KindName(item)} · {item.Name}")).ToArray();
            count.Text=$"{chosen.Layout.Elements.Count} part{(chosen.Layout.Elements.Count==1?"":"s")} in {chosen.Layout.Name}. Ctrl-click to pick several.";
        }
        sourceBox.SelectionChanged+=(_,_)=>Fill();
        Fill();
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content="Cancel",MinWidth=90,Margin=new Thickness(4,0,0,0)};
        cancel.Click+=(_,_)=>dialog.Close();
        var add=new Button{Content="Add selected parts",IsDefault=true,MinWidth=150,Margin=new Thickness(6,0,0,0),Background=new SolidColorBrush(Color.FromRgb(0x0B,0x6B,0x50)),BorderBrush=new SolidColorBrush(Color.FromRgb(0x14,0xA6,0x7C)),Foreground=Brushes.White};
        ThemeManager.SetSkipTheme(add,true);
        add.Click+=(_,_)=>
        {
            if(list.SelectedItems.Count==0)return;
            AddMany(list.SelectedItems.Cast<PartItem>().Select(part=>part.Element));
            dialog.DialogResult=true;
            dialog.Close();
        };
        actions.Children.Add(cancel);
        actions.Children.Add(add);
        DockPanel.SetDock(intro,Dock.Top);
        DockPanel.SetDock(sourceBox,Dock.Top);
        DockPanel.SetDock(actions,Dock.Bottom);
        DockPanel.SetDock(count,Dock.Bottom);
        panel.Children.Add(intro);
        panel.Children.Add(sourceBox);
        panel.Children.Add(actions);
        panel.Children.Add(count);
        panel.Children.Add(list);
        dialog.Content=panel;
        ThemeManager.Apply(dialog,_theme);
        dialog.ShowDialog();
    }

    static string KindName(ScorebugElement item)=>item.Kind switch
    {
        ScorebugElementKind.Logo=>"Logo",
        ScorebugElementKind.Shape=>"Shape",
        ScorebugElementKind.Video=>"Video",
        ScorebugElementKind.Layout=>"Live layout",
        _=>"Text"
    };

    sealed record PartItem(ScorebugElement Element,string Text){ public override string ToString()=>Text; }

    /// <summary>Deletes every selected object at once — the Remove button and the Delete key.</summary>
    void RemoveSelected()
    {
        if(_selectedIds.Count==0)return;
        var ids=_selectedIds.ToArray();
        ClearSelection();
        EditLayout(layout=>layout.Elements.RemoveAll(x=>ids.Contains(x.Id)));
        Render();
    }

    void Remove_Click(object sender,RoutedEventArgs e) => RemoveSelected();

    // ---------- this window's own shortcuts ----------

    /// <summary>Opens the shortcut editor on this window's list, so Undo or Delete can be rebound
    /// for the studio without touching the console's keys.</summary>
    void StudioKeybinds_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new KeybindsWindow(_keybinds,windowScope:WindowKeys.DisplayStudio,theme:_theme){Owner=this};
        if(dialog.ShowDialog()!=true)return;
        _keybinds=dialog.Result;
        KeybindStore.Save(_keybinds);
        CanvasInfo.Text="shortcuts saved for Display Studio";
    }

    /// <summary>
    /// Runs one of the Display Studio bindings. The list lives in keybinds.json under the studio's
    /// own scope, so rebinding Undo here never changes Undo in another window.
    /// </summary>
    bool RunStudioShortcut(KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        var action=KeybindStore.Match(KeybindStore.Current,WindowKeys.DisplayStudio,key,Keyboard.Modifiers);
        if(action is null)return false;
        switch(action)
        {
            case "studio.undo": Undo(); break;
            case "studio.redo": Redo(); break;
            case "studio.delete":
                if(_selectedIds.Count==0)return false;
                RemoveSelected();
                break;
            case "studio.copy": CopySelection(); break;
            case "studio.paste": PasteSelection(); break;
            case "studio.selectall": SelectAllLayers(); break;
            case "studio.grid": ToggleCanvasGrid(); break;
            case "studio.front": MoveSelectedLayer(1); break;
            case "studio.back": MoveSelectedLayer(-1); break;
            default: return false;
        }
        e.Handled=true;
        return true;
    }

    /// <summary>Selects every unlocked layer, the way Ctrl+A is expected to work in an editor.</summary>
    void SelectAllLayers()
    {
        var ids=_catalog.Layout.Elements.Where(item=>!item.Locked).Select(item=>item.Id).ToArray();
        if(ids.Length==0)return;
        _selectedIds.Clear();
        _selectedIds.AddRange(ids);
        _selectedId=ids[^1];
        SyncLayersFromSelection();
        RefreshAllVisuals();
        LoadProperties();
        CanvasInfo.Text=ids.Length==1?"1 layer selected":$"{ids.Length} layers selected";
    }

    void ToggleCanvasGrid()
    {
        CanvasGridInput.IsChecked=CanvasGridInput.IsChecked!=true;
        CanvasGrid_Changed(CanvasGridInput,new RoutedEventArgs());
    }

    /// <summary>Clicking the artwork hands the keyboard back to the canvas, so Delete and Ctrl+Z
    /// act on the artwork instead of resuming in whatever property field was focused last.</summary>
    void CanvasFrame_PreviewMouseDown(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left)return;
        // The downscale preview's own preset and dimension boxes live over the canvas; clicking
        // them must not clear focus from the field the operator is typing in.
        if(DownscalePreviewPanel is not null&&DownscalePreviewPanel.IsMouseOver)return;
        if(Keyboard.FocusedElement is TextBox)Keyboard.ClearFocus();
    }

    /// <summary>Leaves this copy alone from now on; its linked siblings keep following each other.</summary>
    void BreakLink_Click(object sender,RoutedEventArgs e)
    {
        var item=Selected;
        if(item is null||string.IsNullOrWhiteSpace(item.LinkId))return;
        var id=item.Id;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(x=>x.Id==id);
            if(target is not null)target.LinkId=null;
        });
        LoadProperties();
    }

    void Element_MouseDown(object sender,MouseButtonEventArgs e)
    {
        if(_resizing||sender is not Border host||host.Tag is not ScorebugElement item)return;
        // Clicking the artwork takes focus out of a property field. Without this, Ctrl+C after a
        // click copied the text still focused in the property panel instead of the selected item.
        ReleaseFocus();
        FlushPendingPropertyEdit();
        // The click belongs to the artwork from here on: the window keeps the keyboard so Delete,
        // Ctrl+Z and the arrow keys act on the layer that was just picked on the canvas.
        Focus();
        var ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
        var shift=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
        // A click anywhere inside an already-selected box belongs to that box, even when a larger
        // element sits behind it: grabbing a selected label must never switch to the plate around
        // it. The slack covers the selection border and the resize handle sitting on the edge.
        var point=e.GetPosition(DesignCanvas);
        if(!ctrl&&!shift&&!_selectedIds.Contains(item.Id)&&_selectedIds.Count>0)
        {
            var hit=_catalog.Layout.Elements.FirstOrDefault(x=>_selectedIds.Contains(x.Id)&&Encloses(x,point,6));
            if(hit is not null&&_visuals.TryGetValue(hit.Id,out var selectedVisual))
            {
                item=hit;
                host=selectedVisual.Host;
            }
        }
        var id=item.Id;
        // A locked element is never selected, so it can never be dragged, resized or deleted.
        if(item.Locked)return;
        // Clicking one member of a group grabs the whole group.
        var group=ExpandGroups([id]).ToArray();
        if(group.Length==0)return;
        if(ctrl||shift)
        {
            // Ctrl-click adds this object to the selection, or takes it back out again; Shift-click
            // only ever adds, so a whole group can be gathered one object at a time.
            if(ctrl&&group.All(member=>_selectedIds.Contains(member)))
            {
                foreach(var member in group)_selectedIds.Remove(member);
                if(_selectedId is not null&&group.Contains(_selectedId))_selectedId=_selectedIds.LastOrDefault();
            }
            else
            {
                foreach(var member in group)
                    if(!_selectedIds.Contains(member))_selectedIds.Add(member);
                _selectedId=id;
            }
        }
        else if(group.Any(member=>!_selectedIds.Contains(member)))
        {
            _selectedIds.Clear();
            _selectedIds.AddRange(group);
            _selectedId=id;
        }
        else _selectedId=id; // dragging one of several keeps the whole group together
        SyncLayersFromSelection();
        RefreshAllVisuals();
        LoadProperties();
        if(_selectedIds.Count==0||_selectedId!=id)return;
        _dragElement=item;
        _dragStarted=false;
        _dragStartPoint=e.GetPosition(DesignCanvas);
        _dragOrigins.Clear();
        foreach(var selectedId in _selectedIds)
        {
            var element=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==selectedId);
            if(element is not null)_dragOrigins[selectedId]=(element.X,element.Y);
        }
        host.CaptureMouse();
        e.Handled=true;
    }

    static bool Encloses(ScorebugElement element,Point point,double slack=0) =>
        point.X>=element.X-slack&&point.X<=element.X+element.Width+slack
        &&point.Y>=element.Y-slack&&point.Y<=element.Y+element.Height+slack;

    void Element_MouseMove(object sender,MouseEventArgs e)
    {
        if(_resizing||_dragElement is null||e.LeftButton!=MouseButtonState.Pressed)return;
        var p=e.GetPosition(DesignCanvas);
        var dx=p.X-_dragStartPoint.X;
        var dy=p.Y-_dragStartPoint.Y;
        // A click on an off-grid item may jitter a little. Only a real drag starts moving and
        // snapping; selection alone never changes its position.
        if(!_dragStarted)
        {
            var threshold=Math.Max(2,4/Math.Max(0.05,_canvasFit*_canvasZoom));
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))<threshold)return;
            _dragStarted=true;
        }
        // The whole selection moves by the same offset, each box still kept inside the artwork.
        foreach(var (selectedId,origin) in _dragOrigins)
        {
            var element=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==selectedId);
            if(element is null)continue;
            var x=origin.X+dx; var y=origin.Y+dy;
            if(_gridSnap){x=SnapX(x);y=SnapY(y);}
            x=Math.Clamp(x,0,Math.Max(0,_catalog.Layout.Width-element.Width));
            y=Math.Clamp(y,0,Math.Max(0,_catalog.Layout.Height-element.Height));
            element.X=x; element.Y=y;
            if(_visuals.TryGetValue(selectedId,out var visual)){Canvas.SetLeft(visual.Host,x);Canvas.SetTop(visual.Host,y);}
        }
        UpdateGroupSelectionAdorners();
        if(_dragElement is { } primary&&!string.IsNullOrEmpty(primary.Id))
        {
            var current=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==primary.Id);
            if(current is not null&&!_loading){_loading=true;XInput.Text=current.X.ToString("0");YInput.Text=current.Y.ToString("0");_loading=false;}
        }
        PushLivePreview(refreshVisuals:false);
    }

    void Element_MouseUp(object sender,MouseButtonEventArgs e)
    {
        if(_resizing)return;
        if(sender is Border host)host.ReleaseMouseCapture();
        SaveDrag();
        e.Handled=true;
    }

    /// <summary>Writes every dragged object's new position in one catalog edit.</summary>
    void SaveDrag()
    {
        if(_dragElement is null)return;
        var dragged=_dragStarted;
        _dragElement=null;
        _dragStarted=false;
        var moved=_catalog.Layout.Elements
            .Where(x=>_dragOrigins.ContainsKey(x.Id))
            .ToDictionary(x=>x.Id,x=>(x.X,x.Y));
        _dragOrigins.Clear();
        if(!dragged||moved.Count==0)return;
        EditLayout(layout=>
        {
            foreach(var (id,position) in moved)
            {
                var target=layout.Elements.FirstOrDefault(z=>z.Id==id);
                if(target is not null){target.X=position.X;target.Y=position.Y;_catalog.PropagateLink(target);}
            }
        });
    }

    void Canvas_MouseMove(object sender,MouseEventArgs e) { }

    void Canvas_MouseUp(object sender,MouseButtonEventArgs e)
    {
        if(_resizing)return;
        SaveDrag();
    }

    void Resize_MouseDown(object sender,MouseButtonEventArgs e)
    {
        if(sender is not Border handle||handle.Tag is not ScorebugElement item)return;
        // Nothing queued in the property panel may land while a corner is under the mouse.
        _propertySave.Stop(); _resizeSettling=false;
        // The handle belongs to the primary item or to the group frame. Either way the gesture
        // uses the whole selection, but only a group scales every item around the outer box.
        if(!_selectedIds.Contains(item.Id))
        {
            _selectedIds.Clear(); _selectedIds.Add(item.Id);
        }
        _selectedId=item.Id;
        _dragElement=item; _resizing=true;
        _groupResize=_selectedIds.Count>1;
        SyncLayersFromSelection();
        RefreshAllVisuals();
        LoadProperties();
        var origin=e.GetPosition(DesignCanvas);
        _resizeStartX=origin.X; _resizeStartY=origin.Y;
        if(_groupResize)
        {
            _resizeGroupBounds=SelectionBounds();
            _resizeStartWidth=_resizeGroupBounds.Width;
            _resizeStartHeight=_resizeGroupBounds.Height;
        }
        else
        {
            _resizeGroupBounds=new Rect(item.X,item.Y,item.Width,item.Height);
            _resizeStartWidth=item.Width; _resizeStartHeight=item.Height;
        }
        _resizeOrigins.Clear();
        foreach(var id in _selectedIds)
        {
            var target=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==id);
            if(target is not null)_resizeOrigins[id]=(target.X,target.Y,target.Width,target.Height,target.FontSize,target.TextScaleX,target.TextScaleY);
        }
        handle.CaptureMouse();
        e.Handled=true;
    }

    void Resize_MouseMove(object sender,MouseEventArgs e)
    {
        if(_dragElement is null||!_resizing||e.LeftButton!=MouseButtonState.Pressed)return;
        var p=e.GetPosition(DesignCanvas);
        var left=_groupResize?_resizeGroupBounds.Left:_dragElement.X;
        var top=_groupResize?_resizeGroupBounds.Top:_dragElement.Y;
        var maxWidth=Math.Max(24,_catalog.Layout.Width-left);
        var maxHeight=Math.Max(24,_catalog.Layout.Height-top);
        var width=Math.Clamp(_resizeStartWidth+(p.X-_resizeStartX),24,maxWidth);
        var height=Math.Clamp(_resizeStartHeight+(p.Y-_resizeStartY),24,maxHeight);
        if(_gridSnap){width=Math.Clamp(SnapX(width),24,maxWidth);height=Math.Clamp(SnapY(height),24,maxHeight);}
        var ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
        var shift=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
        var alt=(Keyboard.Modifiers&ModifierKeys.Alt)!=0;
        // A video box that preserves its aspect ratio can only be resized along one diagonal;
        // Shift asks for the same thing on any other element or on a group.
        var lockedAspect=!_groupResize&&_dragElement.PreserveVideoAspect&&_dragElement.VideoAspect>0.05
            ? _dragElement.VideoAspect
            : shift ? _resizeStartWidth/Math.Max(1,_resizeStartHeight) : 0;
        if(lockedAspect>0)
        {
            height=Math.Clamp(width/lockedAspect,24,maxHeight);
            width=Math.Clamp(height*lockedAspect,24,maxWidth);
            height=width/lockedAspect;
        }
        if(_groupResize)
        {
            // Restore every item to its origin before scaling, so repeated mouse moves do not
            // compound. The group's top-left stays put and the rest follows its relative place.
            foreach(var (id,origin) in _resizeOrigins)
            {
                var target=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==id);
                if(target is null)continue;
                target.X=origin.X; target.Y=origin.Y;
                target.Width=origin.Width; target.Height=origin.Height;
                target.FontSize=origin.FontSize;
                target.TextScaleX=origin.TextScaleX; target.TextScaleY=origin.TextScaleY;
            }
            ScaleGroupElements(
                _catalog.Layout.Elements.Where(x=>_resizeOrigins.ContainsKey(x.Id)),
                _resizeGroupBounds,
                width/_resizeStartWidth,
                height/_resizeStartHeight,
                ctrl,
                alt);
            foreach(var (id,origin) in _resizeOrigins)
            {
                var target=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==id);
                if(target is null)continue;
                if(_visuals.TryGetValue(id,out var visual))
                {
                    visual.Host.Width=target.Width; visual.Host.Height=target.Height;
                    Canvas.SetLeft(visual.Host,target.X); Canvas.SetTop(visual.Host,target.Y);
                    visual.Content.Width=double.NaN; visual.Content.Height=double.NaN;
                    ScorebugRender.ApplyToContent(visual.Content,target,_engine.State,
                        ScoreboardTemplates.Bind(target.Content,_engine.State,target.PeriodFormat,target.DownCaps,target.PlayClockColon,target.GameClockLeadingZero,target.ClockDecimals,target.RecordIncludesDivision,periodLowercase:target.PeriodLowercase,timecodeFormat:target.TimecodeFormat,gameClockFinalStyle:target.GameClockFinalStyle));
                }
            }
            UpdateGroupSelectionAdorners();
            if(ctrl)RefreshAllVisuals();
        }
        else
        {
            var deltaWidth=width-_resizeStartWidth;
            var deltaHeight=height-_resizeStartHeight;
            foreach(var (id,origin) in _resizeOrigins)
            {
                var target=_catalog.Layout.Elements.FirstOrDefault(x=>x.Id==id);
                if(target is null)continue;
                target.Width=Math.Clamp(origin.Width+deltaWidth,24,Math.Max(24,_catalog.Layout.Width-target.X));
                target.Height=Math.Clamp(origin.Height+deltaHeight,24,Math.Max(24,_catalog.Layout.Height-target.Y));
                // Text keeps its point size unless Ctrl asks the type to follow the box. Alt
                // stretches the lettering non-uniformly with the new box, so a wide/shallow box
                // can squash or widen the value like a broadcast lower-third.
                if(alt&&target.Kind==ScorebugElementKind.Text&&origin.Width>0.5&&origin.Height>0.5)
                {
                    target.TextScaleX=Math.Clamp(origin.TextScaleX*(target.Width/origin.Width),0.05,8);
                    target.TextScaleY=Math.Clamp(origin.TextScaleY*(target.Height/origin.Height),0.05,8);
                }
                else if(ctrl&&origin.Height>0.5)
                    target.FontSize=Math.Clamp(origin.FontSize*(target.Height/origin.Height),8,480);
                if(_visuals.TryGetValue(id,out var visual))
                {
                    visual.Host.Width=target.Width; visual.Host.Height=target.Height;
                    visual.Content.Width=double.NaN; visual.Content.Height=double.NaN;
                    ScorebugRender.ApplyToContent(visual.Content,target,_engine.State,
                        ScoreboardTemplates.Bind(target.Content,_engine.State,target.PeriodFormat,target.DownCaps,target.PlayClockColon,target.GameClockLeadingZero,target.ClockDecimals,target.RecordIncludesDivision,periodLowercase:target.PeriodLowercase,timecodeFormat:target.TimecodeFormat,gameClockFinalStyle:target.GameClockFinalStyle));
                }
            }
            if(ctrl)RefreshAllVisuals();
        }
        PushLivePreview();
        if(!_loading)
        {
            _loading=true;
            XInput.Text=_dragElement.X.ToString("0.##"); YInput.Text=_dragElement.Y.ToString("0.##");
            WidthInput.Text=_dragElement.Width.ToString("0.##"); HeightInput.Text=_dragElement.Height.ToString("0.##");
            FontInputSize.Text=_dragElement.FontSize.ToString("0.##");
            _loading=false;
        }
        e.Handled=true;
    }

    /// <summary>Scales every selected element around the group's top-left corner.</summary>
    static void ScaleGroupElements(IEnumerable<ScorebugElement> elements,Rect bounds,double scaleX,double scaleY,bool scaleText,bool distortText=false)
    {
        foreach(var target in elements)
        {
            target.X=bounds.Left+(target.X-bounds.Left)*scaleX;
            target.Y=bounds.Top+(target.Y-bounds.Top)*scaleY;
            target.Width=Math.Max(8,target.Width*scaleX);
            target.Height=Math.Max(8,target.Height*scaleY);
            if(scaleText)target.FontSize=Math.Clamp(target.FontSize*Math.Min(scaleX,scaleY),8,480);
            if(distortText&&target.Kind==ScorebugElementKind.Text)
            {
                target.TextScaleX=Math.Clamp(target.TextScaleX*scaleX,0.05,8);
                target.TextScaleY=Math.Clamp(target.TextScaleY*scaleY,0.05,8);
            }
        }
    }

    void Resize_MouseUp(object sender,MouseButtonEventArgs e)
    {
        if(sender is Border handle)handle.ReleaseMouseCapture();
        _propertySave.Stop(); _resizeSettling=true;
        var resized=_catalog.Layout.Elements
            .Where(x=>_resizeOrigins.ContainsKey(x.Id))
            .ToDictionary(x=>x.Id,x=>(x.X,x.Y,x.Width,x.Height,x.FontSize,x.TextScaleX,x.TextScaleY));
        _dragElement=null; _resizing=false; _groupResize=false;
        _resizeOrigins.Clear();
        if(resized.Count>0)
        {
            EditLayout(layout=>
            {
                foreach(var (id,value) in resized)
                {
                    var target=layout.Elements.FirstOrDefault(z=>z.Id==id);
                    if(target is null)continue;
                    var width=Math.Clamp(value.Width,24,layout.Width);
                    var height=Math.Clamp(value.Height,24,layout.Height);
                    target.X=Math.Clamp(value.X,0,Math.Max(0,layout.Width-width));
                    target.Y=Math.Clamp(value.Y,0,Math.Max(0,layout.Height-height));
                    target.Width=width; target.Height=height;
                    target.FontSize=Math.Clamp(value.FontSize,8,480);
                    if(target.Kind==ScorebugElementKind.Text)
                    {
                        target.TextScaleX=Math.Clamp(double.IsFinite(value.TextScaleX)&&value.TextScaleX>0?value.TextScaleX:1,0.05,8);
                        target.TextScaleY=Math.Clamp(double.IsFinite(value.TextScaleY)&&value.TextScaleY>0?value.TextScaleY:1,0.05,8);
                    }
                    _catalog.PropagateLink(target);
                }
            });
        }
        UpdateGroupSelectionAdorners();
        // Keep the panel quiet until after the catalog's rebuild and LoadProperties have run, so a
        // late save from before the drag cannot rewrite the just-scaled widths and heights.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(()=>_resizeSettling=false));
        e.Handled=true;
    }

    /// <summary>
    /// Shows an edit that is still under the mouse: the canvas re-applies its own artwork and every
    /// preview follows the new box before the operator lets go. Nothing is saved here, so an
    /// in-progress drag never records an undo point or writes the layout file.
    /// </summary>
    void PushLivePreview(bool refreshVisuals=true)
    {
        var now=_livePreviewClock.ElapsedMilliseconds;
        if(now-_lastLivePreviewMs<60)return;
        _lastLivePreviewMs=now;
        // A drag only moves boxes: their geometry is already set, so re-binding every text and
        // icon sixteen times a second is wasted work and makes placement feel heavy. A resize
        // still refreshes, because size and font have changed too.
        if(refreshVisuals)RefreshAllVisuals();
        _catalog.NotifyLivePreview();
    }

    void Layers_MouseDown(object sender,MouseButtonEventArgs e)=>_listStart=e.GetPosition(null);

    void Layers_MouseMove(object sender,MouseEventArgs e)
    {
        if(e.LeftButton!=MouseButtonState.Pressed||Layers.SelectedItem is not LayerItem item)return;
        var p=e.GetPosition(null);
        if(Math.Abs(p.X-_listStart.X)>8||Math.Abs(p.Y-_listStart.Y)>8)DragDrop.DoDragDrop(Layers,item.Element.Id,DragDropEffects.Move);
    }

    void Layers_Drop(object sender,DragEventArgs e)
    {
        if(e.Data.GetData(typeof(string)) is not string movedId)return;
        var p=e.GetPosition(Layers);
        var target=Layers.InputHitTest(p) as DependencyObject;
        while(target is not null&&target is not ListBoxItem)target=VisualTreeHelper.GetParent(target);
        if(target is not ListBoxItem row||row.Content is not LayerItem drop)return;
        var from=_catalog.Layout.Elements.FindIndex(x=>x.Id==movedId);
        var to=_catalog.Layout.Elements.FindIndex(x=>x.Id==drop.Element.Id);
        if(from<0||to<0||from==to)return;
        EditLayout(layout=>{var item=layout.Elements[from];layout.Elements.RemoveAt(from);layout.Elements.Insert(Math.Clamp(to,0,layout.Elements.Count),item);});
    }

    void IconColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(IconColorInput);
    void IconBorderColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(IconBorderColorInput);
    void IconBackgroundColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(IconBackgroundInput);
    void IconUsedColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(IconUsedColorInput);
    void ChromaKeyColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(ChromaKeyInput);

    void ChoosePresetColor(TextBox target)
    {
        // Choosing a fixed color must also switch the source to Custom: otherwise a team palette
        // slot keeps overriding the picked color and the change looks like it did nothing.
        if(target==ColorInput)ForegroundSourceInput.SelectedItem=ColorSources[0];
        else if(target==BackgroundInput)BackgroundSourceInput.SelectedItem=ColorSources[0];
        else if(target==GradientColorInput)GradientSourceInput.SelectedItem=ColorSources[0];
        else if(target==BorderColorInput)BorderSourceInput.SelectedItem=ColorSources[0];
        else if(target==IconFillInput)IconFillSourceInput.SelectedItem=ColorSources[0];
        var picked=ColorPickerWindow.Pick(this,target.Text);
        if(picked is not null){target.Text=picked;SaveProperties();RefreshAllVisuals();}
    }

    /// <summary>
    /// Shows or hides the explanatory lines in the studio. Preferences turns them off by default,
    /// because a broadcast operator who knows the room does not need a paragraph beside every panel.
    /// </summary>
    void ApplyTipVisibility(bool show)
    {
        _showHints=show;
        var visibility=show?Visibility.Visible:Visibility.Collapsed;
        // The score-animation rows are working controls, not tips; only their explanatory line
        // and the empty-state sentence follow this preference.
        ScoreAnimationEmptyText.Visibility=show&&ScoreAnimationRows.Children.Count==0?Visibility.Visible:Visibility.Collapsed;
        FrameworkElement[] tips=
        [
            HeaderHint,DisplayHintText,TransitionCaption,LinkTipText,LayersHintText,
            CanvasBackgroundHintText,PlayerDataHintText,LogoHintText,VideoTagHintText,VideoCropHintText,ChromaKeyHintText,AudioHintText,
            CanvasFitTipText,ResizeTipText,AllValuesHintText,ScoreAnimationHintText
        ];
        foreach(var tip in tips)if(tip is not null)tip.Visibility=visibility;
    }

    // ---------- the artwork backdrop ----------

    /// <summary>Puts the backdrop back to the ScorePlus navy a layout starts with.</summary>
    void CanvasBackgroundNavy_Click(object sender,RoutedEventArgs e)=>SetCanvasBackground("#FF091018");
    void CanvasBackgroundBlack_Click(object sender,RoutedEventArgs e)=>SetCanvasBackground("#FF000000");
    void CanvasBackground_Click(object sender,RoutedEventArgs e)
    {
        var picked=ColorPickerWindow.Pick(this,_catalog.Layout.Background);
        if(picked is not null)SetCanvasBackground(picked);
    }

    /// <summary>Typing a valid color repaints the backdrop as you go; half-typed hex is ignored.</summary>
    void CanvasBackgroundInput_Changed(object sender,TextChangedEventArgs e)
    {
        if(_canvasLoading)return;
        var text=CanvasBackgroundInput.Text.Trim();
        if(TryColor(text,out _))SetCanvasBackground(text);
    }

    /// <summary>Sets the backdrop on this layout only, for the studio, the preview and the audience.</summary>
    void SetCanvasBackground(string color)
    {
        if(string.Equals(_catalog.Layout.Background,color,StringComparison.OrdinalIgnoreCase))return;
        // The catalog's Changed event repaints the studio, so the backdrop appears without a reopen.
        EditLayout(layout=>layout.Background=color);
    }

    void TextColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(ColorInput);
    void BackgroundColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(BackgroundInput);
    void BorderColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(BorderColorInput);
    void GradientColor2_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(GradientColorInput);
    void IconFillColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(IconFillInput);
    void Done_Click(object sender,RoutedEventArgs e)=>Close();

    // Enter inside a property field commits that value. It must never close the studio.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Either a focused field or the field the key was raised on counts as typing, so a key
        // that tunnels in from a property box never triggers an artwork shortcut.
        var field=Keyboard.FocusedElement as TextBox??e.OriginalSource as TextBox;
        var ctrlDown=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
        var shiftDown=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
        var altDown=(Keyboard.Modifiers&ModifierKeys.Alt)!=0;
        // This window's own shortcut list runs first, so a rebind made in KEYBINDS… is what actually
        // happens here. A text field keeps its own keys; clicking the canvas takes focus out of the
        // property panel, which is what made Delete and Ctrl+Z look broken.
        if(field is null&&RunStudioShortcut(e))return;
        // Direct fallbacks for the core editing keys. They work even when a window binding is
        // missing, stale or the focus sits on a layer row, picker or button; text fields keep
        // their own copy, paste and undo.
        if(field is null&&ctrlDown&&!altDown)
        {
            if(e.Key==Key.C&&!shiftDown){CopySelection();e.Handled=true;return;}
            if(e.Key==Key.V&&!shiftDown){PasteSelection();e.Handled=true;return;}
            if(e.Key==Key.Z){if(shiftDown)Redo();else Undo();e.Handled=true;return;}
            if(e.Key==Key.Y&&!shiftDown){Redo();e.Handled=true;return;}
        }
        // A layer picked on the artwork is a real selection, so Delete must remove it even when no
        // studio binding was ever saved for this window. Clicking the canvas used to leave focus in
        // a property box, which swallowed the key.
        if(field is null&&e.Key==Key.Delete&&_selectedIds.Count>0)
        {
            RemoveSelected();
            e.Handled=true;
            return;
        }
        // Arrow keys nudge the selected items. Text fields, pickers and lists keep their own arrow
        // behaviour; a chunk is 10 px, or the grid step when snapping is on.
        if(_selectedIds.Count>0&&field is null&&Keyboard.FocusedElement is not ComboBox
            &&Keyboard.FocusedElement is not Slider&&Keyboard.FocusedElement is not ListBox
            &&Keyboard.FocusedElement is not ListBoxItem
            &&e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var chunk=(Keyboard.Modifiers&ModifierKeys.Shift)!=0?10:1;
            var dx=e.Key==Key.Left?-chunk:e.Key==Key.Right?chunk:0;
            var dy=e.Key==Key.Up?-chunk:e.Key==Key.Down?chunk:0;
            NudgeSelection(dx,dy);
            e.Handled=true;
            return;
        }
        if(e.Key==Key.Enter&&field is not null)
        {
            // The content field is multi-line: Enter is a new line there, not a commit-and-leave.
            if(field.AcceptsReturn) return;
            _propertySave.Stop(); SaveProperties(); RefreshAllVisuals();
            e.Handled=true;
            ReleaseFocus();
            return;
        }
        // Escape drops the selection, so the operator never has to click empty canvas to get out.
        // It also lets go of a property box, which is why focus is cleared first.
        if(e.Key==Key.Escape)
        {
            if(_selectedIds.Count>0)
            {
                Keyboard.ClearFocus();
                ClearSelection();
                SyncLayersFromSelection();
                RefreshAllVisuals();
                LoadProperties();
                e.Handled=true;
                return;
            }
        }
        // Copy and paste of size or placement. Ctrl+Shift carries the size, Ctrl+Alt the X, Y and
        // angle, so a matching plate or a repeated logo never has to be measured by eye.
        if(field is null&&Keyboard.FocusedElement is not TextBox&&e.Key is Key.C or Key.V)
        {
            var control=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
            var shift=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
            var alt=(Keyboard.Modifiers&ModifierKeys.Alt)!=0;
            if(control&&shift)
            {
                if(e.Key==Key.C)CopySize(); else PasteSize();
                e.Handled=true;
                return;
            }
            if(control&&alt)
            {
                if(e.Key==Key.C)CopyPlacement(); else PastePlacement();
                e.Handled=true;
                return;
            }
        }
        base.OnPreviewKeyDown(e);
    }
    protected override void OnClosed(EventArgs e)
    {
        _propertySave.Stop(); SaveProperties();
        foreach(var visual in _visuals.Values)
            if(visual.Content is ScorebugLayoutFeed feed)feed.Dispose();
        foreach(var surface in _videoSurfaces.Values) surface.Dispose();
        _videoSurfaces.Clear();
        _wallClock.Stop();
        _catalog.Changed-=Render; _catalog.Changed-=CaptureLayoutHistory; _catalog.Changed-=TrackExternalStateChange; _engine.Changed-=RefreshBoundText;
        base.OnClosed(e);
    }
    /// <summary>Moves the selected element to the front or all the way to the back.</summary>
    void MoveSelectedLayer(int delta)
    {
        if(Selected is not { } item) return;
        var from=_catalog.Layout.Elements.IndexOf(item);
        if(from<0) return;
        var to=delta>0?_catalog.Layout.Elements.Count-1:0;
        if(from==to) return;
        EditLayout(layout=>{var moved=layout.Elements[from];layout.Elements.RemoveAt(from);layout.Elements.Insert(to,moved);});
    }

    /// <summary>Rounds to the drawn grid's own column, so a drag lands on a line that is visible.</summary>
    double SnapX(double value)=>Math.Round(value/Math.Max(1,_snapX),MidpointRounding.AwayFromZero)*Math.Max(1,_snapX);
    double SnapY(double value)=>Math.Round(value/Math.Max(1,_snapY),MidpointRounding.AwayFromZero)*Math.Max(1,_snapY);

    void CopySize_Click(object sender,RoutedEventArgs e)=>CopySize();
    void PasteSize_Click(object sender,RoutedEventArgs e)=>PasteSize();
    void CopyPlacement_Click(object sender,RoutedEventArgs e)=>CopyPlacement();
    void PastePlacement_Click(object sender,RoutedEventArgs e)=>PastePlacement();
    void TextShadowColor_Click(object sender,RoutedEventArgs e)=>ChoosePresetColor(TextShadowColorInput);

    /// <summary>Remembers the width and height of the item being edited.</summary>
    void CopySize()
    {
        if(Selected is not { } item)return;
        _copiedSize=new Size(item.Width,item.Height);
        CanvasInfo.Text=$"size copied · {item.Width:0} × {item.Height:0}";
    }

    /// <summary>Gives every selected item the remembered size.</summary>
    void PasteSize()
    {
        if(_copiedSize is not { } size)return;
        var ids=TargetIds();
        if(ids.Length==0)return;
        ApplyPlacement(ids,item=>{item.Width=Math.Max(16,size.Width);item.Height=Math.Max(16,size.Height);});
        CanvasInfo.Text=$"size pasted · {size.Width:0} × {size.Height:0}";
    }

    /// <summary>Remembers where the item sits and how far it is turned.</summary>
    void CopyPlacement()
    {
        if(Selected is not { } item)return;
        _copiedPlacement=(item.X,item.Y,item.Rotation);
        CanvasInfo.Text=$"X {item.X:0} · Y {item.Y:0} · {item.Rotation:0}° copied";
    }

    /// <summary>Moves every selected item to the remembered X, Y and rotation.</summary>
    void PastePlacement()
    {
        if(_copiedPlacement is not { } placement)return;
        var ids=TargetIds();
        if(ids.Length==0)return;
        ApplyPlacement(ids,item=>{item.X=placement.X;item.Y=placement.Y;item.Rotation=placement.Rotation;});
        CanvasInfo.Text=$"X {placement.X:0} · Y {placement.Y:0} · {placement.Rotation:0}° pasted";
    }

    /// <summary>The selection, or the element being edited when nothing else is picked.</summary>
    string[] TargetIds()
    {
        if(_selectedIds.Count>0)return _selectedIds.ToArray();
        return _selectedId is { } id ? new[] { id } : Array.Empty<string>();
    }

    /// <summary>One edit across every given item, painted in place instead of rebuilding the canvas.</summary>
    void ApplyPlacement(string[] ids,Action<ScorebugElement> edit)
    {
        _propertySave.Stop();
        _skipRebuild=true;
        try
        {
            EditLayout(layout=>
            {
                foreach(var target in layout.Elements.Where(z=>ids.Contains(z.Id)))edit(target);
            });
        }
        finally { _skipRebuild=false; }
        RefreshAllVisuals();
        LoadProperties();
        Render();
    }

    void NudgeSelection(double dx,double dy)
    {
        if(_catalog.Layout is not { } layout||_dragElement is not null||_resizing)return;
        var moved=false;
        foreach(var id in _selectedIds)
        {
            var item=layout.Elements.FirstOrDefault(element=>element.Id==id);
            if(item is null||item.Locked)continue;
            var x=item.X+dx; var y=item.Y+dy;
            if(_gridSnap){x=SnapX(x);y=SnapY(y);}
            x=Math.Clamp(x,0,Math.Max(0,layout.Width-item.Width));
            y=Math.Clamp(y,0,Math.Max(0,layout.Height-item.Height));
            if(Math.Abs(x-item.X)<0.001&&Math.Abs(y-item.Y)<0.001)continue;
            item.X=x; item.Y=y;
            if(_visuals.TryGetValue(id,out var visual)){Canvas.SetLeft(visual.Host,x);Canvas.SetTop(visual.Host,y);}
            moved=true;
        }
        if(!moved)return;
        UpdateGroupSelectionAdorners();
        var primary=layout.Elements.FirstOrDefault(element=>element.Id==_selectedId);
        if(primary is not null)
        {
            _loading=true;
            XInput.Text=primary.X.ToString("0");
            YInput.Text=primary.Y.ToString("0");
            _loading=false;
        }
        // The move already changed the live boxes; one catalog save persists it and auto-saves
        // the selected state, instead of waiting on the property debounce timer.
        _propertySave.Stop();
        _skipRebuild=true;
        try { EditLayout(layout=>{ }); }
        finally { _skipRebuild=false; }
    }

    void CanvasGrid_Changed(object sender,RoutedEventArgs e)
    {
        _gridSnap=CanvasGridInput.IsChecked==true;
        RefreshCanvasGrid();
    }

    bool _canvasResizeItemsLoading;

    /// <summary>Remembers whether a canvas resize scales the items too, so the next studio opens the same way.</summary>
    void CanvasResizeItems_Changed(object sender,RoutedEventArgs e)
    {
        if(_canvasResizeItemsLoading)return;
        try
        {
            var preferences=PreferencesStore.Load();
            preferences.LayoutResizeItems=CanvasResizeItemsInput.IsChecked==true;
            PreferencesStore.Save(preferences);
        }
        catch { }
    }

    void RefreshCanvasGrid()
    {
        if(_catalog is null||GridCanvas is null)return;
        var layout=_catalog.Layout;
        GridCanvas.Width=layout.Width;
        GridCanvas.Height=layout.Height;
        // A symmetrical guide: a whole number of equal cells across and down, so the margin at the
        // right and bottom edge matches the left and top instead of the last cell ending short.
        var columns=Math.Max(1,(int)Math.Round(layout.Width/GridStep,MidpointRounding.AwayFromZero));
        var rows=Math.Max(1,(int)Math.Round(layout.Height/GridStep,MidpointRounding.AwayFromZero));
        _snapX=layout.Width/columns;
        _snapY=layout.Height/rows;
        if(!_gridSnap)
        {
            GridCanvas.Visibility=Visibility.Collapsed;
            return;
        }
        GridCanvas.Background=GridBrush(layout.Width,layout.Height,_snapX,_snapY);
        GridCanvas.Visibility=Visibility.Visible;
    }

    void DownscalePreview_Changed(object sender,RoutedEventArgs e)=>RefreshDownscalePreview();

    /// <summary>Picks a display size preset for the downscale preview and shows it.</summary>
    void DownscalePreset_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_downscaleLoading||_catalog is null)return;
        if(DownscalePresetInput?.SelectedIndex is not int index||index<0||index>=DownscalePresets.Length)return;
        var preset=DownscalePresets[index];
        _downscalePreset=preset.Key;
        if(preset.Key=="Auto")
        {
            RefreshDownscalePreview();
            return;
        }
        if(preset.Key=="Custom")
        {
            // Keep the dimensions that are already shown, so switching to Custom starts from the
            // current preset and can be nudged instead of starting from a blank box.
            if(string.IsNullOrWhiteSpace(DownscaleWidthInput?.Text))SetDownscaleBoxes(_downscaleWidth,_downscaleHeight);
            RefreshDownscalePreview();
            return;
        }
        _downscaleWidth=preset.Width;
        _downscaleHeight=preset.Height;
        SetDownscaleBoxes(preset.Width,preset.Height);
        RefreshDownscalePreview();
    }

    /// <summary>Typing an exact width or height switches the preview to Custom.</summary>
    void DownscaleSize_Changed(object sender,TextChangedEventArgs e)
    {
        if(_downscaleLoading||_catalog is null)return;
        if(_downscalePreset!="Custom")
        {
            var customIndex=Array.FindIndex(DownscalePresets,p=>p.Key=="Custom");
            if(customIndex>=0&&DownscalePresetInput is not null&&DownscalePresetInput.SelectedIndex!=customIndex)
            {
                _downscaleLoading=true;
                try { DownscalePresetInput.SelectedIndex=customIndex; }
                finally { _downscaleLoading=false; }
            }
            _downscalePreset="Custom";
        }
        RefreshDownscalePreview();
    }

    void SetDownscaleBoxes(int width,int height)
    {
        if(DownscaleWidthInput is null||DownscaleHeightInput is null)return;
        var was=_downscaleLoading; _downscaleLoading=true;
        try
        {
            if(!string.Equals(DownscaleWidthInput.Text,width.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal))
                DownscaleWidthInput.Text=width.ToString(CultureInfo.InvariantCulture);
            if(!string.Equals(DownscaleHeightInput.Text,height.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal))
                DownscaleHeightInput.Text=height.ToString(CultureInfo.InvariantCulture);
        }
        finally { _downscaleLoading=was; }
    }

    /// <summary>Shows the artwork at a chosen display size: a standard preset such as 4K, QHD or
    /// 1080p, or exact dimensions the operator typed. The preview renders the design canvas at the
    /// actual target raster (capped at 4K for memory) and draws it so resolution changes are
    /// visible: view only, never a layout change.</summary>
    void RefreshDownscalePreview()
    {
        if(DownscalePreviewPanel is null||DownscalePreviewImage is null||DownscalePreviewFrame is null)return;
        if(_catalog is null||DownscalePreviewInput?.IsChecked!=true)
        {
            if(DownscalePreviewPanel is not null)DownscalePreviewPanel.Visibility=Visibility.Collapsed;
            return;
        }
        var layout=_catalog.Layout;
        var sourceWidth=Math.Max(1,layout.Width);
        var sourceHeight=Math.Max(1,layout.Height);
        int targetWidth,targetHeight;
        string label;
        if(_downscalePreset=="Custom")
        {
            if(int.TryParse((DownscaleWidthInput?.Text??"").Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out var typedWidth)
                &&typedWidth>=32&&typedWidth<=16384) targetWidth=typedWidth; else targetWidth=Math.Max(32,_downscaleWidth);
            if(int.TryParse((DownscaleHeightInput?.Text??"").Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out var typedHeight)
                &&typedHeight>=32&&typedHeight<=16384) targetHeight=typedHeight; else targetHeight=Math.Max(32,_downscaleHeight);
            _downscaleWidth=targetWidth; _downscaleHeight=targetHeight;
            label="Custom";
        }
        else if(_downscalePreset=="Auto")
        {
            NextSmallerDownscale(sourceWidth,sourceHeight,out targetWidth,out targetHeight,out label);
            _downscaleWidth=targetWidth; _downscaleHeight=targetHeight;
            SetDownscaleBoxes(targetWidth,targetHeight);
        }
        else
        {
            var preset=DownscalePresets.FirstOrDefault(p=>p.Key==_downscalePreset)??DownscalePresets[1];
            targetWidth=preset.Width; targetHeight=preset.Height; label=preset.Key;
            _downscaleWidth=targetWidth; _downscaleHeight=targetHeight;
            SetDownscaleBoxes(targetWidth,targetHeight);
        }
        targetWidth=Math.Max(32,targetWidth); targetHeight=Math.Max(32,targetHeight);
        var percent=100.0*targetWidth/sourceWidth;
        var direction=targetWidth>sourceWidth||targetHeight>sourceHeight?"UPSCALE":"DOWNSCALE";
        DownscalePreviewLabel.Text=$"PREVIEW · {targetWidth} × {targetHeight} · {label} · {direction} · {percent:0}% of {sourceWidth} × {sourceHeight}";
        // The preview frame stays readable at every target size but still visibly scales with the
        // target resolution (4K largest through 480p smallest) and keeps the target's own shape.
        var relative=Math.Clamp(Math.Sqrt(Math.Max(1,Math.Max(targetWidth,targetHeight))/3840.0),0.4,1.0);
        var previewScale=Math.Min(288.0*relative/targetWidth,200.0*relative/targetHeight);
        DownscalePreviewFrame.Width=Math.Max(16,targetWidth*previewScale);
        DownscalePreviewFrame.Height=Math.Max(16,targetHeight*previewScale);
        // Render the current artwork at the target raster (capped at 4K for memory) with black bars
        // when the aspect differs. This works in both directions: larger targets upscale the vector
        // artwork, smaller targets really render fewer pixels.
        try
        {
            DesignCanvas.UpdateLayout();
            var renderScale=Math.Min(1.0,Math.Min(3840.0/Math.Max(1,targetWidth),2160.0/Math.Max(1,targetHeight)));
            var renderWidth=Math.Max(1,(int)Math.Round(targetWidth*renderScale));
            var renderHeight=Math.Max(1,(int)Math.Round(targetHeight*renderScale));
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black,null,new Rect(0,0,renderWidth,renderHeight));
                var fit=Math.Min(renderWidth/(double)sourceWidth,renderHeight/(double)sourceHeight);
                var artWidth=sourceWidth*fit; var artHeight=sourceHeight*fit;
                var artX=(renderWidth-artWidth)/2; var artY=(renderHeight-artHeight)/2;
                var brush=new VisualBrush(DesignCanvas)
                {
                    Stretch=Stretch.Fill,
                    Viewbox=new Rect(0,0,sourceWidth,sourceHeight),
                    ViewboxUnits=BrushMappingMode.Absolute,
                    AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top
                };
                dc.DrawRectangle(brush,null,new Rect(artX,artY,artWidth,artHeight));
            }
            var bitmap=new RenderTargetBitmap(renderWidth,renderHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            RenderOptions.SetBitmapScalingMode(DownscalePreviewImage,BitmapScalingMode.HighQuality);
            DownscalePreviewImage.Fill=new ImageBrush(bitmap){Stretch=Stretch.Fill};
        }
        catch
        {
            DownscalePreviewImage.Fill=new VisualBrush(DesignCanvas)
            {
                Stretch=Stretch.Uniform,
                AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center
            };
        }
        DownscalePreviewPanel.Visibility=Visibility.Visible;
    }

    /// <summary>The automatic preview target: the next smaller standard raster, source shape kept.</summary>
    static void NextSmallerDownscale(int sourceWidth,int sourceHeight,out int targetWidth,out int targetHeight,out string label)
    {
        var longSide=Math.Max(sourceWidth,sourceHeight);
        double targetLong=longSide>=2560?1920:longSide>=1920?1280:longSide>=1280?720:Math.Max(160,longSide/2.0);
        targetWidth=Math.Max(1,(int)Math.Round(sourceWidth*targetLong/longSide));
        targetHeight=Math.Max(1,(int)Math.Round(sourceHeight*targetLong/longSide));
        label=targetLong>=1920?"1080p":targetLong>=1280?"720p":targetLong>=720?"360p":$"{targetWidth} px";
    }

    void CanvasFrame_SizeChanged(object sender,SizeChangedEventArgs e)=>FitCanvas();

    void CanvasFrame_MouseWheel(object sender,MouseWheelEventArgs e)
    {
        if(e.Delta==0)return;
        _canvasZoom=Math.Clamp(_canvasZoom*(e.Delta>0?1.14:1/1.14),0.25,4);
        ApplyCanvasZoom();
        e.Handled=true;
    }

    void FitCanvas()
    {
        if(_catalog is null||CanvasFrame is null||CanvasFrame.ActualWidth<=1||CanvasFrame.ActualHeight<=1)return;
        var layout=_catalog.Layout;
        var availableWidth=Math.Max(1,CanvasFrame.ActualWidth-4);
        var availableHeight=Math.Max(1,CanvasFrame.ActualHeight-4);
        _canvasFit=Math.Max(0.02,Math.Min(availableWidth/Math.Max(1,layout.Width),availableHeight/Math.Max(1,layout.Height)));
        ApplyCanvasZoom();
    }

    void ApplyCanvasZoom()
    {
        if(_catalog is null||CanvasFrame is null)return;
        if(CanvasFrame.ActualWidth<=1||CanvasFrame.ActualHeight<=1){FitCanvas();return;}
        if(_canvasFit<=0)_canvasFit=1;
        var scale=Math.Max(0.02,_canvasFit*_canvasZoom);
        // A Viewbox, not a layout transform: it always paints the artwork inside its own bounds, so
        // every edge stays draggable even at 100% zoom.
        ArtworkViewbox.Width=Math.Max(1,_catalog.Layout.Width*scale);
        ArtworkViewbox.Height=Math.Max(1,_catalog.Layout.Height*scale);
        if(CanvasZoomText is not null)CanvasZoomText.Text=$"{_canvasZoom*100:0}%";
    }

    /// <summary>The studio's grid is a guide only: it is never part of the artwork or the output.</summary>
    Brush GridBrush(double width,double height,double stepX,double stepY)
    {
        width=Math.Max(1,width); height=Math.Max(1,height);
        stepX=Math.Max(4,stepX); stepY=Math.Max(4,stepY);
        var group=new DrawingGroup();
        var minor=new GeometryGroup();
        var major=new GeometryGroup();
        // Every fifth line is the heavier one, which keeps the guide readable without a ruler.
        var column=0;
        for(var x=stepX;x<width-0.5;x+=stepX)
            ((++column%5)==0?major:minor).Children.Add(new LineGeometry(new Point(x,0),new Point(x,height)));
        var row=0;
        for(var y=stepY;y<height-0.5;y+=stepY)
            ((++row%5)==0?major:minor).Children.Add(new LineGeometry(new Point(0,y),new Point(width,y)));
        group.Children.Add(new GeometryDrawing(null,new Pen(new SolidColorBrush(Color.FromArgb(0x45,0x38,0xD7,0xA3)),1),minor));
        group.Children.Add(new GeometryDrawing(null,new Pen(new SolidColorBrush(Color.FromArgb(0x85,0x38,0xD7,0xA3)),1),major));
        // White center cross: one vertical and one horizontal line meet at the exact canvas center
        // so placement and symmetry are obvious. Guides only; never part of the artwork or output.
        var center=new GeometryGroup();
        center.Children.Add(new LineGeometry(new Point(width/2,0),new Point(width/2,height)));
        center.Children.Add(new LineGeometry(new Point(0,height/2),new Point(width,height/2)));
        group.Children.Add(new GeometryDrawing(null,new Pen(new SolidColorBrush(Color.FromArgb(0xD8,0xFF,0xFF,0xFF)),1.5),center));
        group.Freeze();
        return new DrawingBrush(group)
        {
            Viewbox=new Rect(0,0,width,height),Viewport=new Rect(0,0,width,height),
            ViewboxUnits=BrushMappingMode.Absolute,ViewportUnits=BrushMappingMode.Absolute,
            Stretch=Stretch.Fill,TileMode=TileMode.None
        };
    }

    void OpaqueBackdrop_Click(object sender,RoutedEventArgs e)
    {
        if(Selected is not { } chosen)return;
        EditLayout(layout=>
        {
            var target=layout.Elements.FirstOrDefault(item=>item.Id==chosen.Id);
            if(target is null)return;
            target.TransparentBackground=false;
            target.Opacity=1;
            target.BackgroundOpacity=1;
            target.Background=Opaque(target.Background);
            target.BackgroundColor2=Opaque(target.BackgroundColor2);
            target.X=0;target.Y=0;target.Width=layout.Width;target.Height=layout.Height;
            layout.Elements.Remove(target);
            layout.Elements.Insert(0,target);
        });
        Render();
        LoadProperties();
    }

    static string Opaque(string value)=>TryColor(value,out var color)
        ? $"#FF{color.R:X2}{color.G:X2}{color.B:X2}"
        : "#FF000000";

    void LayerFront_Click(object sender,RoutedEventArgs e)=>MoveSelectedLayer(1);
    void LayerBack_Click(object sender,RoutedEventArgs e)=>MoveSelectedLayer(-1);
    void LayerForward_Click(object sender,RoutedEventArgs e)=>StepSelectedLayer(1);
    void LayerBackward_Click(object sender,RoutedEventArgs e)=>StepSelectedLayer(-1);

    /// <summary>Moves the selected element one place towards the front (+1) or the back (-1).</summary>
    void StepSelectedLayer(int step)
    {
        if(Selected is not { } item)return;
        var from=_catalog.Layout.Elements.IndexOf(item);
        var to=Math.Clamp(from+step,0,_catalog.Layout.Elements.Count-1);
        if(from<0||from==to)return;
        EditLayout(layout=>{var moved=layout.Elements[from];layout.Elements.RemoveAt(from);layout.Elements.Insert(to,moved);});
    }

    sealed class LayerItem : INotifyPropertyChanged
    {
        public LayerItem(ScorebugElement element)=>Element=element;
        public ScorebugElement Element { get; }
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Re-reads the element into the row. The list is not rebuilt for a property
        /// save, so without this a rename (or a visibility change) kept the old text on screen.</summary>
        public void Refresh()
        {
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Label)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Glyph)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(KindLabel)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(LockGlyph)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(LockTip)));
        }
        public string Glyph => !Element.Visible ? "○" : Element.Kind switch
        {
            ScorebugElementKind.Logo => "▣",
            ScorebugElementKind.Shape => "◼",
            ScorebugElementKind.Video => "▶",
            ScorebugElementKind.Html => "◧",
        ScorebugElementKind.Layout => "▤",
            _ => "T"
        };
        public string Label => Element.Name;
        /// <summary>The lock is always offered on the row, so a locked layer can be freed again.</summary>
        // Segoe MDL2 glyphs instead of emoji: the emoji face was wider than the row button and got
        // clipped by its own background.
        public string LockGlyph => Element.Locked ? "\uE72E" : "\uE785";
        public string LockTip => Element.Locked
            ? "Locked — click to unlock (a locked layer cannot be selected or moved)"
            : "Click to lock this layer (and its group)";
        public string KindLabel => Element.AllGroups.Count==0
            ? Element.Kind.ToString().ToUpperInvariant()
            : Element.AllGroups.Count==1
                ? $"{Element.Kind.ToString().ToUpperInvariant()} · GROUP"
                : $"{Element.Kind.ToString().ToUpperInvariant()} · {Element.AllGroups.Count} GROUPS";
    }
}
