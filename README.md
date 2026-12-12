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
- Real cleanup scan and execution for package caches across the major modern
  distributions: Arch/Manjaro/CachyOS (`pacman`), Debian/Ubuntu/Mint/Pop!_OS/
  Kali (`apt`), Fedora/RHEL/Rocky/Alma (`dnf`, `dnf5`), openSUSE (`zypper`),
  Alpine (`apk`), Void (`xbps`), Solus (`eopkg`), Gentoo (`Portage`), Clear
  Linux (`swupd`), Mageia (`urpmi`) and Fedora atomic (`rpm-ostree`). NixOS is
  detected; its store is intentionally left alone because it is not a package
  cache.
- The systemd journal, coredumps, thumbnails, trash, browser web caches
  (Firefox, Chrome, Chromium, Brave, Edge, Vivaldi, Opera) and a broad set of
  developer caches: pip, uv, npm, pnpm, Yarn, Bun, Deno, Go, Cargo, NuGet,
  Maven, Gradle, Composer, Conda, ccache, sccache, rustup, Playwright,
  Puppeteer, Hugging Face, VS Code, JetBrains, `yay`, `paru` and Electron.
- Snap cleanup that only offers **disabled revisions**, never the active one,
  and removes them with `snap remove <name> --revision <rev>`.
- Docker **and Podman** cleanup limited to stopped containers, dangling images,
  unused build cache and anonymous unused volumes. Running containers, tagged
  images and named volumes are never offered.
- Flatpak cleanup that only runs `flatpak uninstall --unused`, so it removes
  base runtimes no installed application uses and lets Flatpak handle locale,
  GL and codec extensions itself. Pinned runtimes are never offered.
- Btrfs snapshots tab with real Snapper and native `.snapshots` discovery,
  per-snapshot selection, exclusive-size estimates and selective deletion.
  When Btrfs quotas (qgroups) are disabled, the list still loads instantly and
  sizes are shown as `unknown` instead of a misleading `0 B`.
- Optional in-tab quota toggle that enables or disables Btrfs qgroups after a
  warning about the initial rescan, metadata overhead and the upstream caution
  around snapshots. It waits for the rescan so sizes appear immediately.
- Read-only large-files view backed by a real `find` scan, with 1 GB / 5 GB /
  10 GB thresholds (5 GB by default) and an `Open folder` action per row.
- Read-only host detection (`/etc/os-release`, package manager, root
  filesystem and Btrfs mounts).
- CLI with working `--scan`, `--dry-run` and `--clean-safe` commands.
- Shared sudo flow: `SudoEnvironment`, `ShellHelper`, in-memory credentials and
  the startup password dialog (maximum 3 attempts, never written to disk).

The cleanup executor runs exactly the actions captured by the scan, measures
each target before and after, and reports the space that was actually freed.
Snapshots and large files remain separate tabs so the cleanup tab never acts on
rows the user cannot see.

### Distribution coverage

| Family | Examples | Package cache module |
| --- | --- | --- |
| Arch | Arch, Manjaro, EndeavourOS, CachyOS, Garuda | `paccache -r` or `pacman -Sc` |
| Debian/Ubuntu | Debian, Ubuntu, Mint, Pop!_OS, Kali, Zorin, elementary, MX | `apt-get clean` |
| Fedora/RHEL | Fedora, RHEL, CentOS Stream, Rocky, Alma, Nobara, Amazon Linux | `dnf clean` / `dnf5 clean` |
| openSUSE | Leap, Tumbleweed, SLES | `zypper clean --all` |
| Alpine | Alpine Linux | `apk cache clean` |
| Void | Void Linux | `xbps-remove -O` |
| Solus | Solus | `eopkg clean -y` |
| Gentoo | Gentoo, Funtoo | Portage `distfiles` cache |
| Clear Linux | Intel Clear Linux | `swupd clean --all` |
| Mageia | Mageia | `urpmi --clean` |
| Fedora atomic | Silverblue, Kinoite, Bazzite, Aurora, Bluefin | `rpm-ostree cleanup -m` |

Container cleanup, Flatpak, Snap, systemd and developer caches are
distribution-independent and appear whenever the corresponding tool and data
exist.

Scans were verified on CachyOS (pacman), Fedora 45 (dnf5, Podman) and Debian 13
(apt, Flatpak, Podman). Real cleanup of disposable test objects was verified on
Debian 13 for the apt cache, unused Flatpak runtimes and Podman containers,
images and volumes; host caches were never used as test data.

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
dotnet run --project CLEAN-Util.csproj -- --dry-run
dotnet run --project CLEAN-Util.csproj -- --clean-safe
```

`--clean-safe` asks for the sudo password, prints every planned action and only
runs after typing `yes`. When stdin is redirected it additionally requires
`CLEAN_UTIL_CONFIRM=1`.

---

## Safety

- Scanning user paths never runs as root; only system caches and snapshots are
  measured or changed with sudo.
- Elevation uses `sudo` only, exactly like the other `*-util` tools.
- Every destructive action shows the exact paths and sizes before it runs, and
  the audit console records the exact command and its output.
- Both the GUI and the CLI require explicit confirmation before destructive
  actions.
- The cleanup executor runs the item list captured by the scan, not whatever is
  selected while the operation is already running.
- Active/default Snapper snapshots and the live Btrfs subvolume are never
  offered for deletion.
- Snapshot sizes are only measured when quotas are enabled. Otherwise the
  expensive per-snapshot `btrfs filesystem du` walk is skipped, so opening the
  tab stays fast and the UI clearly reports that sizes are unavailable.
- The quota toggle only acts on mount points returned by `findmnt -t btrfs`,
  never on arbitrary paths, and shows the exact `btrfs quota` command it will
  run. Enabling is a non-destructive configuration change; disabling discards
  only qgroup accounting data, never snapshots or files.
- Snap items are restricted to revisions marked `disabled`; the active revision
  and enabled packages are never selected.
- Docker and Podman follow the same conservative rules. Items never include
  running containers, tagged images, named volumes or `system prune -a`.
  Rootful engines are only cleaned through sudo so the freed space stays
  measurable; rootless engines remain usable.
- Flatpak cleanup only offers `flatpak uninstall --unused`, which removes
  runtimes no installed application uses. Extensions and pinned runtimes are
  excluded from the scan, so it reports a lower-bound size and the executor
  reports the actual freed bytes.
- Package-cache commands are fixed per manager and only touch the documented
  cache directories. The Gentoo source cache is cleared as a directory action;
  no package database or installed file is modified.
- The large-files tab is read-only: it can open a containing folder but never
  deletes a file.

---

## License

MIT. See [LICENSE.txt](LICENSE.txt).
