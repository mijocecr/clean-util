# CLEAN‑Util

[![CI](https://github.com/mijocecr/clean-util/actions/workflows/ci.yml/badge.svg)](https://github.com/mijocecr/clean-util/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/mijocecr/clean-util)](LICENSE.txt)

CLEAN‑Util is a graphical and command-line cleanup tool for Linux. It scans the
system, shows exactly what would be removed and how much space would be freed,
and only deletes after explicit confirmation.

The goal is a transparent cleaner: no black boxes, a visible command console,
risk levels and a dry-run mode by default.

---

## Status

Early development (`v0.1.0`). The project currently includes:

- Avalonia 11 desktop shell with a system profile dashboard.
- GUI tabs for cleanup candidates, Btrfs snapshots (selective deletion) and a
  read-only large-files view that only opens the containing folder.
- Read-only host detection (`/etc/os-release`, package manager and root filesystem).
- CLI entry point with the planned interface (`--scan`, `--clean-safe`, `--dry-run`).
- Shared sudo flow: `SudoEnvironment`, `ShellHelper`, in-memory credentials and
  the startup password dialog (maximum 3 attempts, never written to disk).

Real cleanup, snapshot and large-file scanning modules are next; the GUI
currently uses simulated data.

---

## Stack

- .NET 10
- Avalonia 11 (code-behind, no MVVM)
- C#
- xUnit for tests

---

## Build

```bash
dotnet build CLEAN-Util.sln
dotnet test CLEAN-Util.sln
```

Run the GUI:

```bash
dotnet run --project CLEAN-Util.csproj
```

Run the CLI:

```bash
dotnet run --project CLEAN-Util.csproj -- --help
```

---

## Safety

- Scanning user paths never runs as root.
- Elevation uses `sudo` only, exactly like the other `*-util` tools.
- Every destructive action goes through a dry-run preview first.

---

## License

MIT. See [LICENSE.txt](LICENSE.txt).
