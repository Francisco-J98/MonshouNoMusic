using System;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Shell;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Enlace reutilizable entre el estado de reproducción y un conjunto de controles (reproductor completo,
/// mini reproductor, barra de transporte desktop y modo coche).
/// <para><b>Hot-path Zero-GC</b>: <see cref="Update"/> se llama cada frame; lee el
/// <see cref="PlaybackSnapshot"/> (struct), mueve el deslizador (sin redibujar si no cambia un píxel) y
/// solo cambia la etiqueta de tiempo cuando cambia el segundo, con cadenas de <c>DurationLabelCache</c>.
/// Los textos de título/artista se asignan únicamente cuando cambia la pista (versión del modelo).</para>
/// </summary>
public sealed class PlayerBinding
{
    private int _version = -1;
    private long _elapsedSecond = -1;
    private long _totalSecond = -1;
    private PlaybackState _state = (PlaybackState)255;
    private ShuffleMode _shuffle = (ShuffleMode)255;
    private RepeatMode _repeat = (RepeatMode)255;
    private bool _favorite;

    public Label? Title { get; init; }

    public Label? Artist { get; init; }

    public Label? Album { get; init; }

    public ArtworkView? Artwork { get; init; }

    public ValueSlider? Seek { get; init; }

    public Label? Elapsed { get; init; }

    public Label? Total { get; init; }

    public IconButton? PlayPause { get; init; }

    public IconButton? Shuffle { get; init; }

    public IconButton? Repeat { get; init; }

    public IconButton? Favorite { get; init; }

    /// <summary>Barra fina de progreso (mini reproductor): valor 0..1.</summary>
    public ProgressLine? Progress { get; init; }

    /// <summary>Texto cuando no hay pista.</summary>
    public string IdleTitle { get; init; } = "Nada en reproducción";

    public Track? Track { get; private set; }

    /// <summary>Conecta los botones con el controlador de reproducción (una vez).</summary>
    public void Wire(IconButton? previous, IconButton? next)
    {
        if (PlayPause is not null)
        {
            PlayPause.Pressed += static () => UiContext.Current?.Playback?.TogglePlayPause();
        }

        if (previous is not null)
        {
            previous.Pressed += static () => UiContext.Current?.Playback?.Previous();
        }

        if (next is not null)
        {
            next.Pressed += static () => UiContext.Current?.Playback?.Next();
        }

        if (Shuffle is not null)
        {
            Shuffle.Pressed += ToggleShuffle;
        }

        if (Repeat is not null)
        {
            Repeat.Pressed += CycleRepeat;
        }

        if (Favorite is not null)
        {
            Favorite.Pressed += ToggleFavorite;
        }

        if (Seek is not null)
        {
            Seek.ValueChanged += OnSeekDragged;
            Seek.ValueCommitted += static seconds => UiContext.Current?.Playback?.Seek(seconds);
        }
    }

    public static void ToggleShuffle()
    {
        UiContext? ui = UiContext.Current;
        if (ui?.Playback is { } p)
        {
            p.Queue.Shuffle = p.Queue.Shuffle == ShuffleMode.On ? ShuffleMode.Off : ShuffleMode.On;
            TrackActions.PublishQueue(ui);
            ui.Toast(p.Queue.Shuffle == ShuffleMode.On ? "Aleatorio activado" : "Aleatorio desactivado");
        }
    }

    public static void CycleRepeat()
    {
        UiContext? ui = UiContext.Current;
        if (ui?.Playback is { } p)
        {
            p.Queue.Repeat = p.Queue.Repeat switch
            {
                RepeatMode.Off => RepeatMode.All,
                RepeatMode.All => RepeatMode.One,
                _ => RepeatMode.Off,
            };
            ui.Toast(p.Queue.Repeat switch
            {
                RepeatMode.All => "Repetir todo",
                RepeatMode.One => "Repetir una",
                _ => "Repetición desactivada",
            });
        }
    }

    private void ToggleFavorite()
    {
        UiContext? ui = UiContext.Current;
        if (ui is not null && Track is not null)
        {
            _ = TrackActions.ToggleFavoriteAsync(ui, Track);
        }
    }

    private void OnSeekDragged(double seconds)
    {
        UiContext? ui = UiContext.Current;
        if (ui is not null && Elapsed is not null)
        {
            Elapsed.Text = ui.Durations.Get(seconds);
            _elapsedSecond = (long)seconds;
        }
    }

    /// <summary>Actualiza los controles. Llamar cada frame desde <c>_Process</c> del propietario.</summary>
    public void Update(UiContext ui)
    {
        if (ui.NowPlaying.Version != _version)
        {
            _version = ui.NowPlaying.Version;
            ApplyTrack(ui, ui.NowPlaying.Track);
        }

        PlaybackSnapshot s = ui.Engine?.Snapshot ?? PlaybackSnapshot.Idle;
        double duration = s.DurationSeconds > 0 ? s.DurationSeconds : Track?.Audio.Duration.TotalSeconds ?? 0;
        double position = Math.Clamp(s.PositionSeconds, 0, Math.Max(0, duration));

        if (Seek is not null && !Seek.IsDragging)
        {
            if (Seek.MaxValue != Math.Max(1, duration))
            {
                Seek.MaxValue = Math.Max(1, duration);
            }

            Seek.Value = position;
        }

        if (Progress is not null)
        {
            Progress.Value = duration > 0 ? position / duration : 0;
        }

        if (Elapsed is not null && (Seek is null || !Seek.IsDragging))
        {
            long second = (long)position;
            if (second != _elapsedSecond)
            {
                _elapsedSecond = second;
                Elapsed.Text = ui.Durations.Get(position);
            }
        }

        if (Total is not null)
        {
            long total = (long)duration;
            if (total != _totalSecond)
            {
                _totalSecond = total;
                Total.Text = ui.Durations.Get(duration);
            }
        }

        if (s.State != _state)
        {
            _state = s.State;
            if (PlayPause is not null)
            {
                bool playing = s.State is PlaybackState.Playing or PlaybackState.Loading or PlaybackState.Buffering;
                PlayPause.Glyph = playing ? IconKind.Pause : IconKind.Play;
                PlayPause.TooltipText = playing ? "Pausa" : "Reproducir";
            }
        }

        if (ui.Playback is { } p)
        {
            ShuffleMode shuffle = p.Queue.Shuffle;
            if (shuffle != _shuffle && Shuffle is not null)
            {
                _shuffle = shuffle;
                Shuffle.Active = shuffle == ShuffleMode.On;
            }

            RepeatMode repeat = p.Queue.Repeat;
            if (repeat != _repeat && Repeat is not null)
            {
                _repeat = repeat;
                Repeat.Active = repeat != RepeatMode.Off;
                Repeat.Glyph = repeat == RepeatMode.One ? IconKind.RepeatOne : IconKind.Repeat;
            }
        }

        bool favorite = Track?.Stats.IsFavorite == true;
        if (Favorite is not null && favorite != _favorite)
        {
            _favorite = favorite;
            Favorite.Glyph = favorite ? IconKind.HeartFilled : IconKind.Heart;
            Favorite.Active = favorite;
        }
    }

    private void ApplyTrack(UiContext ui, Track? track)
    {
        Track = track;
        _totalSecond = -1;
        _elapsedSecond = -1;
        if (track is null)
        {
            SetText(Title, IdleTitle);
            SetText(Artist, string.Empty);
            SetText(Album, string.Empty);
            Artwork?.Clear();
            return;
        }

        SetText(Title, track.DisplayTitle);
        SetText(Artist, track.Metadata.Artist.Length > 0 ? track.Metadata.Artist : "Artista desconocido");
        SetText(Album, track.Metadata.Album);
        Artwork?.SetArtwork(track.Artwork, track.Id);
        _favorite = !track.Stats.IsFavorite; // fuerza refresco del icono
        _ = ui;
    }

    private static void SetText(Label? label, string text)
    {
        if (label is not null)
        {
            label.Text = text;
        }
    }
}
