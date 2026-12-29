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
    /// <summary>Usar siempre el diálogo integrado (el de Android), para probarlo en escritorio.</summary>
    public static bool ForceBuiltIn { get; set; }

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

    private static readonly StringName EmbeddedBorder = "embedded_border";
    private static readonly StringName EmbeddedUnfocusedBorder = "embedded_unfocused_border";
    private static readonly StringName TitleHeight = "title_height";
    private const float DropDownMinWidth = 56;
    private static bool s_labelsRegistered;

    /// <summary>
    /// Las plantillas de exportación no traen las traducciones del editor, así que los rótulos internos del
    /// diálogo integrado salían en inglés. Se registran una vez para el idioma en uso.
    /// </summary>
    private static void EnsureSpanishLabels()
    {
        if (s_labelsRegistered)
        {
            return;
        }

        s_labelsRegistered = true;
        var translation = new Translation { Locale = TranslationServer.GetLocale() };
        translation.AddMessage("Path:", "Ruta:");
        translation.AddMessage("Directories & Files:", "Carpetas y archivos:");
        translation.AddMessage("File:", "Archivo:");
        translation.AddMessage("Open", "Abrir");
        translation.AddMessage("Cancel", "Cancelar");
        translation.AddMessage("Save", "Guardar");
        translation.AddMessage("Open a File", "Abrir un archivo");
        translation.AddMessage("Open a Directory", "Abrir una carpeta");
        translation.AddMessage("Select Current Folder", "Elegir esta carpeta");
        translation.AddMessage("Select This Folder", "Elegir esta carpeta");
        translation.AddMessage("Go to previous folder.", "Carpeta anterior.");
        translation.AddMessage("Go to next folder.", "Carpeta siguiente.");
        translation.AddMessage("Go to parent folder.", "Subir un nivel.");
        translation.AddMessage("Refresh files.", "Actualizar.");
        translation.AddMessage("Create Folder", "Crear carpeta");
        translation.AddMessage("Create a new folder.", "Crear una carpeta nueva.");
        translation.AddMessage("Name:", "Nombre:");
        translation.AddMessage("You don't have permission to access contents of this folder.", "No tienes permiso para ver el contenido de esta carpeta.");
        translation.AddMessage("Invalid extension, or empty filename.", "Extensión no válida o nombre vacío.");
        translation.AddMessage("All Recognized", "Todos los compatibles");
        translation.AddMessage("All Files", "Todos los archivos");
        TranslationServer.AddTranslation(translation);
    }

    private static void Show(Node owner, string title, string startDirectory, FileDialog.FileModeEnum mode, string[] filters, Action<string> onPicked) =>
        Wire(owner, Create(title, startDirectory, mode, filters), onPicked);

    private static FileDialog Create(string title, string startDirectory, FileDialog.FileModeEnum mode, string[] filters)
    {
        bool mobile = OS.HasFeature("mobile") || ForceBuiltIn;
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
        if (mobile)
        {
            // En un teléfono en vertical el diálogo completo no cabe (favoritos, recientes y barra de opciones
            // suman más de 600 dp de ancho) y quedaba cortado por la derecha: se deja solo lo imprescindible.
            dialog.FavoritesEnabled = false;
            dialog.RecentListEnabled = false;
            dialog.LayoutToggleEnabled = false;
            dialog.FileSortOptionsEnabled = false;
            dialog.HiddenFilesToggleEnabled = false;
            dialog.FileFilterToggleEnabled = false;
            dialog.DisplayMode = FileDialog.DisplayModeEnum.List;
            dialog.CancelButtonText = "Cancelar";
            dialog.OkButtonText = mode switch
            {
                FileDialog.FileModeEnum.OpenDir => "Elegir carpeta",
                FileDialog.FileModeEnum.SaveFile => "Guardar",
                _ => "Abrir",
            };
            EnsureSpanishLabels();
        }

        if (!string.IsNullOrEmpty(startDirectory) && System.IO.Directory.Exists(startDirectory))
        {
            dialog.CurrentDir = startDirectory;
        }

        return dialog;
    }

    private static void Wire(Node owner, FileDialog dialog, Action<string> onPicked)
    {
        owner.AddChild(dialog);
        if (!dialog.UseNativeDialog && dialog.GetThemeStylebox(EmbeddedBorder) is StyleBoxFlat border)
        {
            // El título de una ventana integrada se dibuja por encima de su marco: sin este margen quedaba
            // flotando sobre la página de detrás, sin fondo.
            var frame = (StyleBoxFlat)border.Duplicate();
            frame.ExpandMarginTop = Math.Max(frame.ExpandMarginTop, dialog.GetThemeConstant(TitleHeight) + 4);
            dialog.AddThemeStyleboxOverride(EmbeddedBorder, frame);
            dialog.AddThemeStyleboxOverride(EmbeddedUnfocusedBorder, frame);
        }

        if (!dialog.UseNativeDialog)
        {
            ShrinkDropDowns(dialog);
        }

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

    /// <summary>
    /// Los desplegables del diálogo (unidades y filtro) reservan el ancho de su texto. Una carpeta personal o una
    /// tarjeta SD con la ruta larga lo hacían más ancho que un teléfono en vertical.
    /// </summary>
    private static void ShrinkDropDowns(Node node)
    {
        foreach (Node child in node.GetChildren(includeInternal: true))
        {
            if (child is MenuButton or OptionButton)
            {
                if (child is OptionButton options)
                {
                    options.FitToLongestItem = false;
                }

                var button = (Button)child;
                button.ClipText = true;
                button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                button.CustomMinimumSize = new Vector2(Math.Max(button.CustomMinimumSize.X, DropDownMinWidth), button.CustomMinimumSize.Y);
            }

            ShrinkDropDowns(child);
        }
    }
}
