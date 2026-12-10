using Avalonia.Controls;
using CLEAN_Util.Helpers;
using CLEAN_Util.Models;
using System;
using System.Threading.Tasks;

namespace CLEAN_Util;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await LoadProfileAsync();
    }

    private async Task LoadProfileAsync()
    {
        try
        {
            var profile = await OsDetector.GetProfileAsync();
            ProfileText.Text = BuildProfileText(profile);
        }
        catch (Exception ex)
        {
            ProfileText.Text = $"Could not detect the system: {ex.Message}";
        }
    }

    private static string BuildProfileText(SystemProfile profile)
    {
        var filesystem = profile.RootFilesystem ?? "unknown";
        var manager = profile.HasPackageManager ? profile.PackageManager : "not supported";

        return $"{profile.PrettyName}{Environment.NewLine}" +
               $"Distribution ID: {profile.DistroId}{Environment.NewLine}" +
               $"Package manager: {manager}{Environment.NewLine}" +
               $"Root filesystem: {filesystem}";
    }
}
