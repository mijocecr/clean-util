using Avalonia.Controls;
using Avalonia.Input;

namespace CLEAN_Util.Views;

/// <summary>
/// Small topmost dialog with an indeterminate progress bar. It is managed by
/// <see cref="Helpers.LoadingService"/> so operations only need to wrap their
/// work in a using scope.
/// </summary>
public partial class LoadingDialog : Window
{
    public LoadingDialog()
        : this("Loading...")
    {
    }

    public LoadingDialog(string message)
    {
        InitializeComponent();
        SetMessage(message);

        // The dialog has no controls; swallowing keys avoids accidental closes.
        KeyDown += (_, e) => e.Handled = true;
    }

    public void SetMessage(string message)
    {
        MessageText.Text = message;
    }
}
