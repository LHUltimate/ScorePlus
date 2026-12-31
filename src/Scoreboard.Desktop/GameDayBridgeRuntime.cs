using System.IO;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 game-day data bridge: listens to serial, TCP, UDP and GPIO line inputs and feeds
/// scoreboard and shot-clock readings into the game through the normal controller path
/// (<see cref="HardwareService.Inject"/>), so layouts and feeds follow the venue scoreboard.
/// </summary>
public sealed class GameDayBridgeRuntime : IDisposable
{
    readonly GameEngine _engine;
    readonly Func<GameDayBridgeSettings> _settings;
    readonly Action<DeviceSnapshot>? _apply;
    readonly object _gate = new();
    readonly List<Task> _workers = [];
    CancellationTokenSource? _cancellation;
    bool _disposed;

    public static GameDayBridgeRuntime? Current { get; set; }

    public event Action<string>? Status;
    public event Action<DeviceSnapshot>? SnapshotApplied;

    public bool IsRunning { get; private set; }
    public string LastStatus { get; private set; } = "Game-day bridge stopped.";

    public GameDayBridgeRuntime(GameEngine engine, Func<GameDayBridgeSettings> settingsProvider,
        Action<DeviceSnapshot>? apply = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _settings = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _apply = apply;
    }

    public void Start()
    {
        if (_disposed) return;
        StopCore(say: false);
        var settings = _settings();
        settings.Enabled = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var token = cancellation.Token;
        var started = 0;
        foreach (var input in settings.Inputs.Where(input => input.Enabled).ToList())
        {
            input.Normalize();
            started++;
            switch (input.Kind)
            {
                case GameDayInputKind.Serial:
                    AddWorker(Task.Run(() => RunSerial(input, token), token));
                    break;
                case GameDayInputKind.Tcp:
                    AddWorker(Task.Run(() => RunTcp(input, token), token));
                    break;
                case GameDayInputKind.Udp:
                    AddWorker(Task.Run(() => RunUdp(input, token), token));
                    break;
                case GameDayInputKind.Gpio:
                    // GPIO contacts arrive as GPIO <pin> <0|1> lines; a GPIO input keeps the pin
                    // and action map, and the line comes through the test box or a gpio-format port.
                    Say($"{input.Name} · GPIO pin {input.GpioPin} → {input.GpioAction}");
                    break;
            }
        }
        IsRunning = true;
        Say(started == 0 ? "GAME-DAY BRIDGE · no enabled inputs" : $"GAME-DAY BRIDGE started · {started} input{(started == 1 ? "" : "s")}");
    }

    void AddWorker(Task worker)
    {
        lock (_gate) _workers.Add(worker);
    }

    public void Stop()
    {
        StopCore(say: true);
    }

    void StopCore(bool say)
    {
        var cancellation = _cancellation;
        _cancellation = null;
        try { cancellation?.Cancel(); } catch { }
        Task[] workers;
        lock (_gate)
        {
            workers = _workers.ToArray();
            _workers.Clear();
        }
        if (workers.Length > 0)
        {
            // Bounded wait: a stuck serial driver must not hang the window or app close.
            try { Task.WaitAll(workers, 400); } catch { }
        }
        try { cancellation?.Dispose(); } catch { }
        IsRunning = false;
        if (say) Say("GAME-DAY BRIDGE stopped");
    }

    public void Restart()
    {
        if (_disposed) return;
        StopCore(say: false);
        Start();
    }

    // ---------- line handling ----------

    /// <summary>Parses one input line and applies it. Also used by the window's TEST box.</summary>
    public void HandleLine(GameDayInput? input, string line)
    {
        if (_disposed) return;
        var text = (line ?? "").Trim();
        if (text.Length == 0) return;
        if (input is not null)
        {
            input.LastLine = text.Length > 200 ? text[..200] : text;
            input.LastAt = DateTimeOffset.Now;
        }
        var isGpio = string.Equals((input?.Format ?? "").Trim(), "gpio", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("GPIO", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("PIN", StringComparison.OrdinalIgnoreCase);
        if (isGpio && input is not null && GameDayBridgeRules.GpioPressed(text, input, out var gpioAction)
            && gpioAction is GameDayGpioAction.ScoreHome or GameDayGpioAction.ScoreAway
                or GameDayGpioAction.ClockToggle or GameDayGpioAction.PeriodPlus)
        {
            ApplyGpioAction(gpioAction, input.Name);
            return;
        }
        var snapshot = GameDayBridgeRules.ParseLine(text, input?.Format, input);
        if (snapshot is null)
        {
            if (input is not null) input.LastError = "Unrecognized line";
            Say($"{input?.Name ?? "GAME-DAY"} · unrecognized line · {Shorten(text)}");
            return;
        }
        if (input is not null) input.LastError = "";
        if (!snapshot.HasValues)
        {
            Say($"{input?.Name ?? "GAME-DAY"} · {Shorten(text)} · no change");
            return;
        }
        Deliver(snapshot, input);
    }

    void ApplyGpioAction(GameDayGpioAction action, string owner)
    {
        RunOnUi(() =>
        {
            try
            {
                switch (action)
                {
                    case GameDayGpioAction.ScoreHome: _engine.Score(true, 1); break;
                    case GameDayGpioAction.ScoreAway: _engine.Score(false, 1); break;
                    case GameDayGpioAction.ClockToggle: _engine.ToggleClock(); break;
                    case GameDayGpioAction.PeriodPlus: _engine.NextPeriod(); break;
                    case GameDayGpioAction.Horn: break;
                }
            }
            catch (Exception ex)
            {
                Say($"{owner} · GPIO {action} failed · {ex.Message}");
            }
        });
        Say($"{owner} · GPIO · {action}");
    }

    void Deliver(DeviceSnapshot snapshot, GameDayInput? input)
    {
        RunOnUi(() =>
        {
            try
            {
                if (_apply is not null) _apply(snapshot);
                else if (HardwareService.Current is { } hardware) hardware.Inject(snapshot);
                else _engine.ApplyHardwareSnapshot(snapshot);
                SnapshotApplied?.Invoke(snapshot);
            }
            catch (Exception ex)
            {
                if (input is not null) input.LastError = ex.Message;
                Say($"{input?.Name ?? "GAME-DAY"} · apply failed · {ex.Message}");
            }
        });
        Say($"{input?.Name ?? "GAME-DAY"} · {Describe(snapshot)}");
    }

    static string Describe(DeviceSnapshot snapshot)
    {
        var parts = new List<string>();
        if (snapshot.HomeScore is int home) parts.Add($"HOME {home}");
        if (snapshot.AwayScore is int away) parts.Add($"AWAY {away}");
        if (snapshot.ClockSeconds is int clock) parts.Add($"CLOCK {clock / 60:00}:{clock % 60:00}");
        if (snapshot.Period is int period) parts.Add($"PERIOD {period}");
        if (snapshot.ShotClockSeconds is int shot) parts.Add($"SHOT {GameDayBridgeRules.FormatShotClock(shot)}");
        if (snapshot.PlayClockSeconds is int play) parts.Add($"PLAY {GameDayBridgeRules.FormatShotClock(play)}");
        if (snapshot.Down is int down) parts.Add($"DOWN {down}");
        if (snapshot.YardsToGo is int togo) parts.Add($"TOGO {togo}");
        if (snapshot.BallOn is int ball) parts.Add($"BALL {ball}");
        if (parts.Count == 0) parts.Add("reading");
        return string.Join(" · ", parts);
    }

    void RunOnUi(Action action)
    {
        try
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }
        catch
        {
            // Never take a show down from an input callback.
        }
    }

    void Say(string message)
    {
        LastStatus = message;
        try { Status?.Invoke(message); } catch { }
    }

    static string Shorten(string text) => text.Length > 80 ? text[..80] : text;

    // ---------- listeners ----------

    void Failure(GameDayInput input, Exception error, int waitMs, CancellationToken token)
    {
        input.LastError = error.Message;
        Say($"{input.Name} · {error.Message}");
        try { token.WaitHandle.WaitOne(waitMs); } catch { }
    }

    void RunSerial(GameDayInput input, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            SerialPort? port = null;
            try
            {
                port = new SerialPort(input.SerialPort, input.BaudRate)
                {
                    NewLine = "\n",
                    ReadTimeout = 500,
                    DtrEnable = true,
                    RtsEnable = true
                };
                using var registration = token.Register(() => { try { port?.Close(); } catch { } });
                port.Open();
                input.LastError = "";
                Say($"{input.Name} · opened {input.SerialPort} @ {input.BaudRate}");
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var line = port.ReadLine();
                        if (!string.IsNullOrWhiteSpace(line)) HandleLine(input, line);
                    }
                    catch (TimeoutException) { }
                    catch (IOException)
                    {
                        if (token.IsCancellationRequested) break;
                        throw;
                    }
                }
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) break;
                Failure(input, error, 2000, token);
            }
            finally
            {
                try { port?.Close(); } catch { }
                try { port?.Dispose(); } catch { }
            }
        }
    }

    void RunTcp(GameDayInput input, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(AddressFor(input.Host), input.Port);
                listener.Start();
                using var registration = token.Register(() => { try { listener?.Stop(); } catch { } });
                input.LastError = "";
                Say($"{input.Name} · listening on TCP {input.Host}:{input.Port}");
                while (!token.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch { if (token.IsCancellationRequested) break; throw; }
                    _ = Task.Run(() => ReadTcpClient(input, client, token), token);
                }
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) break;
                Failure(input, error, 2500, token);
            }
            finally
            {
                try { listener?.Stop(); } catch { }
            }
        }
    }

    void ReadTcpClient(GameDayInput input, TcpClient client, CancellationToken token)
    {
        try
        {
            using (client)
            using (var reader = new StreamReader(client.GetStream(), Encoding.UTF8))
            {
                while (!token.IsCancellationRequested)
                {
                    var line = reader.ReadLine();
                    if (line is null) break;
                    if (!string.IsNullOrWhiteSpace(line)) HandleLine(input, line);
                }
            }
        }
        catch
        {
            // A client disconnecting is normal.
        }
    }

    void RunUdp(GameDayInput input, CancellationToken token)
    {
        UdpClient? udp = null;
        try
        {
            udp = new UdpClient(input.Port);
            using var registration = token.Register(() => { try { udp?.Close(); } catch { } });
            input.LastError = "";
            Say($"{input.Name} · listening on UDP {input.Host}:{input.Port}");
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    var data = udp.Receive(ref remote);
                    var text = Encoding.UTF8.GetString(data);
                    foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                        if (!string.IsNullOrWhiteSpace(line)) HandleLine(input, line);
                }
                catch (SocketException)
                {
                    if (token.IsCancellationRequested) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception error)
                {
                    if (token.IsCancellationRequested) break;
                    Failure(input, error, 500, token);
                }
            }
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) Failure(input, error, 2500, token);
        }
        finally
        {
            try { udp?.Close(); } catch { }
            try { udp?.Dispose(); } catch { }
        }
    }

    static IPAddress AddressFor(string? host)
    {
        var clean = (host ?? "").Trim();
        if (clean.Length == 0 || clean == "0.0.0.0" || clean == "*" || clean == "any") return IPAddress.Any;
        return IPAddress.TryParse(clean, out var address) ? address : IPAddress.Loopback;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCore(say: false);
        if (ReferenceEquals(Current, this)) Current = null;
    }
}
