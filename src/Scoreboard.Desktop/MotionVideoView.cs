using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The picture inside a video box on a timeline. A transition or a score celebration can carry a
/// clip in its own box on the canvas, and it plays here: looped for as long as the hand-over or
/// celebration runs, keyed when the operator picked a chroma colour, and silent unless they asked
/// for its sound. It uses the same decoded-picture drawing as a scorebug video element, so a shader
/// can key it and the builder preview shows exactly what an audience output shows.
/// </summary>
public sealed class MotionVideoView : Grid, IDisposable
{
    readonly MotionPiece _piece;
    readonly MediaPlayer _player;
    readonly VideoDrawing _drawing;
    readonly DrawingBrush _brush;
    readonly Rectangle _video;
    readonly RectangleGeometry _clip = new();
    ChromaKeyEffect? _chromaKey;
    bool _opened;
    bool _disposed;
    bool _failed;
    // A loop restarts only when the decoder actually reported the end, so a short clip cannot be
    // retriggered by a timer while it is still playing.
    bool _restarting;

    public MotionVideoView(MotionPiece piece)
    {
        _piece = piece;
        ClipToBounds = true;
        Clip = _clip;
        SizeChanged += (_, _) => SyncClip();
        IsHitTestVisible = false;

        _player = new MediaPlayer
        {
            IsMuted = piece.MuteAudio,
            Volume = piece.MuteAudio ? 0 : 1,
            ScrubbingEnabled = false
        };
        _drawing = new VideoDrawing { Player = _player, Rect = new Rect(0, 0, 16, 9) };
        _brush = new DrawingBrush(_drawing)
        {
            Stretch = piece.PreserveAspect ? Stretch.Uniform : Stretch.UniformToFill,
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center
        };
        _video = new Rectangle { Fill = _brush, Stretch = Stretch.Fill, IsHitTestVisible = false };
        Children.Add(_video);

        _player.MediaOpened += (_, _) =>
        {
            _opened = true;
            FitVideo();
            // A take that was already running when the view was rebuilt starts from the top again:
            // a transition sting is authored to be seen from its first frame.
            try { _player.Position = TimeSpan.Zero; _player.Play(); } catch { }
        };
        _player.MediaEnded += (_, _) => Loop();
        // A missing or unsupported file leaves the box empty rather than crashing the show.
        _player.MediaFailed += (_, _) => { _failed = true; };
        ApplyChromaKey();

        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
    }

    /// <summary>The box this view draws, in design pixels.</summary>
    public MotionPiece Piece => _piece;

    void Start()
    {
        if (_disposed || _failed || string.IsNullOrWhiteSpace(_piece.MediaPath)) return;
        if (!File.Exists(_piece.MediaPath)) { _failed = true; return; }
        try
        {
            _player.Open(new Uri(System.IO.Path.GetFullPath(_piece.MediaPath)));
        }
        catch { _failed = true; }
    }

    void Stop()
    {
        try { _player.Pause(); } catch { }
    }

    void Loop()
    {
        if (_disposed || !_opened || !_piece.LoopVideo || _restarting) return;
        _restarting = true;
        try
        {
            _player.Position = TimeSpan.Zero;
            _player.Play();
        }
        catch { }
        finally { _restarting = false; }
    }

    void FitVideo()
    {
        var width = _player.NaturalVideoWidth;
        var height = _player.NaturalVideoHeight;
        if (width > 0 && height > 0) _drawing.Rect = new Rect(0, 0, width, height);
        SyncClip();
    }

    void SyncClip() => _clip.Rect = new Rect(0, 0, Math.Max(0, ActualWidth), Math.Max(0, ActualHeight));

    /// <summary>
    /// Keys the piece's chroma colour out of the picture. A blank colour or a zero tolerance
    /// leaves the clip untouched, which is what an operator who never chose a key expects.
    /// </summary>
    void ApplyChromaKey()
    {
        Color? colour = null;
        var text = (_piece.ChromaKeyColor ?? "").Trim();
        if (text.Length > 0)
        {
            try
            {
                if (ColorConverter.ConvertFromString(text) is Color parsed) colour = parsed;
            }
            catch { }
        }
        if (colour is null || _piece.ChromaKeyTolerance <= 0)
        {
            _chromaKey = null;
            _video.Effect = null;
            return;
        }
        _chromaKey ??= new ChromaKeyEffect();
        _chromaKey.KeyColor = colour.Value;
        _chromaKey.Tolerance = _piece.ChromaKeyTolerance;
        _video.Effect = _chromaKey;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _player.Stop(); } catch { }
        try { _player.Close(); } catch { }
        _video.Effect = null;
        _chromaKey = null;
    }
}
