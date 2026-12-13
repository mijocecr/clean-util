using System;
using System.IO;
using CLEAN_Util.Models;

namespace CLEAN_Util.Helpers;

/// <summary>
/// Reads the space of the system disk through the filesystem API. It only
/// queries the mount point, so it is fast, works without root and never starts
/// a shell or a cleanup.
/// </summary>
public static class DiskUsageProbe
{
    public const string SystemMountPoint = "/";

    public static DiskUsage Read(string mountPoint = SystemMountPoint)
    {
        try
        {
            var drive = new DriveInfo(mountPoint);
            if (!drive.IsReady)
            {
                return DiskUsage.Unavailable;
            }

            return DiskUsage.From(drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            // The mount point may be unavailable in a container or chroot.
            return DiskUsage.Unavailable;
        }
    }
}
