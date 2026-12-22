using System;
using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Storage.Settings;

/// <summary>
/// Ajustes en <c>settings.json</c> con escritura atómica (temporal + <c>File.Replace</c>, vía
/// <see cref="AtomicFile"/>). Serialización manual con <see cref="Utf8JsonWriter"/>/<see cref="JsonDocument"/>:
/// sin reflexión (seguro con trimming/AOT en Android) y tolerante a campos ausentes o de tipo
/// incorrecto. Un fichero corrupto se aparta como <c>settings.json.corrupt</c> y se usan valores por defecto.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore, IDisposable
{
    public const int SchemaVersion = 1;
    private const long MaxSettingsBytes = 1 << 20;

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppSettings _current = new();

    public JsonSettingsStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _path = Path.Join(dataDirectory, "settings.json");
    }

    public string FilePath => _path;

    public AppSettings Current => Volatile.Read(ref _current);

    public void Dispose() => _gate.Dispose();

    public async ValueTask<Result> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
            {
                Volatile.Write(ref _current, new AppSettings());
                return Result.Ok;
            }

            var info = new FileInfo(_path);
            if (info.Length > MaxSettingsBytes)
            {
                QuarantineCorrupt();
                return Result.Fail(ErrorCode.CorruptFile, "settings too large");
            }

            byte[] bytes = await File.ReadAllBytesAsync(_path, cancellationToken).ConfigureAwait(false);
            if (!TryParse(bytes, out AppSettings? parsed))
            {
                QuarantineCorrupt();
                Volatile.Write(ref _current, new AppSettings());
                return Result.Fail(ErrorCode.CorruptFile, "settings.json");
            }

            Volatile.Write(ref _current, parsed);
            return Result.Ok;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            Logger.Error(LogCategory.Storage, $"Settings load failed: {ex.Message}");
            return Result.Fail(AtomicFile.MapException(ex), ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<Result> SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var buffer = new ArrayBufferWriter<byte>(2048);
            Serialize(settings, buffer);
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            Result result = AtomicFile.WriteAllBytes(_path, buffer.WrittenSpan);
            if (result.IsSuccess)
            {
                Volatile.Write(ref _current, settings);
            }

            return result;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result.Fail(AtomicFile.MapException(ex), ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void QuarantineCorrupt()
    {
        try
        {
            File.Move(_path, _path + ".corrupt", overwrite: true);
            Logger.Warning(LogCategory.Storage, $"Corrupt settings moved to {_path}.corrupt; defaults restored");
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            Logger.Warning(LogCategory.Storage, $"Cannot quarantine corrupt settings: {ex.Message}");
        }
    }

    internal static void Serialize(AppSettings s, IBufferWriter<byte> output)
    {
        using var w = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        w.WriteNumber("version", SchemaVersion);
        w.WriteString("theme", s.Theme.ToString());
        w.WriteNumber("accentRgba", s.AccentRgba);
        w.WriteBoolean("accentFromArtworkOptIn", s.AccentFromArtwork);
        w.WriteString("orientation", s.Orientation.ToString());
        w.WriteBoolean("confirmBeforeDelete", s.ConfirmBeforeDelete);
        w.WriteBoolean("resumeLastSessionOnStart", s.ResumeLastSessionOnStart);

        AudioSettings a = s.Audio;
        w.WriteStartObject("audio");
        w.WriteNumber("volumeLinear", a.VolumeLinear);
        w.WriteBoolean("gaplessEnabled", a.GaplessEnabled);
        w.WriteNumber("crossfadeSeconds", a.CrossfadeSeconds);
        w.WriteString("replayGainMode", a.ReplayGainMode.ToString());
        w.WriteNumber("replayGainPreampDb", a.ReplayGainPreampDb);
        w.WriteBoolean("replayGainPreventClipping", a.ReplayGainPreventClipping);
        w.WriteBoolean("equalizerEnabled", a.EqualizerEnabled);
        w.WriteNumber("equalizerPreampDb", a.Equalizer.PreampDb);
        w.WriteStartArray("equalizerGainsDb");
        EqualizerGains gains = a.Equalizer.Gains;
        for (int i = 0; i < EqualizerGains.BandCount; i++)
        {
            w.WriteNumberValue(gains[i]);
        }

        w.WriteEndArray();
        w.WriteNumber("visualizerTargetFps", a.VisualizerTargetFps);
        w.WriteNumber("streamingBufferSeconds", a.StreamingBufferSeconds);
        w.WriteNumber("playbackSpeed", a.PlaybackSpeed);
        w.WriteBoolean("preservePitch", a.PreservePitch);
        w.WriteBoolean("resumeLongTracks", a.ResumeLongTracks);
        w.WriteEndObject();
        w.WriteEndObject();
        w.Flush();
    }

    internal static bool TryParse(ReadOnlySpan<byte> json, out AppSettings settings)
    {
        settings = new AppSettings();
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            using JsonDocument doc = JsonDocument.ParseValue(ref reader);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var defaults = new AppSettings();
            var audioDefaults = new AudioSettings();
            AudioSettings audio = audioDefaults;
            if (root.TryGetProperty("audio", out JsonElement a) && a.ValueKind == JsonValueKind.Object)
            {
                var preset = new EqualizerPreset { PreampDb = Clamp(GetFloat(a, "equalizerPreampDb", 0f), -24f, 24f) };
                if (a.TryGetProperty("equalizerGainsDb", out JsonElement gains) && gains.ValueKind == JsonValueKind.Array)
                {
                    int i = 0;
                    foreach (JsonElement g in gains.EnumerateArray())
                    {
                        if (i >= EqualizerGains.BandCount)
                        {
                            break;
                        }

                        preset.Gains[i++] = g.ValueKind == JsonValueKind.Number && g.TryGetSingle(out float v) && float.IsFinite(v)
                            ? Clamp(v, EqualizerBands.MinGainDb, EqualizerBands.MaxGainDb)
                            : 0f;
                    }
                }

                int fps = GetInt(a, "visualizerTargetFps", audioDefaults.VisualizerTargetFps);
                audio = new AudioSettings
                {
                    VolumeLinear = Clamp(GetFloat(a, "volumeLinear", audioDefaults.VolumeLinear), 0f, 1f),
                    GaplessEnabled = GetBool(a, "gaplessEnabled", audioDefaults.GaplessEnabled),
                    CrossfadeSeconds = Clamp(GetFloat(a, "crossfadeSeconds", 0f), 0f, 12f),
                    ReplayGainMode = GetEnum(a, "replayGainMode", audioDefaults.ReplayGainMode),
                    ReplayGainPreampDb = Clamp(GetFloat(a, "replayGainPreampDb", 0f), -15f, 15f),
                    ReplayGainPreventClipping = GetBool(a, "replayGainPreventClipping", audioDefaults.ReplayGainPreventClipping),
                    EqualizerEnabled = GetBool(a, "equalizerEnabled", false),
                    Equalizer = preset,
                    VisualizerTargetFps = fps >= 90 ? 120 : 60,
                    StreamingBufferSeconds = Clamp(GetFloat(a, "streamingBufferSeconds", audioDefaults.StreamingBufferSeconds), 0.5f, 10f),
                    PlaybackSpeed = AudioSettings.ClampSpeed(GetFloat(a, "playbackSpeed", 1f)),
                    PreservePitch = GetBool(a, "preservePitch", audioDefaults.PreservePitch),
                    ResumeLongTracks = GetBool(a, "resumeLongTracks", audioDefaults.ResumeLongTracks),
                };
            }

            settings = new AppSettings
            {
                Audio = audio,
                Theme = GetEnum(root, "theme", defaults.Theme),
                AccentRgba = root.TryGetProperty("accentRgba", out JsonElement accent) && accent.TryGetUInt32(out uint rgba) ? rgba : defaults.AccentRgba,
                // Clave nueva en 1.0.6: el antiguo "accentFromArtwork" (activo por defecto) se ignora a propósito.
                AccentFromArtwork = GetBool(root, "accentFromArtworkOptIn", defaults.AccentFromArtwork),
                Orientation = GetEnum(root, "orientation", defaults.Orientation),
                ConfirmBeforeDelete = GetBool(root, "confirmBeforeDelete", defaults.ConfirmBeforeDelete),
                ResumeLastSessionOnStart = GetBool(root, "resumeLastSessionOnStart", defaults.ResumeLastSessionOnStart),
            };
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // InvalidOperationException: UTF-8 inválido dentro de una cadena (se detecta al leerla) o
            // tipo de valor inesperado. Cualquier contenido así se trata como fichero corrupto.
            return false;
        }
    }

    private static float Clamp(float v, float min, float max) => float.IsFinite(v) ? Math.Clamp(v, min, max) : min;

    private static float GetFloat(JsonElement e, string name, float fallback) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out float f) && float.IsFinite(f) ? f : fallback;

    private static int GetInt(JsonElement e, string name, int fallback) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : fallback;

    private static bool GetBool(JsonElement e, string name, bool fallback) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private static TEnum GetEnum<TEnum>(JsonElement e, string name, TEnum fallback) where TEnum : struct, Enum =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String &&
        Enum.TryParse(v.GetString(), ignoreCase: true, out TEnum parsed) && Enum.IsDefined(parsed) ? parsed : fallback;
}
