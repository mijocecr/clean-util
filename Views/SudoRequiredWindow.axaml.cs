using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace CLEAN_Util.Views;

public partial class SudoRequiredWindow : Window
{
    // Action to run if the user decides to continue without privileges. It can
    // be null when the window is created from the XAML designer.
    private readonly Action? _onContinue;

    public SudoRequiredWindow()
    {
        InitializeComponent();
    }

    public SudoRequiredWindow(Action onContinue)
    {
        InitializeComponent();
        _onContinue = onContinue;
    }

    private void OnContinue(object? sender, RoutedEventArgs e)
    {
        _onContinue?.Invoke();
        Close();
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
