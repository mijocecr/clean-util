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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using CLEAN_Util.Views;

namespace CLEAN_Util;

public partial class MainWindow : Window
{
    private const int MaxPasswordAttempts = 3;
    private const string SuiteSignature = "Cerratonix  |  https://github.com/mijocecr";

    private readonly List<ScanItem> _allItems = [];
    private CancellationTokenSource? _cts;
    private RiskLevel? _activeRiskFilter;
    private string _searchQuery = string.Empty;
    private bool _isBusy;
    private bool _suppressMasterCheckEvent;
    private bool _suppressSnapshotMasterCheckEvent;
    private bool _snapshotsLoaded;
    private bool _snapshotsLoading;
    private readonly List<BtrfsSnapshot> _snapshots = [];
    private bool _quotasEnabled;
    private bool _suppressQuotaToggleEvent;
    private List<string> _quotaMounts = [];
    private readonly List<LargeFile> _largeFiles = [];
    private bool _diskUsageAuditLoaded;
    private readonly List<DiskUsageEntry> _diskUsageEntries = [];
    private long _largeFileThresholdBytes = 5L * 1024 * 1024 * 1024;
    private string _largeFileThresholdLabel = "5 GB";
    private SystemProfile _profile = new();
    private DiskUsage _diskUsage = DiskUsage.Unavailable;
    private readonly DispatcherTimer _diskUsageTimer;
    private bool _sudoAvailable;
    private bool _sudoReady;
    private CleanUtilSettings _settings = new();

    public MainWindow()
    {
        InitializeComponent();

        // Wired here, not in XAML: SelectionChanged fires while the TabItems are
        // still being created, before the generated control fields are ready.
        MainTabs.SelectionChanged += OnMainTabsSelectionChanged;

        // Cheap statvfs poll: the dashboard graph stays current without the
        // user having to press refresh. The first read happens in OnOpened.
        _diskUsageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _diskUsageTimer.Tick += (_, _) => RefreshDiskUsage();

        // Never keep the admin password in memory longer than the session.
        // Stop the background refresh too so a closing window is not kept alive.
        Closed += (_, _) =>
        {
            _diskUsageTimer.Stop();
            Credenciales.Clear();
        };

        // The item and snapshot rows are built in code, so their brushes are
        // resolved when created. Rebuild them when the system switches between
        // light and dark so both tables keep the active theme.
        ActualThemeVariantChanged += (_, _) =>
        {
            RebuildVisibleRows();
            RebuildSnapshotRows();
            RebuildLargeFileRows();
            UpdateDiskUsageUi();
        };

        // Give every list an explicit empty-state row from the start, so the
        // reserved area never looks like a collapsed or broken control.
        RebuildVisibleRows();
        RebuildSnapshotRows();
        RebuildLargeFileRows();
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Read the disk before any async detection, so the graph is populated
        // the moment the window appears. No password dialog is shown here.
        RefreshDiskUsage();
        _diskUsageTimer.Start();

        await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        LoadSettings();

        AppendLog("[INFO] Detecting system profile and mount points...");
        try
        {
            _profile = await OsDetector.GetProfileAsync();
        }
        catch (Exception ex)
        {
            AppendLog($"[WARN] Could not detect the system profile: {ex.Message}");
        }

        // Only inspect whether sudo is available. No password is requested at
        // startup: the window stays usable in user-only mode.
        try
        {
            _sudoAvailable = await Task.Run(SudoEnvironment.CurrentUserHasSudo);
        }
        catch (Exception ex)
        {
            _sudoAvailable = false;
            AppendLog($"[WARN] Could not check sudo availability: {ex.Message}");
        }

        // root is already privileged: no password prompt or opt-in is needed.
        _sudoReady = _profile.IsRoot;

        UpdateProfileUi();
        StatusBarText.Text = CurrentModeText;

        if (AdminAccess.SystemModulesEnabled(_sudoReady))
        {
            AppendLog(_profile.IsRoot
                ? "[READY] Running as root: system modules and Btrfs snapshots are available."
                : "[READY] Administrator access is active. Scan runs read-only until you confirm a cleanup.");
            return;
        }

        AppendLog(
            "[INFO] User-only mode: scanning user caches, browser data, development caches, " +
            "the trash and large files owned by your user.");
        AppendLog(
            _sudoAvailable
                ? "[INFO] Press 'Enable admin access' to include system caches and privileged modules."
                : "[WARN] This user cannot use sudo. System modules stay disabled.");
    }

    private string CurrentModeText => AdminAccess.ModeText(_sudoReady);

    private async void OnEnableAdminClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy || _sudoReady)
        {
            return;
        }

        if (!_sudoAvailable)
        {
            await ShowMessageAsync(
                "Administrator access unavailable",
                "This user cannot run sudo, so system modules and Btrfs snapshots stay disabled. " +
                "You can continue using user caches, browser data, development caches, the trash and large files.");
            return;
        }

        SetBusyState(true, "Mode: Requesting administrator access...");
        try
        {
            AppendLog("[INFO] Requesting administrator privileges...");
            bool authenticated = await AuthenticateAsync();
            _sudoReady = authenticated;
            UpdateProfileUi();

            if (authenticated)
            {
                AppendLog(
                    "[READY] Administrator access enabled. Press Scan to include system modules; " +
                    "the Btrfs snapshots tab is now available.");
            }
            else
            {
                AppendLog("[INFO] Continuing in user-only mode. No system commands were run.");
            }
        }
        finally
        {
            SetBusyState(false, CurrentModeText);
        }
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

    private void UpdateProfileUi()
    {
        string privilegeLabel = _profile.IsRoot
            ? "Root"
            : AdminAccess.PrivilegeLabel(_sudoReady, _sudoAvailable);

        string managerLabel = _profile.HasPackageManager
            ? PackageManagerCatalog.GetDisplayName(_profile.PackageManager)
            : "none";

        // Keep this line compact: the header also hosts the opt-in admin button
        // and the Scan/Clean actions, so a long summary would overlap them at
        // the minimum window width.
        SystemSummaryText.Text =
            $"{_profile.DistroName} · {_profile.FilesystemSummary} · " +
            $"{managerLabel} · {privilegeLabel}";

        string device = _profile.DeviceSummary;
        FilesystemDeviceText.Text = string.IsNullOrWhiteSpace(device) || device == "--"
            ? "Unknown filesystem"
            : device;
        DiskUsageSubvolumeText.Text = _profile.RootSubvolume is { Length: > 0 } subvolume
            ? $"subvol {subvolume}"
            : string.Empty;

        UpdatePrivilegeUi();
        UpdateDiskUsageUi();
    }

    private void UpdatePrivilegeUi()
    {
        bool systemModules = AdminAccess.SystemModulesEnabled(_sudoReady);

        EnableAdminButton.IsVisible = !_sudoReady && _sudoAvailable;
        EnableAdminButton.IsEnabled = !_isBusy;

        SnapshotsTab.IsEnabled = systemModules;
        SnapshotsTab.Header = systemModules
            ? "🗂 Btrfs snapshots"
            : "🔒 Btrfs snapshots (admin)";
        ToolTip.SetTip(
            SnapshotsTab,
            systemModules
                ? null
                : "Enable administrator access to read and delete Btrfs snapshots.");

        if (!systemModules)
        {
            SnapshotSummaryText.Text = "Administrator access is required to read Btrfs snapshots.";
            SnapshotQuotaHint.Text = "Enable administrator access from the header.";
        }
        else if (!_snapshotsLoaded)
        {
            SnapshotSummaryText.Text = "Open this tab to load snapshots.";
            SnapshotQuotaHint.Text = "Load snapshots to check the quota state.";
        }

        DeleteSnapshotsButton.IsEnabled =
            !_isBusy && systemModules &&
            _snapshots.Any(snapshot => snapshot.IsSelected);
        SnapshotQuotaToggle.IsEnabled =
            !_isBusy && systemModules && _quotaMounts.Count > 0;
    }

    private void RefreshDiskUsage()
    {
        _diskUsage = DiskUsageProbe.Read();
        UpdateDiskUsageUi();
    }

    private void UpdateDiskUsageUi()
    {
        if (DiskUsagePercentText is null || DiskUsageDetailText is null ||
            DiskUsageUsedBar is null || DiskUsageBar is null ||
            DiskUsageUsedText is null || DiskUsageSubvolumeText is null ||
            FilesystemDeviceText is null)
        {
            // The theme can change while the window is still being built.
            return;
        }

        if (!_diskUsage.IsAvailable)
        {
            DiskUsagePercentText.Text = "Unavailable";
            DiskUsagePercentText.Foreground = GetBrush("AppMutedForegroundBrush");
            DiskUsageDetailText.Text = string.Empty;
            DiskUsageUsedText.Text = string.Empty;
            ToolTip.SetTip(DiskUsageDetailText,
                "Could not read the free space of the system disk.");
            ToolTip.SetTip(FilesystemDeviceText, BuildFilesystemTooltip());
            DiskUsageUsedBar.Background = GetBrush("AppSurfaceAltBrush");
            SetDiskUsageBar(0);
            return;
        }

        double percent = _diskUsage.UsedPercent;

        // Blue while comfortable, amber when the disk starts to fill up and
        // red when it needs attention.
        string brushKey = percent switch
        {
            >= 90 => "AppDangerBrush",
            >= 75 => "RiskModerateForegroundBrush",
            _ => "AppAccentBrush"
        };

        DiskUsagePercentText.Text = $"{percent:0}% used";
        DiskUsagePercentText.Foreground = GetBrush(brushKey);
        DiskUsageDetailText.Text = string.IsNullOrWhiteSpace(_profile.FilesystemSummary)
            || _profile.FilesystemSummary == "--"
                ? $"{FormatBytes(_diskUsage.FreeBytes)} free"
                : $"{_profile.FilesystemSummary} · {FormatBytes(_diskUsage.FreeBytes)} free";
        DiskUsageUsedText.Text =
            $"{FormatBytes(_diskUsage.UsedBytes)} used of {FormatBytes(_diskUsage.TotalBytes)}";
        ToolTip.SetTip(DiskUsageDetailText, BuildFilesystemTooltip());
        ToolTip.SetTip(FilesystemDeviceText, BuildFilesystemTooltip());
        DiskUsageUsedBar.Background = GetBrush(brushKey);
        SetDiskUsageBar(percent);
    }

    private string BuildFilesystemTooltip()
    {
        var lines = new List<string>();

        string device = _profile.DeviceSummary;
        if (!string.IsNullOrWhiteSpace(device) && device != "--")
        {
            lines.Add($"Source: {device}");
        }

        if (!string.IsNullOrWhiteSpace(_profile.RootSubvolume))
        {
            lines.Add($"Subvolume: {_profile.RootSubvolume}");
        }

        if (!string.IsNullOrWhiteSpace(_profile.RootFilesystem))
        {
            lines.Add($"Type: {_profile.FilesystemSummary}");
        }

        lines.Add("Mount point: /");

        if (!string.IsNullOrWhiteSpace(_profile.RootMountOptions))
        {
            lines.Add($"Options: {_profile.RootMountOptions}");
        }

        if (_diskUsage.IsAvailable)
        {
            lines.Add(
                $"{FormatBytes(_diskUsage.UsedBytes)} used of " +
                $"{FormatBytes(_diskUsage.TotalBytes)} · " +
                $"{FormatBytes(_diskUsage.FreeBytes)} free");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private void SetDiskUsageBar(double percent)
    {
        // Star columns keep the bar proportional when the window is resized.
        double used = Math.Clamp(percent, 0, 100);
        DiskUsageBar.ColumnDefinitions[0].Width = new GridLength(used, GridUnitType.Star);
        DiskUsageBar.ColumnDefinitions[1].Width = new GridLength(100 - used, GridUnitType.Star);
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
            Icon = Icon,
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

    /// <summary>
    /// Loads the per-user settings once at startup. A corrupt or insecure file
    /// is ignored with a visible warning; the window keeps working with
    /// defaults instead of failing to open.
    /// </summary>
    private void LoadSettings()
    {
        _settings = SettingsStore.Load(
            warning: warning => AppendLog($"[WARN] {warning}"));

        ApplySettingsToLargeFileFilter();
    }

    private async Task<SystemProfile> GetProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(_profile.PrettyName) || _profile.PrettyName == "Unknown distribution")
        {
            try { _profile = await OsDetector.GetProfileAsync(); } catch { }
        }
        return _profile;
    }

    private async void OnDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            DoctorSnapshot snapshot;
            {
                using var loading = LoadingService.Show("Collecting diagnostics...", this);
                var profile = await GetProfileAsync();
                // Run off the UI thread: sudo/engine probes are synchronous and can
                // take several seconds (timeouts), which would freeze the window.
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                snapshot = await Task.Run(() => DoctorReport.CollectAsync(profile, cts.Token), cts.Token);
            }

            var text = DoctorReport.ToText(snapshot);
            var json = DoctorReport.ToJson(snapshot);

            var dialog = new Window
            {
                Title = "Diagnostics",
                Width = 860,
                Height = 680,
                MinWidth = 700,
                MinHeight = 480,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
                FontFamily = new Avalonia.Media.FontFamily("monospace"),
                Margin = new Thickness(12)
            };

            var copyText = new Button { Content = "Copy text" };
            var copyJson = new Button { Content = "Copy JSON" };
            var close = new Button { Content = "Close", IsDefault = true };
            var status = new TextBlock
            {
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Foreground = this.TryFindResource("AppMutedForegroundBrush", out var brush)
                    ? (Avalonia.Media.IBrush)brush!
                    : Avalonia.Media.Brushes.Gray
            };

            copyText.Click += async (_, _) =>
            {
                if (Clipboard is not null)
                {
                    await Clipboard.SetTextAsync(text);
                    status.Text = "Copied text to clipboard.";
                }
            };
            copyJson.Click += async (_, _) =>
            {
                if (Clipboard is not null)
                {
                    await Clipboard.SetTextAsync(json);
                    status.Text = "Copied JSON to clipboard.";
                }
            };
            close.Click += (_, _) => dialog.Close();

            var buttons = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(12, 0, 12, 12)
            };
            buttons.Children.Add(copyText);
            buttons.Children.Add(copyJson);
            buttons.Children.Add(close);
            buttons.Children.Add(status);

            var root = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            root.Children.Add(new ScrollViewer { Content = box });
            dialog.Content = root;

            await dialog.ShowDialog(this);
        }
        catch (OperationCanceledException)
        {
            await ShowMessageAsync("Diagnostics", "Diagnostics timed out. Try 'CLEAN-Util doctor' in a terminal to see partial output.");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Diagnostics", $"Could not collect diagnostics: {ex.Message}");
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var edited = await SettingsDialog.PromptAsync(this, _settings);
        if (edited is null)
        {
            return;
        }

        try
        {
            SettingsStore.Save(edited);
            _settings = edited;
            ApplySettingsToLargeFileFilter();
            RemoveExcludedItems();
            AppendLog($"[OK] Settings saved to {SettingsStore.DefaultPath}.");
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            AppendLog($"[ERROR] Could not save settings: {ex.Message}");
            await ShowMessageAsync(
                "Could not save settings",
                $"The settings file could not be written.{Environment.NewLine}{ex.Message}");
        }
    }

    private void ApplySettingsToLargeFileFilter()
    {
        const long oneGiB = 1024L * 1024 * 1024;

        _largeFileThresholdBytes = _settings.LargeFileThresholdBytes;
        _largeFileThresholdLabel = _largeFileThresholdBytes switch
        {
            oneGiB => "1 GB",
            5 * oneGiB => "5 GB",
            10 * oneGiB => "10 GB",
            _ => FormatBytes(_largeFileThresholdBytes)
        };

        LargeFile1GBtn.IsChecked = _largeFileThresholdBytes == oneGiB;
        LargeFile5GBtn.IsChecked = _largeFileThresholdBytes == 5 * oneGiB;
        LargeFile10GBtn.IsChecked = _largeFileThresholdBytes == 10 * oneGiB;

        RebuildLargeFileRows();
    }

    /// <summary>
    /// Drops saved exclusions from the current scan. Called after a scan and
    /// after editing settings, so an excluded item cannot stay selected.
    /// </summary>
    private void RemoveExcludedItems()
    {
        long hiddenBytes = _allItems
            .Where(item => SettingsStore.IsExcluded(_settings, item))
            .Sum(item => item.EstimatedBytes);
        int removed = _allItems.RemoveAll(
            item => SettingsStore.IsExcluded(_settings, item));

        if (removed == 0)
        {
            return;
        }

        AppendLog(
            $"[INFO] {ItemCount(removed)} hidden by saved exclusions " +
            $"({FormatBytes(hiddenBytes)}, {SettingsStore.DefaultPath}).");

        TotalRecoverableText.Text = FormatBytes(
            _allItems.Sum(item => item.EstimatedBytes));
        RebuildVisibleRows();
        UpdateSelectionCounters();
    }

    private async void OnScanButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            RequestOperationCancellation();
            return;
        }

        // Results land on the cleanup tab, so show them even if the user
        // started the scan from another tab.
        MainTabs.SelectedItem = CleanupTab;
        await ScanAsync();
    }

    private async Task ScanAsync()
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        SetBusyState(true, "Mode: Scanning system...");
        AppendLog("[INFO] Starting real scan (read-only).");
        using var loading = LoadingService.Show("Scanning the system...", this);

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));
            // Scan probes package-manager locks and /proc synchronously.
            // Keep them off the UI thread so the loading dialog keeps painting.
            var found = await Task.Run(
                () => CleanupScanner.ScanAsync(_profile, _sudoReady, progress, token),
                token);

            token.ThrowIfCancellationRequested();

            long hiddenBytes = found
                .Where(item => SettingsStore.IsExcluded(_settings, item))
                .Sum(item => item.EstimatedBytes);
            int hidden = found.RemoveAll(
                item => SettingsStore.IsExcluded(_settings, item));

            _allItems.Clear();
            _allItems.AddRange(found);

            // Only items at or below the configured risk are selected by
            // default; cleaning still requires an explicit confirmation.
            RiskLevel defaultRisk = _settings.DefaultRisk ?? RiskLevel.Safe;
            foreach (var item in _allItems)
            {
                item.IsSelected = item.Risk <= defaultRisk;
            }

            if (hidden > 0)
            {
                AppendLog(
                    $"[INFO] {ItemCount(hidden)} hidden by saved exclusions " +
                    $"({FormatBytes(hiddenBytes)}, {SettingsStore.DefaultPath}). " +
                    "Use Settings or 'clean-util scan --no-config' to see them.");
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                long totalBytes = _allItems.Sum(item => item.EstimatedBytes);
                TotalRecoverableText.Text = FormatBytes(totalBytes);
                RebuildVisibleRows();
                UpdateSelectionCounters();
                RefreshDiskUsage();
            });

            long recoverable = _allItems.Sum(item => item.EstimatedBytes);
            AppendLog(
                $"[INFO] Scan complete: {ItemCount(_allItems.Count)} found " +
                $"({FormatBytes(recoverable)} recoverable).");

            if (_allItems.Count == 0 || recoverable < 1024L * 1024 * 1024)
            {
                AppendLog(
                    "[INFO] Few cleanup candidates: open the 'Disk usage' tab " +
                    "to see the directories that are actually filling the disk.");
            }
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
            SetBusyState(false, CurrentModeText);
        }
    }

    private void RequestOperationCancellation()
    {
        if (_cts is { IsCancellationRequested: false })
        {
            AppendLog("[WARN] Requesting cancellation of the current operation...");
            ScanButton.Content = "Cancelling...";
            ScanButton.IsEnabled = false;
            LoadingService.Update("Cancelling...");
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

        // Defense in depth: even a selection built before a settings change
        // must never execute an item the user excluded.
        var excludedSelection = selected
            .Where(item => SettingsStore.IsExcluded(_settings, item))
            .ToList();

        if (excludedSelection.Count > 0)
        {
            foreach (var item in excludedSelection)
            {
                item.IsSelected = false;
                AppendLog(
                    $"[SKIP] {item.Category}: saved exclusion " +
                    $"(ID {item.Id}). Nothing was run.");
            }

            selected.RemoveAll(item => SettingsStore.IsExcluded(_settings, item));
            UpdateSelectionCounters();
        }

        if (selected.Count == 0)
        {
            return;
        }

        // User-only mode never runs a rooted action. This is a defensive check
        // for stale selections; the scanner does not offer rooted items then.
        if (!_sudoReady && selected.Any(item => item.RequiresRoot))
        {
            await ShowMessageAsync(
                "Administrator access required",
                "Some selected items need administrator access. Enable admin access from the header, " +
                "then scan again. User-owned items were left untouched.");
            return;
        }

        bool hasAdvanced = selected.Any(item => item.Risk == RiskLevel.Advanced);
        long selectedBytes = selected.Sum(item => item.EstimatedBytes);
        string preview = string.Join(Environment.NewLine,
            selected.Select(item =>
            {
                var lines = new List<string> { $"   {item.Action.Description}" };

                foreach (var command in item.Action.Commands)
                {
                    lines.Add($"   run: {ShellHelper.RedactSecrets(command)}");
                }

                if (item.Action.PreviewPaths.Count > 0)
                {
                    lines.Add("   path: " + string.Join(", ", item.Action.PreviewPaths));
                }

                return $"• {item.Category} — {item.TargetPathOrCommand} " +
                       $"({FormatBytes(item.EstimatedBytes)})" +
                       Environment.NewLine + string.Join(Environment.NewLine, lines);
            }));

        string message =
            $"Clean {ItemCount(selected.Count)} and free up to {FormatBytes(selectedBytes)}?" +
            Environment.NewLine + Environment.NewLine +
            "The exact actions captured by the scan will run now. This is a real cleanup." +
            (hasAdvanced
                ? Environment.NewLine +
                  "The selection includes advanced items (for example the trash), so review the list carefully."
                : "") +
            Environment.NewLine + Environment.NewLine + preview;

        bool confirmed = await ShowConfirmationAsync(
            "Clean selected items",
            message,
            $"Clean {selected.Count} {Plural(selected.Count, "item", "items")}");

        if (!confirmed)
        {
            AppendLog("[INFO] Cleanup cancelled.");
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        SetBusyState(true, "Mode: Running cleanup...");
        AppendLog($"[INFO] Cleaning {ItemCount(selected.Count)} ({FormatBytes(selectedBytes)} estimated)...");
        using var loading = LoadingService.Show(
            $"Cleaning {ItemCount(selected.Count)}...", this);

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));

            int succeeded = 0;
            int skipped = 0;
            int failed = 0;
            long measuredFreed = 0;

            foreach (var item in selected)
            {
                token.ThrowIfCancellationRequested();
                LoadingService.Update($"Cleaning {item.Category}...");

                // File deletion and sudo commands are synchronous work inside
                // the executor. Keep them on a worker thread so the loading
                // dialog keeps repainting and Cancel stays responsive.
                var result = await Task.Run(
                    () => CleanupExecutor.ExecuteAsync(item, progress, token),
                    token);

                if (result.Skipped)
                {
                    skipped++;
                    item.Status = "Package manager busy";
                    item.IsSelected = false;
                    AppendLog($"[SKIP] {item.Category}: {result.Message}");
                    continue;
                }

                if (result.Success)
                {
                    succeeded++;
                    measuredFreed += result.FreedBytes;
                    item.Status = null;

                    if (result.RemainingBytes > 0)
                    {
                        // The action worked but something is still there (for
                        // example files that could not be removed). Keep the
                        // real remaining size visible.
                        item.EstimatedBytes = result.RemainingBytes;
                        item.IsSelected = false;
                    }
                    else
                    {
                        _allItems.Remove(item);
                    }
                }
                else
                {
                    failed++;
                    if (result.RemainingBytes > 0)
                    {
                        item.EstimatedBytes = result.RemainingBytes;
                    }

                    item.IsSelected = false;
                }
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                TotalRecoverableText.Text = FormatBytes(_allItems.Sum(item => item.EstimatedBytes));
                RebuildVisibleRows();
                UpdateSelectionCounters();
                RefreshDiskUsage();
            });

            AppendLog(
                $"[OK] Cleanup finished: {succeeded} of {selected.Count} succeeded, " +
                $"{FormatBytes(measuredFreed)} actually freed.");

            if (skipped > 0)
            {
                AppendLog(
                    $"[WARN] {ItemCount(skipped)} skipped because the package manager is busy; " +
                    "run the cleanup again when it finishes.");
            }

            if (failed > 0)
            {
                AppendLog($"[WARN] {ItemCount(failed)} could not be cleaned; review the log above.");
            }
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
            SetBusyState(false, CurrentModeText);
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
        // other tabs to avoid acting on rows the user cannot see.
        if (tabs.SelectedItem == CleanupTab)
        {
            UpdateSelectionCounters();
        }
        else
        {
            CleanButton.IsEnabled = false;
        }

        if (!_snapshotsLoaded && tabs.SelectedItem == SnapshotsTab)
        {
            await LoadSnapshotsAsync();
        }
        else if (!_diskUsageAuditLoaded && tabs.SelectedItem == DiskUsageTab)
        {
            await LoadDiskUsageAuditAsync();
        }
    }

    private async void OnDiskUsageRefreshClick(object? sender, RoutedEventArgs e)
    {
        await LoadDiskUsageAuditAsync();
    }

    private async Task LoadDiskUsageAuditAsync()
    {
        if (_isBusy)
        {
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _diskUsageAuditLoaded = true;
        SetBusyState(true, "Mode: Measuring disk usage...");
        DiskUsageSummaryText.Text = "Measuring the largest directories and files on the system disk...";
        LargeFileSummaryText.Text = "Searching for large files...";
        using var loading = LoadingService.Show("Measuring disk usage...", this);
        AppendLog("[INFO] Measuring disk usage and searching for large files...");

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));
            var result = await Task.Run(
                async () =>
                {
                    var directories = await DiskUsageAudit.ScanAsync(
                        _sudoReady, DiskUsageAudit.DefaultTop, DiskUsageAudit.DefaultMinBytes,
                        progress, token).ConfigureAwait(false);
                    var files = await LargeFileScanner.ScanAsync(
                        _sudoReady, progress, token).ConfigureAwait(false);
                    return (directories, files);
                },
                token);

            token.ThrowIfCancellationRequested();

            _diskUsageEntries.Clear();
            _diskUsageEntries.AddRange(result.directories.Directories);
            _largeFiles.Clear();
            _largeFiles.AddRange(result.files);

            RebuildDiskUsageRows(result.directories.Warnings);
            RebuildLargeFileRows();
            AppendLog(
                $"[INFO] Disk usage ready: {_diskUsageEntries.Count} directories, " +
                $"{_largeFiles.Count} files ≥ 1 GB.");
        }
        catch (OperationCanceledException)
        {
            _diskUsageAuditLoaded = false;
            DiskUsageSummaryText.Text = "Disk usage measurement cancelled. Refresh to try again.";
            LargeFileSummaryText.Text = "Measurement cancelled. Refresh to try again.";
            AppendLog("[WARN] Disk usage measurement cancelled by the user.");
        }
        catch (Exception ex)
        {
            _diskUsageAuditLoaded = false;
            DiskUsageSummaryText.Text = "Could not measure disk usage.";
            AppendLog($"[ERROR] Could not measure disk usage: {ex.Message}");
        }
        finally
        {
            SetBusyState(false, CurrentModeText);
        }
    }

    private void RebuildDiskUsageRows(IReadOnlyList<string> warnings)
    {
        DiskUsageRowsPanel.Children.Clear();

        if (_diskUsageEntries.Count == 0)
        {
            DiskUsageRowsPanel.Children.Add(CreateEmptyListMessage(
                "No directories above 100 MB were found."));
        }
        else
        {
            foreach (var entry in _diskUsageEntries)
            {
                DiskUsageRowsPanel.Children.Add(CreateDiskUsageRow(entry));
            }
        }

        DiskUsageSummaryText.Text =
            $"{_diskUsageEntries.Count} largest directories · " +
            $"{FormatBytes(_diskUsage.UsedBytes)} used / {FormatBytes(_diskUsage.FreeBytes)} free";
        DiskUsageHintText.Text = !_sudoReady
            ? "Some system directories need admin access to be measured. Read-only view."
            : "Read-only view: showing space consumers, not cleanup actions.";

        if (warnings.Count > 0)
        {
            AppendLog($"[INFO] Disk usage notes: {string.Join("; ", warnings.Distinct())}");
        }
    }

    private Control CreateDiskUsageRow(DiskUsageEntry entry)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("130, *")
        };

        var sizeText = new TextBlock
        {
            Text = FormatBytes(entry.Bytes),
            Foreground = GetBrush("AppForegroundStrongBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(sizeText, 0);

        var pathText = new TextBlock
        {
            Text = entry.Path,
            Foreground = GetBrush("AppForegroundBrush"),
            FontFamily = new FontFamily("JetBrains Mono, monospace"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        ToolTip.SetTip(pathText, $"{entry.Path} ({FormatBytes(entry.Bytes)})");
        Grid.SetColumn(pathText, 1);

        rowGrid.Children.Add(sizeText);
        rowGrid.Children.Add(pathText);

        return new Border
        {
            Background = GetBrush("AppRowBackgroundBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7),
            Child = rowGrid
        };
    }

    private async void OnSnapshotRefreshClick(object? sender, RoutedEventArgs e)
    {
        await LoadSnapshotsAsync();
    }

    private async Task LoadSnapshotsAsync()
    {
        if (_isBusy)
        {
            return;
        }

        if (!_sudoReady)
        {
            SnapshotSummaryText.Text = "Administrator access is required to read Btrfs snapshots.";
            SnapshotQuotaHint.Text = "Enable administrator access from the header.";
            SnapshotQuotaToggle.IsEnabled = false;
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _snapshotsLoaded = true;
        _snapshotsLoading = true;
        SetBusyState(true, "Mode: Loading snapshots...");
        SnapshotSummaryText.Text = "Loading snapshots...";
        SnapshotQuotaHint.Text = "Checking Btrfs quota state...";
        AppendLog("[INFO] Reading real Btrfs snapshots...");
        using var loading = LoadingService.Show("Reading Btrfs snapshots...", this);

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));
            // Snapper/native discovery runs findmnt and other shell probes
            // synchronously; keep them off the UI thread.
            var found = await Task.Run(
                () => SnapshotService.ListAsync(progress, token), token);

            token.ThrowIfCancellationRequested();

            _snapshots.Clear();
            _snapshots.AddRange(found);

            await RefreshQuotaStateAsync(token);

            RebuildSnapshotRows();
            UpdateSnapshotCounters();
            AppendLog($"[INFO] Snapshot list ready: {SnapshotCount(_snapshots.Count)}.");
        }
        catch (OperationCanceledException)
        {
            _snapshotsLoaded = false;
            SnapshotSummaryText.Text = "Snapshot load cancelled. Refresh to try again.";
            AppendLog("[WARN] Snapshot load cancelled by the user.");
        }
        catch (Exception ex)
        {
            _snapshotsLoaded = false;
            SnapshotQuotaHint.Text = "Could not read the Btrfs quota state.";
            AppendLog($"[ERROR] Could not load snapshots: {ex.Message}");
            SnapshotSummaryText.Text = "Could not load snapshots.";
        }
        finally
        {
            _snapshotsLoading = false;
            SetBusyState(false, CurrentModeText);
        }
    }

    private async Task RefreshQuotaStateAsync(CancellationToken cancellationToken)
    {
        if (_snapshots.Count == 0)
        {
            _quotaMounts = [];
            _quotasEnabled = false;
            SyncQuotaToggle();
            SnapshotQuotaToggle.IsEnabled = false;
            return;
        }

        var btrfsMounts = await Task.Run(
            () => SnapshotService.GetBtrfsMountsAsync(cancellationToken), cancellationToken);
        _quotaMounts = SnapshotService
            .ResolveQuotaMounts(_snapshots.Select(snapshot => snapshot.SubvolumePath), btrfsMounts)
            .ToList();

        if (_quotaMounts.Count == 0)
        {
            _quotasEnabled = false;
            SyncQuotaToggle();
            SnapshotQuotaHint.Text =
                "Could not match the snapshots to a mounted Btrfs filesystem.";
            SnapshotQuotaToggle.IsEnabled = false;
            return;
        }

        bool? enabled = await Task.Run(
            () => SnapshotService.AreQuotasEnabledAsync(_quotaMounts, cancellationToken),
            cancellationToken);

        if (enabled is null)
        {
            _quotasEnabled = false;
            SyncQuotaToggle();
            SnapshotQuotaHint.Text = "Could not read the Btrfs quota state.";
            SnapshotQuotaToggle.IsEnabled = false;
            return;
        }

        _quotasEnabled = enabled.Value;
        SyncQuotaToggle();
    }

    private void SyncQuotaToggle()
    {
        _suppressQuotaToggleEvent = true;
        SnapshotQuotaToggle.IsChecked = _quotasEnabled;
        _suppressQuotaToggleEvent = false;
        UpdateQuotaHint();
    }

    private void UpdateQuotaHint()
    {
        if (_snapshots.Count == 0)
        {
            SnapshotQuotaHint.Text = "No snapshots found; there is nothing to measure.";
            return;
        }

        if (_quotaMounts.Count == 0)
        {
            SnapshotQuotaHint.Text =
                "Could not match the snapshots to a mounted Btrfs filesystem.";
            return;
        }

        string mounts = string.Join(", ", _quotaMounts);
        SnapshotQuotaHint.Text = _quotasEnabled
            ? $"Quotas are enabled on {mounts}. Sizes are exclusive estimates; shared data is not counted."
            : $"Quotas are disabled on {mounts}. Enable them to calculate snapshot sizes. The first scan can take several minutes.";
    }

    private async void OnSnapshotQuotaToggle(object? sender, RoutedEventArgs e)
    {
        if (_suppressQuotaToggleEvent || SnapshotQuotaToggle.IsChecked is not { } enable)
        {
            return;
        }

        if (_isBusy || _quotaMounts.Count == 0 || enable == _quotasEnabled)
        {
            SyncQuotaToggle();
            return;
        }

        if (!_sudoReady)
        {
            SyncQuotaToggle();
            await ShowMessageAsync(
                "Administrator access required",
                "Enable administrator access from the header to change Btrfs quota state.");
            return;
        }

        string mounts = string.Join(
            Environment.NewLine, _quotaMounts.Select(mount => $"• {mount}"));

        string message = enable
            ? "Enable Btrfs quotas (qgroups) on:" + Environment.NewLine + mounts +
              Environment.NewLine + Environment.NewLine +
              "Why: clean-util needs qgroups to calculate the exclusive size of each snapshot." +
              Environment.NewLine + Environment.NewLine +
              "What to expect:" + Environment.NewLine +
              "• The first rescan starts now and may take from seconds to several minutes." +
              Environment.NewLine +
              "• Quotas add metadata overhead and can slow snapshot creation and deletion." +
              Environment.NewLine +
              "• Btrfs upstream does not recommend keeping qgroups enabled while snapshots are created and deleted frequently." +
              Environment.NewLine +
              "• No files or snapshots are deleted or modified." +
              Environment.NewLine + Environment.NewLine +
              "You can turn this off again from the same switch."
            : "Disable Btrfs quotas on:" + Environment.NewLine + mounts +
              Environment.NewLine + Environment.NewLine +
              "This discards the qgroup accounting data used for snapshot sizes. " +
              "Snapshot sizes will show as unknown until quotas are enabled again. " +
              "No snapshots or files are deleted.";

        if (!await ShowConfirmationAsync(
                enable ? "Enable Btrfs quotas" : "Disable Btrfs quotas",
                message,
                enable ? "Enable quotas" : "Disable quotas",
                destructive: !enable))
        {
            SyncQuotaToggle();
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        bool changed = false;
        SetBusyState(
            true,
            enable ? "Mode: Enabling Btrfs quotas..." : "Mode: Disabling Btrfs quotas...");
        using var loading = LoadingService.Show(
            enable ? "Enabling Btrfs quotas..." : "Disabling Btrfs quotas...", this);

        try
        {
            var progress = new Progress<string>(AppendLog);
            var result = await Task.Run(
                () => SnapshotService.SetQuotasEnabledAsync(
                    _quotaMounts, enable, progress, token),
                token);

            if (!result.Success)
            {
                AppendLog($"[ERROR] {result.Message}");
                return;
            }

            changed = true;
            _quotasEnabled = enable;
            AppendLog($"[INFO] {result.Message}");
        }
        catch (OperationCanceledException)
        {
            AppendLog("[WARN] Quota change cancelled by the user.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] Could not change Btrfs quotas: {ex.Message}");
        }
        finally
        {
            SetBusyState(false, CurrentModeText);
            SyncQuotaToggle();
        }

        if (changed)
        {
            await LoadSnapshotsAsync();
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

        if (!_sudoReady)
        {
            await ShowMessageAsync(
                "Administrator access required",
                "Enable administrator access from the header to delete Btrfs snapshots.");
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

        long selectedBytes = selected.Where(snapshot => snapshot.SizeKnown)
            .Sum(snapshot => snapshot.ExclusiveBytes);
        int selectedUnknown = selected.Count(snapshot => !snapshot.SizeKnown);
        string selectedSizeLabel = selectedUnknown == 0
            ? $"{FormatBytes(selectedBytes)} exclusive"
            : $"{FormatBytes(selectedBytes)} known + {selectedUnknown} unknown";
        string paths = string.Join(Environment.NewLine,
            selected.Select(snapshot =>
                $"• {snapshot.DisplayLabel} {snapshot.SnapshotPath} " +
                $"({snapshot.SourceLabel}, {SnapshotSizeLabel(snapshot)})"));

        bool confirmed = await ShowConfirmationAsync(
            "Delete Btrfs snapshots",
            $"Delete {SnapshotCount(selected.Count)} ({selectedSizeLabel})? " +
            $"This cannot be undone, but the live subvolume is never touched." +
            Environment.NewLine + Environment.NewLine + paths,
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
        AppendLog($"[WARN] Deleting {SnapshotCount(selected.Count)} with snapper/btrfs...");
        using var loading = LoadingService.Show(
            $"Deleting {SnapshotCount(selected.Count)}...", this);

        try
        {
            var progress = new Progress<string>(message => AppendLog(message));
            int succeeded = 0;
            int failed = 0;

            foreach (var snapshot in selected)
            {
                token.ThrowIfCancellationRequested();
                LoadingService.Update($"Deleting snapshot {snapshot.DisplayLabel}...");

                var result = await Task.Run(
                    () => SnapshotService.DeleteAsync(snapshot, progress, token), token);
                if (result.Success)
                {
                    _snapshots.Remove(snapshot);
                    succeeded++;
                }
                else
                {
                    failed++;
                    AppendLog($"[ERR] Could not delete {snapshot.SnapshotPath}: {result.Message}");
                }
            }

            RebuildSnapshotRows();
            UpdateSnapshotCounters();
            RefreshDiskUsage();

            AppendLog(
                $"[OK] Snapshot deletion finished: {succeeded} of {selected.Count} succeeded" +
                (failed > 0 ? $", {failed} failed." : "."));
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
            SetBusyState(false, CurrentModeText);
        }
    }

    private void RebuildSnapshotRows()
    {
        SnapshotRowsPanel.Children.Clear();

        if (_snapshots.Count == 0)
        {
            string message = !_snapshotsLoaded
                ? "No snapshots loaded yet. Open this tab or press Refresh."
                : _snapshotsLoading
                    ? "Loading snapshots..."
                    : "No Btrfs snapshots found on the mounted subvolumes.";
            SnapshotRowsPanel.Children.Add(CreateEmptyListMessage(message));
        }
        else
        {
            foreach (var snapshot in _snapshots.OrderByDescending(snapshot => snapshot.CreatedAt))
            {
                SnapshotRowsPanel.Children.Add(CreateSnapshotRow(snapshot));
            }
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
            Text = SnapshotSizeLabel(snapshot),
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
        long selectedBytes = selected.Where(snapshot => snapshot.SizeKnown)
            .Sum(snapshot => snapshot.ExclusiveBytes);
        int selectedUnknown = selected.Count(snapshot => !snapshot.SizeKnown);
        long totalBytes = _snapshots.Where(snapshot => snapshot.SizeKnown)
            .Sum(snapshot => snapshot.ExclusiveBytes);
        int totalUnknown = _snapshots.Count(snapshot => !snapshot.SizeKnown);

        string selectedLabel = selectedUnknown == 0
            ? FormatBytes(selectedBytes)
            : $"{FormatBytes(selectedBytes)} + {selectedUnknown} unknown";
        string totalLabel = totalUnknown == 0
            ? FormatBytes(totalBytes)
            : $"{FormatBytes(totalBytes)} + {totalUnknown} unknown";

        DeleteSnapshotsButton.Content = $"Delete selected ({selectedLabel})";
        DeleteSnapshotsButton.IsEnabled = !_isBusy && selected.Count > 0 && _sudoReady;

        if (_snapshotsLoading)
        {
            SnapshotSummaryText.Text = "Loading snapshots...";
            return;
        }

        if (!_snapshotsLoaded)
        {
            return;
        }

        SnapshotSummaryText.Text = _snapshots.Count == 0
            ? "No snapshots found."
            : $"{SnapshotCount(_snapshots.Count)} · {totalLabel} exclusive · " +
              $"{selected.Count} selected ({selectedLabel})";
    }

    private async Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        string confirmText,
        bool destructive = true)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var dialog = new Window
        {
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = title,
            Icon = Icon,
            Background = GetBrush("AppSurfaceBrush"),
            Foreground = GetBrush("AppForegroundBrush")
        };

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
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
            Background = GetBrush(destructive ? "AppDangerButtonBrush" : "AppAccentBrush"),
            Foreground = GetBrush("AppAccentForegroundBrush"),
            BorderBrush = GetBrush(destructive ? "AppDangerButtonHoverBrush" : "AppAccentHoverBrush"),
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

    // ---------------------------------------------------------
    // LARGE FILES SECTION (inside the unified Disk usage tab)
    // ---------------------------------------------------------

    private void OnLargeFileFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked)
        {
            return;
        }

        // Exactly one threshold stays active; clicking the active pill keeps it.
        LargeFile1GBtn.IsChecked = ReferenceEquals(clicked, LargeFile1GBtn);
        LargeFile5GBtn.IsChecked = ReferenceEquals(clicked, LargeFile5GBtn);
        LargeFile10GBtn.IsChecked = ReferenceEquals(clicked, LargeFile10GBtn);

        if (ReferenceEquals(clicked, LargeFile1GBtn))
        {
            _largeFileThresholdBytes = 1024L * 1024 * 1024;
            _largeFileThresholdLabel = "1 GB";
        }
        else if (ReferenceEquals(clicked, LargeFile10GBtn))
        {
            _largeFileThresholdBytes = 10L * 1024 * 1024 * 1024;
            _largeFileThresholdLabel = "10 GB";
        }
        else
        {
            _largeFileThresholdBytes = 5L * 1024 * 1024 * 1024;
            _largeFileThresholdLabel = "5 GB";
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

        if (visible.Count == 0)
        {
            string message = !_diskUsageAuditLoaded
                ? "No files loaded yet. Press Refresh to measure disk usage and large files."
                : _largeFiles.Count == 0
                    ? "No large files were found above the minimum threshold."
                    : $"No files ≥ {_largeFileThresholdLabel} found. Try a lower threshold.";
            LargeFileRowsPanel.Children.Add(CreateEmptyListMessage(message));
        }
        else
        {
            foreach (var file in visible)
            {
                LargeFileRowsPanel.Children.Add(CreateLargeFileRow(file));
            }
        }

        LargeFileSummaryText.Text = !_diskUsageAuditLoaded
            ? "Files will be listed here after the disk usage scan."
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

    private void OnStatusBarClick(object? sender, PointerPressedEventArgs e)
    {
        StatusBarText.Text = SuiteSignature;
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

        var visible = GetFilteredItems().ToList();
        if (visible.Count == 0)
        {
            string message = _allItems.Count == 0
                ? "No cleanup candidates yet. Press Scan to audit the system."
                : "No items match the current search or risk filter.";
            ItemsRowsPanel.Children.Add(CreateEmptyListMessage(message));
        }
        else
        {
            foreach (var item in visible)
            {
                ItemsRowsPanel.Children.Add(CreateItemRow(item));
            }
        }

        SyncMasterCheckBox();
    }

    private Control CreateEmptyListMessage(string message)
    {
        return new TextBlock
        {
            Text = message,
            Foreground = GetBrush("AppMutedForegroundBrush"),
            FontSize = 12,
            FontStyle = FontStyle.Italic,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(12, 16, 12, 16)
        };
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
            RiskLevel.Safe => ("RiskSafeBackgroundBrush", "RiskSafeForegroundBrush", "Safe"),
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
            Text = string.IsNullOrWhiteSpace(item.Status)
                ? item.Details
                : $"{item.Details} · {item.Status}",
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

        SelectedSummaryText.Text = $"{formattedBytes} ({selected.Count} of {_allItems.Count} {Plural(_allItems.Count, "item", "items")})";
        CleanButton.Content = $"Clean Selected ({formattedBytes})";
        CleanButton.IsEnabled = !_isBusy && CanCleanSelection(selected) &&
                                MainTabs?.SelectedItem == CleanupTab;
    }

    private bool CanCleanSelection(IReadOnlyCollection<ScanItem> selected) =>
        selected.Count > 0 &&
        (_sudoReady || selected.All(item => !item.RequiresRoot));

    private void SetBusyState(bool busy, string modeText)
    {
        _isBusy = busy;
        Dispatcher.UIThread.Post(() =>
        {
            // One dynamic button: Scan while idle, Cancel while an operation runs.
            ScanButton.Content = busy ? "✖ Cancel" : "🔍 Scan";
            ScanButton.IsEnabled = true;
            // Do not keep the attention halo while the button means Cancel.
            ScanGlow.Classes.Set("Pulse", !busy);
            SelectSafeButton.IsEnabled = !busy;
            UnselectAllButton.IsEnabled = !busy;
            var selectedItems = _allItems.Where(item => item.IsSelected).ToList();
            CleanButton.IsEnabled = !busy && CanCleanSelection(selectedItems) &&
                                    MainTabs.SelectedItem == CleanupTab;
            SnapshotRefreshButton.IsEnabled = !busy;
            SnapshotSelectAllButton.IsEnabled = !busy;
            SnapshotUnselectAllButton.IsEnabled = !busy;
            DiskUsageRefreshButton.IsEnabled = !busy;
            LargeFile1GBtn.IsEnabled = !busy;
            LargeFile5GBtn.IsEnabled = !busy;
            LargeFile10GBtn.IsEnabled = !busy;

            // Freeze the tables while a destructive or long operation runs so
            // the confirmed list cannot be changed mid-flight.
            ItemsRowsPanel.IsEnabled = !busy;
            SnapshotRowsPanel.IsEnabled = !busy;
            DiskUsageRowsPanel.IsEnabled = !busy;
            LargeFileRowsPanel.IsEnabled = !busy;
            MasterCheckBox.IsEnabled = !busy;
            SnapshotMasterCheckBox.IsEnabled = !busy;
            MainTabs.IsEnabled = !busy;

            _isBusy = busy;
            UpdatePrivilegeUi();
            UpdateSnapshotCounters();
            StatusBarText.Text = modeText;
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

    private static string FormatBytes(long bytes) => ByteFormatter.Format(bytes);

    private static string SnapshotSizeLabel(BtrfsSnapshot snapshot) =>
        snapshot.SizeKnown ? FormatBytes(snapshot.ExclusiveBytes) : "unknown";

    private static string ItemCount(int count) =>
        $"{count} {Plural(count, "item", "items")}";

    private static string SnapshotCount(int count) =>
        $"{count} {Plural(count, "snapshot", "snapshots")}";

    private static string Plural(int count, string singular, string plural) =>
        count == 1 ? singular : plural;
}
