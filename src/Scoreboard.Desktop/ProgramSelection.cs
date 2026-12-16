using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// One window's view of the program: which display its preview shows and which layout it has
/// staged for every display. Selection is deliberately per window, so a second control panel can
/// line up a lower third while the first one works on the main scorebug; only Update Output sends
/// anything to an audience.
/// </summary>
public sealed class ProgramSelection
{
    // Which layout id this window has chosen, per display. Stored by id so inserting or deleting a
    // layout elsewhere never silently changes what is staged here.
    readonly Dictionary<string, string> _staged = new(StringComparer.OrdinalIgnoreCase);
    readonly ScorebugCatalog _catalog;
    string _displayId;
    // The display Update Output publishes. It starts on the previewed display — which starts on the
    // one that is on air — and then belongs to the operator, so a panel can look at a second screen
    // while the chosen program display is the one that goes out.
    string _outputDisplayId;
    // Until the operator picks an output display themselves, it follows the preview, so a window that
    // never touches the second picker behaves exactly as it did with one.
    bool _outputPinned;
    // The catalog's active layout as this window last saw it. Quick-layout activation changes it;
    // ordinary studio edits raise Changed too, but must not rewrite another panel's staged choice.
    (string DisplayId, int Index)? _seenActive;

    public ProgramSelection(ScorebugCatalog catalog, string? displayId = null, string? outputDisplayId = null)
    {
        _catalog = catalog;
        // The show's on-air display, not the first one in the list: an operator who added a second
        // display and took it to air should find the panel already looking at it.
        _displayId = (catalog.FindDisplay(displayId) ?? catalog.FindDisplay(catalog.ActiveDisplay.Id) ?? catalog.Displays[0]).Id;
        _outputDisplayId = (catalog.FindDisplay(outputDisplayId) ?? catalog.FindDisplay(_displayId))!.Id;
        _catalog.Changed += Sync;
        Sync();
    }

    /// <summary>Raised when the preview's display or staged layout changes in this window.</summary>
    public event Action? Changed;

    public ScorebugCatalog Catalog => _catalog;

    public IReadOnlyList<ScorebugDisplay> Displays => _catalog.Displays;

    public ScorebugDisplay Display => _catalog.FindDisplay(_displayId) ?? _catalog.Displays[0];

    public string DisplayId => Display.Id;

    /// <summary>The display Update Output publishes; its own choice, independent of the preview.</summary>
    public ScorebugDisplay OutputDisplay => _catalog.FindDisplay(_outputDisplayId) ?? Display;

    public string OutputDisplayId => OutputDisplay.Id;

    /// <summary>The look this window would send out for the output display.</summary>
    public ScorebugLayout? OutputLayout => LayoutFor(OutputDisplay.Id);

    public int LayoutIndex => IndexFor(Display.Id);

    public ScorebugLayout Layout => Display.Layouts[LayoutIndex];

    /// <summary>The staged layout for any display, so every visible output can arm its own hand-over.</summary>
    public ScorebugLayout? LayoutFor(string? displayId)
    {
        var display = _catalog.FindDisplay(displayId);
        return display is null || display.Layouts.Count == 0 ? null : display.Layouts[IndexFor(display.Id)];
    }

    /// <summary>"2 · Lower third" — the layout this window would publish.</summary>
    public string Label => $"{LayoutIndex + 1} · {Layout.Name}";

    /// <summary>"2 · Lower third" for any display, used by the phone's display picker.</summary>
    public string LabelFor(string displayId)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null || display.Layouts.Count == 0) return "";
        var index = IndexFor(display.Id);
        return $"{index + 1} · {display.Layouts[index].Name}";
    }

    /// <summary>The display's staged layout index in this window.</summary>
    public int IndexFor(string displayId)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null) return 0;
        if (_staged.TryGetValue(display.Id, out var layoutId))
        {
            var index = display.Layouts.FindIndex(layout => string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) return index;
        }
        return Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1));
    }

    /// <summary>Stages one display's layout without following links, used while syncing.</summary>
    void Stage(string displayId, int index)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null || display.Layouts.Count == 0) return;
        _staged[display.Id] = display.Layouts[Math.Clamp(index, 0, display.Layouts.Count - 1)].Id;
    }

    public void SelectDisplay(string? displayId)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null || string.Equals(display.Id, _displayId, StringComparison.OrdinalIgnoreCase)) return;
        _displayId = display.Id;
        if (!_outputPinned) _outputDisplayId = display.Id;
        Changed?.Invoke();
    }

    /// <summary>True while Update Output still follows the previewed display.</summary>
    public bool OutputFollowsPreview => !_outputPinned;

    /// <summary>Points Update Output at a display without moving the preview off the one it shows.</summary>
    public void SelectOutputDisplay(string? displayId)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null || string.Equals(display.Id, _outputDisplayId, StringComparison.OrdinalIgnoreCase)) return;
        _outputDisplayId = display.Id;
        _outputPinned = true;
        Changed?.Invoke();
    }

    /// <summary>
    /// Stages a layout for the previewed display. A layout that is linked to another display takes
    /// that display's linked layout with it, so one Update Output changes both screens.
    /// </summary>
    public void SelectLayout(int index)
    {
        var display = Display;
        if (display.Layouts.Count == 0) return;
        var next = Math.Clamp(index, 0, display.Layouts.Count - 1);
        Stage(display.Id, next);
        FollowLinks(display.Id, next);
        Changed?.Invoke();
    }

    /// <summary>Follows this display's link chain, once per display, so a link loop cannot spin.</summary>
    void FollowLinks(string displayId, int layoutIndex)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { displayId };
        var current = (DisplayId: displayId, LayoutIndex: layoutIndex);
        // A chain of links is legitimate (main → interview → name strap); a loop is not.
        for (var hop = 0; hop < 8; hop++)
        {
            var link = _catalog.LinkTarget(current.DisplayId, current.LayoutIndex);
            if (link is null || !visited.Add(link.DisplayId)) return;
            Stage(link.DisplayId, link.LayoutIndex);
            current = (link.DisplayId, link.LayoutIndex);
        }
    }

    /// <summary>Moves the previewed display's layout forward or back, wrapping around.</summary>
    public void Shift(int delta) => ShiftFor(Display.Id, delta);

    /// <summary>Moves any display's staged layout, without taking the preview away from its display.</summary>
    public void ShiftFor(string displayId, int delta)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null || display.Layouts.Count == 0) return;
        var next = (IndexFor(display.Id) + delta + display.Layouts.Count) % display.Layouts.Count;
        Stage(display.Id, next);
        FollowLinks(display.Id, next);
        Changed?.Invoke();
    }

    /// <summary>True when this window holds a layout that is not the one on air for that display.</summary>
    public bool HasStagedChanges => _catalog.Displays.Any(display =>
        display.Layouts.Count > 0 && IndexFor(display.Id) != Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1));

    /// <summary>
    /// Puts the chosen output display's staged layout on air, plus any display its link chain stages
    /// — one Update Output still changes a linked pair. A display another panel has staged but the
    /// operator did not choose as the output keeps its look waiting rather than going out with this
    /// press.
    /// </summary>
    public void PublishStaged()
    {
        var output = OutputDisplay;
        if (output.Layouts.Count == 0) return;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = (DisplayId: output.Id, LayoutIndex: IndexFor(output.Id));
        for (var hop = 0; hop < 8; hop++)
        {
            var display = _catalog.FindDisplay(current.DisplayId);
            if (display is null || display.Layouts.Count == 0) break;
            var index = Math.Clamp(current.LayoutIndex, 0, display.Layouts.Count - 1);
            if (index != Math.Clamp(display.PublishedIndex, 0, display.Layouts.Count - 1))
                _catalog.PublishLayout(display.Id, index);
            var link = _catalog.LinkTarget(display.Id, index);
            if (link is null || !visited.Add(link.DisplayId)) break;
            current = (link.DisplayId, link.LayoutIndex);
        }
    }

    /// <summary>The staged layout ids for every display, for Work Together's shared preview.</summary>
    public Dictionary<string, string> ExportStagedLayouts() =>
        new(_staged, StringComparer.OrdinalIgnoreCase);

    /// <summary>Applies the shared preview selection from another machine or panel.</summary>
    public void ApplyPreviewState(string? displayId, string? outputDisplayId, IReadOnlyDictionary<string, string>? staged)
    {
        var changed = false;
        var display = _catalog.FindDisplay(displayId);
        if (display is not null && !string.Equals(display.Id, _displayId, StringComparison.OrdinalIgnoreCase))
        {
            _displayId = display.Id;
            changed = true;
        }
        var output = _catalog.FindDisplay(outputDisplayId);
        if (output is not null && !string.Equals(output.Id, _outputDisplayId, StringComparison.OrdinalIgnoreCase))
        {
            _outputDisplayId = output.Id;
            _outputPinned = !string.Equals(_outputDisplayId, _displayId, StringComparison.OrdinalIgnoreCase);
            changed = true;
        }
        if (staged is not null)
        {
            foreach (var stale in _staged.Keys.Where(id => _catalog.FindDisplay(id) is null).ToArray())
                _staged.Remove(stale);
            foreach (var pair in staged)
            {
                var target = _catalog.FindDisplay(pair.Key);
                if (target is null || target.Layouts.All(layout =>
                        !string.Equals(layout.Id, pair.Value, StringComparison.OrdinalIgnoreCase))) continue;
                var layout = target.Layouts.First(candidate =>
                    string.Equals(candidate.Id, pair.Value, StringComparison.OrdinalIgnoreCase));
                if (_staged.TryGetValue(target.Id, out var current) &&
                    string.Equals(current, layout.Id, StringComparison.OrdinalIgnoreCase)) continue;
                _staged[target.Id] = layout.Id;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Drops choices for displays or layouts that no longer exist.</summary>
    public void Sync()
    {
        foreach (var stale in _staged.Keys.Where(id => _catalog.FindDisplay(id) is null).ToArray()) _staged.Remove(stale);
        if (_catalog.FindDisplay(_displayId) is null) _displayId = _catalog.Displays[0].Id;
        // A deleted output display falls back to the previewed one, not to the first display; the
        // operator's explicit choice is otherwise left alone across edits, renames and new displays.
        if (_catalog.FindDisplay(_outputDisplayId) is null) { _outputDisplayId = _displayId; _outputPinned = false; }
        // A quick-layout press changes the catalog's active layout without going through this
        // window's SelectLayout, so follow that one event. Ordinary studio edits also raise
        // Changed, and must not overwrite a panel that deliberately staged a different layout.
        var active = _catalog.ActiveDisplay;
        var activeIndex = Math.Clamp(active.ActiveIndex, 0, Math.Max(0, active.Layouts.Count - 1));
        var activeChanged = _seenActive is { } seen
            && (!string.Equals(seen.DisplayId, active.Id, StringComparison.OrdinalIgnoreCase) || seen.Index != activeIndex);
        if (activeChanged && active.Layouts.Count > 0)
            _staged[active.Id] = active.Layouts[activeIndex].Id;
        _seenActive = (active.Id, activeIndex);
        // A layout deleted in the studio must not leave this window pointing at nothing.
        foreach (var display in _catalog.Displays)
            if (_staged.TryGetValue(display.Id, out var layoutId) &&
                !display.Layouts.Any(layout => string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase)))
                _staged.Remove(display.Id);
        Changed?.Invoke();
    }

    public void Dispose() => _catalog.Changed -= Sync;
}
