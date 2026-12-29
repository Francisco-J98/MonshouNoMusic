using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Recortador interactivo de carátulas sobre <see cref="IArtworkEditor{TTexture}"/> (Fase 3).
/// <list type="bullet">
/// <item>Arrastrar dentro de la imagen mueve el recorte cuadrado; rueda, pellizco táctil
/// (<see cref="InputEventMagnifyGesture"/> o dos dedos con <see cref="InputEventScreenDrag"/>) o los
/// botones ± hacen zoom anclado en el centro del recorte.</item>
/// <item>Dibuja la imagen completa (contenida), oscurece lo que queda fuera del recorte y superpone la
/// regla de tercios. Las coordenadas se convierten con la escala de visualización
/// (pantalla ↔ píxeles de origen).</item>
/// </list>
/// </summary>
public sealed partial class ArtworkCropper : ThemedControl
{
    private IArtworkEditor<ImageTexture>? _editor;
    private ImageTexture? _preview;
    private bool _dragging;
    private Vector2 _last;
    private readonly Vector2[] _touches = new Vector2[2];
    private readonly bool[] _touchActive = new bool[2];
    private float _pinchDistance;

    public ArtworkCropper()
    {
        MouseFilter = MouseFilterEnum.Stop;
        CustomMinimumSize = new Vector2(0, 280);
        ClipContents = true;
    }

    /// <summary>El recorte cambió (la vista marca la carátula como modificada).</summary>
    public event Action? CropChanged;

    public void SetEditor(IArtworkEditor<ImageTexture>? editor)
    {
        _editor = editor;
        RefreshPreview();
    }

    /// <summary>Regenera la textura de vista previa (tras cargar, girar o voltear).</summary>
    public void RefreshPreview()
    {
        _preview = _editor is { IsLoaded: true } ? _editor.CreatePreviewTexture(1024) : null;
        QueueRedraw();
    }

    public void Zoom(float factor)
    {
        if (_editor is not { IsLoaded: true })
        {
            return;
        }

        _editor.ZoomCrop(factor);
        CropChanged?.Invoke();
        QueueRedraw();
    }

    private bool TryGetDisplay(out Rect2 display, out float scale)
    {
        display = default;
        scale = 0;
        if (_editor is not { IsLoaded: true })
        {
            return false;
        }

        float w = _editor.SourceWidth;
        float h = _editor.SourceHeight;
        if (w <= 0 || h <= 0 || Size.X <= 0 || Size.Y <= 0)
        {
            return false;
        }

        scale = MathF.Min(Size.X / w, Size.Y / h);
        var size = new Vector2(w * scale, h * scale);
        display = new Rect2((Size - size) * 0.5f, size);
        return true;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), UiPalette.SurfaceVariant);
        if (_preview is null || !TryGetDisplay(out Rect2 display, out float scale) || _editor is null)
        {
            float icon = MathF.Min(Size.X, Size.Y) * 0.3f;
            IconPainter.Draw(this, IconKind.Image, new Rect2((Size - new Vector2(icon, icon)) * 0.5f, new Vector2(icon, icon)), UiPalette.Muted);
            return;
        }

        DrawTextureRect(_preview, display, false);
        CropRegion crop = _editor.Crop;
        var rect = new Rect2(display.Position + new Vector2(crop.X * scale, crop.Y * scale), new Vector2(crop.Size * scale, crop.Size * scale));
        var shade = new Color(0, 0, 0, 0.55f);
        DrawRect(new Rect2(display.Position, new Vector2(display.Size.X, rect.Position.Y - display.Position.Y)), shade);
        DrawRect(new Rect2(new Vector2(display.Position.X, rect.End.Y), new Vector2(display.Size.X, display.End.Y - rect.End.Y)), shade);
        DrawRect(new Rect2(new Vector2(display.Position.X, rect.Position.Y), new Vector2(rect.Position.X - display.Position.X, rect.Size.Y)), shade);
        DrawRect(new Rect2(new Vector2(rect.End.X, rect.Position.Y), new Vector2(display.End.X - rect.End.X, rect.Size.Y)), shade);
        Color line = Colors.White with { A = 0.9f };
        DrawRect(rect, line, false, 2f);
        Color thirds = Colors.White with { A = 0.35f };
        for (int i = 1; i <= 2; i++)
        {
            float t = i / 3f;
            DrawLine(new Vector2(rect.Position.X + (rect.Size.X * t), rect.Position.Y), new Vector2(rect.Position.X + (rect.Size.X * t), rect.End.Y), thirds, 1f);
            DrawLine(new Vector2(rect.Position.X, rect.Position.Y + (rect.Size.Y * t)), new Vector2(rect.End.X, rect.Position.Y + (rect.Size.Y * t)), thirds, 1f);
        }

        float handle = 14f;
        DrawRect(new Rect2(rect.Position - new Vector2(2, 2), new Vector2(handle, 4)), line);
        DrawRect(new Rect2(rect.Position - new Vector2(2, 2), new Vector2(4, handle)), line);
        DrawRect(new Rect2(rect.End - new Vector2(handle - 2, 2), new Vector2(handle, 4)), line);
        DrawRect(new Rect2(rect.End - new Vector2(2, handle - 2), new Vector2(4, handle)), line);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_editor is not { IsLoaded: true } || !TryGetDisplay(out _, out float scale))
        {
            return;
        }

        switch (@event)
        {
            case InputEventScreenTouch touch when touch.Index < 2:
                _touchActive[touch.Index] = touch.Pressed;
                _touches[touch.Index] = touch.Position;
                _pinchDistance = _touchActive[0] && _touchActive[1] ? _touches[0].DistanceTo(_touches[1]) : 0;
                break;
            case InputEventScreenDrag drag when drag.Index < 2 && _touchActive[0] && _touchActive[1]:
                _touches[drag.Index] = drag.Position;
                float distance = _touches[0].DistanceTo(_touches[1]);
                if (_pinchDistance > 1 && distance > 1)
                {
                    // Separar los dedos = acercar = recorte más pequeño (factor < 1).
                    _editor.ZoomCrop(_pinchDistance / distance);
                    CropChanged?.Invoke();
                    QueueRedraw();
                }

                _pinchDistance = distance;
                _dragging = false;
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } mb:
                _dragging = mb.Pressed && !(_touchActive[0] && _touchActive[1]);
                _last = mb.Position;
                AcceptEvent();
                break;
            case InputEventMouseMotion mm when _dragging:
                Vector2 delta = (mm.Position - _last) / scale;
                _last = mm.Position;
                _editor.PanCrop(delta.X, delta.Y);
                CropChanged?.Invoke();
                QueueRedraw();
                AcceptEvent();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }:
                Zoom(0.92f);
                AcceptEvent();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }:
                Zoom(1.08f);
                AcceptEvent();
                break;
            case InputEventMagnifyGesture magnify when magnify.Factor > 0:
                Zoom(1f / magnify.Factor);
                AcceptEvent();
                break;
        }
    }
}
