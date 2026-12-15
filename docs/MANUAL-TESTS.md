# CLEAN‑Util — Pruebas manuales

Las pruebas automáticas (`tests/CLEAN-Util.Tests` y
`tests/CLEAN-Util.IntegrationTests`) usan fixtures temporales y binarios
falsos. Las siguientes comprobaciones necesitan un kernel con Btrfs o una
máquina virtual y **no** deben ejecutarse contra el sistema anfitrión.

## Btrfs con loop devices

Objetivo: validar el escaneo y el borrado de snapshots nativos, el filtrado de
snapshots activos/default de Snapper y el estado de quotas sin tocar el disco
real.

Requisitos: `btrfs-progs`, `snapper` (opcional), `sudo` y unos 2 GiB libres en
`/tmp`.

```bash
# 1. Imagen y loop device aislados.
truncate -s 2G /tmp/clean-util-btrfs.img
LOOP=$(sudo losetup --find --show /tmp/clean-util-btrfs.img)

# 2. Filesystem y subvolumen de prueba.
sudo mkfs.btrfs -f "$LOOP"
sudo mkdir -p /mnt/clean-util-test
sudo mount "$LOOP" /mnt/clean-util-test
sudo btrfs subvolume create /mnt/clean-util-test/@data
sudo mkdir -p /mnt/clean-util-test/@data/.snapshots/1
sudo btrfs subvolume snapshot -r \
  /mnt/clean-util-test/@data \
  /mnt/clean-util-test/@data/.snapshots/1/snapshot

# 3. Datos que deben sobrevivir.
echo keep > /tmp/clean-util-sentinel
```

Con la GUI en modo administrador:

1. Abrir la pestaña **Btrfs snapshots** y comprobar que aparece el snapshot
   `native` bajo `/mnt/clean-util-test/@data`.
2. Seleccionarlo, revisar la ruta exacta en el diálogo de confirmación y
   borrarlo.
3. Verificar que el subvolumen vivo `@data` y `/tmp/clean-util-sentinel`
   siguen existiendo.
4. Repetir con quotas deshabilitadas: los tamaños deben mostrarse como
   desconocidos y la app no debe bloquearse.

Snapper (opcional):

```bash
sudo snapper -c clean-util-test create-config /mnt/clean-util-test/@data
sudo snapper -c clean-util-test create --description baseline
sudo snapper -c clean-util-test list
```

Comprobar que el snapshot `active` y el `default` **no** se ofrecen para borrar
y que los demás se eliminan con `snapper --config clean-util-test delete --sync N`.

Limpieza del entorno de prueba:

```bash
sudo umount /mnt/clean-util-test
sudo losetup -d "$LOOP"
rm -f /tmp/clean-util-btrfs.img /tmp/clean-util-sentinel
```

## Configuración persistente

Objetivo: comprobar que las exclusiones sobreviven a un reinicio y que un
archivo inválido o legible por otros usuarios no rompe la app.

```bash
export XDG_CONFIG_HOME=/tmp/clean-util-config-test
rm -rf "$XDG_CONFIG_HOME"

# 1. Guardar una exclusión y un riesgo por defecto.
dotnet run --project CLEAN-Util.csproj -- \
  config --exclude-id pip-cache --default-risk moderate

# 2. Comprobar permisos y contenido.
stat -c '%a %n' "$XDG_CONFIG_HOME/clean-util/settings.json"
cat "$XDG_CONFIG_HOME/clean-util/settings.json"

# 3. Escanear sin y con --no-config: pip-cache debe desaparecer solo en el
#    primer caso.
dotnet run --project CLEAN-Util.csproj -- scan --no-sudo --id pip-cache
dotnet run --project CLEAN-Util.csproj -- scan --no-sudo --no-config --id pip-cache

# 4. Abrir la GUI con el mismo XDG_CONFIG_HOME y pulsar ⚙ Settings: la
#    exclusión y el riesgo deben aparecer cargados.
dotnet run --project CLEAN-Util.csproj

# 5. Corromper el archivo y reabrir: la GUI/CLI debe avisar y seguir con
#    valores por defecto.
printf 'not json' > "$XDG_CONFIG_HOME/clean-util/settings.json"
chmod 600 "$XDG_CONFIG_HOME/clean-util/settings.json"
dotnet run --project CLEAN-Util.csproj -- config
```

El archivo debe ser `600`, no debe contener contraseñas ni rutas de sudo, y
`config --reset` debe devolver todos los valores a los predeterminados.

## Instalación real en una VM

1. Crear una VM desechable con la misma familia que se quiere validar
   (Arch/CachyOS, Debian/Ubuntu, Fedora, openSUSE).
2. Instalar el paquete AUR o el tarball del release y abrir la GUI **sin
   sudo**. Debe arrancar en `Mode: User only`, escanear cachés de usuario y no
   pedir contraseña.
3. Pulsar **Enable admin access**, cancelar el diálogo y comprobar que la
   ventana sigue usable.
4. Volver a pulsar, autenticar y comprobar que aparecen los módulos de sistema
   y la pestaña de snapshots.
5. Con el gestor de paquetes ocupado (`sudo pacman -Sy` o `apt-get update`
   mantenido), verificar que el ítem se omite con el motivo visible, conserva
   su tamaño y el resto de la limpieza continúa.
6. Revisar el log y confirmar que ninguna contraseña aparece en texto plano.
