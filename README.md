---

🌐  English | [Español](assets/readme-es.md)

---

<img width="2050" height="1165" alt="image" src="https://github.com/user-attachments/assets/bd481f05-cf7e-46fb-8eda-67cea64bb2f4" />


---



# CLEAN‑Util

[![CI](https://github.com/mijocecr/clean-util/actions/workflows/ci.yml/badge.svg)](https://github.com/mijocecr/clean-util/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mijocecr/clean-util?label=release)](https://github.com/mijocecr/clean-util/releases/latest)
[![License](https://img.shields.io/github/license/mijocecr/clean-util)](LICENSE.txt)




CLEAN‑Util is a graphical and command-line cleanup tool for Linux. It scans the
system, shows exactly what would be removed and how much space would be freed,
and only deletes after explicit confirmation.

The goal is a transparent cleaner: no black boxes, a visible command console,
risk levels and a dry-run mode by default.

---

## Manuals

- [User manual (English, PDF)](docs/CLEAN-Util-Manual-EN.pdf)
- [Manual de uso (Español, PDF)](docs/CLEAN-Util-Manual.pdf)

---

## Status

Early development (`v0.1.3`). The project currently includes:

- Avalonia 11 desktop shell with a system profile dashboard.
- The Scan action is highlighted with a tinted accent style and a soft pulsing
  halo, so the first step is obvious. The halo pauses while a scan runs and the
  button becomes Cancel.
- Compact disk-usage bar inside the Filesystem card, with the root device
  (`/dev/...`), filesystem type, subvolume when present, used/total space, free
  space and color thresholds. Mount options and the full usage are available in
  the tooltip. It is only indicative, reads the filesystem without root, and
  refreshes immediately at startup, every 10 seconds and after each scan or
  cleanup.
- Real cleanup scan and execution for package caches across the major modern
  distributions: Arch/Manjaro/CachyOS (`pacman`), Debian/Ubuntu/Mint/Pop!_OS/
  Kali (`apt`), Fedora/RHEL/Rocky/Alma (`dnf`, `dnf5`), openSUSE (`zypper`),
  Alpine (`apk`), Void (`xbps`), Solus (`eopkg`), Gentoo (`Portage`), Clear
  Linux (`swupd`), Mageia (`urpmi`) and Fedora atomic (`rpm-ostree`). NixOS is
  detected; its store is intentionally left alone because it is not a package
  cache.
- Package-cache cleanup re-checks the manager's lock at execution time. A
  running `pacman`, `apt`/`dpkg`, `dnf`, `zypper`, `apk`, Portage and the other
  supported managers cause the item to be skipped with a visible reason instead
  of running concurrently.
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
- Unified read-only **Disk usage** tab: largest directories on the system disk
  (collapsing nested paths that repeat their parent's size) and largest
  individual files from a real `find` scan, with 1 GB / 5 GB / 10 GB thresholds
  (5 GB by default) and an `Open folder` action on file rows only.
- Read-only host detection (`/etc/os-release`, package manager, root
  filesystem and Btrfs mounts).
- CLI with `scan`, `usage` and `clean` commands, ID/category/risk filters,
  human-size thresholds, limits, JSON reports and stable exit codes. `scan`
  reports candidates hidden by saved exclusions or the risk level. The legacy
  `--scan`, `--dry-run` and `--clean-safe` aliases keep working.
- The GUI opens in **user-only mode** and never asks for a password just to
  start. It scans and cleans user caches, browser data, development caches, the
  trash and user-owned large files without sudo. An `Enable admin access`
  button requests elevation only when the user decides to include system
  modules and Btrfs snapshots. Cancelling leaves the app fully usable.
- Shared sudo flow: `SudoEnvironment`, `ShellHelper`, in-memory credentials and
  the password dialog (maximum 3 attempts, never written to disk).

The cleanup executor runs exactly the actions captured by the scan, measures
each target before and after, and reports the space that was actually freed.
Snapshots and disk usage remain separate tabs so the cleanup tab never acts on
rows the user cannot see.

---

## Install on Arch Linux

The AUR package installs the self-contained binary, the desktop launcher and
the icon:

```bash
yay -S clean-util-bin
```

With `paru`:

```bash
paru -S clean-util-bin
```

Manual AUR clone:

```bash
git clone https://aur.archlinux.org/clean-util-bin.git
cd clean-util-bin
makepkg -si
```

System caches and Btrfs snapshots need `sudo`; user caches and user-owned files
do not. The GUI starts in user-only mode and elevation is optional. Optional
tools enable their cleanup modules when installed: `pacman-contrib`
(`paccache`), `flatpak`, `snapd`, `docker`, `podman`, `snapper` and
`btrfs-progs`.

### User-only and administrator modes

The GUI opens without requesting a password. In user-only mode it scans user
caches, browser data, development caches, the trash and user-owned large files;
system package caches, the system journal, systemd coredumps, Snap, rootful
containers, system Flatpak and the Btrfs snapshots tab stay disabled.

Press **Enable admin access** in the header when you need those modules. The
password dialog appears only then, and cancelling it returns to user-only mode
without closing or blocking the window. A user that cannot run `sudo` can keep
using all user-level features.

Pre-built archives and AppImages are available on the
[releases page](https://github.com/mijocecr/clean-util/releases).

### Distribution coverage

| Family | Examples | Package cache module |
| --- | --- | --- |
| Arch | Arch, Manjaro, EndeavourOS, CachyOS, Garuda | `paccache -r -k 0` or `pacman -Scc` |
| Debian/Ubuntu | Debian, Ubuntu, Mint, Pop!_OS, Kali, Zorin, elementary, MX | `apt-get clean` |
| Fedora/RHEL | Fedora, RHEL, CentOS Stream, Rocky, Alma, Nobara, Amazon Linux | `dnf clean` / `dnf5 clean` |
| openSUSE | Leap, Tumbleweed, SLES | `zypper clean --packages` |
| Alpine | Alpine Linux | `apk cache clean` |
| Void | Void Linux | `xbps-remove -O` |
| Solus | Solus | `eopkg clean -y` |
| Gentoo | Gentoo, Funtoo | Portage `distfiles` cache |
| Clear Linux | Intel Clear Linux | `swupd clean --all` |
| Mageia | Mageia | `urpmi --clean` |
| Fedora atomic | Silverblue, Kinoite, Bazzite, Aurora, Bluefin | `rpm-ostree cleanup -m` |

Nix is detected, but its store is not a package-download cache. Garbage
collection removes unreachable store paths and is intentionally not run as a
cache cleanup.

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

`tests/CLEAN-Util.IntegrationTests` exercises destructive actions against
temporary fixtures and fake CLIs; it never needs root, network or host caches.
Manual Btrfs loop-device and VM checks are documented in
[`docs/MANUAL-TESTS.md`](docs/MANUAL-TESTS.md).

Run the GUI:

```bash
dotnet run --project CLEAN-Util.csproj
```

Run the CLI:

```bash
dotnet run --project CLEAN-Util.csproj -- help
dotnet run --project CLEAN-Util.csproj -- scan
dotnet run --project CLEAN-Util.csproj -- scan --json
dotnet run --project CLEAN-Util.csproj -- scan --risk safe --min-size 500MB
dotnet run --project CLEAN-Util.csproj -- clean --dry-run
dotnet run --project CLEAN-Util.csproj -- clean --yes
dotnet run --project CLEAN-Util.csproj -- clean --id pip-cache --yes
dotnet run --project CLEAN-Util.csproj -- config
dotnet run --project CLEAN-Util.csproj -- config --exclude-id pip-cache
dotnet run --project CLEAN-Util.csproj -- doctor
dotnet run --project CLEAN-Util.csproj -- doctor --json
dotnet run --project CLEAN-Util.csproj -- usage
dotnet run --project CLEAN-Util.csproj -- usage --limit 40 --min-size 500MB
dotnet run --project CLEAN-Util.csproj -- usage --json
```

`usage` is a read-only disk audit that lists the largest directories on the
system disk (including Btrfs subvolumes such as `/home`, but excluding other
mounted disks) and the largest individual files. It answers "what is filling the
disk?" even when no cleanup candidates are available. The GUI exposes the same
information in the **Disk usage** tab.

`scan` is read-only and prints the stable ID, size, risk, target and details of
every candidate. It asks for sudo when a terminal is available so system caches
can be measured; use `--no-sudo` to scan user paths only. When saved exclusions
or the risk level hide candidates, `scan` now reports how many items and bytes
are hidden and how to see them (`--no-config --risk all`). `--verbose` or
`--dry-run` also prints the captured action, commands and paths.

`clean` prints the exact plan first and only runs it after explicit
confirmation. It selects safe items by default; moderate and advanced items
require `--risk`. With stdin redirected, pass `--yes` or set
`CLEAN_UTIL_CONFIRM=1`. `--dry-run` prints the plan without changing anything.

Selection options for both commands:

| Option | Meaning |
| --- | --- |
| `--risk safe,moderate,advanced,all` | Risk levels to include |
| `--id LIST` | Exact ID, ID prefix or pattern such as `podman-*` |
| `--category LIST` | Category substring, for example `browser` |
| `--exclude LIST` | Exclude matching IDs or categories |
| `--min-size SIZE` | Ignore items smaller than `500MB`, `2GiB`, ... |
| `--limit N` | Keep the N largest items after filtering |
| `--json` | Machine-readable report on stdout |
| `--quiet` | Hide progress and informational messages |
| `--no-color` | Disable ANSI colors |
| `--no-sudo` | Never ask for sudo; use user paths only |
| `--no-config` | Ignore the saved settings and exclusions |

### Persistent settings

`config` shows or edits `$XDG_CONFIG_HOME/clean-util/settings.json`
(`~/.config/clean-util/settings.json`). The GUI exposes the same values from
the `⚙ Settings` button: excluded IDs and categories, default risk and the
large-file threshold. The file is written atomically with mode `0600`, never
contains passwords or sudo paths, and is ignored with a warning when it is
corrupt, from an unknown schema version or readable by other users.

```bash
CLEAN-Util config
CLEAN-Util config --exclude-id 'pip-cache,podman-*' --exclude-category Browser
CLEAN-Util config --default-risk moderate --large-file-threshold 10GB
CLEAN-Util config --reset
CLEAN-Util scan --no-config
```

Saved exclusions add to a per-run `--exclude` and are applied again before a
cleanup, so an excluded item cannot run from a stale selection.

In JSON mode only the report is written to stdout; progress, the destructive
plan and prompts go to stderr. Exit codes are `0` success, `1` runtime failure,
`2` invalid usage, `3` cancelled and `130` interrupted.

The legacy aliases remain available: `--scan` equals `scan`, `--dry-run` equals
`scan --dry-run` and `--clean-safe` equals `clean`.

---

## Building a release

The release artifacts are generated with a single script:

```bash
scripts/build-release.sh
```

It writes `dist/<version>/` with the self-contained single-file binary, the
`CLEAN-Util.tar.gz` tarball used by the AUR package, `SHA256SUMS` and, when
`APPIMAGETOOL` is set, the AppImage:

```bash
APPIMAGETOOL=/path/to/appimagetool-x86_64.AppImage \
APPIMAGETOOL_FLAGS=--appimage-extract-and-run \
scripts/build-release.sh
```

The tarball is reproducible and always contains `clean-util.desktop` and
`clean-util.png` in its root, which the AUR `package()` installs. Then create
the Git tag `clean-util_v<version>` and upload the files from `dist/<version>/`
to a GitHub release with the same tag.

---

## Safety

- The GUI starts in user-only mode. It never runs `sudo` unless the user presses
  **Enable admin access** and authenticates; cancelling or lacking sudo leaves
  every user-level feature available.
- Scanning user paths never runs as root; only system caches and snapshots are
  measured or changed with sudo.
- Elevation uses only `sudo` for administrative actions.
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
  cache directories. Before running one, the executor probes the manager's
  marker file, advisory lock (`/proc/locks`) and running processes; a busy
  manager skips the item instead of failing the whole cleanup. The Gentoo
  source cache is cleared as a directory action; no package database or
  installed file is modified.
- The Disk usage tab and the `usage` command are read-only: they can open a
  containing folder for a file but never delete anything.

---

## License

MIT. See [LICENSE.txt](LICENSE.txt).
