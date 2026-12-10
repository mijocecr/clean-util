using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
    private bool _suppressMasterCheckEvent;
    private bool _suppressSnapshotMasterCheckEvent;
    private bool _snapshotsLoaded;
    private readonly List<BtrfsSnapshot> _snapshots = [];
    private bool _largeFilesLoaded;
    private readonly List<LargeFile> _largeFiles = [];
    private long _largeFileThresholdBytes = 500L * 1024 * 1024;
    private string _largeFileThresholdLabel = "500 MB";
    private SystemProfile _profile = new();

    public MainWindow()
    {
        InitializeComponent();

        // Wired here, not in XAML: SelectionChanged fires while the TabItems are
        // still being created, before the generated control fields are ready.
        MainTabs.SelectionChanged += OnMainTabsSelectionChanged;

        // Never keep the admin password in memory longer than the session.
        Closed += (_, _) => Credenciales.Clear();

        // The item and snapshot rows are built in code, so their brushes are
        // resolved when created. Rebuild them when the system switches between
        // light and dark so both tables keep the active theme.
        ActualThemeVariantChanged += (_, _) =>
        {
            RebuildVisibleRows();
            RebuildSnapshotRows();
            RebuildLargeFileRows();
        };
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

    private async void OnScanButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            RequestOperationCancellation();
            return;
        }

        // Results land on the cleanup tab, so show them even if the user
        // started the scan from the snapshots tab.
        MainTabs.SelectedIndex = 0;
        await ScanAsync();
    }

    private async Task ScanAsync()
    {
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

    private void RequestOperationCancellation()
    {
        if (_cts is { IsCancellationRequested: false })
        {
            AppendLog("[WARN] Requesting cancellation of the current operation...");
            ScanButton.Content = "Cancelling...";
            ScanButton.IsEnabled = false;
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

    // ---------------------------------------------------------
    // BTRFS SNAPSHOTS TAB
    // ---------------------------------------------------------

    private async void OnMainTabsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabs)
        {
            return;
        }

        // The header actions belong to the cleanup tab; hide their effect on
        // the snapshots tab to avoid acting on rows the user cannot see.
        if (tabs.SelectedIndex == 0)
        {
            UpdateSelectionCounters();
        }
        else
        {
            CleanButton.IsEnabled = false;
        }

        if (!_snapshotsLoaded && tabs.SelectedIndex == 1)
        {
            await LoadSnapshotsAsync();
        }
        else if (!_largeFilesLoaded && tabs.SelectedIndex == 2)
        {
            await LoadLargeFilesAsync();
        }
    }

    private async void OnSnapshotRefreshClick(object? sender, RoutedEventArgs e)
    {
        await LoadSnapshotsAsync();
    }

    private async Task LoadSnapshotsAsync()
    {
        _snapshotsLoaded = true;
        SnapshotSummaryText.Text = "Loading snapshots...";
        AppendLog("[INFO] Loading Btrfs snapshots (simulation mode)...");

        try
        {
            await Task.Delay(220);

            var found = CreateDemoSnapshots();
            _snapshots.Clear();
            _snapshots.AddRange(found);

            RebuildSnapshotRows();
            UpdateSnapshotCounters();
            AppendLog($"[INFO] Snapshot list ready: {_snapshots.Count} snapshots (simulation).");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Could not load snapshots: {ex.Message}");
            SnapshotSummaryText.Text = "Could not load snapshots.";
        }
    }

    private void OnSnapshotSelectAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (var snapshot in _snapshots)
        {
            snapshot.IsSelected = true;
        }

        RebuildSnapshotRows();
        UpdateSnapshotCounters();
    }

    private void OnSnapshotUnselectAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (var snapshot in _snapshots)
        {
            snapshot.IsSelected = false;
        }

        RebuildSnapshotRows();
        UpdateSnapshotCounters();
    }

    private void OnSnapshotMasterCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressSnapshotMasterCheckEvent || SnapshotMasterCheckBox.IsChecked is not { } state)
        {
            return;
        }

        foreach (var snapshot in _snapshots)
        {
            snapshot.IsSelected = state;
        }

        RebuildSnapshotRows();
        UpdateSnapshotCounters();
    }

    private async void OnDeleteSnapshotsClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var selected = _snapshots
            .Where(snapshot => snapshot.IsSelected)
            .OrderByDescending(snapshot => snapshot.CreatedAt)
            .ToList();

        if (selected.Count == 0)
        {
            return;
        }

        long selectedBytes = selected.Sum(snapshot => snapshot.ExclusiveBytes);
        string paths = string.Join(Environment.NewLine,
            selected.Select(snapshot => $"• {snapshot.SnapshotPath}"));

        bool confirmed = await ShowConfirmationAsync(
            "Delete Btrfs snapshots",
            $"Delete {selected.Count} snapshot(s) ({FormatBytes(selectedBytes)})? " +
            $"This cannot be undone.{Environment.NewLine}{Environment.NewLine}{paths}",
            confirmText: $"Delete {selected.Count}");

        if (!confirmed)
        {
            AppendLog("[INFO] Snapshot deletion cancelled.");
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        SetBusyState(true, "Mode: Deleting snapshots...");
        AppendLog($"[WARN] Deleting {selected.Count} snapshot(s) in simulation mode...");

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));

            // Wire the real Btrfs deletion here once the core is implemented:
            // await _snapshotService.DeleteAsync(selected, progress, token);
            await SimulateSnapshotDeleteAsync(selected, progress, token);

            token.ThrowIfCancellationRequested();

            // Remove exactly the snapshots that were confirmed, even if the
            // row checkboxes changed while the simulated deletion was running.
            _snapshots.RemoveAll(selected.Contains);

            RebuildSnapshotRows();
            UpdateSnapshotCounters();

            AppendLog($"[OK] {selected.Count} snapshot(s) removed. Estimated exclusive space freed: {FormatBytes(selectedBytes)} (simulation).");
        }
        catch (OperationCanceledException)
        {
            AppendLog("[WARN] Snapshot deletion cancelled by the user.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Snapshot deletion failed: {ex.Message}");
        }
        finally
        {
            SetBusyState(false, "Mode: Audit / dry-run");
        }
    }

    private void RebuildSnapshotRows()
    {
        SnapshotRowsPanel.Children.Clear();

        foreach (var snapshot in _snapshots.OrderByDescending(snapshot => snapshot.CreatedAt))
        {
            SnapshotRowsPanel.Children.Add(CreateSnapshotRow(snapshot));
        }

        SyncSnapshotMasterCheckBox();
    }

    private Control CreateSnapshotRow(BtrfsSnapshot snapshot)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("36, 155, 3*, 1.6*, 110, 90, 1.6*")
        };

        var checkBox = new CheckBox
        {
            IsChecked = snapshot.IsSelected,
            VerticalAlignment = VerticalAlignment.Center
        };
        checkBox.IsCheckedChanged += (_, _) =>
        {
            snapshot.IsSelected = checkBox.IsChecked == true;
            SyncSnapshotMasterCheckBox();
            UpdateSnapshotCounters();
        };
        Grid.SetColumn(checkBox, 0);

        var createdText = new TextBlock
        {
            Text = snapshot.CreatedLabel,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(createdText, 1);

        var pathText = new TextBlock
        {
            Text = snapshot.SnapshotPath,
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(pathText, 2);

        var subvolumeText = new TextBlock
        {
            Text = snapshot.SubvolumePath,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(subvolumeText, 3);

        var sizeText = new TextBlock
        {
            Text = FormatBytes(snapshot.ExclusiveBytes),
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(sizeText, 4);

        var (backgroundKey, foregroundKey, label) = snapshot.IsReadOnly
            ? ("RiskSafeBackgroundBrush", "RiskSafeForegroundBrush", "Yes")
            : ("RiskModerateBackgroundBrush", "RiskModerateForegroundBrush", "No");

        var readOnlyBadge = new Border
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
        Grid.SetColumn(readOnlyBadge, 5);

        var detailsText = new TextBlock
        {
            Text = snapshot.Details,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(detailsText, 6);

        rowGrid.Children.AddRange(
            [checkBox, createdText, pathText, subvolumeText, sizeText, readOnlyBadge, detailsText]);

        return new Border
        {
            Background = GetBrush("AppRowBackgroundBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7),
            Child = rowGrid
        };
    }

    private void SyncSnapshotMasterCheckBox()
    {
        _suppressSnapshotMasterCheckEvent = true;

        if (_snapshots.Count == 0)
        {
            SnapshotMasterCheckBox.IsChecked = false;
        }
        else if (_snapshots.All(snapshot => snapshot.IsSelected))
        {
            SnapshotMasterCheckBox.IsChecked = true;
        }
        else if (_snapshots.Any(snapshot => snapshot.IsSelected))
        {
            SnapshotMasterCheckBox.IsChecked = null;
        }
        else
        {
            SnapshotMasterCheckBox.IsChecked = false;
        }

        _suppressSnapshotMasterCheckEvent = false;
    }

    private void UpdateSnapshotCounters()
    {
        var selected = _snapshots.Where(snapshot => snapshot.IsSelected).ToList();
        long selectedBytes = selected.Sum(snapshot => snapshot.ExclusiveBytes);
        long totalBytes = _snapshots.Sum(snapshot => snapshot.ExclusiveBytes);

        SnapshotSummaryText.Text = _snapshots.Count == 0
            ? "No snapshots found."
            : $"{_snapshots.Count} snapshots · {FormatBytes(totalBytes)} exclusive · " +
              $"{selected.Count} selected ({FormatBytes(selectedBytes)})";

        DeleteSnapshotsButton.Content = $"Delete selected ({FormatBytes(selectedBytes)})";
        DeleteSnapshotsButton.IsEnabled = !_isBusy && selected.Count > 0;
    }

    private async Task<bool> ShowConfirmationAsync(string title, string message, string confirmText)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var dialog = new Window
        {
            Width = 520,
            SizeToContent = SizeToContent.Height,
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

        var textHost = new ScrollViewer
        {
            MaxHeight = 300,
            Content = text
        };

        var cancelButton = new Button
        {
            Content = "Cancel",
            MinWidth = 100
        };
        cancelButton.Click += (_, _) =>
        {
            result.TrySetResult(false);
            dialog.Close();
        };

        var confirmButton = new Button
        {
            Content = confirmText,
            MinWidth = 120,
            Background = GetBrush("AppDangerButtonBrush"),
            Foreground = GetBrush("AppAccentForegroundBrush"),
            BorderBrush = GetBrush("AppDangerButtonHoverBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 7),
            FontWeight = FontWeight.Bold
        };
        confirmButton.Click += (_, _) =>
        {
            result.TrySetResult(true);
            dialog.Close();
        };

        dialog.Closed += (_, _) => result.TrySetResult(false);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                textHost,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10,
                    Children = { cancelButton, confirmButton }
                }
            }
        };

        await dialog.ShowDialog(this);
        return await result.Task;
    }

    private static List<BtrfsSnapshot> CreateDemoSnapshots()
    {
        var today = DateTime.Now.Date;

        return
        [
            new BtrfsSnapshot
            {
                SnapshotPath = "/.snapshots/61/snapshot",
                SubvolumePath = "@",
                CreatedAt = today.AddHours(8),
                ExclusiveBytes = 1_450_000_000,
                IsReadOnly = true,
                Details = "snapper · timeline"
            },
            new BtrfsSnapshot
            {
                SnapshotPath = "/.snapshots/60/snapshot",
                SubvolumePath = "@home",
                CreatedAt = today.AddHours(8),
                ExclusiveBytes = 780_000_000,
                IsReadOnly = true,
                Details = "snapper · timeline"
            },
            new BtrfsSnapshot
            {
                SnapshotPath = "/.snapshots/59/snapshot",
                SubvolumePath = "@",
                CreatedAt = today.AddDays(-1).AddHours(22),
                ExclusiveBytes = 2_100_000_000,
                IsReadOnly = true,
                Details = "snapper · pre-upgrade"
            },
            new BtrfsSnapshot
            {
                SnapshotPath = "/.snapshots/58/snapshot",
                SubvolumePath = "@home",
                CreatedAt = today.AddDays(-1).AddHours(22),
                ExclusiveBytes = 1_200_000_000,
                IsReadOnly = true,
                Details = "snapper · pre-upgrade"
            },
            new BtrfsSnapshot
            {
                SnapshotPath = "/.snapshots/57/snapshot",
                SubvolumePath = "@",
                CreatedAt = today.AddDays(-2).AddHours(8),
                ExclusiveBytes = 3_400_000_000,
                IsReadOnly = true,
                Details = "snapper · weekly"
            },
            new BtrfsSnapshot
            {
                SnapshotPath = "/.snapshots/56/snapshot",
                SubvolumePath = "@home",
                CreatedAt = today.AddDays(-3).AddHours(8),
                ExclusiveBytes = 950_000_000,
                IsReadOnly = false,
                Details = "writable snapshot · review first"
            }
        ];
    }

    private static async Task SimulateSnapshotDeleteAsync(
        IReadOnlyList<BtrfsSnapshot> snapshots,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        foreach (var snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report($"[DELETE] btrfs subvolume delete {snapshot.SnapshotPath}");
            await Task.Delay(220, cancellationToken);
        }
    }

    // ---------------------------------------------------------
    // LARGE FILES TAB (read-only orientation)
    // ---------------------------------------------------------

    private async void OnLargeFileRefreshClick(object? sender, RoutedEventArgs e)
    {
        await LoadLargeFilesAsync();
    }

    private async Task LoadLargeFilesAsync()
    {
        _largeFilesLoaded = true;
        LargeFileSummaryText.Text = "Searching for large files...";
        AppendLog("[INFO] Loading large files (simulation mode)...");

        try
        {
            await Task.Delay(220);

            var found = CreateDemoLargeFiles();
            _largeFiles.Clear();
            _largeFiles.AddRange(found);

            RebuildLargeFileRows();
            AppendLog($"[INFO] Large file list ready: {_largeFiles.Count} files (simulation).");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Could not load large files: {ex.Message}");
            LargeFileSummaryText.Text = "Could not load large files.";
        }
    }

    private void OnLargeFileFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked)
        {
            return;
        }

        // Exactly one threshold stays active; clicking the active pill keeps it.
        LargeFile100Btn.IsChecked = ReferenceEquals(clicked, LargeFile100Btn);
        LargeFile500Btn.IsChecked = ReferenceEquals(clicked, LargeFile500Btn);
        LargeFile1GBtn.IsChecked = ReferenceEquals(clicked, LargeFile1GBtn);

        if (ReferenceEquals(clicked, LargeFile100Btn))
        {
            _largeFileThresholdBytes = 100L * 1024 * 1024;
            _largeFileThresholdLabel = "100 MB";
        }
        else if (ReferenceEquals(clicked, LargeFile1GBtn))
        {
            _largeFileThresholdBytes = 1024L * 1024 * 1024;
            _largeFileThresholdLabel = "1 GB";
        }
        else
        {
            _largeFileThresholdBytes = 500L * 1024 * 1024;
            _largeFileThresholdLabel = "500 MB";
        }

        RebuildLargeFileRows();
    }

    private void RebuildLargeFileRows()
    {
        LargeFileRowsPanel.Children.Clear();

        var visible = _largeFiles
            .Where(file => file.SizeBytes >= _largeFileThresholdBytes)
            .OrderByDescending(file => file.SizeBytes)
            .ToList();

        foreach (var file in visible)
        {
            LargeFileRowsPanel.Children.Add(CreateLargeFileRow(file));
        }

        LargeFileSummaryText.Text = !_largeFilesLoaded
            ? "Open this tab to list the files that take up the most space."
            : visible.Count == 0
                ? $"No files ≥ {_largeFileThresholdLabel} found."
                : $"{visible.Count} of {_largeFiles.Count} files ≥ " +
                  $"{_largeFileThresholdLabel} · " +
                  $"{FormatBytes(visible.Sum(file => file.SizeBytes))} total · read-only view";
    }

    private Control CreateLargeFileRow(LargeFile file)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("110, 3*, 2.4*, 130, 110, 120")
        };

        var sizeText = new TextBlock
        {
            Text = FormatBytes(file.SizeBytes),
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(sizeText, 0);

        var fileText = new TextBlock
        {
            Text = file.FileName,
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        ToolTip.SetTip(fileText, file.FullPath);
        Grid.SetColumn(fileText, 1);

        var folderText = new TextBlock
        {
            Text = file.DirectoryPath,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        ToolTip.SetTip(folderText, file.DirectoryPath);
        Grid.SetColumn(folderText, 2);

        var modifiedText = new TextBlock
        {
            Text = file.ModifiedLabel,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(modifiedText, 3);

        var kindText = new TextBlock
        {
            Text = file.Kind,
            Foreground = GetBrush("AppForegroundBrush"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(kindText, 4);

        var openFolderButton = new Button
        {
            Content = "📂 Open folder",
            Tag = file,
            Padding = new Thickness(10, 4),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        openFolderButton.Classes.Add("ToolbarBtn");
        openFolderButton.Click += OnOpenLargeFileFolderClick;
        Grid.SetColumn(openFolderButton, 5);

        rowGrid.Children.AddRange(
            [sizeText, fileText, folderText, modifiedText, kindText, openFolderButton]);

        return new Border
        {
            Background = GetBrush("AppRowBackgroundBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7),
            Child = rowGrid
        };
    }

    private void OnOpenLargeFileFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LargeFile file })
        {
            return;
        }

        string folder = file.DirectoryPath;
        if (!Directory.Exists(folder))
        {
            AppendLog($"[WARN] Folder does not exist: {folder}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "xdg-open",
                ArgumentList = { folder },
                UseShellExecute = false
            });
            AppendLog($"[INFO] Opened folder: {folder}");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Could not open folder '{folder}': {ex.Message}");
        }
    }

    private static List<LargeFile> CreateDemoLargeFiles()
    {
        return
        [
            new LargeFile
            {
                FullPath = "/home/miguel/.local/share/libvirt/images/opensuse.qcow2",
                SizeBytes = 21_478_375_424,
                ModifiedAt = new DateTime(2026, 11, 19, 23, 2, 0),
                Kind = "VM image"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.local/share/libvirt/images/fedora.qcow2",
                SizeBytes = 21_478_375_424,
                ModifiedAt = new DateTime(2026, 12, 9, 15, 52, 0),
                Kind = "VM image"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.local/share/libvirt/images/debian13.qcow2",
                SizeBytes = 21_478_375_424,
                ModifiedAt = new DateTime(2026, 11, 29, 2, 27, 0),
                Kind = "VM image"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.android/avd/Medium_Phone.avd/userdata-qemu.img.qcow2",
                SizeBytes = 7_646_216_261,
                ModifiedAt = new DateTime(2026, 12, 6, 23, 50, 0),
                Kind = "Android AVD"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.config/BraveSoftware/Brave-Browser/Default/File System/003/p/00/00000004",
                SizeBytes = 5_931_082_418,
                ModifiedAt = new DateTime(2026, 11, 15, 23, 13, 0),
                Kind = "Browser storage"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.ollama/models/blobs/sha256-60e05f2100071479f596b964f89f510f057ce397ea22f2833a0cfe029bfc2463",
                SizeBytes = 4_683_074_048,
                ModifiedAt = new DateTime(2026, 11, 13, 18, 14, 0),
                Kind = "Model cache"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.android/avd/Medium_Phone.avd/snapshots/default_boot/ram.bin",
                SizeBytes = 4_122_622_271,
                ModifiedAt = new DateTime(2026, 12, 6, 23, 49, 0),
                Kind = "Android snapshot"
            },
            new LargeFile
            {
                FullPath = "/var/cache/pacman/pkg/cuda-13.5.0-1-x86_64.pkg.tar.zst",
                SizeBytes = 2_921_951_671,
                ModifiedAt = new DateTime(2026, 11, 16, 18, 37, 0),
                Kind = "Package cache"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/.cache/pip/http-v2/e/3/5/f/e/e35fee96c7b2a777c55a93f3568c256f558e7834dab1aeb1f15a0c25.body",
                SizeBytes = 519_150_073,
                ModifiedAt = new DateTime(2026, 11, 28, 0, 54, 0),
                Kind = "pip cache"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/Descargas/psxpackager-linux-x64/Tekken.bin",
                SizeBytes = 716_329_824,
                ModifiedAt = new DateTime(2026, 11, 9, 2, 52, 0),
                Kind = "Download"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/Descargas/psxpackager-linux-x64/Tekken.PBP",
                SizeBytes = 642_614_908,
                ModifiedAt = new DateTime(2022, 7, 31, 1, 16, 0),
                Kind = "Download"
            },
            new LargeFile
            {
                FullPath = "/home/miguel/Descargas/psxpackager-linux-x64/Bloody Roar.bin",
                SizeBytes = 596_956_416,
                ModifiedAt = new DateTime(2026, 11, 8, 21, 21, 0),
                Kind = "Download"
            }
        ];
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
        CleanButton.IsEnabled = !_isBusy && selected.Count > 0 && MainTabs?.SelectedIndex == 0;
    }

    private void SetBusyState(bool busy, string modeText)
    {
        _isBusy = busy;
        Dispatcher.UIThread.Post(() =>
        {
            // One dynamic button: Scan while idle, Cancel while an operation runs.
            ScanButton.Content = busy ? "✖ Cancel" : "🔍 Scan";
            ScanButton.IsEnabled = true;
            SelectSafeButton.IsEnabled = !busy;
            UnselectAllButton.IsEnabled = !busy;
            CleanButton.IsEnabled = !busy && _allItems.Any(item => item.IsSelected)
                                    && MainTabs.SelectedIndex == 0;
            SnapshotRefreshButton.IsEnabled = !busy;
            SnapshotSelectAllButton.IsEnabled = !busy;
            SnapshotUnselectAllButton.IsEnabled = !busy;
            LargeFileRefreshButton.IsEnabled = !busy;
            LargeFile100Btn.IsEnabled = !busy;
            LargeFile500Btn.IsEnabled = !busy;
            LargeFile1GBtn.IsEnabled = !busy;
            _isBusy = busy;
            UpdateSnapshotCounters();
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
