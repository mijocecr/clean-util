using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace CLEAN_Util.Views;

/// <summary>
/// Modal dialog that asks for the sudo password. It does not validate anything:
/// it only returns the entered value, or null when cancelled. The password
/// stays in memory and is never written to disk, argv or logs.
/// </summary>
public partial class PasswordDialog : Window
{
    private readonly TaskCompletionSource<string?> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PasswordDialog()
    {
        InitializeComponent();
        Closed += (_, _) => _result.TrySetResult(null);
        Opened += (_, _) => PwdBox.Focus();
    }

    public static async Task<string?> PromptAsync(Window owner)
    {
        var dialog = new PasswordDialog();
        await dialog.ShowDialog(owner);
        return await dialog._result.Task;
    }

    private void OnPasswordKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnAccept(sender, e);
        }
        else if (e.Key == Key.Escape)
        {
            OnCancel(sender, e);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        _result.TrySetResult(null);
        Close();
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        var password = PwdBox.Text ?? string.Empty;

        if (string.IsNullOrWhiteSpace(password))
        {
            ShowError("Password cannot be empty.");
            return;
        }

        _result.TrySetResult(password);
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;

        PwdBox.Text = string.Empty;
        PwdBox.Focus();
    }
}
