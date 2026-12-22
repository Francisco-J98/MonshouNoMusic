using System;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.UI.Layout;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Data;

/// <summary>
/// Punto único de cambio de ajustes desde la UI: aplica al instante (tema, acento, orientación, audio,
/// ecualizador) y persiste con <i>debounce</i> (0,6 s) para no escribir el JSON en cada movimiento de un
/// deslizador. La escritura es atómica (temp + replace, Fase 1/2). Solo hilo principal.
/// </summary>
public sealed class SettingsCoordinator
{
    private const double SaveDelaySeconds = 0.6;

    private readonly ISettingsStore _store;
    private readonly ThemeService _theme;
    private readonly IAudioEngine? _engine;
    private readonly IEqualizer? _equalizer;
    private AppSettings _current;
    private double _saveCountdown = -1;
    private bool _saving;

    public SettingsCoordinator(ISettingsStore store, ThemeService theme, IAudioEngine? engine, IEqualizer? equalizer)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _engine = engine;
        _equalizer = equalizer;
        _current = store.Current;
    }

    public AppSettings Current => _current;

    public OrientationController? Orientation { get; set; }

    /// <summary>
    /// Se invoca con los ajustes de audio cada vez que cambian (y al cargarlos): el shell lo usa para aplicar
    /// la velocidad a la salida y avisar al controlador de reproducción.
    /// </summary>
    public Action<AudioSettings>? AudioApplied { get; set; }

    /// <summary>Incrementa con cada cambio (las vistas de ajustes lo comparan para refrescarse).</summary>
    public int Version { get; private set; }

    public bool HasPendingSave => _saveCountdown >= 0 || _saving;

    /// <summary>Recarga desde el almacén (tras el arranque asíncrono) y aplica todo.</summary>
    public void ReloadFromStore()
    {
        _current = _store.Current;
        ApplyAll();
        Version++;
    }

    public void Update(Func<AppSettings, AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        AppSettings previous = _current;
        AppSettings next = mutate(previous);
        // Solo referencia: la igualdad de records con EqualizerGains (InlineArray) no compara todas las bandas.
        if (ReferenceEquals(next, previous))
        {
            return;
        }

        _current = next;
        ApplyDiff(previous, next);
        Version++;
        _saveCountdown = SaveDelaySeconds;
    }

    public void UpdateAudio(Func<AudioSettings, AudioSettings> mutate) =>
        Update(s => s with { Audio = mutate(s.Audio) });

    /// <summary>Avanza el debounce de guardado (llamado por el shell cada frame).</summary>
    public void Tick(double delta)
    {
        if (_saveCountdown < 0 || _saving)
        {
            return;
        }

        _saveCountdown -= delta;
        if (_saveCountdown <= 0)
        {
            _saveCountdown = -1;
            _ = SaveAsync();
        }
    }

    /// <summary>Guarda inmediatamente si hay cambios pendientes (al pasar a segundo plano o cerrar).</summary>
    public Task FlushAsync()
    {
        if (_saveCountdown < 0)
        {
            return Task.CompletedTask;
        }

        _saveCountdown = -1;
        return SaveAsync();
    }

    private async Task SaveAsync()
    {
        _saving = true;
        try
        {
            AppSettings snapshot = _current;
            var result = await _store.SaveAsync(snapshot, default).ConfigureAwait(true);
            if (result.IsFailure)
            {
                Logger.Log(LogLevel.Warning, LogCategory.Storage, $"No se pudieron guardar los ajustes: {result.Error} {result.Detail}");
            }
        }
        finally
        {
            _saving = false;
        }
    }

    public void ApplyAll()
    {
        AppSettings s = _current;
        _theme.SetMode(s.Theme);
        _theme.SetAccent(s.AccentRgba, s.AccentFromArtwork);
        _engine?.ApplySettings(s.Audio);
        if (_engine is not null)
        {
            _engine.Volume = s.Audio.VolumeLinear;
        }

        ApplyEqualizer(s.Audio);
        AudioApplied?.Invoke(s.Audio);
        if (Orientation is not null)
        {
            Orientation.Preference = s.Orientation;
        }
    }

    private void ApplyDiff(AppSettings a, AppSettings b)
    {
        if (a.Theme != b.Theme)
        {
            _theme.SetMode(b.Theme);
        }

        if (a.AccentRgba != b.AccentRgba || a.AccentFromArtwork != b.AccentFromArtwork)
        {
            _theme.SetAccent(b.AccentRgba, b.AccentFromArtwork);
        }

        if (a.Orientation != b.Orientation && Orientation is not null)
        {
            Orientation.Preference = b.Orientation;
        }

        if (!ReferenceEquals(a.Audio, b.Audio))
        {
            _engine?.ApplySettings(b.Audio);
            AudioApplied?.Invoke(b.Audio);
            if (_engine is not null && a.Audio.VolumeLinear != b.Audio.VolumeLinear)
            {
                _engine.Volume = b.Audio.VolumeLinear;
            }

            if (a.Audio.EqualizerEnabled != b.Audio.EqualizerEnabled || !SamePreset(a.Audio.Equalizer, b.Audio.Equalizer))
            {
                ApplyEqualizer(b.Audio);
            }
        }
    }

    private void ApplyEqualizer(AudioSettings audio)
    {
        if (_equalizer is null)
        {
            return;
        }

        EqualizerPreset preset = audio.Equalizer;
        _equalizer.ApplyPreset(in preset);
        _equalizer.Enabled = audio.EqualizerEnabled;
    }

    private static bool SamePreset(EqualizerPreset a, EqualizerPreset b)
    {
        if (a.PreampDb != b.PreampDb)
        {
            return false;
        }

        for (int i = 0; i < EqualizerGains.BandCount; i++)
        {
            if (a.Gains[i] != b.Gains[i])
            {
                return false;
            }
        }

        return true;
    }
}
