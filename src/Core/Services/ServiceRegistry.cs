using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace MonshouNoMusic.Core.Services;

/// <summary>
/// Registro de servicios minimalista (composition root). Las búsquedas NO son hot-path: los
/// consumidores deben resolver una vez y guardar la referencia en un campo.
/// <para>Al liberar, los servicios <see cref="IDisposable"/>/<see cref="IAsyncDisposable"/> se
/// liberan en orden inverso de registro.</para>
/// </summary>
public sealed class ServiceRegistry : IDisposable
{
    private readonly Dictionary<Type, object> _services = [];
    private readonly List<object> _registrationOrder = [];
    private readonly Lock _gate = new();
    private bool _disposed;

    public void Register<TService>(TService instance) where TService : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_services.TryAdd(typeof(TService), instance))
            {
                throw new InvalidOperationException($"El servicio {typeof(TService).Name} ya está registrado.");
            }

            if (!_registrationOrder.Contains(instance))
            {
                _registrationOrder.Add(instance);
            }
        }
    }

    public bool TryGet<TService>([NotNullWhen(true)] out TService? service) where TService : class
    {
        lock (_gate)
        {
            if (_services.TryGetValue(typeof(TService), out object? value))
            {
                service = (TService)value;
                return true;
            }
        }

        service = null;
        return false;
    }

    public TService Get<TService>() where TService : class =>
        TryGet(out TService? service)
            ? service
            : throw new InvalidOperationException($"Servicio no registrado: {typeof(TService).Name}.");

    public bool IsRegistered<TService>() where TService : class
    {
        lock (_gate)
        {
            return _services.ContainsKey(typeof(TService));
        }
    }

    public void Dispose()
    {
        object[] toDispose;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toDispose = [.. _registrationOrder];
            _registrationOrder.Clear();
            _services.Clear();
        }

        for (int i = toDispose.Length - 1; i >= 0; i--)
        {
            try
            {
                switch (toDispose[i])
                {
                    case IDisposable d:
                        d.Dispose();
                        break;
                    case IAsyncDisposable ad:
                        ad.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        break;
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Exception(Logging.LogCategory.General, ex, "Dispose de servicio");
            }
        }
    }
}
