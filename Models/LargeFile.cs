using System;
using System.IO;

namespace CLEAN_Util.Models;

/// <summary>
/// A file that stands out for its size. This is an orientation-only model:
/// the UI shows it so the user can inspect the containing folder, but it is
/// never deleted from the application.
/// </summary>
public sealed class LargeFile
{
    /// <summary>Absolute path of the file.</summary>
    public required string FullPath { get; init; }

    /// <summary>Size of the file in bytes.</summary>
    public required long SizeBytes { get; init; }

    /// <summary>Last modification time reported by the filesystem.</summary>
    public required DateTime ModifiedAt { get; init; }

    /// <summary>Short category shown in the table (for example "VM image").</summary>
    public required string Kind { get; init; }

    /// <summary>File name without its directory.</summary>
    public string FileName => Path.GetFileName(FullPath);

    /// <summary>Directory that contains the file.</summary>
    public string DirectoryPath => Path.GetDirectoryName(FullPath) ?? "/";

    /// <summary>Modification time formatted for the table.</summary>
    public string ModifiedLabel => ModifiedAt.ToString("yyyy-MM-dd HH:mm");
}
