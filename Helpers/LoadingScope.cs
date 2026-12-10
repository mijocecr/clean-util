using System;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Closes the loading dialog when the using scope ends.
/// </summary>
public sealed class LoadingScope : IDisposable
{
    private readonly Action _onDispose;
    private bool _disposed;

    public LoadingScope(Action onDispose)
    {
        _onDispose = onDispose;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _onDispose();
    }
}
