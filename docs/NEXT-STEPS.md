# CLEAN‑Util — Nota para continuar el desarrollo

Fecha: 2026-12-14  
Estado de partida: `v0.1.0`, tag `clean-util_v0.1.0`, paquete AUR
`clean-util-bin 0.1.0-1`, 325 tests en Release (298 unitarios + 27 de
integración) y release publicado con binario, `.pdb`, tarball, AppImage,
`.zsync` y `SHA256SUMS`.

Esta nota no repite la arquitectura completa: para el contexto del proyecto,
las decisiones de seguridad y el historial, ver
`/home/miguel/RiderProjects/clean-util-CONTEXT.md`.

---

## Criterio de prioridad

- **P0**: necesario antes de recomendar la herramienta para uso general o para
  una versión `0.2.x` estable.
- **P1**: robustez, mantenimiento y reducción de errores humanos.
- **P2**: mejoras futuras que no bloquean el uso actual.

El orden dentro de cada bloque es el orden recomendado de trabajo.

---

## P0 — Antes de una versión estable

### 1. Bloqueo y concurrencia de los gestores de paquetes

**Estado: implementado.** Ver `Helpers/PackageManagerLock.cs`,
`Models/PackageManagerLockStatus.cs` y `tests/CLEAN-Util.Tests/PackageManagerLockTests.cs`.
Se comprueba en el escaneo (para mostrarlo) y se vuelve a comprobar justo antes
de ejecutar. Si el gestor está ocupado, el ítem se omite, conserva su tamaño
estimado y no impide limpiar el resto. La CLI lo marca como `[SKIP]`, el JSON
separa `skipped` de `failed` y la GUI muestra `Package manager busy`.

**Por qué:** hoy se puede lanzar una limpieza mientras `pacman`, `apt`, `dnf`,
`zypper`, `apk`, etc. están instalando o actualizando. Según el gestor, eso
puede provocar un fallo de la limpieza, medir mal el espacio o competir por el
mismo estado. Es el riesgo funcional más importante que queda.

**Qué hacer:**

- Añadir una comprobación previa específica para cada gestor de paquetes, antes
  de ejecutar cualquier acción de categoría `package-cache`.
- Empezar por los casos conocidos y verificables:
  - `pacman`: `/var/lib/pacman/db.lck`.
  - `apt`/`dpkg`: `/var/lib/dpkg/lock-frontend`,
    `/var/lib/dpkg/lock`, `/var/cache/apt/archives/lock`.
  - `dnf`/`dnf5`, `zypper`, `apk`, `xbps`, `eopkg`, `urpmi`, `swupd` y
    `rpm-ostree`: documentar y probar el lock real de cada uno antes de
    implementarlo; no inventar rutas.
- Si el gestor está ocupado:
  - no ejecutar la acción;
  - marcar el ítem como omitido con un mensaje claro;
  - mantener el tamaño estimado visible;
  - no tratar la omisión como un fallo fatal del resto de la limpieza.
- En la GUI, mostrar el estado `Package manager busy` junto al ítem y en el
  resumen. En la CLI, incluir el motivo en el plan, el JSON y el resumen.
- Añadir tests unitarios con locks temporales y tests de integración con
  gestores falsos.

**Criterio de aceptación:** con un lock simulado, el comando real nunca se
ejecuta, el ítem se reporta como omitido y el resto de la limpieza continúa.
La salida JSON incluye el motivo.

**Archivos probables:** `Helpers/PackageManagerCatalog.cs`,
`Services/CleanupActions.cs`, `Services/CleanupExecutor.cs`,
`Services/CleanupScanner.cs`, `Helpers/CliApp.cs`, `MainWindow.axaml.cs`.

---

### 2. Tests de integración de las acciones destructivas

**Estado: implementado.** Nuevo proyecto
`tests/CLEAN-Util.IntegrationTests` (23 tests, serializado porque modifica
`PATH`, `HOME` y `XDG_*`). Usa `TestSandbox` para crear un árbol temporal con
binarios falsos (`sudo`, `snap`, `docker`, `flatpak`, `snapper`, `btrfs`) y un
`sudo` falso que nunca eleva privilegios. Cubre:

- borrado real de entradas ocultas y anidadas conservando el directorio;
- symlinks que no se siguen y rutas inseguras que se rechazan;
- el comando exacto capturado por el escaneo;
- Snap solo con revisiones `disabled`;
- Docker solo con estados parados, imágenes `dangling` y volúmenes anónimos;
- Flatpak solo con runtimes sin uso y sin pins, sin ejecutar `uninstall`;
- borrado Snapper/Btrfs exacto y rechazo de rutas fuera de `.snapshots`;
- filtrado de snapshots activos/default de Snapper;
- cancelación de un proceso hijo sin dejar huérfanos;
- un fallo no impide procesar el ítem siguiente.

`.github/workflows/ci.yml` ejecuta unitarios e integración en pasos separados
sobre `ubuntu-latest`, sin root ni red. La comprobación con loop devices y la
instalación en VM quedan documentadas en `docs/MANUAL-TESTS.md`.

**Por qué:** la mayoría de los tests son unitarios. Cubren parsing, catálogos y
cálculos, pero no garantizaban que una acción real borrase solo lo permitido,
que los comandos exactos fuesen los esperados ni que los motores externos
respetasen las reglas de seguridad.

**Qué hacer (referencia histórica):**

- Crear un proyecto `tests/CLEAN-Util.IntegrationTests` o scripts de
  integración equivalentes.
- Ejecutar siempre contra fixtures aislados, nunca contra el host:
  - directorios temporales para `DeleteContentsAction` y mediciones;
  - `PATH` temporal con binarios falsos de `pacman`, `apt-get`, `dnf`,
    `flatpak`, `snap`, `docker`, `podman`, `snapper`, `btrfs`, etc.;
  - respuestas JSON/CSV controladas para contenedores, Flatpak y Snap;
  - `HOME`, `XDG_CACHE_HOME` y `XDG_DATA_HOME` temporales.
- Verificar como mínimo:
  - que se ejecuta el comando exacto capturado por el escaneo;
  - que Snap solo borra revisiones `disabled`;
  - que Docker/Podman nunca ofrecen contenedores en ejecución, imágenes
    etiquetadas, volúmenes con nombre ni `system prune -a`;
  - que Flatpak solo usa `flatpak uninstall --unused` y respeta pins;
  - que los snapshots activos, el default y el subvolumen vivo nunca se
    ofrecen;
  - que una cancelación a mitad de operación no deja procesos hijos;
  - que un fallo de un ítem no impide procesar los siguientes.
- Añadir el job a `.github/workflows/ci.yml` en un runner limpio, sin `sudo`,
  sin red y sin depender de herramientas instaladas en el host.
- Mantener una prueba manual separada, documentada, para Btrfs con loop
  devices y para instalaciones reales en VM.

**Criterio de aceptación:** `dotnet test -c Release` ejecuta también las
pruebas de integración; no requieren root ni red; no tocan rutas del sistema;
pasan en CI desde un checkout limpio.

**Archivos probables:** `tests/`, `.github/workflows/ci.yml`,
`Services/CleanupActions.cs`, `Services/CleanupExecutor.cs`.

---

### 3. Modo GUI sin privilegios (solo usuario)

**Estado: implementado.** `App.axaml.cs` abre siempre `MainWindow`; ya no existe
`SudoRequiredWindow`. Al arrancar no se pide contraseña: se detecta si `sudo`
está disponible, la barra de estado muestra `Mode: User only` y el botón
`Enable admin access` solicita la contraseña solo cuando el usuario lo decide.
Si la autenticación se cancela o falla, la ventana sigue en modo usuario.
`CleanupScanner.ScanAsync` recibe `canUseRoot: false`, los módulos de sistema
se omiten con su motivo en el log y la pestaña de snapshots queda bloqueada
hasta habilitar el acceso. Tests nuevos: `AdminAccessTests` y
`UserModeUiTests`. La CLI mantiene `--no-sudo` como antes.

**Por qué:** la CLI ya tiene `--no-sudo`, pero la GUI estaba pensada para exigir
sudo al arrancar. Si el usuario cancela o no pertenece al grupo `sudo`, la
ventana principal quedaba bloqueada y no podía limpiar ni siquiera sus propias
cachés. Eso contradecía el funcionamiento seguro por defecto y la experiencia
de la suite.

**Qué hacer (referencia histórica):**

- Permitir abrir `MainWindow` con `_sudoReady = false` y un estado explícito
  `Mode: User only`.
- Pasar `canUseRoot: false` a `CleanupScanner.ScanAsync` en ese modo.
- Ocultar o deshabilitar claramente:
  - cachés de sistema;
  - Snap, Docker/Podman rootful y Flatpak de sistema;
  - pestaña de snapshots Btrfs y toggle de quotas.
- Mantener disponibles las cachés de usuario, navegadores, desarrollo,
  papelera y miniaturas.
- No pedir contraseña al arrancar en modo usuario. Ofrecer un botón
  `Enable administrator access` que la pida solo cuando el usuario lo decida.
- Si el usuario pertenece a `sudo` pero cancela, seguir en modo usuario, no
  dejar la app inutilizable.
- Revisar `SudoRequiredWindow`: debe explicar la diferencia entre “continuar
  en modo usuario” y “cerrar”, no solo advertir.

**Criterio de aceptación:** un usuario sin sudo puede abrir la GUI, escanear y
limpiar rutas de usuario; nunca se ejecuta un comando con `sudo`; los módulos
de sistema aparecen deshabilitados con un motivo claro.

**Archivos probables:** `App.axaml.cs`, `MainWindow.axaml.cs`,
`MainWindow.axaml`, `Views/SudoRequiredWindow.*`,
`Services/CleanupScanner.cs`.

---

### 4. Configuración persistente y exclusiones

**Estado: implementado.** `Models/CleanUtilSettings.cs` y
`Helpers/SettingsStore.cs` gestionan
`$XDG_CONFIG_HOME/clean-util/settings.json` (o `~/.config/...`). La carga
ignora con warning los JSON corruptos, las versiones desconocidas y los
archivos con permisos distintos de `0600`. El guardado es atómico (`tmp` +
rename) y crea el archivo con `0600`; el esquema solo contiene
`excludedIds`, `excludedCategories`, `defaultRisk` y
`largeFileThresholdBytes`, nunca contraseñas, tokens ni rutas de sudo.

- La GUI añade un botón `⚙ Settings` con editor de IDs/categorías, riesgo por
  defecto y umbral de archivos grandes.
- La CLI añade `config` (`--exclude-id`, `--exclude-category`,
  `--default-risk`, `--large-file-threshold`, `--reset`, `--json`).
- `--exclude` sigue siendo por invocación y se suma a las exclusiones
  persistentes; `--no-config` las ignora para diagnósticos.
- Las exclusiones se aplican al escanear y otra vez antes de ejecutar, así que
  un ítem excluido no puede colarse en una selección ya construida.
- Tests: lectura/escritura, `0600`, ausencia de `.tmp`, JSON inválido,
  versión desconocida, permisos inseguros, normalización, secretos ausentes y
  el comando `config` de extremo a extremo con `XDG_CONFIG_HOME` temporal.

**Por qué:** `--exclude` solo existe por invocación. En la GUI no hay forma de
decir “no me propongas nunca esta caché”, y el usuario tiene que volver a
excluirla en cada escaneo. También falta un lugar estable para preferencias
como el umbral de archivos grandes o el modo de riesgo.

**Qué hacer:**

- Crear un archivo de configuración por usuario, por ejemplo
  `$XDG_CONFIG_HOME/clean-util/settings.json`
  (`~/.config/clean-util/settings.json` por defecto).
- Esquema mínimo con versión:
  - `excludedIds` y `excludedCategories`;
  - `defaultRisk` para la GUI/CLI;
  - `largeFileThresholdBytes`;
  - `confirmBeforeClean` si se decide mantenerlo configurable.
- No guardar contraseñas, tokens ni rutas de sudo.
- Validar el archivo al cargar: si está corrupto o tiene permisos inseguros,
  ignorarlo con un warning visible y seguir con valores por defecto.
- Escribir de forma atómica (`tmp` + rename) y con permisos `0600`.
- Añadir un diálogo `Settings` en la GUI y un comando/flag equivalente en la
  CLI. `--exclude` debe seguir funcionando y sumarse a las exclusiones
  persistentes.
- Aplicar las exclusiones tanto al escanear como al ejecutar; un ítem excluido
  nunca debe poder colarse en una selección ya construida.
- Añadir `--no-config` para diagnósticos y pruebas reproducibles.

**Criterio de aceptación:** una exclusión guardada desaparece de la GUI y de
la CLI tras reiniciar; un JSON inválido no rompe la app; no se escriben secretos;
hay tests de lectura, escritura atómica y compatibilidad de esquema.

**Archivos probables:** `Helpers/` (nuevo `SettingsStore`),
`Models/` (nuevo modelo de configuración), `MainWindow.axaml*`,
`Helpers/CliOptions.cs`, `Helpers/CliApp.cs`, `tests/`.

---

### 5. Diagnóstico global (`doctor`)

**Por qué:** cuando un usuario reporta “no me detecta Flatpak”, “no aparecen
snapshots” o “sudo falla”, hoy hay que pedirle muchos comandos sueltos. Un
diagnóstico de solo lectura reduce el soporte y mejora la calidad de los
reportes.

**Qué hacer:**

- Añadir `CLEAN-Util doctor [--json]` a la CLI.
- Mostrar, sin modificar nada:
  - versión, distro, kernel, arquitectura y filesystem raíz;
  - usuario, grupos, pertenencia a `sudo`/`wheel`/`admin` y estado de sudo;
  - gestor de paquetes detectado, versión y estado de su lock;
  - herramientas requeridas y opcionales encontradas, con versión;
  - rutas de caché detectadas y tamaño actual;
  - estado de Snap, Flatpak, Docker, Podman y sus scopes;
  - Btrfs, Snapper, `.snapshots` y estado de quotas;
  - permisos de los directorios relevantes.
- No ejecutar limpiezas, no pedir contraseña y no medir con `du` sobre rutas
  enormes salvo que se pida explícitamente.
- Redactar cualquier secreto y no volcar variables de entorno completas.
- Añadir un botón `Diagnostics` en la GUI que muestre lo mismo y permita
  copiarlo al portapapeles.
- Documentar que el JSON es estable y apto para adjuntar a un issue.

**Criterio de aceptación:** `doctor` funciona como usuario normal y como root,
no cambia el sistema, y su salida permite identificar un módulo deshabilitado
sin comandos adicionales.

**Archivos probables:** `Helpers/CliApp.cs`, `Helpers/CliHelp.cs`,
`Helpers/OsDetector.cs`, `Helpers/PackageManagerCatalog.cs`,
`Services/`, `MainWindow.axaml*`, `tests/`.

---

## P1 — Robustez y mantenimiento

### 6. Endurecer el ejecutor y los resultados

- Revisar timeouts por acción y por comando; hoy la cancelación existe, pero
  conviene un límite explícito para comandos externos que se cuelgan.
- Asegurar que un fallo parcial no oculta el resumen ni cambia el código de
  salida de forma inesperada.
- Añadir tests para: comando que devuelve error, comando que no existe,
  permiso denegado, cancelación durante la medición y durante la acción.
- Revisar que `SizeProbe` no siga symlinks fuera de la ruta objetivo y que
  respete límites de montaje.
- Documentar el contrato de `CleanupActionResult` y los códigos de salida.

### 7. Automatizar el release y la validación AUR

- Añadir un workflow que, al empujar un tag `clean-util_v*`, construya los
  assets y cree el GitHub Release, o al menos un `scripts/verify-release.sh`
  que compruebe:
  - que el tag coincide con `<Version>`;
  - que el tarball contiene `clean-util.desktop` y `clean-util.png`;
  - que `SHA256SUMS` cubre todos los assets;
  - que el AppImage arranca con `--version`;
  - que el binario extraído del tarball arranca con `--version`.
- Añadir una comprobación automática del `PKGBUILD`/`.SRCINFO` (por ejemplo
  `makepkg --printsrcinfo` y `namcap` en un contenedor Arch) para evitar
  divergencias entre el release y AUR.
- Mantener el proceso manual documentado como fallback.

### 8. Cobertura específica de motores externos y Btrfs

- Ampliar los fixtures de integración para Snap, Flatpak, Docker, Podman,
  Snapper y Btrfs nativo.
- Probar los casos que más duelen:
  - Snap con revisión activa y revisión deshabilitada;
  - Flatpak con runtime usado, no usado, extensión y runtime pinned;
  - Docker/Podman rootful y rootless, contenedor parado, imagen colgante,
    volumen anónimo y volumen con nombre;
  - Snapper con snapshot default/activo y con quotas desactivadas;
  - Btrfs nativo con `.snapshots` y subvolumen vivo.
- Mantener un test privilegiado separado, con loop devices, que no se ejecute
  en el CI normal.

### 9. Documentación de seguridad, límites y soporte

- Añadir `docs/SAFETY.md` con el modelo de confianza y las reglas de qué nunca
  se borra.
- Añadir `docs/TESTING.md` con los fixtures, las pruebas en VM y el test
  privilegiado de Btrfs.
- Ampliar el README con:
  - instalación AUR y desinstalación;
  - modo usuario vs. administrador;
  - limitaciones conocidas (Nix store intacto, Snap/Docker/Podman opcionales,
    quotas Btrfs, etc.);
  - qué hacer si un gestor está bloqueado;
  - cómo actualizar el paquete AUR tras un release.
- Enlazar `doctor` y la sección de soporte.

### 10. Rendimiento y experiencia de escaneo

- Revisar si los módulos independientes se pueden escanear en paralelo sin
  saturar I/O ni romper el orden del log.
- Mostrar progreso por módulo y permitir cancelar sin dejar el estado a medias.
- Revisar la selección por defecto de ítems `Safe` y el comportamiento tras
  cambiar filtros.
- Añadir un resumen exportable del último escaneo/limpieza desde la GUI.

---

## P2 — Futuro

- Nix: ofrecer `nix-collect-garbage` como módulo explícito, nunca por defecto.
- Flatpak: distinguir instalación de sistema y de usuario en la UI.
- Docker/Podman: reportar mejor el espacio de build cache y capas compartidas.
- Escaneos programados o perfiles de limpieza guardados.
- Traducción de la interfaz si se decide ampliar el público.
- Empaquetado para otras distros (deb/rpm) usando el mismo tarball.

---

## Orden recomendado de trabajo

1. ~~Lock de gestores de paquetes + tests unitarios.~~ (hecho)
2. ~~Proyecto de tests de integración y job de CI.~~ (hecho)
3. ~~Modo GUI solo usuario.~~ (hecho)
4. ~~Configuración persistente y exclusiones.~~ (hecho)
5. `doctor`.
6. Endurecer ejecutor y timeouts.
7. Automatizar release/AUR.
8. Ampliar fixtures de motores y Btrfs.
9. Documentación de seguridad y pruebas.
10. Rendimiento y UX.

## Definición de “listo” para `0.2.0`

- Todos los P0 completados.
- Tests de integración en CI, sin root ni red.
- La GUI funciona en modo usuario sin pedir sudo.
- Ningún comando de caché se ejecuta con el gestor bloqueado.
- Exclusiones persistentes compartidas por GUI y CLI.
- `doctor` disponible en CLI y GUI.
- README y documentación de seguridad actualizados.
- Release y AUR actualizados con el mismo checksum.
