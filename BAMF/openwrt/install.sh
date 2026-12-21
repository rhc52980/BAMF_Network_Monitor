#!/bin/sh
# BAMF installer for OpenWrt (a 64-bit ARM router, using the musl build).
#
# Run it from the folder you extracted the download into:
#
#   tar xzf BAMF-*-linux-musl-arm64.tar.gz
#   cd BAMF-*-linux-musl-arm64
#   sh install.sh
#
#   sh install.sh --dir /mnt/usb/bamf     put BAMF on a USB drive, SD card or other disk
#   sh install.sh --no-start              install it but don't start it
#   sh install.sh --uninstall             stop it and take the start-up script away (keeps your data)
#   sh install.sh --uninstall --purge     the same, and delete the data too
#
# Running it again from a newer download is the update: the database, backups and appsettings.json
# stay as they are, and the database is copied to backups/ first.
#
# This is plain POSIX shell, because OpenWrt has BusyBox and no bash.

set -eu

APP_DIR="/opt/bamf"
PORT=8840
PKGS="libstdcpp6 libopenssl3 libpcap1 ca-bundle"
NEED_KB=307200          # the program is 110 MB; the database and nightly backups grow
IN_PLACE_KB=102400
INIT="/etc/init.d/bamf"
DIR_GIVEN=0
DO_START=1
UNINSTALL=0
PURGE=0

say()  { printf '==> %s\n' "$*"; }
note() { printf '    %s\n' "$*"; }
die()  { printf 'Error: %s\n' "$*" >&2; exit 1; }

usage() {
    sed -n '2,16p' "$0" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
    case "$1" in
        --dir)       [ $# -ge 2 ] || die "--dir needs a folder, like --dir /mnt/usb/bamf"; APP_DIR="$2"; DIR_GIVEN=1; shift ;;
        --no-start)  DO_START=0 ;;
        --uninstall) UNINSTALL=1 ;;
        --purge)     PURGE=1 ;;
        -h|--help)   usage; exit 0 ;;
        *)           die "I don't know '$1'. Try: sh install.sh --help" ;;
    esac
    shift
done

[ "$(id -u)" -eq 0 ] || die "Run this as root."
[ -f /etc/openwrt_release ] || die "This installer is for OpenWrt. On other Linux, use linux/install.sh or the Docker image."

# Already installed somewhere? Then that is the folder to update (or remove), unless --dir says otherwise.
if [ "$DIR_GIVEN" -eq 0 ] && [ -f "$INIT" ]; then
    OLD="$(sed -n 's|^[[:space:]]*procd_set_param command "\(.*\)/BAMF"$|\1|p' "$INIT" | head -1)"
    if [ -n "$OLD" ] && [ -d "$OLD" ]; then
        say "BAMF is already in $OLD, so that is the folder used"
        APP_DIR="$OLD"
    fi
fi

# ---- a folder worth keeping data in -------------------------------------------------------------------------------

case "$APP_DIR" in
    /*) ;;
    *)  die "--dir needs a full path starting with /, like /mnt/usb/bamf." ;;
esac
APP_DIR="${APP_DIR%/}"
case "$APP_DIR" in
    ""|/bin|/boot|/dev|/etc|/lib|/lib64|/overlay|/proc|/rom|/root|/sbin|/sys|/usr|/www)
        die "'${APP_DIR:-/}' isn't a place to put BAMF. Use a folder of its own, like /opt/bamf." ;;
esac

# The nearest folder that exists: where free space and the kind of disk are read from.
existing_parent() { p="$1"; while [ ! -d "$p" ]; do p="$(dirname "$p")"; done; printf '%s' "$p"; }
free_kb()  { df -kP "$(existing_parent "$1")" | awk 'NR==2 {print $4}'; }
mount_of() { df -kP "$(existing_parent "$1")" | awk 'NR==2 {print $6}'; }
fstype_of() { m="$(mount_of "$1")"; awk -v m="$m" '$2 == m { t = $3 } END { print t }' /proc/mounts; }

# ---- taking it away --------------------------------------------------------------------------------------------

if [ "$UNINSTALL" -eq 1 ]; then
    if [ -x "$INIT" ]; then
        say "Stopping BAMF and taking away its start-up script"
        "$INIT" stop >/dev/null 2>&1 || true
        "$INIT" disable >/dev/null 2>&1 || true
        rm -f "$INIT"
    else
        note "There is no BAMF start-up script, so nothing to stop."
    fi
    if [ "$PURGE" -eq 1 ]; then
        [ -x "$APP_DIR/BAMF" ] || die "$APP_DIR has no BAMF program in it, so I won't delete it. (Use --dir if it's somewhere else.)"
        say "Deleting $APP_DIR, including the database and backups"
        rm -rf "$APP_DIR"
    elif [ -d "$APP_DIR" ]; then
        note "Your data is still in $APP_DIR. Delete it yourself, or run again with --purge."
    fi
    say "BAMF is uninstalled. The packages it needed (${PKGS}) are left alone."
    exit 0
fi

# ---- is this the right router and the right download --------------------------------------------------------------

case "$(uname -m)" in
    aarch64|arm64) ;;
    *) die "This download is for 64-bit ARM routers (aarch64). This one is $(uname -m)." ;;
esac
[ -e /lib/ld-musl-aarch64.so.1 ] || die "This router has no 64-bit musl loader, so this build can't run on it."

SRC="$(cd "$(dirname "$0")" && pwd)"
[ -f "$SRC/BAMF" ] || die "The BAMF program isn't next to this script (looked in $SRC). Run install.sh from inside the folder you extracted."
chmod +x "$SRC/BAMF" 2>/dev/null || true

# ---- room for it -------------------------------------------------------------------------------------------------------

if [ "$(fstype_of "$APP_DIR")" = "tmpfs" ]; then
    die "$APP_DIR is in memory and would be empty after a reboot. Use --dir with a folder on a USB drive, SD card or the router's storage."
fi
NEED="$NEED_KB"
[ "$SRC" = "$APP_DIR" ] && NEED="$IN_PLACE_KB"
FREE="$(free_kb "$APP_DIR")"
if [ "${FREE:-0}" -lt "$NEED" ]; then
    die "Only $((FREE / 1024)) MB is free where $APP_DIR would be, and BAMF needs about $((NEED / 1024)) MB there (the program is 110 MB, and its database and nightly backups grow). A router's own flash is often too small: plug in a USB drive or SD card, mount it, and run again with --dir /mnt/usb/bamf."
fi
if [ "$(mount_of "$APP_DIR")" = "/" ] || [ "$(mount_of "$APP_DIR")" = "/overlay" ]; then
    note "Note: this is the router's own flash. BAMF writes its database all the time. eMMC copes; on cheap NAND flash a USB drive or SD card lasts longer."
fi

# ---- the packages it needs -----------------------------------------------------------------------------------------------

MISSING=""
if command -v apk >/dev/null 2>&1; then
    for p in $PKGS; do apk info -e "$p" >/dev/null 2>&1 || MISSING="$MISSING $p"; done
    if [ -n "$MISSING" ]; then
        say "Installing${MISSING}"
        apk update >/dev/null 2>&1 || true
        apk add $MISSING || die "Couldn't install${MISSING}. Check the router can reach the internet, then run: apk update && apk add${MISSING}"
    fi
elif command -v opkg >/dev/null 2>&1; then
    for p in $PKGS; do opkg status "$p" 2>/dev/null | grep -q '^Status:.* installed' || MISSING="$MISSING $p"; done
    if [ -n "$MISSING" ]; then
        say "Installing${MISSING}"
        opkg update >/dev/null 2>&1 || true
        opkg install $MISSING || die "Couldn't install${MISSING}. Check the router can reach the internet, then run: opkg update && opkg install${MISSING}"
    fi
else
    die "Found neither apk nor opkg, so I can't install ${PKGS}. Install them, then run this again."
fi

# ---- the program ----------------------------------------------------------------------------------------------------------

# A fresh install is one that has never run (no database) and whose networks are still the shipped ones, so that
# the router's own can be put in. An install that has run, or whose list you have edited, is left as it is.
FRESH=0
if [ ! -f "$APP_DIR/bamf.db" ]; then
    # Shipped empty since 2.75; older packages shipped 192.168.1.0/24 and 192.168.2.0/24, which still counts.
    if [ ! -f "$APP_DIR/appsettings.json" ] || grep -q -E '"Subnets": *\[ *(\]|"192\.168\.1\.0/24", *"192\.168\.2\.0/24" *\])' "$APP_DIR/appsettings.json"; then FRESH=1; fi
fi

if [ -x "$INIT" ]; then
    say "Stopping the running BAMF"
    "$INIT" stop >/dev/null 2>&1 || true
    sleep 2
fi

if [ "$SRC" = "$APP_DIR" ]; then
    say "Using the files where they are, in $APP_DIR"
else
    say "Putting BAMF in $APP_DIR"
    mkdir -p "$APP_DIR"
    if [ -f "$APP_DIR/bamf.db" ]; then
        mkdir -p "$APP_DIR/backups"
        B="$APP_DIR/backups/bamf-$(date +%Y%m%d-%H%M%S).db"
        cp "$APP_DIR/bamf.db" "$B"
        note "Database copied to $B"
        # Only the newest few: these are for rolling an update back, and a full copy each adds up on a small disk.
        KEEP_COPIES=5
        ls -1t "$APP_DIR"/backups/bamf-*.db 2>/dev/null | tail -n +$((KEEP_COPIES + 1)) | xargs rm -f 2>/dev/null || true
    fi
    for item in "$SRC"/*; do
        name="$(basename "$item")"
        # What BAMF keeps for itself, or what you may have changed, is never replaced.
        case "$name" in
            bamf.db*|backups|themes|oui.csv|appsettings.json) continue ;;
        esac
        rm -rf "${APP_DIR:?}/$name"
        cp -a "$item" "$APP_DIR/"
    done
    if [ -f "$APP_DIR/appsettings.json" ]; then
        if [ -f "$SRC/appsettings.json" ]; then
            cp -f "$SRC/appsettings.json" "$APP_DIR/appsettings.new.json"
            note "Kept your appsettings.json. The new defaults are in appsettings.new.json."
        fi
    else
        cp "$SRC/appsettings.json" "$APP_DIR/appsettings.json"
    fi
fi
chmod +x "$APP_DIR/BAMF"

# ---- which networks to scan -----------------------------------------------------------------------------------------------

# The shipped list names 192.168.1.0/24 and 192.168.2.0/24, which suits almost nobody. A router sits on every one of its
# own networks, so a fresh install starts with the bridges it has (br-lan, a guest or IoT bridge, and so on) and never
# the internet side. Settings, Scanning, Networks changes the list later.
if [ "$FRESH" -eq 1 ] && [ -f "$APP_DIR/appsettings.json" ] && command -v ipcalc.sh >/dev/null 2>&1; then
    LIST=""
    for cidr in $(ip -4 -o addr show 2>/dev/null | awk '$2 ~ /^br-/ {print $4}'); do
        net="$(ipcalc.sh "$cidr" | sed -n 's/^NETWORK=//p')"
        pfx="$(ipcalc.sh "$cidr" | sed -n 's/^PREFIX=//p')"
        [ -n "$net" ] && [ -n "$pfx" ] || continue
        # BAMF scans private networks from /21 to /30; anything else on a bridge is left for you to add by hand.
        case "$net" in 10.*|192.168.*|172.1[6-9].*|172.2[0-9].*|172.3[01].*) ;; *) continue ;; esac
        [ "$pfx" -ge 21 ] && [ "$pfx" -le 30 ] || continue
        case ",$LIST," in *"\"$net/$pfx\""*) continue ;; esac
        LIST="${LIST:+$LIST, }\"$net/$pfx\""
    done
    if [ -n "$LIST" ]; then
        sed -i "s|\"Subnets\": *\[[^]]*\]|\"Subnets\": [ $LIST ]|" "$APP_DIR/appsettings.json"
        say "Scanning this router's own networks: $(printf '%s' "$LIST" | tr -d '"')"
    else
        note "Found no network of this router's to scan; the default list in appsettings.json is unchanged. Set it under Settings, Scanning, Networks."
    fi
fi

# ---- the start-up script ------------------------------------------------------------------------------------------------------

say "Writing the start-up script $INIT"
cat > "$INIT" <<'EOF'
#!/bin/sh /etc/rc.common
# BAMF - Basic ARP Monitoring Framework. Written by install.sh; running it again rewrites this.
USE_PROCD=1
START=95
STOP=10

start_service() {
	# A folder on a USB drive or SD card can show up a little after boot, so wait for it rather than give up.
	n=0
	while [ ! -x "__APP_DIR__/BAMF" ] && [ "$n" -lt 60 ]; do sleep 1; n=$((n + 1)); done
	if [ ! -x "__APP_DIR__/BAMF" ]; then
		logger -t bamf "__APP_DIR__/BAMF isn't there, so BAMF is not starting"
		return 1
	fi
	procd_open_instance
	procd_set_param command "__APP_DIR__/BAMF"
	procd_set_param env DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
	procd_set_param respawn 3600 5 0
	procd_set_param stdout 1
	procd_set_param stderr 1
	procd_close_instance
}
EOF
sed -i "s|__APP_DIR__|$APP_DIR|g" "$INIT"
chmod +x "$INIT"
"$INIT" enable

if [ "$DO_START" -eq 0 ]; then
    say "Installed, not started. Start it with: $INIT start"
    exit 0
fi

# ---- start it and see that it answers ----------------------------------------------------------------------------------------------

say "Starting BAMF"
"$INIT" start
i=0
while [ "$i" -lt 45 ]; do
    wget -q -O /dev/null "http://127.0.0.1:$PORT/health" 2>/dev/null && break
    sleep 2
    i=$((i + 1))
done
if ! wget -q -O /dev/null "http://127.0.0.1:$PORT/health" 2>/dev/null; then
    printf 'BAMF was installed but is not answering on port %s yet.\n' "$PORT" >&2
    printf 'See what it says with: logread -e BAMF | tail -30\n' >&2
    exit 1
fi
VER="$(wget -q -O - "http://127.0.0.1:$PORT/api/hosts" 2>/dev/null | grep -o '"version":"[^"]*"' | head -1 | cut -d'"' -f4)"
LAN="$(ip -4 -o addr show br-lan 2>/dev/null | awk '{print $4}' | cut -d/ -f1 | head -1)"
[ -n "$LAN" ] || LAN="$(uci -q get network.lan.ipaddr | cut -d/ -f1)"
echo
echo "BAMF ${VER:-} is running from $APP_DIR."
echo "Dashboard: http://${LAN:-<this router's address>}:$PORT   (from your own network; the firewall keeps it off the internet side)"
echo "Logs:      logread -e BAMF"
echo "Update:    extract a newer download in a new folder and run its install.sh"
if [ "$SRC" != "$APP_DIR" ]; then
    echo "You can delete $SRC now."
fi
