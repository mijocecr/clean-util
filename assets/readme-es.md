---

🌐  [English](../README.md) | Español

---

<img width="2050" height="1165" alt="image" src="https://github.com/user-attachments/assets/bd481f05-cf7e-46fb-8eda-67cea64bb2f4" />


---



# CLEAN‑Util

[![CI](https://github.com/mijocecr/clean-util/actions/workflows/ci.yml/badge.svg)](https://github.com/mijocecr/clean-util/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mijocecr/clean-util?label=release)](https://github.com/mijocecr/clean-util/releases/latest)
[![License](https://img.shields.io/github/license/mijocecr/clean-util)](../LICENSE.txt)

CLEAN‑Util es una herramienta de limpieza para Linux con interfaz gráfica y línea de
comandos. Analiza el sistema, muestra exactamente qué se va a eliminar y cuánto
espacio se liberará, y solo borra tras una confirmación explícita.

El objetivo es un limpiador transparente: sin cajas negras, con una consola de
comandos visible, niveles de riesgo y un modo de simulación (dry-run) por defecto.

---

## Manuales

- [User manual (English, PDF)](../docs/CLEAN-Util-Manual-EN.pdf)
- [Manual de uso (Español, PDF)](../docs/CLEAN-Util-Manual.pdf)

---

## Estado

Desarrollo inicial (`v0.1.3`). El proyecto incluye actualmente:

- Shell de escritorio Avalonia 11 con un panel de perfil del sistema.
- La acción **Scan** está destacada con un estilo de acento y un halo pulsante
  suave, para que el primer paso sea evidente. El halo se pausa mientras se
  ejecuta el análisis y el botón se convierte en Cancelar.
- Barra compacta de uso del disco dentro de la tarjeta del sistema de archivos,
  con el dispositivo raíz (`/dev/...`), tipo de filesystem, subvolumen si existe,
  espacio usado/total, espacio libre y umbrales de color. Las opciones de montaje
  y el uso completo están en el tooltip. Es solo indicativa, lee el filesystem
  sin root y se actualiza al iniciar, cada 10 segundos y tras cada análisis o
  limpieza.
- Análisis y ejecución reales de limpieza para cachés de paquetes de las
  principales distribuciones modernas: Arch/Manjaro/CachyOS (`pacman`),
  Debian/Ubuntu/Mint/Pop!_OS/Kali (`apt`), Fedora/RHEL/Rocky/Alma (`dnf`,
  `dnf5`), openSUSE (`zypper`), Alpine (`apk`), Void (`xbps`), Solus (`eopkg`),
  Gentoo (`Portage`), Clear Linux (`swupd`), Mageia (`urpmi`) y Fedora atomic
  (`rpm-ostree`). NixOS se detecta; su store se deja intacto a propósito porque
  no es una caché de paquetes.
- La limpieza de cachés de paquetes vuelve a comprobar el bloqueo del gestor en
  el momento de ejecutarla. Un `pacman`, `apt`/`dpkg`, `dnf`, `zypper`, `apk`,
  Portage u otro gestor en ejecución hace que el elemento se omita con un motivo
  visible en lugar de ejecutarse en paralelo.
- Journal de systemd, coredumps, miniaturas, papelera, cachés web de navegadores
  (Firefox, Chrome, Chromium, Brave, Edge, Vivaldi, Opera) y un amplio conjunto
  de cachés de desarrollo: pip, uv, npm, pnpm, Yarn, Bun, Deno, Go, Cargo, NuGet,
  Maven, Gradle, Composer, Conda, ccache, sccache, rustup, Playwright, Puppeteer,
  Hugging Face, VS Code, JetBrains, `yay`, `paru` y Electron.
- Limpieza de Snap que solo ofrece **revisiones desactivadas**, nunca la activa,
  y las elimina con `snap remove <name> --revision <rev>`.
- Limpieza de Docker **y Podman** limitada a contenedores detenidos, imágenes
  colgantes, caché de build sin uso y volúmenes anónimos sin uso. Nunca se
  ofrecen contenedores en ejecución, imágenes etiquetadas ni volúmenes con nombre.
- Limpieza de Flatpak que solo ejecuta `flatpak uninstall --unused`, de modo que
  elimina runtimes base que ninguna aplicación instalada usa y deja que Flatpak
  gestione por sí mismo las extensiones de idioma, GL y códecs. Los runtimes
  fijados (pinned) nunca se ofrecen.
- Pestaña de snapshots Btrfs con descubrimiento real de Snapper y `.snapshots`
  nativos, selección por snapshot, estimaciones de tamaño exclusivo y borrado
  selectivo. Cuando las cuotas Btrfs (qgroups) están desactivadas, la lista
  carga al instante y los tamaños se muestran como `unknown` en lugar de un
  `0 B` engañoso.
- Interruptor opcional de cuotas dentro de la pestaña que activa o desactiva los
  qgroups de Btrfs tras advertir sobre el rescaneo inicial, el overhead de
  metadatos y la precaución oficial respecto a los snapshots. Espera al rescaneo
  para que los tamaños aparezcan de inmediato.
- Pestaña unificada **Disk usage** de solo lectura: directorios más grandes del
  disco del sistema (colapsando rutas anidadas que repiten el tamaño de su padre)
  y archivos individuales más grandes obtenidos con `find`, con umbrales de
  1 GB / 5 GB / 10 GB (5 GB por defecto) y acción `Open folder` solo en las
  filas de archivos.
- Detección de host de solo lectura (`/etc/os-release`, gestor de paquetes,
  filesystem raíz y montajes Btrfs).
- CLI con comandos `scan`, `usage` y `clean`, filtros por ID/categoría/riesgo,
  umbrales de tamaño legibles, límites, informes JSON y códigos de salida
  estables. `scan` informa de los candidatos ocultos por exclusiones guardadas
  o por el nivel de riesgo. Los alias antiguos `--scan`, `--dry-run` y
  `--clean-safe` siguen funcionando.
- La GUI arranca en **modo solo usuario** y nunca pide contraseña solo por
  iniciarse. Analiza y limpia cachés de usuario, datos del navegador, cachés de
  desarrollo, papelera y archivos grandes del usuario sin sudo. El botón
  `Enable admin access` solicita elevación solo cuando el usuario decide incluir
  los módulos del sistema y los snapshots Btrfs. Cancelarlo deja la aplicación
  totalmente usable.
- Flujo de sudo compartido: `SudoEnvironment`, `ShellHelper`, credenciales en
  memoria y diálogo de contraseña (máximo 3 intentos, nunca escrito en disco).

El ejecutor de limpieza aplica exactamente las acciones capturadas en el análisis,
mide cada destino antes y después, e informa del espacio realmente liberado.
Los snapshots y el uso de disco siguen en pestañas separadas para que la pestaña
de limpieza nunca actúe sobre filas que el usuario no puede ver.

---

## Instalación en Arch Linux

El paquete AUR instala el binario autocontenido, el lanzador de escritorio y
el icono:

```bash
yay -S clean-util-bin
```

Con `paru`:

```bash
paru -S clean-util-bin
```

Clonado manual de AUR:

```bash
git clone https://aur.archlinux.org/clean-util-bin.git
cd clean-util-bin
makepkg -si
```

Las cachés del sistema y los snapshots Btrfs necesitan `sudo`; las cachés de
usuario y los archivos del usuario no. La GUI arranca en modo solo usuario y la
elevación es opcional. Las herramientas opcionales activan sus módulos cuando
están instaladas: `pacman-contrib` (`paccache`), `flatpak`, `snapd`, `docker`,
`podman`, `snapper` y `btrfs-progs`.

### Modo solo usuario y modo administrador

La ventana se abre sin pedir contraseña. En modo solo usuario analiza las cachés
de usuario, datos del navegador, cachés de desarrollo, la papelera y los
archivos grandes propiedad del usuario; las cachés de paquetes del sistema, el
journal del sistema, los coredumps de systemd, Snap, los contenedores rootful,
el Flatpak del sistema y la pestaña de snapshots Btrfs permanecen desactivados.

Pulsa **Enable admin access** en la cabecera cuando necesites esos módulos. El
diálogo de contraseña aparece solo entonces, y cancelarlo vuelve al modo solo
usuario sin cerrar ni bloquear la ventana. Un usuario sin permisos `sudo` puede
seguir usando todas las funciones de usuario.

Los archivos y AppImages precompilados están en la
[página de releases](https://github.com/mijocecr/clean-util/releases).

### Cobertura de distribuciones

| Familia | Ejemplos | Módulo de caché de paquetes |
| --- | --- | --- |
| Arch | Arch, Manjaro, EndeavourOS, CachyOS, Garuda | `paccache -r -k 0` o `pacman -Scc` |
| Debian/Ubuntu | Debian, Ubuntu, Mint, Pop!_OS, Kali, Zorin, elementary, MX | `apt-get clean` |
| Fedora/RHEL | Fedora, RHEL, CentOS Stream, Rocky, Alma, Nobara, Amazon Linux | `dnf clean` / `dnf5 clean` |
| openSUSE | Leap, Tumbleweed, SLES | `zypper clean --packages` |
| Alpine | Alpine Linux | `apk cache clean` |
| Void | Void Linux | `xbps-remove -O` |
| Solus | Solus | `eopkg clean -y` |
| Gentoo | Gentoo, Funtoo | Caché `distfiles` de Portage |
| Clear Linux | Intel Clear Linux | `swupd clean --all` |
| Mageia | Mageia | `urpmi --clean` |
| Fedora atomic | Silverblue, Kinoite, Bazzite, Aurora, Bluefin | `rpm-ostree cleanup -m` |

Nix se detecta, pero su store no es una caché de descargas de paquetes. La
recolección de basura elimina rutas del store inalcanzables y no se ejecuta
intencionadamente como limpieza de caché.

La limpieza de contenedores, Flatpak, Snap, systemd y las cachés de desarrollo
son independientes de la distribución y aparecen siempre que existan la
herramienta y los datos correspondientes.

Los análisis se verificaron en CachyOS (pacman), Fedora 45 (dnf5, Podman) y
Debian 13 (apt, Flatpak, Podman). La limpieza real de objetos de prueba
desechables se verificó en Debian 13 para la caché de apt, los runtimes de
Flatpak sin uso y los contenedores, imágenes y volúmenes de Podman; nunca se
usaron las cachés del anfitrión como datos de prueba.

---

## Stack

- .NET 10
- Avalonia 11 (code-behind, sin MVVM)
- C#
- xUnit para los tests

---

## Compilación

```bash
dotnet build CLEAN-Util.sln
dotnet test CLEAN-Util.sln
```

`tests/CLEAN-Util.IntegrationTests` ejercita acciones destructivas contra
fixtures temporales y CLIs falsos; nunca necesita root, red ni cachés del
anfitrión. Las comprobaciones manuales con loop devices Btrfs y VM están
documentadas en [`docs/MANUAL-TESTS.md`](../docs/MANUAL-TESTS.md).

Ejecutar la GUI:

```bash
dotnet run --project CLEAN-Util.csproj
```

Ejecutar la CLI:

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

`usage` es una auditoría de solo lectura que enumera los directorios más grandes
del disco del sistema (incluidos los subvolúmenes Btrfs como `/home`, sin otros
discos montados) y los archivos individuales más grandes. Responde a «qué ocupa
el disco?» incluso cuando no hay candidatos de limpieza. La GUI ofrece la misma
información en la pestaña **Disk usage**.

`scan` es de solo lectura e imprime el ID estable, tamaño, riesgo, destino y
detalles de cada candidato. Pide sudo cuando hay una terminal disponible para
medir las cachés del sistema; usa `--no-sudo` para analizar solo rutas de
usuario. Cuando las exclusiones guardadas o el nivel de riesgo ocultan
candidatos, `scan` informa de cuántos elementos y bytes quedan ocultos y cómo
verlos (`--no-config --risk all`). `--verbose` o `--dry-run` también muestran la
acción capturada, los comandos y las rutas.

`clean` imprime primero el plan exacto y solo lo ejecuta tras una confirmación
explícita. Por defecto selecciona elementos seguros; los de riesgo moderado y
avanzado requieren `--risk`. Con stdin redirigido, pasa `--yes` o define
`CLEAN_UTIL_CONFIRM=1`. `--dry-run` imprime el plan sin cambiar nada.

Opciones de selección para ambos comandos:

| Opción | Significado |
| --- | --- |
| `--risk safe,moderate,advanced,all` | Niveles de riesgo a incluir |
| `--id LIST` | ID exacto, prefijo de ID o patrón como `podman-*` |
| `--category LIST` | Subcadena de categoría, por ejemplo `browser` |
| `--exclude LIST` | Excluye IDs o categorías coincidentes |
| `--min-size SIZE` | Ignora elementos menores que `500MB`, `2GiB`, ... |
| `--limit N` | Conserva los N elementos más grandes tras filtrar |
| `--json` | Informe legible por máquinas en stdout |
| `--quiet` | Oculta progreso y mensajes informativos |
| `--no-color` | Desactiva los colores ANSI |
| `--no-sudo` | Nunca pide sudo; solo rutas de usuario |
| `--no-config` | Ignora la configuración y exclusiones guardadas |

### Configuración persistente

`config` muestra o edita `$XDG_CONFIG_HOME/clean-util/settings.json`
(normalmente `~/.config/clean-util/settings.json`). La GUI expone los mismos
valores desde el botón `⚙ Settings`: exclusiones de IDs y categorías, riesgo
predeterminado y umbral de archivos grandes. El archivo se escribe de forma
atómica con permisos `0600`, nunca contiene contraseñas ni rutas de sudo, y se
ignora con una advertencia si está corrupto, tiene una versión de esquema
desconocida o es legible por otros usuarios.

```bash
CLEAN-Util config
CLEAN-Util config --exclude-id 'pip-cache,podman-*' --exclude-category Browser
CLEAN-Util config --default-risk moderate --large-file-threshold 10GB
CLEAN-Util config --reset
CLEAN-Util scan --no-config
```

Las exclusiones guardadas se añaden a un `--exclude` por ejecución y se aplican
de nuevo antes de una limpieza, para que un elemento excluido no pueda ejecutarse
desde una selección obsoleta.

En modo JSON solo el informe va a stdout; el progreso, el plan destructivo y los
avisos van a stderr. Códigos de salida: `0` éxito, `1` fallo de ejecución,
`2` uso incorrecto, `3` cancelado y `130` interrumpido.

Los alias antiguos siguen disponibles: `--scan` equivale a `scan`, `--dry-run`
equivale a `scan --dry-run` y `--clean-safe` equivale a `clean`.

---

## Compilar un release

Los artefactos se generan con un único script:

```bash
scripts/build-release.sh
```

Escribe `dist/<version>/` con el binario autocontenido de archivo único, el
tarball `CLEAN-Util.tar.gz` que usa el paquete AUR, `SHA256SUMS` y, si se define
`APPIMAGETOOL`, el AppImage:

```bash
APPIMAGETOOL=/path/to/appimagetool-x86_64.AppImage \
APPIMAGETOOL_FLAGS=--appimage-extract-and-run \
scripts/build-release.sh
```

El tarball es reproducible y siempre contiene `clean-util.desktop` y
`clean-util.png` en su raíz, que `package()` del AUR instala. Después crea el
tag `clean-util_v<version>` y sube los archivos de `dist/<version>/` a un release
de GitHub con ese tag.

---

## Seguridad

- La GUI arranca en modo solo usuario. Nunca ejecuta `sudo` salvo que el usuario
  pulse **Enable admin access** y se autentique; cancelar o no tener sudo deja
  disponibles todas las funciones de usuario.
- El análisis de rutas de usuario nunca se ejecuta como root; solo las cachés
  del sistema y los snapshots se miden o modifican con sudo.
- La elevación usa únicamente `sudo` para acciones administrativas.
- Toda acción destructiva muestra primero las rutas y tamaños exactos, y la
  consola de auditoría registra el comando exacto y su salida.
- Tanto la GUI como la CLI requieren confirmación explícita antes de acciones
  destructivas.
- El ejecutor aplica la lista de elementos capturada en el análisis, no lo que
  esté seleccionado mientras la operación ya está en curso.
- Nunca se ofrecen para borrar los snapshots activos/predeterminados de Snapper
  ni el subvolumen Btrfs en uso.
- Los tamaños de snapshots solo se miden si las cuotas están habilitadas. Si no,
  se omite el costoso recorrido `btrfs filesystem du` por snapshot, la pestaña
  carga rápido y la UI indica claramente que los tamaños no están disponibles.
- El interruptor de cuotas solo actúa sobre puntos de montaje devueltos por
  `findmnt -t btrfs`, nunca sobre rutas arbitrarias, y muestra el comando exacto
  `btrfs quota` que ejecutará. Activar es un cambio de configuración no
  destructivo; desactivar descarta solo datos de contabilidad de qgroups, nunca
  snapshots ni archivos.
- Snap solo ofrece revisiones marcadas como `disabled`; nunca se selecciona la
  revisión activa ni los paquetes habilitados.
- Docker y Podman siguen las mismas reglas conservadoras. Los elementos nunca
  incluyen contenedores en ejecución, imágenes etiquetadas, volúmenes con nombre
  ni `system prune -a`. Los motores rootful solo se limpian mediante sudo para
  que el espacio liberado sea medible; los rootless siguen disponibles.
- La limpieza de Flatpak solo ofrece `flatpak uninstall --unused`, que elimina
  runtimes que ninguna aplicación instalada usa. Las extensiones y los runtimes
  fijados se excluyen del análisis, por lo que informa de un tamaño mínimo y el
  ejecutor informa de los bytes realmente liberados.
- Los comandos de cachés de paquetes son fijos por gestor y solo tocan los
  directorios de caché documentados. Antes de ejecutarlos, el ejecutor comprueba
  el archivo marcador del gestor, el bloqueo advisory (`/proc/locks`) y los
  procesos en ejecución; si el gestor está ocupado, omite el elemento en lugar
  de fallar toda la limpieza. La caché de fuentes de Gentoo se limpia como
  acción de directorio; no se modifica ninguna base de datos de paquetes ni
  archivo instalado.
- La pestaña Disk usage y el comando `usage` son de solo lectura: pueden abrir la
  carpeta contenedora de un archivo, pero nunca eliminan nada.

---

## Licencia

MIT. Consulta [LICENSE.txt](../LICENSE.txt).
