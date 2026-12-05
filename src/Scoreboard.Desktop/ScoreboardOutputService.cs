using System.IO.Ports;
using System.Text;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Drives plain serial scoreboards. Each board shows one field, and ScorePlus only writes when the
/// digits for that field change, so a two-digit play clock board receives "40", "39" … while a
/// second board on another port carries the score or the period. Boards are independent: one that
/// is unplugged or slow never holds up the others or the console.
/// </summary>
public sealed class ScoreboardOutputService : IDisposable
{
    sealed class Line
    {
        public required ScoreboardOutput Output { get; init; }
        public SerialPort? Port { get; set; }
        public string Last { get; set; } = "";
        public bool Failed { get; set; }
    }

    readonly List<Line> _lines = [];
    readonly object _gate = new();

    /// <summary>Plain status text for the hardware window; already marshalled by the caller.</summary>
    public event Action<string>? Status;

    public bool IsRunning
    {
        get { lock (_gate) return _lines.Count > 0; }
    }

    public IReadOnlyList<string> Names
    {
        get { lock (_gate) return _lines.Select(line => line.Output.Name).ToArray(); }
    }

    /// <summary>Opens every board that is switched on and has a port.</summary>
    public void Start(IEnumerable<ScoreboardOutput> outputs)
    {
        Stop();
        var opened = 0;
        var failures = new List<string>();
        lock (_gate)
        {
            foreach (var output in outputs)
            {
                var copy = output.Copy();
                copy.Normalize();
                if (!copy.IsWired) continue;
                var line = new Line { Output = copy };
                try
                {
                    line.Port = new SerialPort(copy.Port, copy.BaudRate, Parity.None, 8, StopBits.One)
                    {
                        WriteTimeout = 300,
                        ReadTimeout = 300,
                        Handshake = Handshake.None,
                        DtrEnable = true,
                        RtsEnable = true
                    };
                    line.Port.Open();
                    _lines.Add(line);
                    opened++;
                }
                catch (Exception error)
                {
                    try { line.Port?.Dispose(); } catch { }
                    failures.Add($"{copy.Name} ({copy.Port}): {error.Message}");
                }
            }
        }
        foreach (var failure in failures) Status?.Invoke(failure);
        if (opened > 0) Status?.Invoke($"{opened} scoreboard output{(opened == 1 ? "" : "s")} connected.");
    }

    public void Stop()
    {
        lock (_gate)
        {
            foreach (var line in _lines)
            {
                try { line.Port?.Close(); } catch { }
                try { line.Port?.Dispose(); } catch { }
            }
            _lines.Clear();
        }
    }

    /// <summary>Sends every board its field. A board whose value has not changed is not written again.</summary>
    public void Publish(GameState state)
    {
        if (state is null) return;
        lock (_gate)
        {
            foreach (var line in _lines)
            {
                if (line.Port is null || line.Failed) continue;
                var text = line.Output.Render(state);
                if (text == line.Last) continue;
                try
                {
                    var bytes = Encoding.ASCII.GetBytes(text);
                    line.Port.Write(bytes, 0, bytes.Length);
                    line.Last = text;
                }
                catch (Exception error)
                {
                    // One bad cable must not spam the log at clock speed, and must not stall the console.
                    line.Failed = true;
                    Status?.Invoke($"{line.Output.Name}: {error.Message}");
                }
            }
        }
    }

    public void Dispose() => Stop();
}
