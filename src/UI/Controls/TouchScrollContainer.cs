using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// <see cref="ScrollContainer"/> que se puede arrastrar con el dedo empezando encima de cualquier botón.
/// <para>
/// En Godot el arrastre táctil lo procesa el propio <see cref="ScrollContainer"/> en su <c>gui_input</c>,
/// pero el evento solo le llega si el control tocado lo deja pasar. Los botones, paneles e interruptores
/// usan <see cref="Control.MouseFilterEnum.Stop"/> por defecto, así que en Android solo se podía desplazar
/// tocando huecos vacíos (Ajustes, Ecualizador, editor de etiquetas…). Este contenedor cambia a
/// <see cref="Control.MouseFilterEnum.Pass"/> los descendientes que solo se pulsan; los que necesitan
/// arrastre propio (deslizadores, campos de texto, listas virtualizadas, otros scrolls) se dejan como están.
/// Al superar la zona muerta, el contenedor envía <c>NOTIFICATION_SCROLL_BEGIN</c> y los botones cancelan
/// su pulsación, así que desplazar nunca activa un botón por accidente.
/// </para>
/// Se aplica a lo que ya hay al entrar en el árbol y a lo que se añada después (filas reconstruidas).
/// No es un hot-path: solo actúa cuando se añaden nodos.
/// <para>
/// 1.0.6: tocar mientras la página aún se desliza por inercia solo la detiene, como en Android. Antes el
/// botón que pasaba bajo el dedo recibía la pulsación y se activaba (el «clic fantasma» que abría el
/// selector de carpetas en Ajustes).
/// </para>
/// </summary>
public sealed partial class TouchScrollContainer : ScrollContainer
{
    private SceneTree? _tree;
    private bool _moving;

    public override void _Ready()
    {
        ScrollStarted += () => _moving = true;
        ScrollEnded += () => _moving = false;
    }

    public override void _Input(InputEvent @event)
    {
        // El ratón emulado desde el dedo llega antes que el propio InputEventScreenTouch. Si la página se
        // está moviendo, se consume para que ningún botón lo reciba; el toque real sigue su camino y el
        // ScrollContainer detiene la inercia al recibirlo.
        if (_moving && @event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb
            && mb.Device == InputEvent.DeviceIdEmulation && IsVisibleInTree() && GetGlobalRect().HasPoint(mb.Position))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _EnterTree()
    {
        _tree = GetTree();
        _tree.NodeAdded += OnNodeAdded;
        MakePassThrough(this);
    }

    public override void _ExitTree()
    {
        if (_tree is not null)
        {
            _tree.NodeAdded -= OnNodeAdded;
            _tree = null;
        }
    }

    private void OnNodeAdded(Node node)
    {
        if (node is Control control && IsAncestorOf(control) && OwnsNode(control))
        {
            Apply(control);
        }
    }

    /// <summary>El nodo pertenece a este scroll y no a otro anidado más interno.</summary>
    private bool OwnsNode(Node node)
    {
        for (Node? p = node.GetParent(); p is not null && p != this; p = p.GetParent())
        {
            if (p is Virtualization.VirtualList)
            {
                return false;
            }
        }

        return true;
    }

    private static void MakePassThrough(Node root)
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is Virtualization.VirtualList)
            {
                continue;
            }

            if (child is Control control)
            {
                Apply(control);
            }

            MakePassThrough(child);
        }
    }

    /// <summary>Regla: solo se tocan controles de pulsación simple que bloquean el evento.</summary>
    public static bool ShouldPass(Control control) =>
        control.MouseFilter == MouseFilterEnum.Stop &&
        control is not (Range or LineEdit or TextEdit or ScrollContainer or ItemList or Tree or Virtualization.VirtualList or ColorPicker);

    private static void Apply(Control control)
    {
        if (ShouldPass(control))
        {
            control.MouseFilter = MouseFilterEnum.Pass;
        }
    }
}
