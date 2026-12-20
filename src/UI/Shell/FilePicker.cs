using System;
using Godot;

namespace MonshouNoMusic.UI.Shell;

/// <summary>
/// Selector de carpetas/archivos del sistema de ficheros real.
/// <list type="bullet">
/// <item>Desktop: diálogo nativo del SO (<c>UseNativeDialog</c>; portal XDG en Linux) con
/// <see cref="FileDialog.AccessEnum.Filesystem"/>.</item>
/// <item>Android: diálogo integrado de Godot (el nativo devuelve URIs <c>content://</c> que el escáner por
/// rutas no puede usar); con <c>READ_MEDIA_AUDIO</c> se navegan las rutas de <c>/storage/…</c>.</item>
/// </list>
/// El nodo se crea por uso y se libera al cerrarse.
/// </summary>
public static class FilePicker
{
    public static void PickDirectory(Node owner, string title, string startDirectory, Action<string> onPicked) =>
        Show(owner, title, startDirectory, FileDialog.FileModeEnum.OpenDir, [], onPicked);

    public static void PickFile(Node owner, string title, string startDirectory, string[] filters, Action<string> onPicked) =>
        Show(owner, title, startDirectory, FileDialog.FileModeEnum.OpenFile, filters, onPicked);

    public static void SaveFile(Node owner, string title, string startDirectory, string fileName, string[] filters, Action<string> onPicked)
    {
        FileDialog dialog = Create(title, startDirectory, FileDialog.FileModeEnum.SaveFile, filters);
        dialog.CurrentFile = fileName;
        Wire(owner, dialog, onPicked);
    }

    private static void Show(Node owner, string title, string startDirectory, FileDialog.FileModeEnum mode, string[] filters, Action<string> onPicked) =>
        Wire(owner, Create(title, startDirectory, mode, filters), onPicked);

    private static FileDialog Create(string title, string startDirectory, FileDialog.FileModeEnum mode, string[] filters)
    {
        bool mobile = OS.HasFeature("mobile");
        var dialog = new FileDialog
        {
            Title = title,
            FileMode = mode,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = !mobile,
            Filters = filters,
            ShowHiddenFiles = false,
            Exclusive = true,
        };
        if (!string.IsNullOrEmpty(startDirectory) && System.IO.Directory.Exists(startDirectory))
        {
            dialog.CurrentDir = startDirectory;
        }

        return dialog;
    }

    private static void Wire(Node owner, FileDialog dialog, Action<string> onPicked)
    {
        owner.AddChild(dialog);
        dialog.DirSelected += dir =>
        {
            onPicked(dir);
            dialog.QueueFree();
        };
        dialog.FileSelected += file =>
        {
            onPicked(file);
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        Vector2 visible = owner.GetViewport().GetVisibleRect().Size;
        dialog.PopupCentered(new Vector2I((int)Math.Min(760, visible.X - 16), (int)Math.Min(560, visible.Y - 16)));
    }
}
