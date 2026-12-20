using Godot;
using MonshouNoMusic.UI.Shell;

namespace MonshouNoMusic.UI.Navigation;

/// <summary>Secciones de primer nivel de la aplicación.</summary>
public enum Section : byte
{
    Library = 0,
    Playlists = 1,
    Queue = 2,
    Lyrics = 3,
    Visualizer = 4,
    Equalizer = 5,
    Settings = 6,
}

/// <summary>
/// Base de todas las páginas navegables. Construyen su contenido en <see cref="Build"/> (una vez, en el
/// primer <c>_Ready</c>), lo que permite reparentarlas entre layouts (vertical ↔ multipanel) sin perder
/// estado. <see cref="OnShown"/>/<see cref="OnHidden"/> permiten pausar trabajo (p. ej. el visualizador).
/// </summary>
public abstract partial class PageView : Control
{
    private bool _built;

    protected PageView()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    /// <summary>Título mostrado en la barra superior.</summary>
    public virtual string Title => string.Empty;

    /// <summary>Si es false, la página se libera al salir de la pila.</summary>
    public virtual bool KeepAlive => false;

    /// <summary>Barra superior propia: la página dibuja su cabecera (oculta la barra común).</summary>
    public virtual bool HidesTopBar => false;

    protected static UiContext? Ui => UiContext.Current;

    public bool IsShown { get; private set; }

    public override void _Ready()
    {
        if (_built)
        {
            return;
        }

        _built = true;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Build();
    }

    protected abstract void Build();

    public void NotifyShown()
    {
        IsShown = true;
        OnShown();
    }

    public void NotifyHidden()
    {
        IsShown = false;
        OnHidden();
    }

    protected virtual void OnShown()
    {
    }

    protected virtual void OnHidden()
    {
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            OnDispose();
        }
    }

    /// <summary>La página se va a liberar: cancelar suscripciones a eventos.</summary>
    protected virtual void OnDispose()
    {
    }

    /// <summary>Atrás dentro de la página (p. ej. cerrar búsqueda). True si lo consumió.</summary>
    public virtual bool HandleBack() => false;
}
