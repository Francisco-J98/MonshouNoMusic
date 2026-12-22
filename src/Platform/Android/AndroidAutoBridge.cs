using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Platform.Abstractions;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Android Auto (y cualquier navegador multimedia del sistema): atiende las peticiones que llegan del
/// <c>MediaBrowserService</c> del plugin con el <see cref="MediaBrowseCatalog"/>.
/// <para>Las señales llegan por el hilo de Godot, también con la app en segundo plano (el caso normal en el
/// coche). El trabajo —consultas SQLite— se hace en el pool y la respuesta vuelve al plugin por JNI.</para>
/// </summary>
public sealed class AndroidAutoBridge : IDisposable
{
    private readonly AndroidPluginBridge _plugin;
    private readonly MediaBrowseCatalog _catalog;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public AndroidAutoBridge(AndroidPluginBridge plugin, MediaBrowseCatalog catalog)
    {
        _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _plugin.BrowseRequested += OnBrowseRequested;
        _plugin.PlayRequested += OnPlayRequested;
    }

    private void OnBrowseRequested(int requestId, string parentId) => _ = Task.Run(() => BrowseAsync(requestId, parentId));

    private void OnPlayRequested(int kind, string value) => _ = Task.Run(() => PlayAsync(kind, value));

    private async Task BrowseAsync(int requestId, string parentId)
    {
        IReadOnlyList<BrowseItem> items = [];
        try
        {
            items = await _catalog.GetChildrenAsync(parentId, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Apagado: se responde vacío para no dejar esperando al coche.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Platform, ex, "Android Auto: catálogo");
        }

        try
        {
            var ids = new string[items.Count];
            var titles = new string[items.Count];
            var subtitles = new string[items.Count];
            var flags = new int[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                BrowseItem item = items[i];
                ids[i] = item.Id;
                titles[i] = item.Title;
                subtitles[i] = item.Subtitle;
                flags[i] = (item.Browsable ? AndroidPluginContract.BrowseFlags.Browsable : 0)
                    | (item.Playable ? AndroidPluginContract.BrowseFlags.Playable : 0);
            }

            _plugin.ProvideChildren(requestId, ids, titles, subtitles, flags);
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Platform, ex, "Android Auto: respuesta");
        }
    }

    private async Task PlayAsync(int kind, string value)
    {
        try
        {
            bool played = kind == AndroidPluginContract.PlayRequestKind.Search
                ? await _catalog.PlaySearchAsync(value, _cts.Token).ConfigureAwait(false)
                : await _catalog.PlayAsync(value, _cts.Token).ConfigureAwait(false);
            if (played)
            {
                _plugin.NotifyCatalogChanged(MediaBrowseCatalog.Queue);
            }
            else
            {
                Logger.Log(LogLevel.Info, LogCategory.Platform, $"Android Auto: nada que reproducir para la petición {kind}.");
            }
        }
        catch (OperationCanceledException)
        {
            // Apagado.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Platform, ex, "Android Auto: reproducir");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _plugin.BrowseRequested -= OnBrowseRequested;
        _plugin.PlayRequested -= OnPlayRequested;
        _cts.Cancel();
        _cts.Dispose();
    }
}
