using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>Iconos vectoriales de la aplicación.</summary>
public enum IconKind : byte
{
    None = 0,
    Play,
    Pause,
    Next,
    Previous,
    Shuffle,
    Repeat,
    RepeatOne,
    Queue,
    Lyrics,
    Visualizer,
    Equalizer,
    Library,
    Album,
    Artist,
    Playlist,
    Settings,
    Search,
    Back,
    More,
    Close,
    Heart,
    HeartFilled,
    Edit,
    Delete,
    Folder,
    Add,
    Check,
    Sort,
    RotateLeft,
    RotateRight,
    Flip,
    Image,
    Car,
    Music,
    Volume,
    VolumeMute,
    ChevronDown,
    ChevronRight,
    Refresh,
    Genre,
    Import,
    Export,
    Lock,
    Smart,
    Drag,
    Info,
}

/// <summary>
/// Dibujo procedural de iconos (rejilla 24×24 escalada al rectángulo destino). Vectorial ⇒ nítido a
/// cualquier densidad sin texturas ni fuentes de iconos; los polígonos se construyen con
/// <c>stackalloc</c> y las sobrecargas <see cref="ReadOnlySpan{T}"/> de <see cref="CanvasItem"/>: Zero-GC.
/// </summary>
public static class IconPainter
{
    public static void Draw(CanvasItem ci, IconKind kind, Rect2 rect, Color color)
    {
        if (kind == IconKind.None || rect.Size.X <= 0 || rect.Size.Y <= 0)
        {
            return;
        }

        float side = MathF.Min(rect.Size.X, rect.Size.Y);
        var p = new Pen(ci, rect.Position + ((rect.Size - new Vector2(side, side)) * 0.5f), side / 24f, color);
        switch (kind)
        {
            case IconKind.Play:
                p.Tri(8, 5, 8, 19, 19, 12);
                break;
            case IconKind.Pause:
                p.Box(6, 5, 4, 14);
                p.Box(14, 5, 4, 14);
                break;
            case IconKind.Next:
                p.Tri(6, 6, 6, 18, 15, 12);
                p.Box(16, 6, 2.4f, 12);
                break;
            case IconKind.Previous:
                p.Tri(18, 6, 18, 18, 9, 12);
                p.Box(5.6f, 6, 2.4f, 12);
                break;
            case IconKind.Shuffle:
                p.Line(4, 17, 9, 17);
                p.Line(9, 17, 15, 7);
                p.Line(15, 7, 19, 7);
                p.Line(4, 7, 9, 7);
                p.Line(9, 7, 11, 10.3f);
                p.Line(13, 13.7f, 15, 17);
                p.Line(15, 17, 19, 17);
                p.Tri(18, 4.5f, 18, 9.5f, 21, 7);
                p.Tri(18, 14.5f, 18, 19.5f, 21, 17);
                break;
            case IconKind.Repeat:
            case IconKind.RepeatOne:
                p.Line(6, 11, 6, 8);
                p.Line(6, 8, 17, 8);
                p.Tri(16, 5, 16, 11, 20, 8);
                p.Line(18, 13, 18, 16);
                p.Line(18, 16, 7, 16);
                p.Tri(8, 13, 8, 19, 4, 16);
                if (kind == IconKind.RepeatOne)
                {
                    p.Line(12, 10.5f, 12, 14, 1.6f);
                }

                break;
            case IconKind.Queue:
                p.Line(4, 6, 16, 6);
                p.Line(4, 11, 16, 11);
                p.Line(4, 16, 11, 16);
                p.Tri(14, 13, 14, 20, 20, 16.5f);
                break;
            case IconKind.Lyrics:
                p.Line(4, 6, 20, 6);
                p.Line(4, 10, 20, 10);
                p.Line(4, 14, 14, 14);
                p.Line(4, 18, 11, 18);
                p.Dot(18, 18, 2.2f);
                p.Line(20, 18, 20, 12);
                break;
            case IconKind.Visualizer:
                p.Box(4, 12, 2.6f, 8);
                p.Box(8.5f, 6, 2.6f, 14);
                p.Box(13, 9, 2.6f, 11);
                p.Box(17.5f, 4, 2.6f, 16);
                break;
            case IconKind.Equalizer:
                p.Line(6, 4, 6, 20);
                p.Line(12, 4, 12, 20);
                p.Line(18, 4, 18, 20);
                p.Dot(6, 14, 2.6f);
                p.Dot(12, 8, 2.6f);
                p.Dot(18, 16, 2.6f);
                break;
            case IconKind.Library:
                p.Box(4, 4, 2.4f, 16);
                p.Box(9, 4, 2.4f, 16);
                p.Line(14.5f, 5, 19.5f, 19.5f, 2.4f);
                break;
            case IconKind.Album:
                p.Ring(12, 12, 8.5f);
                p.Dot(12, 12, 2.4f);
                break;
            case IconKind.Artist:
                p.Dot(12, 8, 4);
                p.Arc(12, 21, 7.5f, MathF.PI, MathF.Tau);
                break;
            case IconKind.Playlist:
                p.Line(4, 6, 15, 6);
                p.Line(4, 11, 15, 11);
                p.Line(4, 16, 10, 16);
                p.Dot(16, 17, 2.4f);
                p.Line(18.2f, 17, 18.2f, 9);
                p.Line(18.2f, 9, 21, 10);
                break;
            case IconKind.Settings:
                p.Ring(12, 12, 3.2f);
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathF.Tau / 8f;
                    float c = MathF.Cos(a), s = MathF.Sin(a);
                    p.Line(12 + (c * 6.5f), 12 + (s * 6.5f), 12 + (c * 9f), 12 + (s * 9f), 3f);
                }

                p.Ring(12, 12, 6.6f);
                break;
            case IconKind.Search:
                p.Ring(10.5f, 10.5f, 6);
                p.Line(15, 15, 20, 20, 2.6f);
                break;
            case IconKind.Back:
                p.Line(5, 12, 19, 12);
                p.Line(5, 12, 11, 6);
                p.Line(5, 12, 11, 18);
                break;
            case IconKind.More:
                p.Dot(12, 5.5f, 1.9f);
                p.Dot(12, 12, 1.9f);
                p.Dot(12, 18.5f, 1.9f);
                break;
            case IconKind.Close:
                p.Line(6, 6, 18, 18);
                p.Line(18, 6, 6, 18);
                break;
            case IconKind.Heart:
            case IconKind.HeartFilled:
                p.Heart(kind == IconKind.HeartFilled);
                break;
            case IconKind.Edit:
                p.Line(5, 19, 17, 7, 3f);
                p.Line(17, 7, 19, 5, 3f);
                p.Tri(3.5f, 20.5f, 4.5f, 16.5f, 7.5f, 19.5f);
                break;
            case IconKind.Delete:
                p.Line(5, 6, 19, 6);
                p.Line(10, 6, 10, 4);
                p.Line(10, 4, 14, 4);
                p.Line(14, 4, 14, 6);
                p.Line(6.5f, 6, 7.5f, 20);
                p.Line(7.5f, 20, 16.5f, 20);
                p.Line(16.5f, 20, 17.5f, 6);
                p.Line(10.5f, 10, 10.5f, 16);
                p.Line(13.5f, 10, 13.5f, 16);
                break;
            case IconKind.Folder:
                p.Line(3.5f, 6, 9, 6);
                p.Line(9, 6, 11, 8);
                p.Line(11, 8, 20.5f, 8);
                p.Line(20.5f, 8, 20.5f, 18.5f);
                p.Line(20.5f, 18.5f, 3.5f, 18.5f);
                p.Line(3.5f, 18.5f, 3.5f, 6);
                break;
            case IconKind.Add:
                p.Line(12, 5, 12, 19);
                p.Line(5, 12, 19, 12);
                break;
            case IconKind.Check:
                p.Line(5, 12.5f, 10, 17.5f);
                p.Line(10, 17.5f, 19, 7);
                break;
            case IconKind.Sort:
                p.Line(4, 7, 20, 7);
                p.Line(6.5f, 12, 17.5f, 12);
                p.Line(9.5f, 17, 14.5f, 17);
                break;
            case IconKind.RotateLeft:
            case IconKind.RotateRight:
                {
                    bool right = kind == IconKind.RotateRight;
                    float sgn = right ? 1f : -1f;
                    p.Arc(12, 13, 6.5f, right ? -MathF.PI * 0.5f : MathF.PI * 0.5f - MathF.PI, right ? MathF.PI : MathF.PI * 1.5f - MathF.PI);
                    p.Tri(12, 3.5f, 12, 9.5f, 12 + (sgn * 4.5f), 6.5f);
                    break;
                }

            case IconKind.Flip:
                p.Line(12, 3, 12, 21, 1.6f);
                p.Tri(10, 6, 10, 18, 3, 18);
                p.Tri(14, 6, 14, 18, 21, 18);
                break;
            case IconKind.Image:
                p.Line(4, 5, 20, 5);
                p.Line(20, 5, 20, 19);
                p.Line(20, 19, 4, 19);
                p.Line(4, 19, 4, 5);
                p.Tri(6, 17, 11, 10, 15, 17);
                p.Tri(12, 17, 15.5f, 12.5f, 18.5f, 17);
                p.Dot(16, 8.5f, 1.6f);
                break;
            case IconKind.Car:
                p.Line(4, 15, 4, 11.5f);
                p.Line(4, 11.5f, 7, 7);
                p.Line(7, 7, 17, 7);
                p.Line(17, 7, 20, 11.5f);
                p.Line(20, 11.5f, 20, 15);
                p.Line(20, 15, 4, 15);
                p.Dot(7.5f, 17, 2.2f);
                p.Dot(16.5f, 17, 2.2f);
                break;
            case IconKind.Music:
                p.Polygon(NoteOutline);
                break;
            case IconKind.Volume:
            case IconKind.VolumeMute:
                p.Box(4, 9, 4, 6);
                p.Tri(7, 9, 12, 4.5f, 12, 19.5f);
                p.Tri(7, 9, 12, 19.5f, 7, 15);
                if (kind == IconKind.Volume)
                {
                    p.Arc(13, 12, 4, -MathF.PI * 0.35f, MathF.PI * 0.35f);
                    p.Arc(13, 12, 7.5f, -MathF.PI * 0.35f, MathF.PI * 0.35f);
                }
                else
                {
                    p.Line(15, 9, 20, 15);
                    p.Line(20, 9, 15, 15);
                }

                break;
            case IconKind.ChevronDown:
                p.Line(6, 9, 12, 15);
                p.Line(12, 15, 18, 9);
                break;
            case IconKind.ChevronRight:
                p.Line(9, 6, 15, 12);
                p.Line(15, 12, 9, 18);
                break;
            case IconKind.Refresh:
                p.Arc(12, 12, 7, -MathF.PI * 0.3f, MathF.PI * 1.45f);
                p.Tri(17, 3.5f, 20.5f, 8.5f, 14.5f, 8.8f);
                break;
            case IconKind.Genre:
                p.Ring(8, 8, 3.2f);
                p.Ring(16, 8, 3.2f);
                p.Ring(8, 16, 3.2f);
                p.Ring(16, 16, 3.2f);
                break;
            case IconKind.Import:
                p.Line(12, 4, 12, 15);
                p.Line(12, 15, 7.5f, 10.5f);
                p.Line(12, 15, 16.5f, 10.5f);
                p.Line(5, 19, 19, 19);
                break;
            case IconKind.Export:
                p.Line(12, 15, 12, 4);
                p.Line(12, 4, 7.5f, 8.5f);
                p.Line(12, 4, 16.5f, 8.5f);
                p.Line(5, 19, 19, 19);
                break;
            case IconKind.Lock:
                p.Box(5.5f, 11, 13, 9);
                p.Arc(12, 11, 4, MathF.PI, MathF.Tau);
                p.Line(8, 11, 8, 10.5f);
                p.Line(16, 11, 16, 10.5f);
                break;
            case IconKind.Smart:
                p.Tri(12, 3, 14.5f, 9.5f, 9.5f, 9.5f);
                p.Tri(12, 21, 14.5f, 14.5f, 9.5f, 14.5f);
                p.Tri(3, 12, 9.5f, 9.5f, 9.5f, 14.5f);
                p.Tri(21, 12, 14.5f, 9.5f, 14.5f, 14.5f);
                p.Box(9.5f, 9.5f, 5, 5);
                break;
            case IconKind.Drag:
                p.Line(5, 9, 19, 9);
                p.Line(5, 15, 19, 15);
                break;
            case IconKind.Info:
                p.Ring(12, 12, 8.5f);
                p.Line(12, 11, 12, 17);
                p.Dot(12, 7.8f, 1.3f);
                break;
        }
    }

    /// <summary>
    /// Silueta de la corchea de la marca (la misma del icono de la app), vectorizada con potrace y
    /// simplificada a 54 vértices en la rejilla 24×24 (pares x, y). Array estático creado una vez: una propiedad
    /// <c>ReadOnlySpan&lt;float&gt; =&gt; [...]</c> asignaba un array en cada dibujo (lo detectó la prueba Zero-GC).
    /// </summary>
    private static readonly float[] NoteOutline = [9.243f, 21.944f, 9.836f, 21.786f, 10.427f, 21.541f, 10.994f, 21.218f, 11.37f, 20.92f, 12.157f, 20.051f, 12.445f, 19.484f, 12.629f, 18.957f, 12.681f, 17.191f, 12.689f, 7.429f, 13.335f, 7.613f, 14.062f, 7.944f, 14.776f, 8.366f, 15.358f, 8.812f, 15.722f, 9.214f, 16.049f, 9.707f, 16.569f, 10.921f, 16.818f, 12.032f, 16.803f, 13.487f, 16.484f, 14.626f, 15.611f, 16.999f, 16.026f, 16.44f, 16.53f, 15.316f, 16.987f, 13.976f, 17.286f, 12.733f, 17.358f, 12.033f, 17.324f, 11.213f, 17.173f, 10.407f, 16.952f, 9.76f, 16.56f, 8.982f, 16.012f, 8.155f, 13.878f, 5.608f, 13.286f, 4.761f, 12.996f, 4.14f, 12.792f, 3.443f, 12.702f, 2.804f, 12.689f, 2.0f, 11.998f, 2.0f, 12.002f, 17.375f, 11.181f, 17.143f, 10.452f, 17.097f, 9.642f, 17.214f, 8.894f, 17.507f, 8.066f, 17.989f, 7.414f, 18.542f, 6.868f, 19.299f, 6.662f, 19.93f, 6.65f, 20.405f, 6.767f, 20.869f, 6.99f, 21.255f, 7.369f, 21.638f, 7.696f, 21.83f, 8.16f, 21.959f, 8.692f, 21.999f];

    /// <summary>Pluma de dibujo en el espacio 24×24.</summary>
    private readonly ref struct Pen(CanvasItem ci, Vector2 origin, float scale, Color color)
    {
        private const float DefaultStroke = 2f;

        private Vector2 P(float x, float y) => origin + new Vector2(x * scale, y * scale);

        public void Line(float x1, float y1, float x2, float y2, float width = DefaultStroke)
        {
            float w = MathF.Max(1f, width * scale);
            Vector2 a = P(x1, y1);
            Vector2 b = P(x2, y2);
            ci.DrawLine(a, b, color, w, true);
            // Extremos redondeados
            ci.DrawCircle(a, w * 0.5f, color, true, -1f, true);
            ci.DrawCircle(b, w * 0.5f, color, true, -1f, true);
        }

        public void Tri(float x1, float y1, float x2, float y2, float x3, float y3)
        {
            Span<Vector2> pts = stackalloc Vector2[3];
            pts[0] = P(x1, y1);
            pts[1] = P(x2, y2);
            pts[2] = P(x3, y3);
            ci.DrawColoredPolygon(pts, color, ReadOnlySpan<Vector2>.Empty, null);
        }

        public void Box(float x, float y, float w, float h)
        {
            Span<Vector2> pts = stackalloc Vector2[4];
            pts[0] = P(x, y);
            pts[1] = P(x + w, y);
            pts[2] = P(x + w, y + h);
            pts[3] = P(x, y + h);
            ci.DrawColoredPolygon(pts, color, ReadOnlySpan<Vector2>.Empty, null);
        }

        public void Polygon(ReadOnlySpan<float> xy)
        {
            Span<Vector2> pts = stackalloc Vector2[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++)
            {
                pts[i] = P(xy[2 * i], xy[(2 * i) + 1]);
            }

            ci.DrawColoredPolygon(pts, color, ReadOnlySpan<Vector2>.Empty, null);
        }

        public void Dot(float x, float y, float r) => ci.DrawCircle(P(x, y), r * scale, color, true, -1f, true);

        public void Ring(float x, float y, float r, float width = DefaultStroke) =>
            ci.DrawArc(P(x, y), r * scale, 0, MathF.Tau, 40, color, MathF.Max(1f, width * scale), true);

        public void Arc(float x, float y, float r, float from, float to, float width = DefaultStroke)
        {
            float w = MathF.Max(1f, width * scale);
            ci.DrawArc(P(x, y), r * scale, from, to, 28, color, w, true);
        }

        public void Heart(bool filled)
        {
            Span<Vector2> pts = stackalloc Vector2[40];
            for (int i = 0; i < pts.Length; i++)
            {
                float t = i / (float)pts.Length * MathF.Tau;
                float hx = 16f * MathF.Pow(MathF.Sin(t), 3);
                float hy = (13f * MathF.Cos(t)) - (5f * MathF.Cos(2 * t)) - (2f * MathF.Cos(3 * t)) - MathF.Cos(4 * t);
                pts[i] = P(12f + (hx * 0.5f), 12.5f - (hy * 0.5f));
            }

            if (filled)
            {
                ci.DrawColoredPolygon(pts, color, ReadOnlySpan<Vector2>.Empty, null);
                return;
            }

            float w = MathF.Max(1f, DefaultStroke * scale);
            ci.DrawPolyline(pts, color, w, true);
            ci.DrawLine(pts[^1], pts[0], color, w, true);
        }
    }
}
