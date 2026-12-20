using System;
using System.Collections.Generic;
using Godot;

namespace MonshouNoMusic.UI.Navigation;

/// <summary>
/// Pila de navegación dentro de un contenedor de páginas.
/// <list type="bullet">
/// <item>Las páginas raíz de cada <see cref="Section"/> se crean una vez y se conservan (estado de scroll,
/// búsqueda…); las de detalle se liberan al hacer <see cref="Back"/> salvo <see cref="PageView.KeepAlive"/>.</item>
/// <item><see cref="Back"/> respeta: página → pila → sección por defecto; devuelve false en la raíz para que
/// el shell decida (doble "Atrás" para salir en Android).</item>
/// <item><see cref="Host"/> puede cambiar al cambiar de layout: las páginas se reparentan sin recrearse.</item>
/// </list>
/// </summary>
public sealed class NavigationController
{
    private readonly Dictionary<Section, PageView> _roots = [];
    private readonly List<PageView> _stack = [];
    private readonly Func<Section, PageView> _rootFactory;
    private Control _host;

    public NavigationController(Control host, Func<Section, PageView> rootFactory)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _rootFactory = rootFactory ?? throw new ArgumentNullException(nameof(rootFactory));
    }

    public Control Host => _host;

    public Section CurrentSection { get; private set; } = Section.Library;

    public PageView? Current => _stack.Count > 0 ? _stack[^1] : null;

    public int Depth => _stack.Count;

    public bool CanGoBack => _stack.Count > 1 || CurrentSection != Section.Library;

    /// <summary>Cambió la página visible (el shell actualiza título y botón atrás).</summary>
    public event Action? Changed;

    public PageView GetRoot(Section section)
    {
        if (!_roots.TryGetValue(section, out PageView? page))
        {
            page = _rootFactory(section);
            _roots[section] = page;
        }

        return page;
    }

    public void ShowSection(Section section)
    {
        PageView root = GetRoot(section);
        if (CurrentSection == section && _stack.Count == 1 && _stack[0] == root)
        {
            return;
        }

        PageView? previous = Current;
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            Detach(_stack[i], free: i > 0 && !_stack[i].KeepAlive);
        }

        _stack.Clear();
        CurrentSection = section;
        _stack.Add(root);
        Attach(root, previous);
    }

    public void Push(PageView page)
    {
        ArgumentNullException.ThrowIfNull(page);
        PageView? previous = Current;
        if (previous is not null)
        {
            Detach(previous, free: false);
        }

        _stack.Add(page);
        Attach(page, previous);
    }

    /// <summary>Atrás. Devuelve false si ya está en la raíz de la sección por defecto.</summary>
    public bool Back()
    {
        PageView? current = Current;
        if (current is not null && current.HandleBack())
        {
            return true;
        }

        if (_stack.Count > 1)
        {
            _stack.RemoveAt(_stack.Count - 1);
            Detach(current!, free: !current!.KeepAlive);
            Attach(_stack[^1], current);
            return true;
        }

        if (CurrentSection != Section.Library)
        {
            ShowSection(Section.Library);
            return true;
        }

        return false;
    }

    /// <summary>Cambia el contenedor (cambio de layout) reparentando la página visible.</summary>
    public void SetHost(Control host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host == _host)
        {
            return;
        }

        PageView? current = Current;
        if (current is not null && current.GetParent() == _host)
        {
            _host.RemoveChild(current);
            host.AddChild(current);
        }

        _host = host;
    }

    /// <summary>Libera todas las páginas (también las raíces fuera del árbol) al cerrar el shell.</summary>
    public void FreeAll()
    {
        foreach (PageView page in _stack)
        {
            if (GodotObject.IsInstanceValid(page) && page.GetParent() is null)
            {
                page.Free();
            }
        }

        foreach (PageView page in _roots.Values)
        {
            if (GodotObject.IsInstanceValid(page) && page.GetParent() is null)
            {
                page.Free();
            }
        }

        _stack.Clear();
        _roots.Clear();
    }

    private void Attach(PageView page, PageView? previous)
    {
        if (page.GetParent() is Node parent && parent != _host)
        {
            parent.RemoveChild(page);
        }

        if (page.GetParent() is null)
        {
            _host.AddChild(page);
        }

        page.Visible = true;
        page.NotifyShown();
        _ = previous;
        Changed?.Invoke();
    }

    private static void Detach(PageView page, bool free)
    {
        page.NotifyHidden();
        if (page.GetParent() is Node parent)
        {
            parent.RemoveChild(page);
        }

        if (free)
        {
            page.QueueFree();
        }
    }
}
