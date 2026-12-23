#!/bin/sh
# BAMF installer for macOS (Apple Silicon: M1 and newer, using the osx-arm64 download).
#
# Run it from the folder you extracted the download into:
#
#   tar xzf BAMF-*-osx-arm64.tar.gz
#   cd BAMF-*-osx-arm64
#   sudo sh install.sh
#
#   sudo sh install.sh --dir /Users/Shared/bamf   put BAMF in another folder
#   sudo sh install.sh --keep-awake               stop the Mac sleeping while BAMF runs
#   sudo sh install.sh --no-keep-awake            take that back
#   sudo sh install.sh --no-start                 install it but don't start it
#   sudo sh install.sh --uninstall                stop it and take the launchd job away (keeps your data)
#   sudo sh install.sh --uninstall --purge        the same, and delete the data too
#
# Running it again from a newer download is the update: the database, backups and appsettings.json
# stay as they are, and the database is copied to backups/ first.
#
# BAMF runs as a system service (a launchd daemon, as root). That is on purpose: macOS hides the other
# devices on the network from a program that a normal user starts, and shows them to a service.
#
# This is plain POSIX shell: macOS's own /bin/sh is old, and this runs on it as it is.

set -eu

LABEL="com.bamf"
APP_DIR="/usr/local/bamf"
PLIST="/Library/LaunchDaemons/$LABEL.plist"
LOG="/var/log/bamf.log"
LOG_MAX_KB=51200        # a log past 50 MB is moved aside at each install, since nothing else would
NEED_KB=307200          # the program is 110 MB; the database and nightly backups grow
IN_PLACE_KB=102400
DIR_GIVEN=0
DO_START=1
KEEP_AWAKE=""           # "" = leave it as it is, 1 = on, 0 = off
UNINSTALL=0
PURGE=0

say()  { printf '==> %s\n' "$*"; }
note() { printf '    %s\n' "$*"; }
die()  { printf 'Error: %s\n' "$*" >&2; exit 1; }

usage() {
    sed -n '2,15p' "$0" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
    case "$1" in
        --dir)           [ $# -ge 2 ] || die "--dir needs a folder, like --dir /Users/Shared/bamf"; APP_DIR="$2"; DIR_GIVEN=1; shift ;;
        --keep-awake)    KEEP_AWAKE=1 ;;
        --no-keep-awake) KEEP_AWAKE=0 ;;
        --no-start)      DO_START=0 ;;
        --uninstall)     UNINSTALL=1 ;;
        --purge)         PURGE=1 ;;
        -h|--help)       usage; exit 0 ;;
        *)               die "I don't know '$1'. Try: sh install.sh --help" ;;
    esac
    shift
done

[ "$(uname -s)" = "Darwin" ] || die "This installer is for macOS. On Linux use linux/install.sh or the Docker image."
[ "$(id -u)" -eq 0 ] || die "Run this with sudo: sudo sh install.sh"

# Already installed somewhere? Then that is the folder to update (or remove), unless --dir says otherwise.
if [ "$DIR_GIVEN" -eq 0 ] && [ -f "$PLIST" ]; then
    OLD="$(sed -n '/<key>WorkingDirectory<\/key>/{n;s|.*<string>\(.*\)</string>.*|\1|p;}' "$PLIST" | head -1)"
    if [ -n "$OLD" ] && [ -d "$OLD" ]; then
        say "BAMF is already in $OLD, so that is the folder used"
        APP_DIR="$OLD"
    fi
fi
# An install that keeps the Mac awake keeps doing so when it is updated, unless told otherwise.
if [ -z "$KEEP_AWAKE" ]; then
    if [ -f "$PLIST" ] && grep -q '/usr/bin/caffeinate' "$PLIST"; then KEEP_AWAKE=1; else KEEP_AWAKE=0; fi
fi

# ---- a folder worth keeping data in -------------------------------------------------------------------------------

case "$APP_DIR" in
    /*) ;;
    *)  die "--dir needs a full path starting with /, like /Users/Shared/bamf." ;;
esac
APP_DIR="${APP_DIR%/}"
# The folder goes into the launchd file as it is, so it is kept to plain characters.
case "$APP_DIR" in
    *[!A-Za-z0-9/._-]*) die "'$APP_DIR' has a character BAMF's launchd file can't hold. Use a folder name with only letters, numbers and . _ - in it." ;;
esac
case "$APP_DIR" in
    ""|/Applications|/Library|/System|/Users|/Volumes|/bin|/cores|/dev|/etc|/opt|/private|/sbin|/tmp|/usr|/usr/local|/var)
        die "'${APP_DIR:-/}' isn't a place to put BAMF. Use a folder of its own, like /usr/local/bamf." ;;
esac

# The nearest folder that exists: where free space is read from.
existing_parent() { p="$1"; while [ ! -d "$p" ]; do p="$(dirname "$p")"; done; printf '%s' "$p"; }
free_kb() { df -kP "$(existing_parent "$1")" | awk 'NR==2 {print $4}'; }

# Takes the launchd job out and waits until the program has really gone, so that files can be replaced.
stop_job() {
    launchctl bootout "system/$LABEL" >/dev/null 2>&1 || true
    i=0
    while launchctl print "system/$LABEL" >/dev/null 2>&1 && [ "$i" -lt 30 ]; do sleep 1; i=$((i + 1)); done
}

# ---- taking it away --------------------------------------------------------------------------------------------

if [ "$UNINSTALL" -eq 1 ]; then
    if [ -f "$PLIST" ] || launchctl print "system/$LABEL" >/dev/null 2>&1; then
        say "Stopping BAMF and taking away its launchd job"
        stop_job
        rm -f "$PLIST"
    else
        note "There is no BAMF launchd job, so nothing to stop."
    fi
    if [ "$PURGE" -eq 1 ]; then
        [ -x "$APP_DIR/BAMF" ] || die "$APP_DIR has no BAMF program in it, so I won't delete it. (Use --dir if it's somewhere else.)"
        say "Deleting $APP_DIR, including the database and backups, and the log"
        rm -rf "$APP_DIR"
        rm -f "$LOG" "$LOG.1"
    elif [ -d "$APP_DIR" ]; then
        note "Your data is still in $APP_DIR. Delete it yourself, or run again with --purge."
    fi
    say "BAMF is uninstalled."
    exit 0
fi

# ---- is this the right Mac and the right download --------------------------------------------------------------

# hw.optional.arm64 is 1 on Apple Silicon even when this shell is running under Rosetta, where uname says x86_64.
[ "$(sysctl -n hw.optional.arm64 2>/dev/null || echo 0)" = "1" ] || die "This download is for Apple Silicon Macs (M1 and newer). This one has an Intel processor, which BAMF doesn't cover yet."

SRC="$(cd "$(dirname "$0")" && pwd)"
[ -f "$SRC/BAMF" ] || die "The BAMF program isn't next to this script (looked in $SRC). Run install.sh from inside the folder you extracted."
file "$SRC/BAMF" | grep -q 'Mach-O.*arm64' || die "$SRC/BAMF isn't a Mac program for Apple Silicon, so this isn't the osx-arm64 download."

# ---- room for it -------------------------------------------------------------------------------------------------------

NEED="$NEED_KB"
[ "$SRC" = "$APP_DIR" ] && NEED="$IN_PLACE_KB"
FREE="$(free_kb "$APP_DIR")"
if [ "${FREE:-0}" -lt "$NEED" ]; then
    die "Only $((FREE / 1024)) MB is free where $APP_DIR would be, and BAMF needs about $((NEED / 1024)) MB there (the program is 110 MB, and its database and nightly backups grow). Free some space, or use --dir with a folder on a disk with more."
fi

# ---- the program ----------------------------------------------------------------------------------------------------------

if [ -f "$PLIST" ] || launchctl print "system/$LABEL" >/dev/null 2>&1; then
    say "Stopping the running BAMF"
    stop_job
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
        # Only the newest few: these are for rolling an update back, and a full copy each adds up.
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
        cp -R "$item" "$APP_DIR/"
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

# A download from a browser carries a "from the internet" mark that makes macOS stop and ask about every file. Taking it off,
# and signing the program ad hoc (no Apple account involved), is what lets a program that was built elsewhere start on Apple
# Silicon, which refuses an unsigned one.
say "Signing the program for this Mac"
xattr -dr com.apple.quarantine "$APP_DIR" 2>/dev/null || true
for f in "$APP_DIR/BAMF" "$APP_DIR"/*.dylib; do
    [ -f "$f" ] || continue
    codesign -s - --force "$f" >/dev/null 2>&1 || die "macOS wouldn't sign $f. Nothing is started."
done
codesign --verify "$APP_DIR/BAMF" >/dev/null 2>&1 || die "The signature on $APP_DIR/BAMF doesn't check out, so macOS would refuse to start it. Nothing is started."

# Owned by root and nobody else's to write to: BAMF runs as root, and a folder that anyone could change would let them run what they like as root.
chown -R root:wheel "$APP_DIR"
chmod -R go-w "$APP_DIR"

# ---- the launchd job ------------------------------------------------------------------------------------------------------

say "Writing the launchd job $PLIST"
if [ "$KEEP_AWAKE" -eq 1 ]; then
    # caffeinate -i holds off the Mac's idle sleep for as long as BAMF runs; the screen can still turn off.
    ARGS="<string>/usr/bin/caffeinate</string><string>-i</string><string>$APP_DIR/BAMF</string>"
else
    ARGS="<string>$APP_DIR/BAMF</string>"
fi
cat > "$PLIST" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>Label</key><string>$LABEL</string>
	<key>ProgramArguments</key><array>$ARGS</array>
	<key>WorkingDirectory</key>
	<string>$APP_DIR</string>
	<key>RunAtLoad</key><true/>
	<key>KeepAlive</key><true/>
	<key>ThrottleInterval</key><integer>10</integer>
	<key>StandardOutPath</key><string>$LOG</string>
	<key>StandardErrorPath</key><string>$LOG</string>
</dict>
</plist>
EOF
chown root:wheel "$PLIST"
chmod 644 "$PLIST"
plutil -lint "$PLIST" >/dev/null || die "The launchd file written to $PLIST isn't valid, so nothing is started."

# The log grows for as long as BAMF runs, and the Mac has no job to trim it: one that has got big is moved aside.
if [ -f "$LOG" ] && [ "$(du -k "$LOG" | awk '{print $1}')" -gt "$LOG_MAX_KB" ]; then
    mv -f "$LOG" "$LOG.1"
    note "The old log was over 50 MB, so it is now $LOG.1"
fi

if [ "$DO_START" -eq 0 ]; then
    say "Installed, not started. Start it with: sudo launchctl bootstrap system $PLIST"
    exit 0
fi

# ---- start it and see that it answers ----------------------------------------------------------------------------------------------

PORT="$(sed -n 's/.*"Urls"[[:space:]]*:[[:space:]]*"[^";]*:\([0-9][0-9]*\)[";].*/\1/p' "$APP_DIR/appsettings.json" 2>/dev/null | head -1)"
PORT="${PORT:-8840}"
LOG_LINES=0
if [ -f "$LOG" ]; then LOG_LINES="$(wc -l < "$LOG" | tr -d ' ')"; fi

say "Starting BAMF"
launchctl bootstrap system "$PLIST" || die "macOS wouldn't load the launchd job. See what it says with: sudo launchctl print system/$LABEL"
launchctl enable "system/$LABEL" >/dev/null 2>&1 || true
i=0
while [ "$i" -lt 45 ]; do
    curl -fs --max-time 2 -o /dev/null "http://127.0.0.1:$PORT/health" 2>/dev/null && break
    sleep 2
    i=$((i + 1))
done
if ! curl -fs --max-time 2 -o /dev/null "http://127.0.0.1:$PORT/health" 2>/dev/null; then
    printf 'BAMF was installed but is not answering on port %s yet.\n' "$PORT" >&2
    printf 'See what it says with: tail -30 %s\n' "$LOG" >&2
    exit 1
fi
VER="$(curl -fs --max-time 5 "http://127.0.0.1:$PORT/api/hosts" 2>/dev/null | sed -n 's/.*"version":"\([^"]*\)".*/\1/p' | head -1)"

# This address is the Mac's own, from whichever network port it uses to reach the router.
IFACE="$(route -n get default 2>/dev/null | awk '/interface:/ {print $2}')"
IP="$(ipconfig getifaddr "${IFACE:-en0}" 2>/dev/null || true)"

# The first scan comes a few seconds after the start. If macOS has hidden the network from the program, BAMF says so in the log.
sleep 12
if tail -n +"$((LOG_LINES + 1))" "$LOG" 2>/dev/null | grep -q 'macOS gave BAMF an empty neighbour table'; then
    printf 'BAMF is running, but macOS is hiding the other devices on the network from it.\n' >&2
    printf 'Open System Settings, Privacy & Security, Local Network, and allow BAMF there. Then run: sudo launchctl kickstart -k system/%s\n' "$LABEL" >&2
fi

echo
echo "BAMF ${VER:-} is running from $APP_DIR."
[ -n "$IP" ] || IP="<your-Mac-address>"
echo "Dashboard: http://$IP:$PORT"
echo "Logs:      tail -f $LOG"
if [ "$KEEP_AWAKE" -eq 1 ]; then
    echo "The Mac won't sleep while BAMF runs (--keep-awake). Take that back with: sudo sh $APP_DIR/install.sh --no-keep-awake"
else
    echo "A sleeping Mac stops BAMF scanning. To keep it awake: sudo sh $APP_DIR/install.sh --keep-awake"
fi
echo "Update:    unpack a newer download in a new folder and run: sudo sh install.sh"
if [ "$SRC" != "$APP_DIR" ]; then
    echo "You can delete $SRC now."
fi
