using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The shared window state Work Together carries in its <c>windows</c> section. Only operator
/// window values travel here: walls, replay fills, talkback pages, Live Switch choices, Live Clips
/// fills, the Camera Switch and Replay Switch pages and the Stage 5 House operations state. Personal
/// preferences (theme, interface colors, keybinds, local device bindings, Work Together identity
/// and credentials) are never included.
/// </summary>
public sealed class WindowSyncState
{
    public string MultiviewWall { get; set; } = "";
    public string Talkback { get; set; } = "";
    public string LiveSwitch { get; set; } = "";
    public string LiveClips { get; set; } = "";
    public string CameraSwitch { get; set; } = "";
    public string ReplaySwitch { get; set; } = "";
    public string House { get; set; } = "";
    public string LeagueOps { get; set; } = "";
}

/// <summary>
/// One place Work Together captures and applies the values owned by operator windows that are not
/// already covered by the game, design, venue, media, camera, preview, review, replay or playback
/// sections. Every apply is in place: open windows reload live and closed windows read the saved
/// copy the next time they open. A peer apply never raises <see cref="Changed"/>.
/// </summary>
public static class WindowSync
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    static WindowSync()
    {
        // Local changes to these windows travel at once; periodic exchange catches the rest.
        MultiviewWindow.WallChanged += _ => RaiseChanged();
        TalkbackWindow.SharedChanged += RaiseChanged;
        LiveClipsWindow.SharedChanged += RaiseChanged;
        CameraSwitchWindow.SharedChanged += RaiseChanged;
        ReplaySwitchWindow.SharedChanged += RaiseChanged;
    }

    /// <summary>Raised after a local window change that should be sent to peers.</summary>
    public static event Action? Changed;

    static void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>Captures every shared window value as JSON for the Work Together section.</summary>
    public static string CaptureJson(OperationsStore? operations = null, LeagueOpsStore? leagueOps = null)
    {
        var state = new WindowSyncState
        {
            MultiviewWall = MultiviewWindow.CaptureSharedJson(),
            Talkback = TalkbackWindow.CaptureSharedJson(),
            LiveSwitch = LiveSwitchWindow.CaptureSharedJson(),
            LiveClips = LiveClipsWindow.CaptureSharedJson(),
            CameraSwitch = CameraSwitchWindow.CaptureSharedJson(),
            ReplaySwitch = ReplaySwitchWindow.CaptureSharedJson(),
            House = operations is null ? "" : JsonSerializer.Serialize(operations.State.House, JsonOptions),
            LeagueOps = leagueOps is null ? "" : leagueOps.CaptureJson()
        };
        return JsonSerializer.Serialize(state, JsonOptions);
    }

    /// <summary>
    /// Applies a peer's shared window values to every open window and saves the copies closed
    /// windows read on their next open. Returns true when at least one part was applied.
    /// </summary>
    public static bool ApplyJson(string? json, OperationsStore? operations = null, LeagueOpsStore? leagueOps = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        WindowSyncState? incoming;
        try { incoming = JsonSerializer.Deserialize<WindowSyncState>(json, JsonOptions); }
        catch { return false; }
        if (incoming is null) return false;
        var applied = false;
        if (!string.IsNullOrWhiteSpace(incoming.MultiviewWall))
            applied |= MultiviewWindow.ApplySharedJson(incoming.MultiviewWall);
        if (!string.IsNullOrWhiteSpace(incoming.Talkback))
            applied |= TalkbackWindow.ApplySharedJson(incoming.Talkback);
        if (!string.IsNullOrWhiteSpace(incoming.LiveSwitch))
            applied |= LiveSwitchWindow.ApplySharedJson(incoming.LiveSwitch);
        if (!string.IsNullOrWhiteSpace(incoming.LiveClips))
            applied |= LiveClipsWindow.ApplySharedJson(incoming.LiveClips);
        if (!string.IsNullOrWhiteSpace(incoming.CameraSwitch))
            applied |= CameraSwitchWindow.ApplySharedJson(incoming.CameraSwitch);
        if (!string.IsNullOrWhiteSpace(incoming.ReplaySwitch))
            applied |= ReplaySwitchWindow.ApplySharedJson(incoming.ReplaySwitch);
        if (operations is not null && !string.IsNullOrWhiteSpace(incoming.House))
        {
            HouseState? house = null;
            try { house = JsonSerializer.Deserialize<HouseState>(incoming.House, JsonOptions); }
            catch { house = null; }
            if (house is not null)
            {
                house.Normalize();
                operations.State.House = house;
                operations.Save();
                OperationsWindow.NotifySharedStateChanged(operations);
                applied = true;
            }
        }
        if (leagueOps is not null && !string.IsNullOrWhiteSpace(incoming.LeagueOps))
            applied |= leagueOps.ApplyJson(incoming.LeagueOps);
        return applied;
    }
}
