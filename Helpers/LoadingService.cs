using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CLEAN_Util.Views;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Single loading dialog shared by all long-running operations:
///
/// <code>
/// using var loading = LoadingService.Show("Scanning the system...", this);
/// ...
/// LoadingService.Update("Almost done...");
/// </code>
///
/// The dialog is shown as an owned topmost window, not as a modal dialog, so
/// the owner window keeps updating and its Cancel button stays reachable.
/// </summary>
public static class LoadingService
{
    private static LoadingDialog? _dialog;

    public static IDisposable Show(string message, Window? owner = null)
    {
        // Headless probes and tests often drive a window before it is shown.
        if (Application.Current is null || owner is { IsVisible: false })
        {
            return new LoadingScope(static () => { });
        }

        if (_dialog is not null)
        {
            _dialog.SetMessage(message);
            return new LoadingScope(Hide);
        }

        var dialog = new LoadingDialog(message);
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_dialog, dialog))
            {
                _dialog = null;
            }
        };

        _dialog = dialog;

        if (owner is not null)
        {
            dialog.Show(owner);
        }
        else
        {
            dialog.Show();
        }

        return new LoadingScope(Hide);
    }

    public static void Update(string message)
    {
        var dialog = _dialog;
        if (dialog is null)
        {
            return;
        }

        // Callers may run on a worker thread. Mutating the TextBlock there
        // would be unsafe, so always hand the update to the UI dispatcher.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_dialog, dialog))
            {
                dialog.SetMessage(message);
            }
        });
    }

    public static void Hide()
    {
        _dialog?.Close();
        _dialog = null;
    }
}
