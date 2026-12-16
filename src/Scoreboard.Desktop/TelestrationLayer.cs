using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// A transparent drawing layer a review desk or clip preview can put over its picture. It owns the
/// document, draws the marks for the current frame with <see cref="AnnotationRenderer"/>, and turns
/// pointer input into vector marks anchored to the frame that was current at pointer-down.
/// </summary>
public sealed class TelestrationLayer : Grid
{
    readonly MarkSurface _surface;
    AnnotationDocument _document = new();
    readonly List<(AnnotationDocument Document, string Action)> _undo = [];
    readonly List<(AnnotationDocument Document, string Action)> _redo = [];
    AnnotationMark? _draft;
    AnnotationMark? _lastStroke;
    Point _start;
    bool _drawing;
    int _strokeFrame;
    int _strokeCamera;
    string? _documentPath;
    bool _drawEnabled;
    int _frame;
    int _cameraIndex;
    string? _activeSetId;
    string _presenter = "Operator";
    string _labelText = "Note";
    string _colorHex = "#FFFFD400";
    double _width = 4;
    bool _arrowStart;
    bool _arrowEnd;
    bool _eraser;
    bool _showOnlyFrameMarks = true;
    bool _calibratingField;
    string _calibrationKind = "LineOfScrimmage";
    BitmapSource? _backdrop;

    public TelestrationLayer()
    {
        ClipToBounds = true;
        Focusable = true;
        SnapsToDevicePixels = true;
        _surface = new MarkSurface(this);
        Children.Add(_surface);
        MouseLeftButtonDown += (_, _) => { if (DrawEnabled) Focus(); };
        Loaded += (_, _) =>
        {
            PenShadowSettings.Changed -= ShadowChanged;
            PenShadowSettings.Changed += ShadowChanged;
            Redraw();
        };
        Unloaded += (_, _) => PenShadowSettings.Changed -= ShadowChanged;
    }

    void ShadowChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Redraw)); return; }
        Redraw();
    }

    public AnnotationDocument Document
    {
        get => _document;
        set
        {
            _document = value ?? new AnnotationDocument();
            _document.Normalize();
            Redraw();
        }
    }

    public string? DocumentPath
    {
        get => _documentPath;
        set => _documentPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Frame number currently shown by the host. Marks are shown only on their own frame.</summary>
    public int Frame
    {
        get => _frame;
        set { if (_frame == value) return; _frame = Math.Max(0, value); if (!_drawing) Redraw(); }
    }

    public int CameraIndex
    {
        get => _cameraIndex;
        set { if (_cameraIndex == value) return; _cameraIndex = value; Redraw(); }
    }

    public string? ActiveSetId
    {
        get => _activeSetId;
        set { _activeSetId = string.IsNullOrWhiteSpace(value) ? null : value; Redraw(); }
    }

    public string Presenter
    {
        get => _presenter;
        set
        {
            var next = (value ?? "").Trim();
            if (_presenter == next) return;
            _presenter = next;
            RaiseState();
        }
    }

    public string LabelText
    {
        get => _labelText;
        set
        {
            var next = (value ?? "").Trim();
            if (_labelText == next) return;
            _labelText = next;
            RaiseState();
        }
    }

    public AnnotationTool Tool { get; private set; } = AnnotationTool.Pen;

    public bool Eraser
    {
        get => _eraser;
        set
        {
            if (_eraser == value) return;
            _eraser = value;
            CancelDraft();
            RaiseState();
            Status?.Invoke(_eraser ? "ERASER · click a mark to remove it" : $"TOOL · {Tool}");
        }
    }

    public string ColorHex
    {
        get => _colorHex;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "#FFFFD400" : value.Trim();
            if (string.Equals(_colorHex, next, StringComparison.OrdinalIgnoreCase)) return;
            _colorHex = next;
            RaiseState();
        }
    }

    public new double Width
    {
        get => _width;
        set
        {
            var next = Math.Clamp(double.IsFinite(value) ? value : 4, 0.5, 48);
            if (Math.Abs(_width - next) < 0.001) return;
            _width = next;
            RaiseState();
        }
    }

    public bool ArrowStart
    {
        get => _arrowStart;
        set { if (_arrowStart == value) return; _arrowStart = value; RaiseState(); }
    }

    public bool ArrowEnd
    {
        get => _arrowEnd;
        set { if (_arrowEnd == value) return; _arrowEnd = value; RaiseState(); }
    }

    /// <summary>True when pointer input draws on this layer. Marks stay visible when false.</summary>
    public bool DrawEnabled
    {
        get => _drawEnabled;
        set
        {
            if (_drawEnabled == value) return;
            _drawEnabled = value;
            Background = value ? Brushes.Transparent : null;
            Cursor = value ? (Eraser ? Cursors.Hand : Cursors.Cross) : Cursors.Arrow;
            if (!value) CancelDraft();
            RaiseState();
        }
    }

    public bool ShowOnlyFrameMarks
    {
        get => _showOnlyFrameMarks;
        set { if (_showOnlyFrameMarks == value) return; _showOnlyFrameMarks = value; Redraw(); }
    }

    public bool AutoSave { get; set; } = true;

    /// <summary>A picture to sample for the Magnifier tool. Optional: the lens draws a ring without it.</summary>
    public BitmapSource? Backdrop
    {
        get => _backdrop;
        set { if (ReferenceEquals(_backdrop, value)) return; _backdrop = value; Redraw(); }
    }

    public bool CalibratingField => _calibratingField;
    public string CalibrationKind => _calibrationKind;
    public AnnotationMark? LastStroke => _lastStroke;

    public event Action? Changed;
    public event Action? StateChanged;
    public event Action<string>? Status;

    /// <summary>Optional confirmation callback for destructive actions. Default uses ConfirmWindow.</summary>
    public Func<string, string, bool>? ConfirmAction { get; set; }

    public string? UndoAction => _undo.Count > 0 ? _undo[^1].Action : null;
    public string? RedoAction => _redo.Count > 0 ? _redo[^1].Action : null;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public AnnotationSet? ActiveSet => _document.SetFor(_cameraIndex, _activeSetId);

    public IReadOnlyList<AnnotationMark> MarksOnCurrentFrame =>
        _document.MarksAt(_frame, _cameraIndex, _activeSetId).ToList();

    /// <summary>The normalized document path for a clip. A path that already ends in the annotation extension is kept.</summary>
    static string ResolvePath(string? path)
    {
        var clean = (path ?? "").Trim();
        if (clean.EndsWith(AnnotationStore.Extension, StringComparison.OrdinalIgnoreCase)) return clean;
        return AnnotationStore.PathForClip(clean);
    }

    static string ClipPathFor(string annotationPath) =>
        annotationPath.EndsWith(AnnotationStore.Extension, StringComparison.OrdinalIgnoreCase)
            ? annotationPath[..^AnnotationStore.Extension.Length] : annotationPath;

    public void SetDocument(AnnotationDocument? document, string? path = null)
    {
        _document = document ?? new AnnotationDocument();
        _document.Normalize();
        DocumentPath = string.IsNullOrWhiteSpace(path) ? null : ResolvePath(path);
        if (string.IsNullOrWhiteSpace(_document.ClipPath) && DocumentPath is not null) _document.ClipPath = ClipPathFor(DocumentPath);
        _undo.Clear();
        _redo.Clear();
        _draft = null;
        _drawing = false;
        _calibratingField = false;
        ActiveSetId = _document.ActiveSetId;
        Redraw();
        Changed?.Invoke();
        StateChanged?.Invoke();
    }

    public bool Load(string path)
    {
        var annotationPath = ResolvePath(path);
        var clipPath = ClipPathFor(annotationPath);
        var loaded = AnnotationStore.Load(annotationPath);
        var document = loaded ?? new AnnotationDocument { ClipPath = clipPath };
        if (string.IsNullOrWhiteSpace(document.ClipPath)) document.ClipPath = clipPath;
        SetDocument(document, annotationPath);
        var recovered = loaded is not null && System.IO.File.Exists(annotationPath) && annotationPath.Length > 0;
        Status?.Invoke(recovered ? $"ANNOTATION SETS LOADED · {clipPath}" : "NEW ANNOTATION SET");
        return loaded is not null;
    }

    public bool Save(string? path = null)
    {
        if (!string.IsNullOrWhiteSpace(path)) DocumentPath = ResolvePath(path);
        if (string.IsNullOrWhiteSpace(DocumentPath))
        {
            if (string.IsNullOrWhiteSpace(_document.ClipPath)) return false;
            DocumentPath = AnnotationStore.PathForClip(_document.ClipPath);
        }
        _document.Normalize();
        if (string.IsNullOrWhiteSpace(_document.ClipPath)) _document.ClipPath = ClipPathFor(DocumentPath);
        var saved = AnnotationStore.Save(_document, DocumentPath);
        if (!saved) Status?.Invoke("ANNOTATION FILE COULD NOT BE SAVED · check the clip folder");
        return saved;
    }

    void AutoSaveIfNeeded()
    {
        if (AutoSave) Save();
    }

    public void SetTool(AnnotationTool tool)
    {
        Tool = tool;
        _eraser = false;
        CancelDraft();
        RaiseState();
        Status?.Invoke($"TOOL · {tool}");
    }

    public void SetArrowHeads(bool start, bool end)
    {
        _arrowStart = start;
        _arrowEnd = end;
        RaiseState();
    }

    public void BeginFieldCalibration(string kind)
    {
        _calibrationKind = string.Equals(kind, "LineToGain", StringComparison.OrdinalIgnoreCase) ? "LineToGain" : "LineOfScrimmage";
        _calibratingField = true;
        _eraser = false;
        CancelDraft();
        RaiseState();
        Status?.Invoke(_calibrationKind == "LineToGain"
            ? "CALIBRATE LINE TO GAIN · drag the line across the field on this camera"
            : "CALIBRATE LINE OF SCRIMMAGE · drag the line across the field on this camera");
    }

    public void CancelFieldCalibration()
    {
        if (!_calibratingField) return;
        _calibratingField = false;
        CancelDraft();
        RaiseState();
        Status?.Invoke("FIELD CALIBRATION CANCELLED");
    }

    /// <summary>Draws the calibrated LOS and line to gain on the current frame.</summary>
    public bool ApplyFieldPreset()
    {
        var lines = _document.FieldLinesFor(_cameraIndex);
        if (lines.Count == 0)
        {
            Status?.Invoke("FIELD LINES NOT SET · calibrate LOS and LTG for this camera first");
            return false;
        }
        PushUndo("Field lines");
        foreach (var line in lines)
        {
            var mark = new AnnotationMark
            {
                Tool = string.Equals(line.Kind, "LineToGain", StringComparison.OrdinalIgnoreCase)
                    ? AnnotationTool.LineToGain : AnnotationTool.LineOfScrimmage,
                Frame = _frame,
                CameraIndex = _cameraIndex,
                Color = _colorHex,
                Width = _width,
                Presenter = _presenter,
                Text = string.Equals(line.Kind, "LineToGain", StringComparison.OrdinalIgnoreCase) ? "LTG" : "LOS",
                Points = [line.Start with { }, line.End with { }]
            };
            _document.AddMark(mark, _activeSetId, _cameraIndex);
        }
        AfterMutation("Field lines placed");
        return true;
    }

    public void RepeatLast()
    {
        if (_lastStroke is null)
        {
            Status?.Invoke("REPEAT · no stroke has been drawn yet");
            return;
        }
        var copy = _lastStroke.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Frame = _frame;
        copy.CameraIndex = _cameraIndex;
        copy.Presenter = _presenter;
        copy.Number = 0;
        PushUndo("Repeat stroke");
        _document.AddMark(copy, _activeSetId, _cameraIndex);
        AfterMutation("Stroke repeated");
    }

    public bool Undo()
    {
        if (_undo.Count == 0)
        {
            Status?.Invoke("UNDO · nothing to undo");
            return false;
        }
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add((_document.Copy(), entry.Action));
        _document = entry.Document.Copy();
        AfterMutation($"Undo · {entry.Action}", save: true);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
        {
            Status?.Invoke("REDO · nothing to redo");
            return false;
        }
        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add((_document.Copy(), entry.Action));
        _document = entry.Document.Copy();
        AfterMutation($"Redo · {entry.Action}", save: true);
        return true;
    }

    public void ClearCurrentSet()
    {
        var set = _document.SetFor(_cameraIndex, _activeSetId);
        if (set.Marks.Count == 0)
        {
            Status?.Invoke("CLEAR · this set has no marks");
            return;
        }
        var confirmed = ConfirmAction?.Invoke("Clear annotations", $"Remove all {set.Marks.Count} mark(s) from “{set.Name}”?")
            ?? ConfirmWindow.Ask(Window.GetWindow(this), PreferencesStore.Load().Theme,
                "Clear annotations", $"Remove all {set.Marks.Count} mark(s) from “{set.Name}”?", "Clear marks", destructive: true);
        if (!confirmed)
        {
            Status?.Invoke("CLEAR CANCELLED");
            return;
        }
        PushUndo($"Clear {set.Name}");
        set.Marks.Clear();
        AfterMutation("All marks in the set cleared");
    }

    public AnnotationSet AddSet(string? name, bool sharedAcrossAngles)
    {
        PushUndo("Add set");
        var set = _document.AddSet(name, _cameraIndex, sharedAcrossAngles);
        _activeSetId = set.Id;
        AfterMutation($"Set added · {set.Name}");
        return set;
    }

    public AnnotationSet? DuplicateCurrentSet()
    {
        var source = _document.SetFor(_cameraIndex, _activeSetId);
        PushUndo($"Duplicate {source.Name}");
        var copy = _document.DuplicateSet(source.Id);
        if (copy is null) return null;
        _activeSetId = copy.Id;
        AfterMutation($"Set duplicated · {copy.Name}");
        return copy;
    }

    public bool DeleteCurrentSet()
    {
        var source = _document.SetFor(_cameraIndex, _activeSetId);
        if (_document.Sets.Count <= 1)
        {
            Status?.Invoke("One set must stay · add another set first");
            return false;
        }
        var confirmed = ConfirmAction?.Invoke("Delete annotation set", $"Delete “{source.Name}” and its {source.Marks.Count} mark(s)?")
            ?? ConfirmWindow.Ask(Window.GetWindow(this), PreferencesStore.Load().Theme,
                "Delete annotation set", $"Delete “{source.Name}” and its {source.Marks.Count} mark(s)?", "Delete set", destructive: true);
        if (!confirmed) return false;
        PushUndo($"Delete {source.Name}");
        if (!_document.DeleteSet(source.Id)) return false;
        _activeSetId = _document.ActiveSetId;
        AfterMutation("Set deleted");
        return true;
    }

    public bool SelectSet(string? id)
    {
        if (!_document.SelectSet(id)) return false;
        _activeSetId = _document.ActiveSetId;
        _undo.Clear();
        _redo.Clear();
        Redraw();
        Changed?.Invoke();
        StateChanged?.Invoke();
        Status?.Invoke($"SET · {_document.ActiveSet?.Name ?? "Set"}");
        return true;
    }

    public bool MoveCurrentSet(int delta)
    {
        var source = _document.SetFor(_cameraIndex, _activeSetId);
        var before = _document.Copy();
        if (!_document.MoveSet(source.Id, delta)) return false;
        _undo.Add((before, "Reorder set"));
        if (_undo.Count > 60) _undo.RemoveAt(0);
        _redo.Clear();
        AfterMutation($"Set moved · {source.Name}");
        return true;
    }

    public void SelectBestSetForCamera()
    {
        var set = _document.SetFor(_cameraIndex, null);
        _activeSetId = set.Id;
        Redraw();
        StateChanged?.Invoke();
    }

    void PushUndo(string action)
    {
        _undo.Add((_document.Copy(), action));
        if (_undo.Count > 60) _undo.RemoveAt(0);
        _redo.Clear();
    }

    void AfterMutation(string status, bool save = true)
    {
        _document.Normalize();
        if (string.IsNullOrWhiteSpace(_activeSetId)) _activeSetId = _document.ActiveSetId;
        Redraw();
        if (save) AutoSaveIfNeeded();
        Changed?.Invoke();
        StateChanged?.Invoke();
        if (!string.IsNullOrWhiteSpace(status)) Status?.Invoke(status);
    }

    void RaiseState()
    {
        Cursor = DrawEnabled ? (Eraser ? Cursors.Hand : Cursors.Cross) : Cursors.Arrow;
        StateChanged?.Invoke();
    }

    void Redraw()
    {
        _surface.InvalidateVisual();
        InvalidateVisual();
    }

    // ---------- mouse input ----------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!DrawEnabled) return;
        Focus();
        var point = Normalize(e.GetPosition(this));
        if (_eraser)
        {
            EraseAt(point);
            e.Handled = true;
            return;
        }
        if (_drawing) FinishDraft(point);
        _start = point;
        _strokeFrame = _frame;
        _strokeCamera = _cameraIndex;
        _drawing = true;
        var tool = _calibratingField
            ? (string.Equals(_calibrationKind, "LineToGain", StringComparison.OrdinalIgnoreCase)
                ? AnnotationTool.LineToGain : AnnotationTool.LineOfScrimmage)
            : Tool;
        _draft = new AnnotationMark
        {
            Tool = tool,
            Frame = _strokeFrame,
            CameraIndex = _strokeCamera,
            Color = _colorHex,
            Width = _width,
            Presenter = _presenter,
            ArrowStart = _arrowStart,
            ArrowEnd = _arrowEnd,
            Points = [new AnnotationPoint(point.X, point.Y)]
        };
        if (tool is AnnotationTool.Label) _draft.Text = string.IsNullOrWhiteSpace(_labelText) ? "Note" : _labelText;
        if (tool is AnnotationTool.LineOfScrimmage) _draft.Text = "LOS";
        if (tool is AnnotationTool.LineToGain) _draft.Text = "LTG";
        CaptureMouse();
        Redraw();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_drawing || _draft is null) return;
        var point = Normalize(e.GetPosition(this));
        if (_draft.Tool is AnnotationTool.Pen or AnnotationTool.Highlighter)
        {
            var last = _draft.Points[^1];
            if (Math.Abs(point.X - last.X) * ActualWidth < 1.2 && Math.Abs(point.Y - last.Y) * ActualHeight < 1.2) return;
            _draft.Points.Add(new AnnotationPoint(point.X, point.Y));
        }
        else if (_draft.Points.Count < 2) _draft.Points.Add(new AnnotationPoint(point.X, point.Y));
        else _draft.Points[^1] = new AnnotationPoint(point.X, point.Y);
        Redraw();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_drawing) return;
        FinishDraft(Normalize(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drawing) CancelDraft();
    }

    void FinishDraft(Point end)
    {
        if (!_drawing || _draft is null) { _drawing = false; return; }
        _drawing = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        var mark = _draft;
        _draft = null;
        if (mark.Tool is AnnotationTool.Pen or AnnotationTool.Highlighter)
        {
            if (mark.Points.Count == 0) mark.Points.Add(new AnnotationPoint(end.X, end.Y));
        }
        else if (mark.Points.Count < 2) mark.Points.Add(new AnnotationPoint(end.X, end.Y));
        else mark.Points[^1] = new AnnotationPoint(end.X, end.Y);
        var distance = (end - _start).Length;
        if (mark.Tool is not (AnnotationTool.Label or AnnotationTool.Number))
        {
            if (mark.Tool is AnnotationTool.Pen or AnnotationTool.Highlighter)
            {
                if (mark.Points.Count < 2 && distance < 0.003) { Redraw(); return; }
            }
            else if (distance < 0.004) { Redraw(); return; }
        }
        if (_calibratingField)
        {
            var start = mark.Points[0];
            var finish = mark.Points.Count > 1 ? mark.Points[^1] : new AnnotationPoint(end.X, end.Y);
            PushUndo("Calibrate field");
            _document.SetFieldLine(_strokeCamera, new AnnotationFieldLine
            {
                Kind = string.Equals(_calibrationKind, "LineToGain", StringComparison.OrdinalIgnoreCase) ? "LineToGain" : "LineOfScrimmage",
                Start = start, End = finish
            });
            _calibratingField = false;
            _lastStroke = null;
            AfterMutation(_calibrationKind == "LineToGain" ? "Line to gain calibrated for this camera" : "Line of scrimmage calibrated for this camera");
            return;
        }
        mark.CameraIndex = _strokeCamera;
        mark.Frame = _strokeFrame;
        PushUndo(ToolActionName(mark.Tool));
        _document.AddMark(mark, _activeSetId, _strokeCamera);
        _lastStroke = mark.Copy();
        AfterMutation($"{ToolActionName(mark.Tool)} placed on f {_strokeFrame}");
    }

    void CancelDraft()
    {
        if (!_drawing && _draft is null) return;
        _drawing = false;
        _draft = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Redraw();
    }

    void EraseAt(Point point)
    {
        var threshold = Math.Max(0.018, Math.Min(0.06, 0.012 + _width / 1280.0));
        AnnotationMark? best = null;
        var bestDistance = double.MaxValue;
        foreach (var mark in _document.MarksAt(_frame, _cameraIndex, _activeSetId))
        {
            var distance = DistanceToMark(mark, point);
            if (distance < bestDistance) { bestDistance = distance; best = mark; }
        }
        if (best is null || bestDistance > threshold)
        {
            Status?.Invoke("ERASER · no mark under the pointer on this frame");
            return;
        }
        PushUndo("Erase mark");
        _document.RemoveMark(best.Id, _activeSetId, _cameraIndex);
        AfterMutation("Mark erased");
    }

    static string ToolActionName(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Pen => "Pen stroke",
        AnnotationTool.Highlighter => "Highlighter stroke",
        AnnotationTool.Line => "Line",
        AnnotationTool.Arrow => "Arrow",
        AnnotationTool.DoubleArrow => "Double arrow",
        AnnotationTool.Rectangle => "Box",
        AnnotationTool.Ellipse => "Ellipse",
        AnnotationTool.Diamond => "Diamond",
        AnnotationTool.Wedge => "Zone",
        AnnotationTool.Spot => "Spot",
        AnnotationTool.Spotlight => "Spotlight",
        AnnotationTool.Magnifier => "Magnifier",
        AnnotationTool.Label => "Label",
        AnnotationTool.Arc => "Angle arc",
        AnnotationTool.Number => "Number",
        AnnotationTool.Hash => "Hash marks",
        AnnotationTool.LineOfScrimmage => "Line of scrimmage",
        AnnotationTool.LineToGain => "Line to gain",
        _ => "Mark"
    };

    static double DistanceToMark(AnnotationMark mark, Point point)
    {
        if (mark.Points.Count == 0) return double.MaxValue;
        if (mark.Points.Count == 1)
            return Math.Sqrt(Math.Pow(mark.Points[0].X - point.X, 2) + Math.Pow(mark.Points[0].Y - point.Y, 2));
        if (mark.Tool is AnnotationTool.Number or AnnotationTool.Label or AnnotationTool.Magnifier or AnnotationTool.Spot)
        {
            var centre = mark.Points[0];
            var radius = mark.Points.Count > 1
                ? Math.Sqrt(Math.Pow(mark.Points[^1].X - centre.X, 2) + Math.Pow(mark.Points[^1].Y - centre.Y, 2))
                : 0.03;
            var distance = Math.Sqrt(Math.Pow(centre.X - point.X, 2) + Math.Pow(centre.Y - point.Y, 2));
            return Math.Max(0, distance - Math.Max(radius, 0.025));
        }
        if (mark.Tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Diamond or AnnotationTool.Spotlight)
        {
            var p0 = mark.Points[0];
            var p1 = mark.Points[^1];
            var x0 = Math.Min(p0.X, p1.X); var x1 = Math.Max(p0.X, p1.X);
            var y0 = Math.Min(p0.Y, p1.Y); var y1 = Math.Max(p0.Y, p1.Y);
            if (point.X >= x0 && point.X <= x1 && point.Y >= y0 && point.Y <= y1)
                return Math.Min(Math.Min(Math.Abs(point.X - x0), Math.Abs(point.X - x1)),
                    Math.Min(Math.Abs(point.Y - y0), Math.Abs(point.Y - y1)));
        }
        var best = double.MaxValue;
        var previous = new Point(mark.Points[0].X, mark.Points[0].Y);
        foreach (var nextPoint in mark.Points.Skip(1))
        {
            var next = new Point(nextPoint.X, nextPoint.Y);
            best = Math.Min(best, DistanceToSegment(point, previous, next));
            previous = next;
        }
        return best;
    }

    static double DistanceToSegment(Point point, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared < 1e-9) return (point - a).Length;
        var t = Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
        var projection = new Point(a.X + dx * t, a.Y + dy * t);
        return (point - projection).Length;
    }

    Point Normalize(Point point)
    {
        var width = Math.Max(1, ActualWidth);
        var height = Math.Max(1, ActualHeight);
        return new Point(Math.Clamp(point.X / width, 0, 1), Math.Clamp(point.Y / height, 0, 1));
    }

    // ---------- drawing ----------

    internal void Render(DrawingContext dc, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        if (_document is not null)
        {
            _document.Normalize();
            if (_showOnlyFrameMarks)
            {
                foreach (var mark in _document.MarksAt(_frame, _cameraIndex, _activeSetId))
                    AnnotationRenderer.DrawMark(dc, mark, width, height, includeShadow: true, backdrop: _backdrop);
            }
            else
            {
                var set = _document.SetFor(_cameraIndex, _activeSetId);
                foreach (var mark in set.Marks)
                {
                    if (!set.SharedAcrossAngles && _cameraIndex >= 0 && mark.CameraIndex >= 0 && mark.CameraIndex != _cameraIndex) continue;
                    AnnotationRenderer.DrawMark(dc, mark, width, height, includeShadow: true, backdrop: _backdrop);
                }
            }
        }
        if (_draft is not null) AnnotationRenderer.DrawMark(dc, _draft, width, height, includeShadow: true, backdrop: _backdrop);
    }

    // ---------- keyboard ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (HandleKey(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Keyboard shortcuts the host can call when its window, not this layer, owns focus.</summary>
    public bool HandleKey(Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        if (key == Key.Escape)
        {
            if (_calibratingField) { CancelFieldCalibration(); return true; }
            if (_drawing) { CancelDraft(); return true; }
            return false;
        }
        if (ctrl && key == Key.Z) { if (shift) Redo(); else Undo(); return true; }
        if (ctrl && key == Key.Y) { Redo(); return true; }
        if (ctrl && key == Key.R) { RepeatLast(); return true; }
        if (key == Key.Delete && !ctrl) { ClearCurrentSet(); return true; }
        var digit = key switch
        {
            Key.D1 or Key.NumPad1 => 1, Key.D2 or Key.NumPad2 => 2, Key.D3 or Key.NumPad3 => 3,
            Key.D4 or Key.NumPad4 => 4, Key.D5 or Key.NumPad5 => 5, Key.D6 or Key.NumPad6 => 6,
            Key.D7 or Key.NumPad7 => 7, Key.D8 or Key.NumPad8 => 8, Key.D9 or Key.NumPad9 => 9,
            Key.D0 or Key.NumPad0 => 0, _ => -1
        };
        if (digit < 0) return false;
        if (ctrl) return false;
        if (!shift)
        {
            switch (digit)
            {
                case 1: SetTool(AnnotationTool.Pen); return true;
                case 2: SetTool(AnnotationTool.Highlighter); return true;
                case 3: SetTool(AnnotationTool.Line); return true;
                case 4: SetTool(AnnotationTool.Arrow); return true;
                case 5: SetTool(AnnotationTool.Rectangle); return true;
                case 6: SetTool(AnnotationTool.Ellipse); return true;
                case 7: SetTool(AnnotationTool.Spotlight); return true;
                case 8: SetTool(AnnotationTool.Label); return true;
                case 9: Eraser = true; return true;
                default: return false;
            }
        }
        switch (digit)
        {
            case 1: SetTool(AnnotationTool.Diamond); return true;
            case 2: SetTool(AnnotationTool.Wedge); return true;
            case 3: SetTool(AnnotationTool.Spot); return true;
            case 4: SetTool(AnnotationTool.Magnifier); return true;
            case 5: SetTool(AnnotationTool.Arc); return true;
            case 6: SetTool(AnnotationTool.DoubleArrow); return true;
            case 7: SetTool(AnnotationTool.Number); return true;
            case 8: SetTool(AnnotationTool.Hash); return true;
            case 9: SetTool(AnnotationTool.LineOfScrimmage); return true;
            case 0: SetTool(AnnotationTool.LineToGain); return true;
            default: return false;
        }
    }

    sealed class MarkSurface : FrameworkElement
    {
        readonly TelestrationLayer _owner;
        public MarkSurface(TelestrationLayer owner)
        {
            _owner = owner;
            IsHitTestVisible = false;
            Focusable = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            _owner.Render(drawingContext, ActualWidth, ActualHeight);
        }
    }
}
