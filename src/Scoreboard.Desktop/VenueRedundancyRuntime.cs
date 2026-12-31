using System.Net.Sockets;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 venue redundancy monitor: stamps local playback machine heartbeats, tracks channel
/// output health, probes configured LED processors over TCP and applies automatic channel
/// failover when the primary playback machine goes offline. All network work is best effort and
/// never throws into the UI.
/// </summary>
public sealed class VenueRedundancyRuntime : IDisposable
{
    readonly VenueStore _store;
    readonly ScorebugCatalog _catalog;
    readonly object _gate = new();
    readonly Dictionary<string, DateTimeOffset> _channelOutputs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _processorReach = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource _cancel = new();
    DateTimeOffset _lastProbe = DateTimeOffset.MinValue;
    bool _probing;
    bool _disposed;

    public static VenueRedundancyRuntime? Current { get; private set; }

    public VenueRedundancyRuntime(VenueStore store, ScorebugCatalog catalog)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        Current = this;
    }

    public event Action? Changed;
    public event Action<string>? Status;

    public IReadOnlyDictionary<string, DateTimeOffset> ChannelOutputs
    {
        get { lock (_gate) return new Dictionary<string, DateTimeOffset>(_channelOutputs, StringComparer.OrdinalIgnoreCase); }
    }

    public IReadOnlyDictionary<string, bool> ProcessorReach
    {
        get { lock (_gate) return new Dictionary<string, bool>(_processorReach, StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>The runtime is shared through <see cref="Current"/>; call this to attach it.</summary>
    public static VenueRedundancyRuntime EnsureStarted(VenueStore store, ScorebugCatalog catalog) =>
        Current ?? new VenueRedundancyRuntime(store, catalog);

    /// <summary>One monitor pass: local heartbeats, channel output stamps and automatic failover.</summary>
    public void Tick(DateTimeOffset now)
    {
        if (_disposed) return;
        VenueRedundancySettings settings;
        try { settings = _store.State.Redundancy ??= new VenueRedundancySettings(); }
        catch { return; }
        var settingsChanged = false;
        foreach (var machine in settings.Machines)
        {
            if (!machine.Enabled) continue;
            if (IsLocal(machine.Address))
            {
                if (machine.LastHeartbeatAt is null || now - machine.LastHeartbeatAt > TimeSpan.FromMilliseconds(500)
                    || !machine.Online)
                {
                    machine.LastHeartbeatAt = now;
                    machine.Online = true;
                    machine.LastError = "";
                }
            }
        }
        lock (_gate)
        {
            foreach (var channel in _store.State.Channels)
            {
                if (!channel.Enabled || channel.Offline) continue;
                if (_catalog.FindDisplay(channel.DisplayId) is not null)
                    _channelOutputs[channel.Id] = now;
            }
        }

        if (settings.AutoFailover)
        {
            var primary = settings.Machines.FirstOrDefault(machine =>
                machine.Enabled && string.Equals(machine.Id, settings.PrimaryMachineId, StringComparison.OrdinalIgnoreCase))
                ?? settings.Machines.FirstOrDefault(machine => machine.Enabled && machine.Role == VenueMachineRole.Primary)
                ?? settings.Machines.FirstOrDefault(machine => machine.Enabled);
            if (primary is not null)
            {
                var reading = VenueRedundancyRules.EvaluateMachine(primary, now,
                    offlineSeconds: Math.Max(1, settings.FailoverAfterSeconds));
                if (reading.State == VenueHealthState.Offline)
                {
                    var switched = VenueRedundancyRules.ApplyFailover(_store.State, now, out var message);
                    if (switched > 0)
                    {
                        settingsChanged = true;
                        Say(message);
                    }
                }
            }
        }
        if (settingsChanged) _store.Save();
        ProbeIfDue(now);
        Changed?.Invoke();
    }

    /// <summary>Records a heartbeat from a machine (or from a remote node that called in).</summary>
    public void MarkHeartbeat(string? machineId, DateTimeOffset? now = null)
    {
        var machine = FindMachine(machineId);
        if (machine is null) return;
        machine.LastHeartbeatAt = now ?? DateTimeOffset.Now;
        machine.Online = true;
        machine.LastError = "";
    }

    /// <summary>Marks a remote machine reachable or unreachable from a probe or an external node.</summary>
    public void SetMachineReachable(string? machineId, bool online, DateTimeOffset? now = null)
    {
        var machine = FindMachine(machineId);
        if (machine is null) return;
        machine.Online = online;
        if (online)
        {
            machine.LastHeartbeatAt = now ?? DateTimeOffset.Now;
            machine.LastError = "";
        }
        else
        {
            machine.LastError = "not reachable";
        }
    }

    VenuePlaybackMachine? FindMachine(string? machineId) =>
        _store.State.Redundancy?.Machines.FirstOrDefault(machine =>
            string.Equals(machine.Id, machineId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(machine.Name, machineId, StringComparison.OrdinalIgnoreCase));

    static bool IsLocal(string? address)
    {
        var clean = (address ?? "").Trim();
        return clean.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || clean.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || clean.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }

    void ProbeIfDue(DateTimeOffset now)
    {
        if (_probing) return;
        if ((now - _lastProbe).TotalSeconds < 5) return;
        _lastProbe = now;
        _ = ProbeProcessorsAsync();
    }

    /// <summary>Probes every enabled processor that has a network address. Safe to call directly.</summary>
    public async Task ProbeProcessorsAsync()
    {
        if (_disposed || _probing) return;
        _probing = true;
        try
        {
            var targets = (_store.State.Redundancy?.Processors ?? [])
                .Where(processor => processor.Enabled && processor.Address.Length > 0)
                .Select(processor => (processor.Id, processor.Address, processor.Port))
                .ToList();
            if (targets.Count == 0) return;
            var tasks = targets.Select(async target =>
            {
                var ok = await TryConnectAsync(target.Address, target.Port, _cancel.Token).ConfigureAwait(false);
                var now = DateTimeOffset.Now;
                lock (_gate)
                {
                    _processorReach[target.Id] = ok;
                    var processor = _store.State.Redundancy?.Processors.FirstOrDefault(item =>
                        string.Equals(item.Id, target.Id, StringComparison.OrdinalIgnoreCase));
                    if (processor is not null)
                    {
                        if (ok)
                        {
                            processor.LastSeenAt = now;
                            processor.LastError = "";
                        }
                        else
                        {
                            processor.LastError = $"no response at {target.Address}:{target.Port}";
                        }
                    }
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // A failed probe is reported per processor; it must never stop the show.
        }
        finally { _probing = false; }
    }

    static async Task<bool> TryConnectAsync(string host, int port, CancellationToken cancel)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(600));
            await client.ConnectAsync(host, Math.Clamp(port, 1, 65535), timeout.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch { return false; }
    }

    void Say(string message)
    {
        try { Status?.Invoke(message); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cancel.Cancel(); } catch { }
        try { _cancel.Dispose(); } catch { }
        if (ReferenceEquals(Current, this)) Current = null;
    }
}
