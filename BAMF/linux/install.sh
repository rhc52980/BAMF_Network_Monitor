#!/bin/bash
# BAMF installer/updater for Debian-based systems (Proxmox LXC containers).
# Run as root from inside the extracted BAMF source folder:
#   bash linux/install.sh
# Re-running the same script performs an update: it preserves your
# appsettings.json and database, and snapshots the DB into /opt/bamf/backups.

set -euo pipefail

APP_DIR="/opt/bamf"
TMP_SRC=""
WORK_TMP=""

# Source resolution:
#   bash install.sh /path/to/BAMF.zip   -> extract zip to temp, build, clean up
#   bash install.sh                      -> if run from inside the source tree, use it;
#                                           else use newest BAMF*.zip in cwd or /root
resolve_source() {
    local zip="${1:-}"
    if [ -z "$zip" ]; then
        local here; here="$(cd "$(dirname "$0")/.." 2>/dev/null && pwd)"
        if [ -f "$here/BAMF.csproj" ]; then SRC_DIR="$here"; return; fi
        zip="$(ls -1t ./BAMF*.zip /root/BAMF*.zip 2>/dev/null | head -1 || true)"
        [ -n "$zip" ] || { echo "No source tree or BAMF*.zip found. Pass the zip: bash install.sh /path/to/BAMF.zip"; exit 1; }
    fi
    [ -f "$zip" ] || { echo "Zip not found: $zip"; exit 1; }
    command -v unzip >/dev/null || { apt-get update -qq; apt-get install -y -qq unzip >/dev/null; }
    TMP_SRC="$(mktemp -d)"
    echo -e "\e[36m==> Extracting $zip (temporary)\e[0m"
    unzip -q "$zip" -d "$TMP_SRC"
    SRC_DIR="$(dirname "$(find "$TMP_SRC" -name BAMF.csproj | head -1)")"
    [ -f "$SRC_DIR/BAMF.csproj" ] || { echo "BAMF.csproj not found in zip."; exit 1; }
}
# Ends with a plain command, not a failed test: a "[ -n ... ] && ..." that finds nothing to clean made a good install exit 1.
cleanup() {
    if [ -n "$TMP_SRC" ]; then rm -rf "$TMP_SRC"; fi
    if [ -n "$WORK_TMP" ]; then rm -rf "$WORK_TMP"; fi
    return 0
}
trap cleanup EXIT

step() { echo -e "\e[36m==> $*\e[0m"; }
[ "$(id -u)" -eq 0 ] || { echo "Run as root (inside the container)."; exit 1; }

# Temporary files go on the disk. The .NET installer unpacks the whole SDK (about 800 MB) into a temporary folder before copying it into
# place, and on current Debian /tmp is in memory with half the RAM: on a 1 GB machine that is 480 MB, so it ran out ("No space left on
# device") with plenty of disk free.
WORK_TMP="$(mktemp -d /var/tmp/bamf-install.XXXXXX)"
export TMPDIR="$WORK_TMP"

# The program is built for the machine it will run on: a Raspberry Pi, or any other 64-bit ARM
# board, needs an ARM build, and an x64 one would not start on it. This is checked first, before
# anything is stopped, downloaded or changed, so a machine it can't build for is left as it was.
rid_for() {
    case "$1" in
        x86_64|amd64)  echo "linux-x64" ;;
        aarch64|arm64) echo "linux-arm64" ;;
        *) return 1 ;;
    esac
}
RID="$(rid_for "$(uname -m)")" || {
    echo "BAMF's installer builds for 64-bit Intel/AMD (x86_64) and 64-bit ARM (aarch64). This machine is $(uname -m), which it can't build for." >&2
    echo "A 32-bit Raspberry Pi OS is one of these: install the 64-bit one, or run BAMF in Docker." >&2
    exit 1
}
# A 64-bit kernel can run a 32-bit system (some Raspberry Pi images do), and the 64-bit build won't run on that.
if [ "$(getconf LONG_BIT 2>/dev/null || echo 64)" != "64" ]; then
    echo "This is a 64-bit kernel with a 32-bit system on it, and BAMF needs a 64-bit system. Install the 64-bit OS, or run BAMF in Docker." >&2
    exit 1
fi

resolve_source "${1:-}"
DOTNET_DIR="/opt/dotnet"
UNIT_SRC="$SRC_DIR/linux/bamf.service"  # resolved after resolve_source
UNIT_DST="/etc/systemd/system/bamf.service"

# --- follow an existing install ---
# The unit may point somewhere other than /opt/bamf. Building into the default
# while the service runs from elsewhere changes nothing and still reports
# success, so update whatever folder is actually in use - which also keeps that
# install's appsettings.json and bamf.db.
if [ -f "$UNIT_DST" ]; then
    EXISTING_EXEC="$(sed -n 's/^ExecStart=//p' "$UNIT_DST" | head -1 | awk '{print $1}')"
    if [ -n "$EXISTING_EXEC" ]; then
        EXISTING_DIR="$(dirname "$EXISTING_EXEC")"
        if [ -d "$EXISTING_DIR" ] && [ "$EXISTING_DIR" != "$APP_DIR" ]; then
            step "Service runs from $EXISTING_DIR - updating that folder (keeps its config and database)"
            APP_DIR="$EXISTING_DIR"
        fi
    fi
fi

# --- dependencies ---
step "Installing dependencies (libpcap, curl, ca-certificates)"
apt-get update -qq
apt-get install -y -qq libpcap0.8 curl ca-certificates >/dev/null

# The SDK itself looks for the ICU library too, and a minimal Debian doesn't have it. BAMF needs none of what it is for.
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1

# --- .NET SDK (distro-agnostic install, works on any Debian version) ---
# BAMF builds with .NET 10. An install from before has only the .NET 8 SDK in
# $DOTNET_DIR, so 10 is added beside it.
sdk10_ok() { [ -x "$DOTNET_DIR/dotnet" ] && "$DOTNET_DIR/dotnet" --list-sdks 2>/dev/null | grep -q '^10\.'; }
if ! sdk10_ok; then
    # An install that stopped half way leaves folders the .NET installer takes for a finished one, so it would skip the download and
    # leave an empty "dotnet" file that "runs" without doing anything. Clear the half-done version 10 pieces (an older SDK beside it stays).
    rm -rf "$DOTNET_DIR"/sdk/10.* "$DOTNET_DIR"/shared/*/10.* "$DOTNET_DIR"/host/fxr/10.* 2>/dev/null || true
    [ -s "$DOTNET_DIR/dotnet" ] || rm -f "$DOTNET_DIR/dotnet"
    step "Installing .NET 10 SDK to $DOTNET_DIR (one-time, ~200 MB)"
    curl -fsSL --retry 4 --retry-delay 3 --retry-all-errors https://dot.net/v1/dotnet-install.sh -o "$WORK_TMP/dotnet-install.sh"
    bash "$WORK_TMP/dotnet-install.sh" --channel 10.0 --install-dir "$DOTNET_DIR"
    sdk10_ok || { echo "The .NET SDK didn't install properly. Delete $DOTNET_DIR/sdk/10.* and run this again; if it keeps happening, tell us what it printed above." >&2; exit 1; }
fi
export DOTNET_ROOT="$DOTNET_DIR"
export PATH="$DOTNET_DIR:$PATH"

# --- stop if running ---
if systemctl is-active --quiet bamf 2>/dev/null; then
    step "Stopping bamf service"
    systemctl stop bamf
fi

# --- preserve config + snapshot database ---
CONFIG_BAK=""
if [ -f "$APP_DIR/appsettings.json" ]; then
    CONFIG_BAK="$(mktemp)"
    cp "$APP_DIR/appsettings.json" "$CONFIG_BAK"
    step "Preserving existing appsettings.json"
fi
if [ -f "$APP_DIR/bamf.db" ]; then
    mkdir -p "$APP_DIR/backups"
    STAMP="$(date +%Y%m%d-%H%M%S)"
    cp "$APP_DIR/bamf.db" "$APP_DIR/backups/bamf-$STAMP.db"
    step "Database backed up to backups/bamf-$STAMP.db"
    # Only the newest few: these are for rolling an update back, and a full copy each adds up on a small disk.
    KEEP_COPIES=5
    ls -1t "$APP_DIR/backups"/bamf-*.db 2>/dev/null | tail -n +$((KEEP_COPIES + 1)) | xargs -r rm -f
fi

# --- build ---
step "Building (first build takes a few minutes)"
cd "$SRC_DIR"
dotnet publish -c Release -r "$RID" -p:PublishSingleFile=true --self-contained true -o "$APP_DIR"
[ -x "$APP_DIR/BAMF" ] || { echo "The build finished but there is no BAMF program in $APP_DIR, so something went wrong above." >&2; exit 1; }

# --- restore config ---
if [ -n "$CONFIG_BAK" ]; then
    cp "$APP_DIR/appsettings.json" "$APP_DIR/appsettings.new.json"
    cp "$CONFIG_BAK" "$APP_DIR/appsettings.json"
    rm -f "$CONFIG_BAK"
    step "Restored your appsettings.json (new defaults saved as appsettings.new.json)"
fi

# --- keep the installer inside the app folder for future updates ---
cp "$SRC_DIR/linux/install.sh" "$APP_DIR/install.sh"
chmod +x "$APP_DIR/install.sh"

# --- install the dashboard ---
# dotnet publish copies a file only when the source is newer, and an archive
# carries the times its files had when it was made - which can land behind the
# copies already installed. That left the dashboard on the old version while
# the program updated, with nothing to show it: the version in the header comes
# from the program. So copy it over every time, and check afterwards. Anything
# you dropped into wwwroot yourself, like a theme, is left alone.
if [ -d "$SRC_DIR/wwwroot" ]; then
    cp -r "$SRC_DIR/wwwroot/." "$APP_DIR/wwwroot/"
fi

# The themes that come with BAMF, for the same reason: replaced every time, so
# a theme fixed in this version doesn't lose to an older copy. This is only the
# library; the themes folder the dashboard reads, with any you've added or
# removed, is left alone, and BAMF brings it up to date at startup.
if [ -d "$SRC_DIR/../themes" ]; then
    rm -rf "$APP_DIR/theme-library"
    mkdir -p "$APP_DIR/theme-library"
    for d in "$SRC_DIR/../themes"/*/; do
        if [ -f "$d/theme.json" ]; then cp -r "$d" "$APP_DIR/theme-library/"; fi
    done
fi

# --- prove the build produced what we expect ---
[ -x "$APP_DIR/BAMF" ] || { echo "Build finished but $APP_DIR/BAMF is missing - nothing was installed."; exit 1; }
[ -f "$APP_DIR/wwwroot/index.html" ] || { echo "Build finished but $APP_DIR/wwwroot is missing - the dashboard would not load."; exit 1; }
# The page and every script and stylesheet it loads.
if [ -d "$SRC_DIR/wwwroot" ]; then
    while IFS= read -r f; do
        rel="${f#"$SRC_DIR/wwwroot/"}"
        if [ ! -f "$APP_DIR/wwwroot/$rel" ] || [ "$(wc -c < "$f")" != "$(wc -c < "$APP_DIR/wwwroot/$rel")" ]; then
            echo "The dashboard in $APP_DIR/wwwroot does not match this package ($rel) - the update would look like it worked while serving the old dashboard."
            exit 1
        fi
    done < <(find "$SRC_DIR/wwwroot" -type f \( -name '*.html' -o -name '*.js' -o -name '*.css' \))
fi

# --- service ---
step "Installing systemd unit"
if [ "$APP_DIR" = "/opt/bamf" ]; then
    cp "$UNIT_SRC" "$UNIT_DST"
else
    # keep the unit pointing at the folder we actually installed to
    sed "s#/opt/bamf#$APP_DIR#g" "$UNIT_SRC" > "$UNIT_DST"
fi
# --- nightly backups ---
# BAMF backs itself up every night (Settings -> System), without stopping, so
# the timer earlier versions installed is switched off: two backups a night,
# one stopping BAMF in the middle of the other, would help no one. The script
# stays, for a backup by hand.
cp "$SRC_DIR/linux/bamf-backup.sh" "$APP_DIR/bamf-backup.sh"
chmod +x "$APP_DIR/bamf-backup.sh"
if systemctl is-enabled --quiet bamf-backup.timer 2>/dev/null; then
    systemctl disable --now bamf-backup.timer >/dev/null 2>&1 || true
    step "Switched off the old backup timer: BAMF now backs itself up every night (Settings -> System)"
fi

systemctl daemon-reload
systemctl enable bamf >/dev/null 2>&1
step "Starting bamf"
systemctl start bamf

VER="$(sed -n 's:.*<Version>[[:space:]]*\([^<[:space:]]*\)[[:space:]]*</Version>.*:\1:p' "$SRC_DIR/BAMF.csproj" | head -1)"

echo
echo -e "\e[32mBAMF ${VER:-} is running from $APP_DIR.\e[0m"
IP="$(hostname -I 2>/dev/null | awk '{print $1}')"
# The first address in Urls, with an all-interfaces host shown as this
# machine's address; 8840 if the setting isn't there.
URL="$(sed -n 's/.*"Urls"[[:space:]]*:[[:space:]]*"\([^";]*\).*/\1/p' "$APP_DIR/appsettings.json" 2>/dev/null | head -1)"
URL="${URL:-http://0.0.0.0:8840}"
echo "Dashboard: $(printf '%s' "$URL" | sed -E "s#://(0\.0\.0\.0|\*|\+|\[::\])#://${IP:-<container-ip>}#")"
[ -n "$VER" ] && echo "Check the dashboard header shows v$VER - if it doesn't, you're seeing a cached page (Ctrl+F5)."
echo "Logs:      journalctl -u bamf -f"
echo "Update:    copy the new zip in and run: bash /opt/bamf/install.sh /root/BAMF.zip"
