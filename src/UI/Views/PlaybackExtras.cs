using System;
using System.Globalization;
using Godot;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Temporizador de apagado y velocidad de reproducción: textos y diálogos compartidos por el reproductor a
/// pantalla completa y por Ajustes. Nada de esto corre por frame salvo <see cref="SleepButtonText"/>, que
/// devuelve cadenas ya creadas (sin asignaciones).
/// </summary>
public static class PlaybackExtras
{
    /// <summary>Velocidades ofrecidas (0,5× a 2×).</summary>
    public static ReadOnlySpan<float> Speeds => SpeedValues;

    // Array estático: SpeedIndex se consulta cada frame desde el reproductor y no debe asignar.
    private static readonly float[] SpeedValues = [0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f];

    private static readonly string[] SpeedLabels = ["0,5×", "0,75×", "1×", "1,25×", "1,5×", "1,75×", "2×"];

    private static readonly int[] SleepMinutes = [5, 15, 30, 45, 60, 90, 120];

    private static readonly string[] SleepLabels =
    [
        "5 minutos", "15 minutos", "30 minutos", "45 minutos", "1 hora", "1 hora y media", "2 horas",
        "Al terminar esta canción", "Desactivar temporizador",
    ];

    public const string SleepIdleText = "Temporizador";

    public const string SleepEndOfTrackText = "Apagar al acabar";

    /// <summary>Texto fijo del botón con cuenta atrás; el tiempo va en una etiqueta aparte (<see cref="SleepTimeText"/>).</summary>
    public const string SleepTimedText = "Apagar en";

    /// <summary>Etiqueta de la velocidad más cercana a <paramref name="speed"/> («1,25×»).</summary>
    public static string SpeedLabel(float speed) => SpeedLabels[SpeedIndex(speed)];

    /// <summary>Índice en <see cref="Speeds"/> de la velocidad más cercana.</summary>
    public static int SpeedIndex(float speed)
    {
        ReadOnlySpan<float> speeds = Speeds;
        int best = 2;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < speeds.Length; i++)
        {
            float distance = MathF.Abs(speeds[i] - speed);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    /// <summary>Texto del botón del temporizador según su estado. Devuelve constantes (sin asignaciones).</summary>
    public static string SleepButtonText(UiContext ui) => (ui.Playback?.SleepTimer.Mode ?? SleepTimerMode.Off) switch
    {
        SleepTimerMode.Timed => SleepTimedText,
        SleepTimerMode.EndOfTrack => SleepEndOfTrackText,
        _ => SleepIdleText,
    };

    /// <summary>
    /// Tiempo que queda («12:34») o cadena vacía si no hay cuenta atrás. Sale de la caché de duraciones, así
    /// que consultarlo cada frame no genera basura.
    /// </summary>
    public static string SleepTimeText(UiContext ui)
    {
        if (ui.Playback is not { } playback)
        {
            return string.Empty;
        }

        SleepTimerStatus status = playback.SleepTimer;
        return status.Mode == SleepTimerMode.Timed ? ui.Durations.Get(Math.Ceiling(status.Remaining.TotalSeconds)) : string.Empty;
    }

    public static void ShowSleepTimer(UiContext ui)
    {
        if (ui.Playback is not { } playback || ui.Dialogs is not { } dialogs)
        {
            return;
        }

        bool active = playback.SleepTimer.IsActive;
        ReadOnlySpan<string> options = active ? SleepLabels : SleepLabels.AsSpan(0, SleepLabels.Length - 1);
        dialogs.Choose("Temporizador de apagado", options, choice => ApplySleepChoice(ui, playback, choice));
    }

    private static void ApplySleepChoice(UiContext ui, IPlaybackController playback, int choice)
    {
        if (choice < 0)
        {
            return;
        }

        if (choice < SleepMinutes.Length)
        {
            playback.StartSleepTimer(TimeSpan.FromMinutes(SleepMinutes[choice]));
            ui.Toast(string.Concat("La música se pausará en ", SleepLabels[choice], "."));
        }
        else if (choice == SleepMinutes.Length)
        {
            playback.SleepAtEndOfTrack();
            ui.Toast("La música se detendrá al terminar esta canción.");
        }
        else
        {
            playback.CancelSleepTimer();
            ui.Toast("Temporizador desactivado.");
        }
    }

    public static void ShowSpeed(UiContext ui)
    {
        if (ui.SettingsCoordinator is not { } settings || ui.Dialogs is not { } dialogs)
        {
            return;
        }

        int current = SpeedIndex(settings.Current.Audio.PlaybackSpeed);
        var options = new string[SpeedLabels.Length];
        for (int i = 0; i < options.Length; i++)
        {
            string label = i == 2 ? "1× (normal)" : SpeedLabels[i];
            options[i] = i == current ? string.Concat("✓  ", label) : label;
        }

        dialogs.Choose("Velocidad de reproducción", options, choice =>
        {
            if (choice >= 0)
            {
                SetSpeed(ui, Speeds[choice]);
            }
        });
    }

    public static void SetSpeed(UiContext ui, float speed)
    {
        speed = AudioSettings.ClampSpeed(speed);
        ui.SettingsCoordinator?.UpdateAudio(a => a.PlaybackSpeed == speed ? a : a with { PlaybackSpeed = speed });
    }

    /// <summary>«3 h 25 min», «48 min» o «menos de 1 min».</summary>
    public static string FormatListeningTime(TimeSpan time)
    {
        long minutes = (long)Math.Round(time.TotalMinutes);
        if (minutes < 1)
        {
            return time > TimeSpan.Zero ? "menos de 1 min" : "0 min";
        }

        if (minutes < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{minutes} min");
        }

        long hours = minutes / 60;
        if (hours < 48)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{hours} h {minutes % 60} min");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{hours / 24} d {hours % 24} h");
    }

    /// <summary>Botón de texto compacto para la fila de extras del reproductor.</summary>
    internal static Button PillButton(string text, string tooltip, Action onPressed)
    {
        Button button = UiFactory.Button(text, onPressed);
        button.TooltipText = tooltip;
        button.CustomMinimumSize = new Vector2(0, 48);
        button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return button;
    }
}
