using System;
using Godot;
using MonshouNoMusic.Core.Contracts.UI;

namespace MonshouNoMusic.UI.Virtualization;

/// <summary>
/// Lista / rejilla virtualizada con <b>object pooling de nodos</b>: solo existen las filas que caben en
/// pantalla (+ margen). Al desplazar, las filas se reciclan (<see cref="IVirtualListDataSource{TRow}.Bind"/>)
/// en lugar de crearse o destruirse, por lo que 50 000 canciones cuestan lo mismo que 20.
/// <list type="bullet">
/// <item><b>Zero-GC al hacer scroll</b>: arrays preasignados, asignación índice→ranura por módulo (una fila
/// conserva su índice mientras sigue visible, sin re-bind), posiciones con structs, sin LINQ ni cadenas.</item>
/// <item>Entrada unificada: arrastre con ratón o dedo (<c>emulate_mouse_from_touch</c>), rueda, panorámica
/// de trackpad, barra de desplazamiento, teclado (↑ ↓ RePág AvPág Inicio Fin Intro) y scroll cinético con
/// rebote (<see cref="KineticScroller"/>).</item>
/// <item>Toque ⇒ <see cref="ItemActivated"/>; pulsación larga o clic derecho ⇒ <see cref="ItemContextRequested"/>.</item>
/// <item>Modo rejilla: con <see cref="GridMinCellWidth"/> &gt; 0 las columnas se calculan con el ancho.</item>
/// </list>
/// </summary>
[GlobalClass]
public sealed partial class VirtualList : Control
{
    private const int Overscan = 1;
    private const float DragSlop = 10f;
    private const float LongPressSeconds = 0.5f;
    private const int VelocitySamples = 5;

    private readonly VScrollBar _scrollBar = new();
    private IVirtualListDataSource<Control>? _source;
    private Func<Control>? _rowFactory;
    private Control[] _rows = [];
    private int[] _bound = [];
    private KineticScroller _kinetic;
    private double _scroll;
    private float _itemHeight = 64f;
    private int _columns = 1;
    private float _cellWidth;
    private bool _layoutDirty = true;
    private bool _bindDirty = true;
    private bool _syncingScrollBar;

    // Estado del puntero
    private bool _pointerDown;
    private bool _dragging;
    private int _hoverIndex = -1;

    // Toque con el dedo (ratón emulado por Godot desde la pantalla táctil): sin resaltado persistente de
    // selección, que en móvil se veía como una «selección fantasma» sobre la última fila tocada.
    private bool _touchPress;

    // El dedo se apoyó mientras la lista aún se deslizaba por inercia: ese toque solo la detiene (como en
    // Android), no activa la fila que pasaba por debajo.
    private bool _pressStoppedFling;
    private bool _longPressFired;
    private Vector2 _pressPosition;
    private double _pressScroll;
    private float _pressTime;
    private readonly float[] _sampleY = new float[VelocitySamples];
    private readonly double[] _sampleT = new double[VelocitySamples];
    private int _sampleCount;

    /// <summary>
    /// Reloj real para las muestras de velocidad. Antes se usaba el tiempo acumulado por frame: todos los
    /// eventos táctiles de un mismo frame (pantallas de 120 Hz) compartían marca y la inercia al soltar
    /// salía irregular o nula.
    /// </summary>
    private static double Now() => Time.GetTicksUsec() * 1e-6;

    public VirtualList()
    {
        ClipContents = true;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
    }

    /// <summary>Altura de cada fila en modo lista (dp).</summary>
    [Export(PropertyHint.Range, "24,400,1")]
    public float ItemHeight
    {
        get => _itemHeight;
        set
        {
            _itemHeight = Math.Max(1f, value);
            _layoutDirty = true;
        }
    }

    /// <summary>Ancho mínimo de celda para el modo rejilla (0 = lista de una columna).</summary>
    [Export] public float GridMinCellWidth { get; set; }

    /// <summary>Alto extra de celda sobre el ancho en modo rejilla (pie con texto).</summary>
    [Export] public float GridExtraHeight { get; set; } = 56f;

    /// <summary>Margen inferior adicional (p. ej. para el mini reproductor flotante).</summary>
    [Export] public float BottomPadding { get; set; }

    public int Count => _source?.Count ?? 0;

    public int Columns => _columns;

    public float CellWidth => _cellWidth;

    public float EffectiveItemHeight => GridMinCellWidth > 0 ? _cellWidth + GridExtraHeight : _itemHeight;

    public int SelectedIndex { get; private set; } = -1;

    public double ScrollOffset => _scroll;

    /// <summary>Nodos de fila creados (para verificar el pooling).</summary>
    public int PooledRowCount => _rows.Length;

    /// <summary>Re-binds realizados (diagnóstico de reciclaje).</summary>
    public long BindCount { get; private set; }

    public event Action<int>? ItemActivated;

    public event Action<int, Vector2>? ItemContextRequested;

    public event Action<int>? SelectionChanged;

    /// <summary>Configura la fuente de datos y la fábrica de filas (se llama una vez por vista).</summary>
    public void Setup(IVirtualListDataSource<Control> source, Func<Control> rowFactory)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(rowFactory);
        UnbindAll();
        foreach (Control row in _rows)
        {
            row.QueueFree();
        }

        _rows = [];
        _bound = [];
        _source = source;
        _rowFactory = rowFactory;
        _layoutDirty = true;
        _bindDirty = true;
    }

    /// <summary>Los datos cambiaron (recuento o contenido): re-bind de las filas visibles.</summary>
    public void Refresh(bool keepScroll = true)
    {
        if (!keepScroll)
        {
            _scroll = 0;
            _kinetic.Stop();
        }

        if (SelectedIndex >= Count)
        {
            SelectedIndex = -1;
        }

        Array.Fill(_bound, -1);
        _layoutDirty = true;
        _bindDirty = true;
    }

    /// <summary>Re-bind de las filas visibles sin invalidar el layout (p. ej. al llegar una página de datos).</summary>
    public void RebindVisible()
    {
        Array.Fill(_bound, -1);
        _bindDirty = true;
    }

    public void ScrollToIndex(int index, bool center = false)
    {
        if (index < 0 || index >= Count)
        {
            return;
        }

        EnsureLayout();
        int line = index / Math.Max(1, _columns);
        float h = EffectiveItemHeight;
        double target = center
            ? (line * (double)h) - ((Size.Y - h) * 0.5)
            : VirtualListMath.ScrollToReveal(_scroll, line, h, Size.Y);
        SetScroll(target);
    }

    /// <summary>Inicia un desplazamiento cinético programático (dp/s; negativo hacia arriba).</summary>
    public void Fling(double velocity)
    {
        _kinetic.Position = _scroll;
        _kinetic.Fling(velocity);
    }

    /// <summary>Quita la selección (sin fila resaltada).</summary>
    public void ClearSelection()
    {
        if (SelectedIndex < 0)
        {
            return;
        }

        SelectedIndex = -1;
        UpdateSelectionFlags();
        SelectionChanged?.Invoke(-1);
    }

    public void Select(int index, bool reveal = true)
    {
        int clamped = Count == 0 ? -1 : Math.Clamp(index, 0, Count - 1);
        if (clamped == SelectedIndex)
        {
            return;
        }

        SelectedIndex = clamped;
        if (reveal && clamped >= 0)
        {
            ScrollToIndex(clamped);
        }

        UpdateSelectionFlags();
        SelectionChanged?.Invoke(clamped);
    }

    public override void _Draw()
    {
        // Resaltado de la fila bajo el ratón (escritorio). Se dibuja en la lista, por debajo de las filas, así
        // que ninguna fila tiene que redibujarse ni saber que está resaltada.
        if (_hoverIndex < 0 || _hoverIndex >= Count)
        {
            return;
        }

        int cols = Math.Max(1, _columns);
        float h = EffectiveItemHeight;
        int line = _hoverIndex / cols;
        int col = _hoverIndex - (line * cols);
        var rect = new Rect2((col * _cellWidth) + 6f, (float)((line * (double)h) - _scroll) + 2f, _cellWidth - 12f, h - 4f);
        Color tint = MonshouNoMusic.UI.Controls.UiPalette.OnBackground with { A = 0.055f };
        MonshouNoMusic.UI.Controls.RoundedPainter.Fill(this, rect, tint, 12f);
    }

    private void SetHover(int index)
    {
        if (index != _hoverIndex)
        {
            _hoverIndex = index;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        _scrollBar.SetAnchorsPreset(LayoutPreset.RightWide);
        MouseExited += () => SetHover(-1);
        _scrollBar.OffsetLeft = -10;
        _scrollBar.MouseFilter = MouseFilterEnum.Stop;
        _scrollBar.FocusMode = FocusModeEnum.None;
        _scrollBar.ValueChanged += OnScrollBarChanged;
        AddChild(_scrollBar, false, InternalMode.Front);
        Resized += OnResized;
    }

    public override void _ExitTree()
    {
        // Al ocultar la página se sueltan las referencias (carátulas) de las filas; al volver al árbol
        // el siguiente _Process vuelve a enlazar las visibles.
        UnbindAll();
        _bindDirty = true;
        _pointerDown = false;
        _dragging = false;
    }

    private void OnResized()
    {
        _layoutDirty = true;
        _bindDirty = true;
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            // Página oculta (otra pestaña, layout distinto): ni layout ni binding, y se olvida una pulsación a
            // medias para que no dispare el menú contextual de una lista que ya no se ve.
            _pointerDown = false;
            _dragging = false;
            return;
        }

        EnsureLayout();
        int lines = LineCount();
        float h = EffectiveItemHeight;
        double maxScroll = Math.Max(0d, (lines * (double)h) + BottomPadding - Size.Y);

        if (_pointerDown && !_dragging && !_longPressFired)
        {
            _pressTime += (float)delta;
            if (_pressTime >= LongPressSeconds)
            {
                _longPressFired = true;
                int index = IndexAt(_pressPosition);
                if (index >= 0)
                {
                    if (!_touchPress)
                    {
                        Select(index, reveal: false);
                    }

                    ItemContextRequested?.Invoke(index, GetGlobalTransformWithCanvas() * _pressPosition);
                }
            }
        }

        if (!_pointerDown)
        {
            _kinetic.Position = _scroll;
            if (_kinetic.Step(delta, maxScroll) || _kinetic.Position != _scroll)
            {
                SetScrollRaw(_kinetic.Position);
            }
        }

        if (_bindDirty)
        {
            BindVisible();
        }
    }

    // ------------------------------------------------------------------ Layout y binding

    private int LineCount() => (Count + Math.Max(1, _columns) - 1) / Math.Max(1, _columns);

    private void EnsureLayout()
    {
        if (!_layoutDirty)
        {
            return;
        }

        _layoutDirty = false;
        float usable = Math.Max(1f, Size.X - (_scrollBar.Visible ? 10f : 0f));
        if (GridMinCellWidth > 0)
        {
            _columns = Math.Max(1, (int)(usable / GridMinCellWidth));
            _cellWidth = usable / _columns;
        }
        else
        {
            _columns = 1;
            _cellWidth = usable;
        }

        int lines = VirtualListMath.PoolSize(Size.Y, EffectiveItemHeight, Overscan);
        int needed = Math.Min(lines * _columns, Math.Max(_columns, Count + _columns));
        if (needed > _rows.Length && _rowFactory is not null)
        {
            // Crece solo al aumentar el viewport: nunca durante el scroll.
            int old = _rows.Length;
            Array.Resize(ref _rows, needed);
            Array.Resize(ref _bound, needed);
            for (int i = old; i < needed; i++)
            {
                Control row = _rowFactory();
                row.MouseFilter = MouseFilterEnum.Pass;
                row.Visible = false;
                AddChild(row);
                _rows[i] = row;
                _bound[i] = -1;
            }
        }

        Array.Fill(_bound, -1);
        _scroll = VirtualListMath.ClampScroll(_scroll, LineCount(), EffectiveItemHeight, Size.Y - BottomPadding);
        SyncScrollBar();
        _bindDirty = true;
    }

    private void BindVisible()
    {
        _bindDirty = false;
        IVirtualListDataSource<Control>? source = _source;
        if (source is null || _rows.Length == 0)
        {
            return;
        }

        int count = source.Count;
        int cols = Math.Max(1, _columns);
        float h = EffectiveItemHeight;
        VirtualListMath.VisibleRange(_scroll, Size.Y, h, LineCount(), Overscan, out int firstLine, out int lastLine);
        int first = Math.Min(count, firstLine * cols);
        int last = Math.Min(count, lastLine * cols);
        int pool = _rows.Length;

        // Ranuras fuera del rango visible: se ocultan y se liberan.
        for (int slot = 0; slot < pool; slot++)
        {
            int idx = _bound[slot];
            if (idx >= 0 && (idx < first || idx >= last || idx % pool != slot))
            {
                source.Unbind(_rows[slot]);
                _bound[slot] = -1;
            }
        }

        var size = new Vector2(_cellWidth, h);
        for (int index = first; index < last; index++)
        {
            int slot = index % pool;
            Control row = _rows[slot];
            if (_bound[slot] != index)
            {
                if (_bound[slot] >= 0)
                {
                    source.Unbind(row);
                }

                _bound[slot] = index;
                if (row is IVirtualRow vr)
                {
                    vr.BoundIndex = index;
                    vr.IsSelected = index == SelectedIndex;
                }

                source.Bind(index, row);
                BindCount++;
            }

            int line = index / cols;
            int col = index - (line * cols);
            row.Position = new Vector2(col * _cellWidth, (float)((line * (double)h) - _scroll));
            if (row.Size != size)
            {
                row.Size = size;
            }

            row.Visible = true;
        }

        for (int slot = 0; slot < pool; slot++)
        {
            if (_bound[slot] < 0 && _rows[slot].Visible)
            {
                _rows[slot].Visible = false;
            }
        }
    }

    private void UnbindAll()
    {
        if (_source is null)
        {
            return;
        }

        for (int slot = 0; slot < _rows.Length; slot++)
        {
            if (_bound[slot] >= 0)
            {
                _source.Unbind(_rows[slot]);
                _bound[slot] = -1;
            }
        }
    }

    private void UpdateSelectionFlags()
    {
        for (int slot = 0; slot < _rows.Length; slot++)
        {
            if (_rows[slot] is IVirtualRow vr && _bound[slot] >= 0)
            {
                bool selected = _bound[slot] == SelectedIndex;
                if (vr.IsSelected != selected)
                {
                    vr.IsSelected = selected;
                    _rows[slot].QueueRedraw();
                }
            }
        }
    }

    // ------------------------------------------------------------------ Scroll

    private void SetScroll(double value)
    {
        _kinetic.Stop();
        SetScrollRaw(VirtualListMath.ClampScroll(value, LineCount(), EffectiveItemHeight, Size.Y - BottomPadding));
    }

    private void SetScrollRaw(double value)
    {
        if (Math.Abs(value - _scroll) < 0.01)
        {
            return;
        }

        _scroll = value;
        _kinetic.Position = value;
        SyncScrollBar();
        _bindDirty = true;
        if (_hoverIndex >= 0)
        {
            // El contenido se movió bajo el cursor: la fila resaltada es la que queda ahora debajo.
            _hoverIndex = _dragging ? -1 : IndexAt(GetLocalMousePosition());
            QueueRedraw();
        }
    }

    private void SyncScrollBar()
    {
        double content = (LineCount() * (double)EffectiveItemHeight) + BottomPadding;
        bool needed = content > Size.Y + 1;
        _syncingScrollBar = true;
        _scrollBar.Visible = needed;
        _scrollBar.MaxValue = Math.Max(content, 1);
        _scrollBar.Page = Size.Y;
        _scrollBar.Value = Math.Clamp(_scroll, 0, Math.Max(0, content - Size.Y));
        _syncingScrollBar = false;
    }

    private void OnScrollBarChanged(double value)
    {
        if (!_syncingScrollBar)
        {
            SetScroll(value);
        }
    }

    private double MaxScroll() => Math.Max(0d, (LineCount() * (double)EffectiveItemHeight) + BottomPadding - Size.Y);

    // ------------------------------------------------------------------ Entrada

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton mb:
                HandleMouseButton(mb);
                break;
            case InputEventMouseMotion mm when _pointerDown:
                HandleDrag(mm.Position);
                AcceptEvent();
                break;
            case InputEventMouseMotion hover:
                // Solo ratón real: con el dedo (ratón emulado) el resaltado se quedaría pegado a la última fila.
                SetHover(hover.Device == InputEvent.DeviceIdEmulation ? -1 : IndexAt(hover.Position));
                break;
            case InputEventPanGesture pan:
                SetScroll(_scroll + (pan.Delta.Y * EffectiveItemHeight * 0.5f));
                AcceptEvent();
                break;
            case InputEventKey { Pressed: true } key:
                HandleKey(key);
                break;
        }
    }

    private void HandleMouseButton(InputEventMouseButton mb)
    {
        switch (mb.ButtonIndex)
        {
            case MouseButton.WheelUp when mb.Pressed:
                Wheel(-1f * Math.Max(1f, mb.Factor));
                AcceptEvent();
                return;
            case MouseButton.WheelDown when mb.Pressed:
                Wheel(Math.Max(1f, mb.Factor));
                AcceptEvent();
                return;
            case MouseButton.Right when mb.Pressed:
                {
                    int index = IndexAt(mb.Position);
                    if (index >= 0)
                    {
                        Select(index, reveal: false);
                        ItemContextRequested?.Invoke(index, mb.GlobalPosition);
                    }

                    AcceptEvent();
                    return;
                }

            case MouseButton.Left:
                break;
            default:
                return;
        }

        if (mb.Pressed)
        {
            _touchPress = mb.Device == InputEvent.DeviceIdEmulation;
            if (_touchPress)
            {
                SetHover(-1);
            }

            _pressStoppedFling = _kinetic.IsMoving;
            GrabFocus(true);
            _pointerDown = true;
            _dragging = false;
            _longPressFired = false;
            _pressTime = 0f;
            _pressPosition = mb.Position;
            _pressScroll = _scroll;
            _kinetic.Stop();
            _sampleCount = 0;
            AddSample(mb.Position.Y);
            AcceptEvent();
            return;
        }

        if (!_pointerDown)
        {
            return;
        }

        _pointerDown = false;
        if (_dragging)
        {
            _kinetic.Position = _scroll;
            _kinetic.Fling(-EstimateVelocity());
        }
        else if (!_longPressFired && !mb.Canceled && !_pressStoppedFling)
        {
            int index = IndexAt(mb.Position);
            if (index >= 0)
            {
                if (_touchPress)
                {
                    ClearSelection();
                }
                else
                {
                    Select(index, reveal: false);
                }

                ItemActivated?.Invoke(index);
            }
        }

        _pressStoppedFling = false;

        _dragging = false;
        AcceptEvent();
    }

    private void HandleDrag(Vector2 position)
    {
        if (!_dragging && position.DistanceTo(_pressPosition) > DragSlop)
        {
            _dragging = true;
        }

        if (_dragging)
        {
            double target = _pressScroll - (position.Y - _pressPosition.Y);
            double max = MaxScroll();
            if (target < 0)
            {
                target = -Math.Min(64, -target / 3); // resistencia elástica en el borde superior
            }
            else if (target > max)
            {
                target = max + Math.Min(64, (target - max) / 3);
            }

            SetScrollRaw(target);
            AddSample(position.Y);
        }
    }

    private void Wheel(float notches)
    {
        double step = Math.Max(EffectiveItemHeight, 48f) * 1.5 * notches;
        SetScroll(_scroll + step);
    }

    private void HandleKey(InputEventKey key)
    {
        int count = Count;
        if (count == 0)
        {
            return;
        }

        int cols = Math.Max(1, _columns);
        int pageItems = Math.Max(1, (int)(Size.Y / EffectiveItemHeight)) * cols;
        int current = SelectedIndex < 0 ? 0 : SelectedIndex;
        int next = key.Keycode switch
        {
            Key.Down => current + cols,
            Key.Up => current - cols,
            Key.Right when cols > 1 => current + 1,
            Key.Left when cols > 1 => current - 1,
            Key.Pagedown => current + pageItems,
            Key.Pageup => current - pageItems,
            Key.Home => 0,
            Key.End => count - 1,
            _ => int.MinValue,
        };

        if (next != int.MinValue)
        {
            Select(Math.Clamp(next, 0, count - 1));
            AcceptEvent();
            return;
        }

        if (key.Keycode is Key.Enter or Key.KpEnter or Key.Space && SelectedIndex >= 0)
        {
            ItemActivated?.Invoke(SelectedIndex);
            AcceptEvent();
        }
        else if (key.Keycode == Key.Menu && SelectedIndex >= 0)
        {
            ItemContextRequested?.Invoke(SelectedIndex, GetGlobalRect().GetCenter());
            AcceptEvent();
        }
    }

    /// <summary>Índice bajo una posición local (−1 si no hay elemento).</summary>
    public int IndexAt(Vector2 local)
    {
        if (local.X < 0 || local.Y < 0 || local.X > Size.X || local.Y > Size.Y)
        {
            return -1;
        }

        int line = (int)Math.Floor((local.Y + _scroll) / EffectiveItemHeight);
        int col = Math.Clamp((int)(local.X / Math.Max(1f, _cellWidth)), 0, Math.Max(1, _columns) - 1);
        int index = (line * Math.Max(1, _columns)) + col;
        return line >= 0 && index < Count ? index : -1;
    }

    private void AddSample(float y)
    {
        int i = _sampleCount % VelocitySamples;
        _sampleY[i] = y;
        _sampleT[i] = Now();
        _sampleCount++;
    }

    private double EstimateVelocity()
    {
        int n = Math.Min(_sampleCount, VelocitySamples);
        if (n < 2)
        {
            return 0;
        }

        int newest = (_sampleCount - 1) % VelocitySamples;
        int oldest = (_sampleCount - n) % VelocitySamples;
        double dt = _sampleT[newest] - _sampleT[oldest];
        if (dt <= 1e-4 || Now() - _sampleT[newest] > 0.1)
        {
            return 0; // el dedo se detuvo antes de soltar
        }

        return (_sampleY[newest] - _sampleY[oldest]) / dt;
    }
}
