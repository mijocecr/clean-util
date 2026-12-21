using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;

namespace CLEAN_Util.Views;

/// <summary>
/// Modal editor for the per-user settings file. It returns the edited values
/// and never writes them itself: MainWindow saves atomically and reports any
/// I/O error without losing the current session.
/// </summary>
public partial class SettingsDialog : Window
{
    private const double BytesPerGiB = 1024d * 1024d * 1024d;

    private readonly TaskCompletionSource<CleanUtilSettings?> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SettingsDialog()
        : this(new CleanUtilSettings())
    {
    }

    public SettingsDialog(CleanUtilSettings settings)
    {
        InitializeComponent();

        SettingsPathText.Text = SettingsStore.DefaultPath;
        ExcludedIdsBox.Text = string.Join(Environment.NewLine, settings.ExcludedIds);
        ExcludedCategoriesBox.Text =
            string.Join(Environment.NewLine, settings.ExcludedCategories);

        switch (settings.DefaultRisk ?? RiskLevel.Safe)
        {
            case RiskLevel.Moderate:
                ModerateRiskRadio.IsChecked = true;
                break;

            case RiskLevel.Advanced:
                AdvancedRiskRadio.IsChecked = true;
                break;

            default:
                SafeRiskRadio.IsChecked = true;
                break;
        }

        ThresholdBox.Value = (decimal)(settings.LargeFileThresholdBytes / BytesPerGiB);

        Closed += (_, _) => _result.TrySetResult(null);
        Opened += (_, _) => ExcludedIdsBox.Focus();
    }

    public static async Task<CleanUtilSettings?> PromptAsync(
        Window owner,
        CleanUtilSettings current)
    {
        var dialog = new SettingsDialog(current);
        await dialog.ShowDialog(owner);
        return await dialog._result.Task;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            OnCancel(sender, e);
        }
    }

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        // Read-only window: opening it must not change or close the settings.
        await new AboutDialog().ShowDialog(this);
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        _result.TrySetResult(null);
        Close();
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        decimal? gigabytes = ThresholdBox.Value;

        if (gigabytes is not decimal value || value <= 0)
        {
            ShowError("The large-file threshold must be greater than zero.");
            return;
        }

        long thresholdBytes = (long)Math.Round((double)value * BytesPerGiB);
        if (thresholdBytes <= 0)
        {
            ShowError("The large-file threshold is too small.");
            return;
        }

        RiskLevel defaultRisk =
            AdvancedRiskRadio.IsChecked == true ? RiskLevel.Advanced :
            ModerateRiskRadio.IsChecked == true ? RiskLevel.Moderate :
            RiskLevel.Safe;

        var settings = new CleanUtilSettings
        {
            ExcludedIds = ParseLines(ExcludedIdsBox.Text),
            ExcludedCategories = ParseLines(ExcludedCategoriesBox.Text),
            DefaultRisk = defaultRisk,
            LargeFileThresholdBytes = thresholdBytes
        };

        _result.TrySetResult(settings);
        Close();
    }

    private static string[] ParseLines(string? text) =>
        (text ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.TrimEnd('\r').Trim())
            .Where(line => line.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
