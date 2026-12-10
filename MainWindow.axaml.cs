using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Views;

namespace CLEAN_Util;

public partial class MainWindow : Window
{
    private const int MaxPasswordAttempts = 3;

    private readonly List<ScanItem> _allItems = [];
    private CancellationTokenSource? _cts;
    private RiskLevel? _activeRiskFilter;
    private string _searchQuery = string.Empty;
    private bool _isBusy;
    private bool _isElevatingRoot;
    private bool _suppressMasterCheckEvent;
    private SystemProfile _profile = new();

    public MainWindow()
    {
        InitializeComponent();
        // Never keep the admin password in memory longer than the session.
        Closed += (_, _) => Credenciales.Clear();

        // The item rows are built in code, so their brushes are resolved when
        // created. Rebuild them when the system switches between light and dark
        // so the table keeps the active theme.
        ActualThemeVariantChanged += (_, _) => RebuildVisibleRows();
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        AppendLog("[INFO] Detecting system profile and mount points...");
        try
        {
            _profile = await OsDetector.GetProfileAsync();
        }
        catch (Exception ex)
        {
            AppendLog($"[WARN] Could not detect the system profile: {ex.Message}");
        }

        UpdateProfileUi(authenticated: false);

        // Same startup flow as the rest of the *-util suite: ask for the sudo
        // password before any privileged action is allowed.
        AppendLog("[INFO] Requesting administrator privileges...");
        if (!await AuthenticateAsync())
        {
            FooterModeText.Text = "Mode: Not authenticated";
            return;
        }

        _profile = _profile with { IsRoot = true };
        UpdateProfileUi(authenticated: true);
        AppendLog("[READY] Administrator privileges available. Scan runs in dry-run mode.");
    }

    private async Task<bool> AuthenticateAsync()
    {
        for (var attempt = 1; attempt <= MaxPasswordAttempts; attempt++)
        {
            var password = await PasswordDialog.PromptAsync(this);
            if (string.IsNullOrEmpty(password))
            {
                Credenciales.Clear();
                AppendLog("[WARN] Administrator authentication cancelled.");
                return false;
            }

            Credenciales.AdminPassword = password;
            AppendLog("[INFO] Validating administrator password...");

            var result = await Task.Run(() => ShellHelper.EjecutarComoRoot("true"));

            if (result.ExitCode == ShellHelper.ExitOk)
            {
                AppendLog("[OK] Administrator password accepted.");
                return true;
            }

            Credenciales.Clear();

            if (result.ExitCode == ShellHelper.ExitPasswordIncorrect)
            {
                AppendLog($"[WARN] Incorrect administrator password (attempt {attempt} of {MaxPasswordAttempts}).");
                if (attempt < MaxPasswordAttempts)
                {
                    await ShowMessageAsync("Authentication error", "Incorrect administrator password.");
                }

                continue;
            }

            AppendLog($"[ERROR] Could not authenticate with sudo: {result.Stderr}");
            await ShowMessageAsync("Authentication error", $"Could not authenticate with sudo.{Environment.NewLine}{result.Stderr}");
            return false;
        }

        AppendLog($"[ERROR] Authentication failed after {MaxPasswordAttempts} attempts.");
        await ShowMessageAsync("Authentication error", $"Authentication failed after {MaxPasswordAttempts} attempts.");
        return false;
    }

    private void UpdateProfileUi(bool authenticated)
    {
        var privilegeLabel = authenticated ? "Root active" : "User (sudo)";
        SystemSummaryText.Text =
            $"System: {_profile.DistroName} | FS: {_profile.FilesystemSummary} | Privileges: {privilegeLabel}";
        FilesystemStatusText.Text = _profile.FilesystemSummary;
        ElevateButton.Content = authenticated ? "🔓 Root Active" : "🔑 Elevate (Root)";
        ElevateButton.IsEnabled = !_isBusy && !authenticated;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new Window
        {
            Width = 420,
            Height = 190,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = title,
            Background = GetBrush("AppSurfaceBrush"),
            Foreground = GetBrush("AppForegroundBrush")
        };

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GetBrush("AppForegroundBrush")
        };

        var okButton = new Button
        {
            Content = "OK",
            Width = 90,
            HorizontalAlignment = HorizontalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        okButton.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children = { text, okButton }
        };

        await dialog.ShowDialog(this);
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        SetBusyState(true, "Mode: Scanning system...");
        AppendLog("[INFO] Starting scan in simulation mode (dry-run)...");

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));

            // Wire the real CleanUtil.Core service here:
            // var found = await _cleanerService.ScanAsync(progress, token);
            var found = await SimulateScanAsync(progress, token);

            token.ThrowIfCancellationRequested();

            _allItems.Clear();
            _allItems.AddRange(found);

            // Safe items are selected by default.
            foreach (var item in _allItems)
            {
                item.IsSelected = item.Risk == RiskLevel.Safe;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                long totalBytes = _allItems.Sum(item => item.EstimatedBytes);
                TotalRecoverableText.Text = FormatBytes(totalBytes);
                RebuildVisibleRows();
                UpdateSelectionCounters();
            });

            AppendLog($"[INFO] Scan complete: {_allItems.Count} items found ({FormatBytes(_allItems.Sum(item => item.EstimatedBytes))} recoverable).");
        }
        catch (OperationCanceledException)
        {
            AppendLog("[WARN] Scan cancelled by the user.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Scan failed: {ex.Message}");
        }
        finally
        {
            SetBusyState(false, "Mode: Audit / dry-run");
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        if (_cts is { IsCancellationRequested: false })
        {
            AppendLog("[WARN] Requesting cancellation of the current operation...");
            _cts.Cancel();
        }
    }

    private async void OnCleanClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var selected = _allItems.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        bool hasAdvanced = selected.Any(item => item.Risk == RiskLevel.Advanced);
        bool needsRoot = selected.Any(item => item.RequiresRoot) && !_profile.IsRoot;

        if (hasAdvanced || needsRoot)
        {
            AppendLog($"[WARN] Selection includes {selected.Count} items ({FormatBytes(selected.Sum(item => item.EstimatedBytes))}) with advanced risk or system actions.");
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        SetBusyState(true, "Mode: Running cleanup...");
        AppendLog($"[INFO] Cleaning {selected.Count} selected items...");

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));

            // Wire the real CleanUtil.Core service here:
            // await _cleanerService.CleanAsync(selected, progress, token);
            await SimulateCleanAsync(selected, progress, token);

            token.ThrowIfCancellationRequested();

            long freedBytes = selected.Sum(item => item.EstimatedBytes);
            _allItems.RemoveAll(item => item.IsSelected);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                TotalRecoverableText.Text = FormatBytes(_allItems.Sum(item => item.EstimatedBytes));
                RebuildVisibleRows();
                UpdateSelectionCounters();
            });

            AppendLog($"[OK] Cleanup complete. Estimated space freed: {FormatBytes(freedBytes)}.");
        }
        catch (OperationCanceledException)
        {
            AppendLog("[WARN] Cleanup cancelled by the user.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Cleanup failed: {ex.Message}");
        }
        finally
        {
            SetBusyState(false, "Mode: Audit / dry-run");
        }
    }

    private async void OnElevateClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy || _isElevatingRoot || _profile.IsRoot)
        {
            return;
        }

        _isElevatingRoot = true;
        ElevateButton.IsEnabled = false;
        AppendLog("[INFO] Requesting administrative privileges for system operations...");

        try
        {
            if (await AuthenticateAsync())
            {
                _profile = _profile with { IsRoot = true };
                UpdateProfileUi(authenticated: true);
                AppendLog("[OK] Administrative privileges available for system modules.");
            }
            else
            {
                UpdateProfileUi(authenticated: false);
            }
        }
        finally
        {
            _isElevatingRoot = false;
        }
    }

    private void OnRiskFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked)
        {
            return;
        }

        // Exclusive pill filter.
        FilterAllBtn.IsChecked = false;
        FilterSafeBtn.IsChecked = false;
        FilterModerateBtn.IsChecked = false;
        FilterSensitiveBtn.IsChecked = false;

        clicked.IsChecked = true;

        if (ReferenceEquals(clicked, FilterSafeBtn))
        {
            _activeRiskFilter = RiskLevel.Safe;
        }
        else if (ReferenceEquals(clicked, FilterModerateBtn))
        {
            _activeRiskFilter = RiskLevel.Moderate;
        }
        else if (ReferenceEquals(clicked, FilterSensitiveBtn))
        {
            _activeRiskFilter = RiskLevel.Advanced;
        }
        else
        {
            _activeRiskFilter = null;
        }

        RebuildVisibleRows();
        UpdateSelectionCounters();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = (SearchBox.Text ?? string.Empty).Trim();
        RebuildVisibleRows();
        UpdateSelectionCounters();
    }

    private void OnSelectSafeClick(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _allItems)
        {
            item.IsSelected = item.Risk == RiskLevel.Safe;
        }

        RebuildVisibleRows();
        UpdateSelectionCounters();
    }

    private void OnUnselectAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _allItems)
        {
            item.IsSelected = false;
        }

        RebuildVisibleRows();
        UpdateSelectionCounters();
    }

    private void OnMasterCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressMasterCheckEvent)
        {
            return;
        }

        bool isChecked = MasterCheckBox.IsChecked == true;
        foreach (var item in GetFilteredItems())
        {
            item.IsSelected = isChecked;
        }

        RebuildVisibleRows();
        UpdateSelectionCounters();
    }

    private void OnClearLogClick(object? sender, RoutedEventArgs e)
    {
        LogTextBlock.Text = string.Empty;
    }

    private IEnumerable<ScanItem> GetFilteredItems()
    {
        return _allItems.Where(item =>
        {
            if (_activeRiskFilter.HasValue && item.Risk != _activeRiskFilter.Value)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(_searchQuery))
            {
                bool match =
                    item.Category.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    item.TargetPathOrCommand.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    item.Details.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase);

                if (!match)
                {
                    return false;
                }
            }

            return true;
        });
    }

    private void RebuildVisibleRows()
    {
        ItemsRowsPanel.Children.Clear();

        foreach (var item in GetFilteredItems())
        {
            ItemsRowsPanel.Children.Add(CreateItemRow(item));
        }

        SyncMasterCheckBox();
    }

    private Control CreateItemRow(ScanItem item)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("36, 2.2*, 3*, 100, 125, 1.4*")
        };

        var checkBox = new CheckBox
        {
            IsChecked = item.IsSelected,
            VerticalAlignment = VerticalAlignment.Center
        };
        checkBox.IsCheckedChanged += (_, _) =>
        {
            item.IsSelected = checkBox.IsChecked == true;
            SyncMasterCheckBox();
            UpdateSelectionCounters();
        };
        Grid.SetColumn(checkBox, 0);

        var categoryText = new TextBlock
        {
            Text = item.Category,
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(categoryText, 1);

        var targetText = new TextBlock
        {
            Text = item.TargetPathOrCommand,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(targetText, 2);

        var sizeText = new TextBlock
        {
            Text = FormatBytes(item.EstimatedBytes),
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(sizeText, 3);

        var (backgroundKey, foregroundKey, label) = item.Risk switch
        {
            RiskLevel.Safe => ("RiskSafeBackgroundBrush", "RiskSafeForegroundBrush", "Low (Safe)"),
            RiskLevel.Moderate => ("RiskModerateBackgroundBrush", "RiskModerateForegroundBrush", "Moderate"),
            _ => ("RiskAdvancedBackgroundBrush", "RiskAdvancedForegroundBrush", "Sensitive")
        };

        var badge = new Border
        {
            Background = GetBrush(backgroundKey),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = label,
                Foreground = GetBrush(foregroundKey),
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold
            }
        };
        Grid.SetColumn(badge, 4);

        var detailsText = new TextBlock
        {
            Text = item.Details,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(detailsText, 5);

        rowGrid.Children.AddRange([checkBox, categoryText, targetText, sizeText, badge, detailsText]);

        return new Border
        {
            Background = GetBrush("AppRowBackgroundBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7),
            Child = rowGrid
        };
    }

    /// <summary>
    /// Resolves a themed brush from the application resources. The theme
    /// variant must be passed explicitly: the resources are only defined for
    /// the Light and Dark dictionaries, so a lookup with the default variant
    /// would not find them.
    /// </summary>
    private IBrush GetBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : Brushes.Transparent;

    private void SyncMasterCheckBox()
    {
        var visible = GetFilteredItems().ToList();
        _suppressMasterCheckEvent = true;

        if (visible.Count == 0)
        {
            MasterCheckBox.IsChecked = false;
        }
        else if (visible.All(item => item.IsSelected))
        {
            MasterCheckBox.IsChecked = true;
        }
        else if (visible.Any(item => item.IsSelected))
        {
            MasterCheckBox.IsChecked = null;
        }
        else
        {
            MasterCheckBox.IsChecked = false;
        }

        _suppressMasterCheckEvent = false;
    }

    private void UpdateSelectionCounters()
    {
        var selected = _allItems.Where(item => item.IsSelected).ToList();
        long selectedBytes = selected.Sum(item => item.EstimatedBytes);
        string formattedBytes = FormatBytes(selectedBytes);

        SelectedSummaryText.Text = $"{formattedBytes} ({selected.Count} of {_allItems.Count} items)";
        FooterSelectionText.Text = $"Selection: {selected.Count} items · {formattedBytes} to free";
        CleanButton.Content = $"Clean Selected ({formattedBytes})";
        CleanButton.IsEnabled = !_isBusy && selected.Count > 0;
    }

    private void SetBusyState(bool busy, string modeText)
    {
        _isBusy = busy;
        Dispatcher.UIThread.Post(() =>
        {
            ScanButton.IsEnabled = !busy;
            CancelButton.IsEnabled = busy;
            SelectSafeButton.IsEnabled = !busy;
            UnselectAllButton.IsEnabled = !busy;
            ElevateButton.IsEnabled = !busy && !_profile.IsRoot;
            CleanButton.IsEnabled = !busy && _allItems.Any(item => item.IsSelected);
            FooterModeText.Text = modeText;
        });
    }

    private void AppendLog(string message)
    {
        string stamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string line = $"[{stamp}] {message}";

        Dispatcher.UIThread.Post(() =>
        {
            if (string.IsNullOrEmpty(LogTextBlock.Text))
            {
                LogTextBlock.Text = line;
            }
            else
            {
                LogTextBlock.Text += Environment.NewLine + line;
            }

            LogScrollViewer.ScrollToEnd();
        });
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int index = 0;

        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0
            ? $"{value:0} {units[index]}"
            : $"{value.ToString("0.0", CultureInfo.InvariantCulture)} {units[index]}";
    }

    private static async Task<List<ScanItem>> SimulateScanAsync(IProgress<string> progress, CancellationToken cancellationToken)
    {
        progress.Report("[INFO] Looking for package caches, journald logs and XDG caches...");
        await Task.Delay(250, cancellationToken);

        progress.Report("[WARN] Checking filesystems and Btrfs snapshots...");
        await Task.Delay(250, cancellationToken);

        return
        [
            new() { Id = "pkg-cache", Category = "Package manager", TargetPathOrCommand = "/var/cache/pacman/pkg (old cache)", EstimatedBytes = 1_850_000_000, Risk = RiskLevel.Safe, Details = "Inactive versions", RequiresRoot = true },
            new() { Id = "flatpak-unused", Category = "Flatpak packages", TargetPathOrCommand = "flatpak uninstall --unused", EstimatedBytes = 940_000_000, Risk = RiskLevel.Safe, Details = "Orphan runtimes", RequiresRoot = false },
            new() { Id = "journald-logs", Category = "Systemd journald", TargetPathOrCommand = "journalctl --vacuum-time=14d", EstimatedBytes = 520_000_000, Risk = RiskLevel.Safe, Details = "Rotated logs older than 14 days", RequiresRoot = true },
            new() { Id = "xdg-thumbs", Category = "User cache (XDG)", TargetPathOrCommand = "~/.cache/thumbnails", EstimatedBytes = 310_000_000, Risk = RiskLevel.Safe, Details = "Regenerable thumbnails", RequiresRoot = false },
            new() { Id = "dev-nuget", Category = "Development (.NET/NuGet)", TargetPathOrCommand = "~/.nuget/packages", EstimatedBytes = 1_420_000_000, Risk = RiskLevel.Moderate, Details = "Cache restorable on build", RequiresRoot = false },
            new() { Id = "btrfs-snaps", Category = "Btrfs snapshots", TargetPathOrCommand = "snapper / btrfs subvolume", EstimatedBytes = 4_800_000_000, Risk = RiskLevel.Advanced, Details = "Retain deleted blocks", RequiresRoot = true }
        ];
    }

    private static async Task SimulateCleanAsync(IEnumerable<ScanItem> items, IProgress<string> progress, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report($"[EXEC] Processing: {item.Category} -> {item.TargetPathOrCommand}");
            await Task.Delay(180, cancellationToken);
        }
    }
}
