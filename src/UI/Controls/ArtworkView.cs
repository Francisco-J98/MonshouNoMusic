using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Layout;
using MonshouNoMusic.UI.Shell;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Carátula asíncrona servida por la caché LRU de texturas (Fase 3).
/// <list type="bullet">
/// <item>Pide el tamaño físico necesario (dp × densidad, normalizado por la caché a 64…1024 px).</item>
/// <item>Mientras está pendiente sondea <c>TryGet</c> (búsqueda en diccionario, Zero-GC) hasta 4 s;
/// la caché decodifica en segundo plano y sube a GPU unas pocas texturas por frame.</item>
/// <item>Dibujo "cover" (recorte centrado) o marcador con nota musical si no hay carátula.</item>
/// <item>Desplazamiento horizontal opcional (<see cref="SlideOffset"/>) para el gesto de swipe.</item>
/// </list>
/// </summary>
[GlobalClass]
public sealed partial class ArtworkView : ThemedControl
{
    // Con almacenamiento lento (SD) la primera decodificación de una carátula grande tarda más de 4 s: antes la
    // vista se rendía y se quedaba con el marcador aunque la imagen llegara después.
    private const float PendingTimeoutSeconds = 15f;
    private const string RoundedShaderPath = "res://assets/shaders/rounded_rect.gdshader";

    private static readonly StringName ParamRectSize = "rect_size";
    private static readonly StringName ParamRadius = "radius";
    private static readonly StringName ParamSlide = "slide";

    private ShaderMaterial? _rounded;
    private Vector2 _shaderSize = new(-1, -1);
    private float _shaderRadius = -1f;
    private float _shaderSlide = float.NaN;

    private ArtworkKey _key;
    private TrackId _track;
    private int _requestPx;
    private ImageTexture? _texture;
    private bool _pending;
    private float _pendingTime;
    private float _slide;
    private float _fade = 1f;

    public ArtworkView()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _EnterTree()
    {
        // Recorte redondeado con borde suavizado también para la imagen (antes solo el marcador era redondo y
        // las carátulas se veían con esquinas en pico). Un material por vista: los parámetros son suyos.
        if (_rounded is null && ResourceLoader.Exists(RoundedShaderPath) && ResourceLoader.Load(RoundedShaderPath) is Shader shader)
        {
            _rounded = new ShaderMaterial { Shader = shader };
            Material = _rounded;
        }
    }

    /// <summary>Envía al shader solo los parámetros que cambiaron (sin asignaciones).</summary>
    private void SyncShader(Vector2 size)
    {
        if (_rounded is null)
        {
            return;
        }

        if (size != _shaderSize)
        {
            _shaderSize = size;
            _rounded.SetShaderParameter(ParamRectSize, size);
        }

        if (CornerRadius != _shaderRadius)
        {
            _shaderRadius = CornerRadius;
            _rounded.SetShaderParameter(ParamRadius, CornerRadius);
        }

        if (_slide != _shaderSlide)
        {
            _shaderSlide = _slide;
            _rounded.SetShaderParameter(ParamSlide, _slide);
        }
    }

    /// <summary>Radio de esquinas del marcador (dp).</summary>
    [Export] public float CornerRadius { get; set; } = 8f;

    /// <summary>Tamaño mínimo pedido a la caché (px físicos).</summary>
    [Export] public int MinRequestPx { get; set; } = 64;

    /// <summary>Desplazamiento horizontal del dibujo (swipe en la carátula).</summary>
    public float SlideOffset
    {
        get => _slide;
        set
        {
            if (Math.Abs(_slide - value) > 0.01f)
            {
                _slide = value;
                QueueRedraw();
            }
        }
    }

    public ArtworkKey Key => _key;

    public bool HasTexture => _texture is not null;

    public void SetArtwork(ArtworkKey key, TrackId track)
    {
        if (key == _key && track == _track && (_texture is not null || _pending))
        {
            return;
        }

        _key = key;
        _track = track;
        _texture = null;
        _pending = false;
        _requestPx = 0;
        if (key.IsValid)
        {
            Resolve(request: true);
        }

        QueueRedraw();
    }

    public void Clear()
    {
        _key = ArtworkKey.None;
        _track = TrackId.None;
        _texture = null;
        _pending = false;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_pending)
        {
            _pendingTime += (float)delta;
            Resolve(request: false);
            if (_pending && _pendingTime > PendingTimeoutSeconds)
            {
                _pending = false;
            }
        }

        if (_fade < 1f)
        {
            _fade = Math.Min(1f, _fade + ((float)delta * 5f));
            QueueRedraw();
        }
    }

    private void Resolve(bool request)
    {
        IArtworkCache<ImageTexture>? cache = UiContext.Current?.Artwork;
        if (cache is null || !_key.IsValid)
        {
            _pending = false;
            return;
        }

        if (_requestPx == 0)
        {
            float side = MathF.Max(Size.X, Size.Y);
            _requestPx = Math.Max(MinRequestPx, (int)MathF.Ceiling((side <= 0 ? 64f : side) * UiScale.Density));
        }

        if (cache.TryGet(_key, _requestPx, out ImageTexture? texture) && texture is not null)
        {
            bool wasPending = _pending;
            _texture = texture;
            _pending = false;
            _fade = wasPending ? 0f : 1f;
            QueueRedraw();
            return;
        }

        if (request)
        {
            cache.Request(_key, _track, _requestPx);
            _pending = true;
            _pendingTime = 0f;
        }
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        if (size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        SyncShader(size);
        var rect = new Rect2(new Vector2(_slide, 0), size);
        Color placeholder = UiPalette.SurfaceVariant;
        if (_texture is null || _fade < 1f)
        {
            if (_rounded is not null)
            {
                DrawRect(rect, placeholder); // el shader recorta las esquinas
            }
            else
            {
                DrawRoundedRect(rect, placeholder, CornerRadius);
            }

            float icon = MathF.Min(size.X, size.Y) * 0.42f;
            IconPainter.Draw(this, IconKind.Music, new Rect2(rect.GetCenter() - new Vector2(icon, icon) * 0.5f, new Vector2(icon, icon)), UiPalette.Muted with { A = 0.6f });
        }

        if (_texture is not null)
        {
            Vector2 tex = _texture.GetSize();
            if (tex.X <= 0 || tex.Y <= 0)
            {
                return;
            }

            // "Cover": recorte centrado que respeta la relación de aspecto del control.
            float targetAspect = size.X / size.Y;
            float texAspect = tex.X / tex.Y;
            Rect2 src = texAspect > targetAspect
                ? new Rect2((tex.X - (tex.Y * targetAspect)) * 0.5f, 0, tex.Y * targetAspect, tex.Y)
                : new Rect2(0, (tex.Y - (tex.X / targetAspect)) * 0.5f, tex.X, tex.X / targetAspect);
            DrawTextureRectRegion(_texture, rect, src, new Color(1, 1, 1, _fade));
        }
    }

    private void DrawRoundedRect(Rect2 rect, Color color, float radius)
    {
        float r = MathF.Min(radius, MathF.Min(rect.Size.X, rect.Size.Y) * 0.5f);
        if (r <= 0.5f)
        {
            DrawRect(rect, color);
            return;
        }

        DrawRect(new Rect2(rect.Position.X + r, rect.Position.Y, rect.Size.X - (2 * r), rect.Size.Y), color);
        DrawRect(new Rect2(rect.Position.X, rect.Position.Y + r, rect.Size.X, rect.Size.Y - (2 * r)), color);
        DrawCircle(rect.Position + new Vector2(r, r), r, color, true, -1f, true);
        DrawCircle(rect.Position + new Vector2(rect.Size.X - r, r), r, color, true, -1f, true);
        DrawCircle(rect.Position + new Vector2(r, rect.Size.Y - r), r, color, true, -1f, true);
        DrawCircle(rect.End - new Vector2(r, r), r, color, true, -1f, true);
    }
}
