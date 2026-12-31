# BAMF — Basic ARP Monitoring Framework

A lightweight WatchYourLAN-style network monitor that runs on **Windows, Linux and
Apple Silicon Macs** from the same codebase. Ping-sweeps your subnet, reads the ARP table,
tracks every MAC address it has ever seen in SQLite, flags unknown hosts, fires
a webhook when something new appears, and serves a web dashboard.

It installs as a Windows Service, a systemd unit or a launchd job on a Mac (and runs fine from a
console on any of them), with the same database format, the same dashboard, and the
same features on each. Popular homes for it: a Windows Server box, or a Debian
LXC container on Proxmox.

## How it works

Every scan cycle (default 60 s) the service:

1. Pings every address in the subnet in parallel (populates the ARP cache).
2. Reads the system ARP table (`arp -a` on Windows, `/proc/net/arp` on Linux)
   and keeps complete/dynamic entries in the subnet.
3. Resolves hostnames via reverse DNS and vendors via OUI prefix lookup.
4. Upserts each host into `bamf.db`. A never-before-seen MAC is stored as
   **unknown** and triggers the webhook (if configured).
5. Hosts not seen this cycle are marked offline.

The dashboard at `http://<server>:8840` polls `/api/hosts` every 10 seconds.

**Sizes are counted in thousands**, the way a router, a Firewalla and a speed test count them: 1 kB is 1,000
bytes, 1 MB is 1,000 kB, 1 GB is 1,000 MB. So a figure here lines up with the same one on your firewall. (Before
2.65.0 BAMF counted in 1,024s and still wrote kB, so its figures ran 2 to 5% higher than the firewall's.) An
upload limit of "100 MB" means 100,000,000 bytes.

## Requirements

- **Windows**: Server 2022 (also fine on Win 10/11 and Server 2019).
- **Linux**: any Debian-based distro (Debian 12 / Ubuntu 22.04+), bare metal,
  VM, or LXC container, on x86-64 or on 64-bit ARM (a Raspberry Pi 3, 4 or 5 running a 64-bit OS; a 32-bit
  Pi OS can't run it).
  There is a download for each (`linux-x64`, `linux-arm64`), the installer (`linux/install.sh`)
  builds for whichever it finds and refuses a 32-bit system before changing anything, and the
  Docker image covers both. Nothing else needs installing for the downloads to start: they run
  without the ICU language library, which a minimal Debian often lacks.
  The source installer was tried on a 1 GB, 2-core 64-bit ARM Debian 13 virtual machine (a Raspberry Pi's size): the
  build peaked at about 800 MB with no swap, and the whole install took under two minutes. The `linux-arm64`
  download and the Docker image were also tried on a real Raspberry Pi 3 Model B (1 GB, 64-bit Pi OS on Debian 13,
  wired): see [the download as a service](#the-download-as-a-service-without-the-installer) and [Docker](#docker).
  The source installer has not been run on a real Pi.
- **OpenWrt and Alpine** (they use the musl C library): a 64-bit ARM router or board, with the
  `linux-musl-arm64` download and the installer inside it. See [Install on OpenWrt](#install-on-openwrt).
- **macOS**: a Mac with an Apple Silicon processor (M1 or newer), with the `osx-arm64` download and the installer
  inside it. An Intel Mac isn't covered. See [Install on macOS](#install-on-macos).
- .NET 10 SDK to build (https://dotnet.microsoft.com/download/dotnet/10.0)
  — the published output can be fully self-contained, so the *server* needs
  nothing installed if you publish that way.
- Optional, for active ARP scanning: Npcap on Windows, libpcap on Linux. (A Mac doesn't use it yet; see [Active ARP scanning](#active-arp-scanning-optional-recommended).)

## Where everything lives

Two folders in the source, one per platform — open the one for your OS and its
`README.md` tells you which file to run:

| | Windows | Linux |
|---|---|---|
| **Scripts** | `BAMF\windows\` | `BAMF/linux/` |
| **What you run** | `Install-BAMF.bat` (first time)<br>`Update-BAMF.bat` (later) | `install.sh` (both) |
| **Installs to** | `C:\BAMF` | `/opt/bamf` |
| **Your config** | `C:\BAMF\appsettings.json` | `/opt/bamf/appsettings.json` |
| **Database** | `C:\BAMF\bamf.db` | `/opt/bamf/bamf.db` |
| **DB snapshots** | `C:\BAMF\backups\` | `/opt/bamf/backups/` |

Everything an install owns is in that one folder, so backing BAMF up means
copying it, and removing BAMF means deleting it plus the service.

On **OpenWrt** it is the Linux column with its own start-up script: `/etc/init.d/bamf`, and the folder
`install.sh` was given (`/opt/bamf` unless you used `--dir`).

On **macOS** it is `/usr/local/bamf`, with a launchd job in `/Library/LaunchDaemons/com.bamf.plist` and a log in
`/var/log/bamf.log`.

## Install

- **Windows** — extract the source anywhere and double-click
  `windows\Install-BAMF.bat`. It elevates, builds to `C:\BAMF`, creates the
  `BAMF` service, and starts it; then open http://localhost:8840. Needs the
  .NET 10 SDK on that machine (it builds there). `windows\Install-DesktopIcon.bat`
  adds a Desktop shortcut, and `windows\Update-BAMF.bat` handles updates later —
  it's the same script, so installing and updating are one operation. Prefer to
  do it by hand? See [Install as a Windows Service](#install-as-a-windows-service).
- **Linux** — `linux/install.sh` handles install *and* updates end to end
  (dependencies, build to `/opt/bamf`, systemd unit, start). For Proxmox LXC
  specifics see `linux/README-PROXMOX.md`.
- **OpenWrt** — on a 64-bit ARM router, the `linux-musl-arm64` download has its
  own `install.sh`. See [Install on OpenWrt](#install-on-openwrt).
- **macOS** — on an Apple Silicon Mac, the `osx-arm64` download has its own `install.sh`. See
  [Install on macOS](#install-on-macos).
- **Home Assistant** — add this repository to the Add-on Store and install
  the BAMF add-on. See [Home Assistant add-on](#home-assistant-add-on).
- **Docker** — `docker run` the image from GHCR on the host's network; nothing
  to build. See [Docker](#docker).

However it's installed, the first time the dashboard opens it asks two things:
which of the networks this machine is on to watch, and a password. Both are in
Settings afterwards. See [First-run setup](#first-run-setup). An install
updated from an older version doesn't ask; it carries on as it was.

### Install on OpenWrt

BAMF can run on the router itself, which sees every network the router is on, including a guest or IoT network
that a separate machine would need its own port on. It needs a **64-bit ARM** router (an Intel or 32-bit one
isn't covered), OpenWrt with `apk` (25.12) or `opkg` (24.10 and older), **about 300 MB of storage** and
**about 150 MB of memory** to spare: BAMF itself is 110 MB, and its database and nightly backups grow.
That is more than the flash of most routers, so the storage is usually a USB drive, an SD card or a partition,
or the eMMC on a router that has one. In a test it used 115 to 150 MB of memory on an OpenWrt 25.12 virtual machine.

Download `BAMF-*-linux-musl-arm64.tar.gz` from the [releases](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest)
(the `musl` one: OpenWrt doesn't use the C library the other Linux downloads do), unpack it somewhere with room, and run
its installer as root:

```sh
VERSION=2.64.0                      # the latest, from the releases page
mkdir -p /opt/download && cd /opt/download
wget -O bamf.tar.gz https://github.com/rhc52980/BAMF_Network_Monitor/releases/download/v$VERSION/BAMF-$VERSION-linux-musl-arm64.tar.gz
tar xzf bamf.tar.gz && rm bamf.tar.gz
cd BAMF-$VERSION-linux-musl-arm64
sh install.sh                       # to /opt/bamf
sh install.sh --dir /mnt/usb/bamf   # or onto a USB drive, SD card or other disk
```

(`wget` on OpenWrt fetches from GitHub over HTTPS as it is. Or copy the file over from another machine
and run `tar xzf` on it.)

It checks the router and the space first, then installs what BAMF needs (`libstdcpp6 libopenssl3 libpcap1
ca-bundle`), puts the program in place, writes a start-up script (`/etc/init.d/bamf`, started at boot and
restarted if it stops), starts it, and prints the dashboard's address. A fresh install is set to scan **the
router's own networks** (every `br-` bridge with a private address: `br-lan`, a guest or IoT bridge) and never
the internet side; change them later in Settings, Scanning, Networks.

- **Update:** unpack a newer download in a new folder and run its `install.sh`. It finds where BAMF is,
  copies the database to `backups/` first, and keeps the database and `appsettings.json` (the new defaults go in
  `appsettings.new.json`).
- **Take it away:** `sh install.sh --uninstall` stops it and removes the start-up script and leaves the data;
  add `--purge` to delete the data too. `sh install.sh --help` lists the options.
- **It refuses** a router that isn't 64-bit ARM, a folder in memory (`/tmp`), and a place without the space,
  and says why.
- **Hardware offloading.** Scanning and finding devices work either way. The traffic monitor (bandwidth by device,
  and DHCP and DNS watching) reads packets as they cross the router, and **hardware flow offloading** sends
  established connections around the CPU, so those would be missed. If those views look empty, switch off
  *hardware* flow offloading (LuCI: Network, Firewall, Routing/NAT Offloading). Software offloading shouldn't matter.
  This hasn't been tried on a router with it on.
- **Tried so far** only on OpenWrt 25.12 in a virtual machine, not yet on a router.

### Install on macOS

BAMF can run on a Mac that stays on, such as a Mac mini. It needs an **Apple Silicon** Mac (M1 or newer; an Intel
Mac isn't covered), **about 300 MB of storage**, and a **sudo** login (an administrator account).

Download `BAMF-*-osx-arm64.tar.gz` from the [releases](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest),
unpack it, and run its installer with `sudo`:

```sh
VERSION=2.79.0                      # the latest, from the releases page
cd ~/Downloads
curl -LO https://github.com/rhc52980/BAMF_Network_Monitor/releases/download/v$VERSION/BAMF-$VERSION-osx-arm64.tar.gz
tar xzf BAMF-$VERSION-osx-arm64.tar.gz
cd BAMF-$VERSION-osx-arm64
sudo sh install.sh                  # to /usr/local/bamf
sudo sh install.sh --keep-awake     # the same, and the Mac won't sleep while BAMF runs
```

It checks the Mac and the space first, puts the program in place, **signs it for this Mac** (an ad hoc signature, made
on the Mac with no Apple account: Apple Silicon won't start a program that was built elsewhere without one), writes a
launchd job (`/Library/LaunchDaemons/com.bamf.plist`, started at boot and started again if it stops), starts it, waits until
the dashboard answers, and prints its address.

- **It runs as a system service, as root, on purpose.** macOS hides the other devices on the network from a program that a
  normal user starts (it sees its own address and an empty ARP table), and shows them to a service. If BAMF ever finds
  nothing and logs "macOS gave BAMF an empty neighbour table", allow it under System Settings, Privacy & Security,
  Local Network, then restart it with `sudo launchctl kickstart -k system/com.bamf`.
- **Sleep.** A sleeping Mac isn't scanning. `--keep-awake` runs BAMF under `caffeinate -i`, which holds off the Mac's idle
  sleep while BAMF runs (the screen can still turn off). It is off unless you ask, an update keeps it as it was, and
  `sudo sh install.sh --no-keep-awake` takes it back.
- **Update:** unpack a newer download in a new folder and run its `sudo sh install.sh`. It finds where BAMF is, copies the
  database to `backups/` first, and keeps the database and `appsettings.json` (the new defaults go in
  `appsettings.new.json`).
- **Take it away:** `sudo sh install.sh --uninstall` stops it and removes the launchd job and leaves the data; add `--purge`
  to delete the data and the log too. `sh install.sh --help` lists the options (`--dir`, `--no-start`, and the rest).
- **Logs:** `tail -f /var/log/bamf.log`. The installer moves a log past 50 MB aside when it runs.
- **Active ARP** (asking every address on the network at once) isn't used on a Mac yet, so BAMF finds devices by pinging
  each address and reading the Mac's ARP table. That finds the same devices a little less quickly.
- **Tried so far** on one Mac mini (Apple Silicon, macOS 27) only.

## Build

From this folder:

```powershell
# Framework-dependent (needs the .NET 10 runtime on the server):
dotnet publish -c Release -o publish

# OR fully self-contained single file (no runtime needed on the server):
dotnet publish -c Release -r win-x64   -p:PublishSingleFile=true --self-contained true -o publish   # Windows
dotnet publish -c Release -r linux-x64 -p:PublishSingleFile=true --self-contained true -o publish   # Linux (use -r linux-arm64 on a 64-bit ARM board)
```

> **Rebuilding over a folder you already run from?** `dotnet publish` overwrites
> `appsettings.json` in the output folder — the build's copy always wins. Your
> `bamf.db` is safe (it isn't a build artifact), but your config is not. Copy it
> aside first and put it back after, or use the updaters below, which handle
> this for you.

### The server's files

`Program.cs` starts BAMF: the settings it reads, the services it runs, HTTPS,
signing in, then the endpoints. Those are in `Api/`, one file for each part of
the dashboard (`DeviceEndpoints.cs`, `SettingsEndpoints.cs`,
`AlertEndpoints.cs` and so on), with what they share in `ApiHelpers.cs` and
the bodies they take in `Requests.cs`. The work itself is in `Services/`.

### Tests

From the repo root, the C# tests and the dashboard's (which devices count as
intruders, and which offer which service). The C# ones test BAMF's parts (themes, reports, passwords, the
network rules, certificates) and, in `EndpointTests`, BAMF itself: each starts
it in memory on a database of its own, with nothing scanned or sent, and
calls its API as a browser, a script or another BAMF would, from signing in
and the view-only password to the saved-password rules:

```bash
dotnet test tests/BAMF.Tests
node --test tests/web/*.test.mjs
```

Every pull request runs both, along with a build and a check of the themes.

### The dashboard's files

The dashboard is plain HTML, CSS and JavaScript in `wwwroot`, with no build
step:

| File | What's in it |
|---|---|
| `index.html` | The page: every view, card and dialog |
| `css/dashboard.css` | Its look, and the Dark, Light and High Contrast themes |
| `js/core.js` | The page's state, and what every part uses: fetching the devices, the refresh loop, formatting, toasts |
| `js/floorplan.js` | Floor plans, and drawing one in BAMF |
| `js/devices.js` | The device list: drawing it, filters, sorting, network tabs, each device's history, and Who's home |
| `js/activity.js` | The Activity tab: the feed, alerts, settings changes, top talkers, network hygiene, what changed |
| `js/cardlayout.js` | Arranging the Activity cards (their order, which are folded and which are hidden) and each Settings section's (order and folded), kept in the browser |
| `js/servicewatch.js` | The service watch card on Activity: what is watched, its last day, the add panel, and its Settings switch |
| `js/watchlists.js` | The watchlists card on Activity: the lists, the editor, the recent catches and their CSV link, how old each log's newest entry is, and the Settings switch |
| `js/syslog.js` | The Firewall events card in Settings → Alerts: the switch, port and senders, the counts, the recent blocks and the lines BAMF didn't understand |
| `js/map.js` | The network map, and printing it |
| `js/dialogs.js` | The device dialogs, the scan panel, Find port and switch counters |
| `js/themes.js` | Themes, Holiday Spirit, Night mode, compact rows and the intruders |
| `js/screensaver.js` | The screen saver and the watchtower |
| `js/view3d.js` | The 3D tab: feeds it the dashboard's data, the service watch's rows, the floor plans and the last day |
| `engine3d/` | What the 3D tab and the grid saver share: `scene.mjs` and `grid.mjs`, three.js, the shaders, the data module and the 46 device models (loaded only when one starts); the tab's own `extras.mjs` (services, satellites, scan rays), `house.mjs` (floor plans stood up) and `sound.mjs` |
| `js/internet.js` | The internet watch, the speed test, the Scan menu and free addresses |
| `js/tools.js` | Ping, trace route and DNS lookup for a device, run from its ⋯ menu |
| `js/services.js` | The Network services card: the public address, gateways, DHCP (with the DHCP check's offers), DNS, UPnP, mDNS and what devices offer |
| `js/views.js` | The Views menu: saving the device list's current combination of filters under a name, and applying one |
| `js/bulk.js` | Select mode for the device list: tick several devices and do one thing to all of them |
| `js/sites.js` | The Sites card: this site and every other BAMF server watched, with their devices counted |
| `js/settings.js` | What's new, where alerts go, and Settings |
| `js/main.js` | Switching views, and starting the page |

The scripts load in that order and share one scope, as if they were one
file, with one difference: code that runs as a file loads can only use what
the files before it define. `node .github/scripts/check-web.mjs` checks each
file and all of them together.

## Run it manually first

```powershell
# Windows
cd publish; .\BAMF.exe
```

```bash
# Linux
cd publish && ./BAMF
```

Then open http://localhost:8840. Run it from a console at least once so you can
watch the log output and confirm the subnet detection and scan look right.

## Version

The version is declared once, as `<Version>` in `BAMF.csproj`, and shows up in
three places so you can always tell what's actually running:

- **Startup log** — `BAMF 1.9.0 (built 2026-08-25 21:40 UTC) starting`, the
  first line in the Windows Event Log or `journalctl -u bamf`.
- **`/api/hosts`** — `version` and `buildDate` fields alongside the scan metadata.
- **Dashboard header** — `v1.9.0 · 2026-08-25` next to the BAMF wordmark; hover
  for the full build timestamp.

Each build is also stamped with its UTC build date, because between releases
the version number doesn't change — the build date is what actually tells two
builds apart.

Handy after an update: Ctrl+F5 the dashboard and check the header actually
changed. If it didn't, the new build isn't the one running.

Bump `<Version>` on any merge that changes behaviour, not only at release time
— otherwise two meaningfully different builds both report the same number and
the only thing separating them is the build date. To cut a release, bump and
tag:

```bash
git tag v1.9.0 && git push --tags
```

## Configuration (`appsettings.json`)

| Setting | Meaning |
|---|---|
| `Urls` | Listen address. Default `http://0.0.0.0:8840` (all interfaces). To use another port, change the number (or list two, separated by `;`), restart BAMF and open the port in the firewall; the Windows desktop shortcut and the installers' Dashboard line follow it. |
| `Bamf:HttpsPort` | The port for HTTPS turned on under **Settings → Security → HTTPS**. Default `8843`. See [Serving the dashboard over HTTPS](#serving-the-dashboard-over-https). |
| `Bamf:Subnets` | List of CIDRs to scan, e.g. `["192.168.1.0/24", "192.168.2.0/24"]`. Empty (as shipped since 2.75) = auto-detect: every private network (10.x, 172.16-31.x, 192.168.x, 100.64-127.x) an active IPv4 interface has an address on. A public network is never scanned unless you list it, and the first-run screen and Settings let you pick. (`Bamf:Subnet` as a single string still works for back-compat.) A list saved in **Settings → Scanning → Networks** replaces this one; see [Networks](#networks). |
| `Bamf:DeviceLinkTemplate` | Where a device's IP link points when it has no link of its own. `{ip}` is the device address. Default `http://{ip}`. |
| `Bamf:HistoryRetentionDays` | Days of online/offline history to keep (default 90, pruned daily). |
| `Bamf:Backup:CopyTo` | A folder each nightly backup is copied to as well, a NAS share say (default none). One saved in **Settings → System** replaces it. See [Backups](#backups). |
| `Bamf:ThemesPath` | The themes folder, relative to the exe (default `themes`; `/data/themes` in Docker and the add-on). See [Adding and removing themes](#adding-and-removing-themes). |
| `Bamf:AutoDownloadOui` | Download the IEEE vendor registry in the background, and fetch it again when it is over 30 days old (default true). The **Refresh now** button in Settings works either way. |
| `Bamf:UpdateCheck` | Check GitHub daily for a newer release and show a badge (default **false**). Read-only — never downloads or installs. Header toggle overrides this. |
| `Bamf:UpdateRepo` | Repository the update check reads. Change it if you run a fork. |
| `Bamf:ActiveArpScan` | Use raw ARP scanning via Npcap/libpcap when available; falls back to ping sweep otherwise. |
| `Bamf:ScanIntervalSeconds` | Seconds between scans. |
| `Bamf:AutoIgnoreRandomizedMacs` | Auto-ignore new hosts with randomized MACs (default in shipped config: true). |
| `Bamf:HookToken` | A token for the inbound webhooks, sent as `X-BAMF-Token` or `?token=`. With a `Password` set, it stands in for the password on those endpoints; without one, they're as open as the dashboard (default empty). One made in **Settings → System** replaces it. |
| `Bamf:RouterImport` | Read device names from your router every hour: `Kind` (`openwrt`, `opnsense`, `pfsense` or `unifi`), `Url`, and the credentials that router needs. Off while `Kind` is empty. See [Names from your router](#names-from-your-router). |
| `Bamf:Remotes` | Other BAMF servers to show here, read-only: `[{"Name": "Cabin", "Url": "http://10.0.0.5:8840", "Password": ""}]`. A list saved in **Settings → System** replaces it. See [Other BAMF servers](#other-bamf-servers). |
| `Bamf:Mqtt:*` | Presence per device over MQTT: `Server` (set it to turn this on), `Port` (1883), `Tls`, `Username`, `Password`, `ClientId` (bamf), `TopicPrefix` (bamf), `Discovery` (true), `DiscoveryPrefix` (homeassistant). A broker saved in **Settings → System** replaces these, all but `ClientId` and `DiscoveryPrefix`. See [MQTT](#mqtt-and-home-assistant). |
| `Bamf:TrafficMonitor` | With Npcap, watch the wire receive-only: bytes in and out per device, and every DHCP and DNS server in use, alerting on new ones (default true). Also in Settings → Scanning. See [Traffic, DHCP and DNS](#traffic-dhcp-and-dns). |
| `Bamf:LatencyProbe` | After each scan, ping every online device on the networks it covered and keep the round-trip time (default true). Also in Settings → Scanning, which wins once changed there. See [Latency and uptime](#latency-and-uptime). |
| `Bamf:WanWatch` | `true` watches the internet connection: a ping a minute to your router and to `Bamf:WanTarget` (default false). Also in Settings → Internet, which wins once changed there. See [Internet watch](#internet-watch). |
| `Bamf:WanTarget` | Which address the internet watch pings (default `8.8.8.8`). |
| `Bamf:WanSlow` | What the internet watch calls slow: `auto` (default: four times the usual ping, at least 100 ms more), `off`, or a limit in ms. Also in Settings → Internet. |
| `Bamf:WanIntervalSeconds` | How often it pings, 20 to 3600 (default 60). Also in Settings → Internet, which wins once changed there. |
| `Bamf:HolidaySpirit` | `true` puts every dashboard in a season's theme by date: Halloween through October, Thanksgiving for the week of the holiday, Christmas from December 1st to 25th, and New Year to January 2nd (default false). Also in Settings → Appearance, which wins once changed there. See [Holiday Spirit](#holiday-spirit). |
| `Bamf:WebhookUrl` | Optional starting value for the notification webhook — the dashboard's **Settings → Alerts** saves over it. POSTs when a new host appears. Discord webhook URLs get rich embeds automatically (amber alert cards with MAC/IP/vendor/network); other endpoints get generic JSON with a `content` field. Use **Test** under Settings → Alerts to verify. |
| `Bamf:Password` | Optional. If set, BAMF asks for it: a browser on a sign-in page, anything else with HTTP Basic auth (any username). One set in **Settings → Security** replaces it. See [Signing in](#signing-in). |
| `Bamf:ViewerPassword` | Optional, with a main password: a second password that opens the same dashboard to look at but not change. One set in Settings replaces it. See [A view-only password](#a-view-only-password). |
| `Bamf:ResetPassword` | `true` clears the passwords set in Settings, once, at the next start: for a forgotten password. Switch it off again after. See [A forgotten password](#a-forgotten-password) (default false). |
| `Bamf:DatabasePath` | SQLite file, relative to the exe. |

## Active ARP scanning (optional, recommended)

With `ActiveArpScan` enabled (default in shipped config), BAMF sends raw ARP
requests to every address instead of relying on ping - catching devices whose
firewalls drop ICMP. This needs a packet-capture driver:

- **Windows** — install the free **Npcap** from https://npcap.com (defaults are
  fine), then restart the BAMF service.
- **Linux** — install `libpcap` (`linux/install.sh` does this for you) and make
  sure the service can open raw sockets; the shipped systemd unit grants
  `CAP_NET_RAW`/`CAP_NET_ADMIN`.
- **macOS** — not used yet. On the Mac mini it was tried on, BAMF fell back to the ping sweep, which finds the same
  devices a little less quickly; nothing needs installing.

There's also a toggle in the Settings tab (**Scanning → Active ARP
scanning**) - flip it anytime and the new mode applies from the next scan
cycle. The dashboard toggle is stored in the database and overrides the
`ActiveArpScan` value in appsettings.json.

The "Last scan" card shows which mode ran (`active ARP` or `ping sweep`), and
each network tab's tooltip shows its mode. If the capture driver is missing or
a raw scan fails, BAMF logs a warning and automatically falls back to ping
sweep - nothing breaks.

Windows note: if you chose "Restrict Npcap driver's access to Administrators only"
during install, the service account needs admin rights - either reinstall Npcap
without that option, or run the service as LocalSystem (recreate it without the
`obj=` argument).

## Update check (optional, off by default)

BAMF can check GitHub once a day for a newer release and show an **update
1.4.0** badge in the header, linking to the release page.

It is **off by default and opt-in**, because BAMF often runs on isolated
networks and this is the only outbound call it would make that you didn't ask
for. Turn it on in the Settings tab (**System → Check GitHub daily for a
newer release**), or with `Bamf:UpdateCheck` in `appsettings.json` — the
dashboard value is stored in the database and overrides the config value, same
as the other settings in that tab.

What it does and doesn't do:

- Reads `https://api.github.com/repos/<repo>/releases/latest` at most once every
  24 hours, plus immediately when you switch it on.
- Compares the release tag with the running version and shows a badge if it's
  newer. **Nothing is downloaded and nothing is installed** — updating stays a
  deliberate act.
- Fails silently. No internet, GitHub down, rate limited, private repo: it logs
  at debug level and scanning carries on untouched.
- `Bamf:UpdateRepo` points it somewhere else if you run a fork.

The state is in `/api/hosts` under `update`, so scripts can see it too:

```json
"update": { "enabled": true, "available": true, "latest": "1.4.0",
            "url": "https://github.com/.../releases/tag/v1.4.0",
            "checkedUtc": "2026-08-11T03:46:00Z" }
```

Note: a **private** repository returns 404 to an unauthenticated request, so
the check quietly finds nothing until the repository is public.

## What BAMF talks to

Everything BAMF initiates on its own, and how it's protected:

**On the internet**, only these, and each is optional:

| Connection | Protection | When |
|---|---|---|
| IEEE vendor registry (`standards-oui.ieee.org`) | **HTTPS** | First run, again when the saved copy is over 30 days old, and when you press **Refresh now**; a failed download is tried again after 1, 5, 15 and 60 minutes, then daily while it keeps failing. None of it automatic if `AutoDownloadOui` is false |
| GitHub update check (`api.github.com`) | **HTTPS** | Daily, only if you enable the update check |
| Your public address (`api.ipify.org`, or `checkip.amazonaws.com`) and GreyNoise (`api.greynoise.io`) | **HTTPS** | Daily, only if you switch on the GreyNoise check. What they learn is your public address |
| One address on the internet (`8.8.8.8` by default) | **an echo request, nothing else** | A ping a minute, only if you switch on the internet watch. Nothing about your network goes with it |
| Cloudflare's speed test (`speed.cloudflare.com`) | **HTTPS** | Only when you press Run now, or on the schedule you choose: daily or every six hours. About 125 MB of test data each time. Cloudflare sees your public address, as any website does, and says it back in its answer, which BAMF shows as your public address |
| Cloudflare, for your public address (`speed.cloudflare.com`) | **HTTPS** | Only when you press **Look it up** (or **Check now**) on the Network services card. One request for a file of no bytes. Cloudflare sees your public address, as any website does, and says it back |
| A monitoring service you name (Healthchecks.io, Uptime Kuma, anything that takes a visit) | **whatever scheme your address uses** | Every few minutes, only if you switch on the heartbeat. A plain request to the address you gave, with nothing about your network in it |
| Cloudflare, for a change of public address (`speed.cloudflare.com`) | **HTTPS** | Every 15 minutes by default (you can choose 30 minutes, 1 hour, 6, 12 or 24 hours), only if you switch on **Alert when your public IP address changes**. One request for a file of no bytes. Cloudflare sees your public address, as any website does |
| Your DNS server, asked about `dns.google`, `one.one.one.one` and `dns.quad9.net` and one name that doesn't exist | **plain DNS (UDP 53)**, to the server this machine is set to use, which is usually your router and passes it on | Every hour, only if you switch on the DNS watch. Nothing about your network is in the question |
| Your DNS server, asked for `dns.google` | **plain DNS (UDP 53)** | Once a reading, with the internet watch on and **Internet quality alerts** on, to time a lookup |
| Firewalla MSP (`<your domain>.firewalla.net`, or `firewalla.net`) | **HTTPS**, and only Firewalla's own addresses | Every one, five or fifteen minutes (your choice), only if you add a Firewalla under **Firewalls** and switch it on. A read-only request for its device list and, with security alarms on, its alarms of the last day, with your token in a header. Firewalla sees BAMF's public address and the token you gave it |
| Your Pi-hole or AdGuard Home (the address you typed, on your own network) | **HTTP or HTTPS**, as you typed it | Every five minutes, only if you switch on **Read a Pi-hole, AdGuard Home or NextDNS**: a login (Pi-hole) and three or four small read-only requests for its totals, busiest clients and most-blocked names. Nothing leaves your network |
| NextDNS (`api.nextdns.io`) | **HTTPS**, certificate always checked | Every five minutes, only if you choose **NextDNS** in that same setting and switch it on. Three read-only requests (totals, devices, the newest blocked lookups of the last day), then one more per device for its own blocked total (at most 30), carrying your API key and profile ID; with **Name the devices behind your router** on, also up to ten more pages of the day's blocked lookups. Nothing about your network is sent |
| Cloudflare, then your own update URL (`speed.cloudflare.com`, then whatever you saved) | **HTTPS** (or HTTP, if that is what you typed) | Every 15 minutes, only if you switch on **Dynamic DNS update**: one request to Cloudflare for a file of no bytes, to learn this network's public address, and, when it isn't the one last updated, one request to the URL you saved, with the address filled in. Your provider sees this network's public address and the name you update |
| A time server (the one you name, else one your DHCP hands out, else `pool.ntp.org`) | **plain SNTP (UDP 123)**: a 48-byte request, a 48-byte answer | Every six hours, only if you switch on the **Clock check**, and when you press Check now. The server sees this machine's public address, as any server does, and nothing else |
| Your webhook | **whatever scheme your URL uses** | When a new host appears, a watched host changes state, or an alert fires |
| Your mail server | **TLS (STARTTLS) unless you chose not encrypted** | When an alert fires, only for an email destination you added. The alert's title and text go in the mail |

**On your own network:**

| Connection | Protection | When |
|---|---|---|
| Scanning: ARP, ICMP, UDP probes, NetBIOS (137), Wake-on-LAN (9), port checks | none — these protocols have none | Every scan / on demand |
| One IPv6 ping to the all-nodes address on each scanned network | none | Every five minutes, with the IPv6 watch on |
| A UPnP search (SSDP multicast) for an internet gateway | none | The health check, and daily with the port watch |
| Reading devices' HTTPS certificates | TLS, trusting whatever is shown, because it's reading the certificate rather than relying on it | Daily with the certificate watch, and the health check |
| Your pfSense firewall (the address you typed, on your own network) | **HTTP or HTTPS**, as you typed it; the certificate isn't checked unless you tick it, since firewalls are usually self-signed | Every minute, only if you add it under **Firewalls**, switch it on and switch on **Devices on other networks**: one read-only request for its ARP table, with your API key in a header. After a failure it waits five minutes, and fifteen when the key is refused. Nothing leaves your network |
| Your OPNsense firewall (the address you typed, on your own network) | **HTTP or HTTPS**, as you typed it; the certificate isn't checked unless you tick it, since firewalls are usually self-signed | Every minute, only if you add it under **Firewalls**, switch it on and switch on **Devices on other networks** or **Gateway events**: read-only requests for its ARP table, its gateways and its intrusion detection alerts. Nothing leaves your network |
| Your router, for device names | **HTTPS** if your `Url` uses it; the router's certificate isn't checked unless `VerifyCertificate` is true, since routers are usually self-signed | Hourly, only if `RouterImport` is set up |
| Your MQTT broker, and other BAMF servers | whatever you configured | Only if set up |

Everywhere else, certificate validation is left at the .NET default: a bad
or expired certificate fails the request. The two exceptions are the ones in
the table, and both are on your own network.

The dashboard itself has **no external dependencies** — fonts are served
locally, and there are no CDN scripts, analytics, or tracking of any kind.

Two things worth knowing:

- **An `http://` webhook sends device names, MACs and IPs in plaintext.** BAMF
  logs a warning at startup if yours is one. Discord and most services offer
  HTTPS endpoints - use them.
- **A password over plain HTTP can be read on the wire.** Signing in sends it
  once, and a script using HTTP Basic auth sends it with every request, readable
  to anyone who can see traffic on that segment. Fine on a trusted LAN; see
  below if not.

### Serving the dashboard over HTTPS

HTTPS encrypts the connection, so the password and everything on the page
can't be read by anyone watching the network. On a home network it matters
most once a password is set.

**The quick way:** **Settings → Security → HTTPS → Make a certificate and turn
HTTPS on**. BAMF makes a certificate of its own for this machine, covering its
name, `name.local`, `localhost` and its addresses. From its next start, it also
serves the dashboard at `https://<server>:8843`. The card says how to restart
BAMF for however it's installed. Plain HTTP stays on beside it, so scripts,
Home Assistant and other BAMF servers carry on unchanged.

- **Browsers warn once.** Nothing vouches for a certificate BAMF made itself,
  so each browser shows a warning the first time, until you tell it to go on
  (usually **Advanced → Continue**). The card shows the certificate's SHA-256
  fingerprint, to check against the one in the warning. To stop the warning
  on a device altogether, **Download certificate** and install it there as
  trusted.
- **The port** is `Bamf:HttpsPort`, 8843 unless you change it. Let it through
  the firewall if the machine has one. In Docker, publish it too
  (`-p 8843:8843`) unless the container uses host networking. The Home
  Assistant add-on already does.
- **If it can't start** (the port is taken, or the certificate can't be read),
  BAMF starts on plain HTTP anyway, and the card says why.
- **New certificate** replaces it at the next start. A device that trusted
  the old one will warn again. The certificate lasts 825 days, the longest
  Apple's devices accept. The [certificate watch](#certificate-watch) sends an
  alert 14 days and 3 days before it runs out, and the card says so too.
- **Turn off** removes it, and HTTPS stops at the next start.
- It's a file, `bamf-https.pfx`, beside the database, not in it. An update
  leaves it alone. A backup doesn't carry it, so after restoring onto a new
  machine, make a new one there.

**With a certificate of your own**, point `Urls` at an `https://` address and
give Kestrel the certificate. BAMF then leaves HTTPS to the file, and the card
says so. With a PFX, in `appsettings.json`:

```json
{
  "Urls": "https://0.0.0.0:8843",
  "Kestrel": {
    "Certificates": {
      "Default": { "Path": "bamf.pfx", "Password": "your-pfx-password" }
    }
  }
}
```

To make a self-signed one by hand instead of from Settings:

```powershell
# Windows - creates the cert and exports it next to the exe
$c = New-SelfSignedCertificate -DnsName "bamf.lan","192.168.1.10" -CertStoreLocation Cert:\LocalMachine\My
$p = ConvertTo-SecureString "your-pfx-password" -AsPlainText -Force
Export-PfxCertificate -Cert $c -FilePath C:\BAMF\bamf.pfx -Password $p
```

```bash
# Linux
openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
  -subj "/CN=bamf.lan" -keyout /tmp/k.pem -out /tmp/c.pem
openssl pkcs12 -export -out /opt/bamf/bamf.pfx -inkey /tmp/k.pem -in /tmp/c.pem \
  -passout pass:your-pfx-password
```

Then restart the service and use `https://<server>:8843`. Remember to open the
new port and, if you had one, close the old 8840 rule.

## Vendor names

On first run BAMF downloads the full IEEE vendor registry automatically in the
background (set `AutoDownloadOui` to false to stay offline) and saves it as
`oui.csv` **in the same folder as the database**: next to the exe on a Windows or
Linux install, and in `/data` in a container, so a new container keeps it. A copy an
older BAMF left next to the exe is moved there the first time. Until the download
completes, a small built-in table covers common vendors; full names fill in on the
next scan. You can also place `oui.csv` there manually
(https://standards-oui.ieee.org/oui/oui.csv).

A download that fails (a connection reset, a server that is down) is tried again after
a minute, five, fifteen and sixty, then once a day while it keeps failing, with no restart
needed. A registry more than 30 days old is fetched again. A new file is read back before it
replaces the old one, so a failed or broken download never costs you a good list.
**Settings → System → Vendor names** shows how many vendors BAMF has, when they were fetched
and why the last try failed, and **Refresh now** fetches the list at once (also when
`AutoDownloadOui` is false, since pressing it is your own request). `GET /api/oui` has the
same status, and `POST /api/oui/refresh` fetches now (409 if one is already running, 429
within ten seconds of the last).

## Mobile

Under ~700px wide the device table reflows into a card layout — one card per
device with labeled fields — so it's usable one-handed on a phone without
horizontal scrolling. The who's-home board and everything else adapt too:

- A device's **⋯** menu and its "+N" address list open as a sheet from the
  bottom of the screen, where a thumb already is, with a dimmed page behind it.
  Tap outside the sheet to close it.
- Dialogs (add a switch, plug into, scan ports, and the rest) are full width
  and rise from the bottom, with their fields stacked under their labels.
- The four stat cards sit two by two, so the device list starts on the first
  screen. Activity rows put the name and what happened on one line and the
  address, network and time underneath.
- Buttons in the cards and the map tools are finger sized, and the page
  respects the phone's safe areas (notch, home bar).

### On the home screen

Add BAMF to a phone's home screen and it gets the BAMF star for an icon and
opens in a window of its own, without the address bar. The status bar takes
the colour of the theme you're using.

- **iPhone and iPad:** in Safari, **Share → Add to Home Screen**.
- **Android:** in Chrome, **⋮ → Add to Home screen** (or **Install app**).
- **A computer:** Chrome and Edge show an install button in the address bar.

Chrome and Edge only install it as an app over HTTPS (see
[Serving the dashboard over HTTPS](#serving-the-dashboard-over-https)); over
plain `http://` they add a shortcut that opens in an ordinary tab. Safari
opens it in its own window either way. With a password set, it asks for it
the first time, and stays signed in like any browser. A link with a `#tab` in
it opens straight on that tab — see [Linking to a tab](#linking-to-a-tab).

## Notes

Everything else you can do with a device is in its **⋯** menu. It opens with the
device's name and address, then four buttons for what is done most: **Note**,
**Snooze**, **Known** and **Ignore** (and **Wake** for one that is offline). Each
shows its state, so you can read it without opening anything: a lit button means
it is on, a note's button says Edit note, and Snooze says until when. Under them
the rest is folded into groups that open in place, one at a time:
**Details** (tags, type, map icon, link), **Wiring** (what it's plugged into,
finding its port, its network cards, gateway, making it a switch or router) and
**Tools** (identify it, scan its ports, ping, trace, show it in 3D). **Off hours**
is a line of its own, with its hours beside it, and **Forget this device**
sits apart at the bottom of an offline one's menu. A device recorded as a switch,
router, access point or hypervisor also gets a group of its own, such as
**This switch**, with its ports, traffic counters and settings.

On a phone the same menu is a sheet from the bottom of the screen, with bigger
buttons. Escape, or a tap outside it, closes it.

Each device row has a **History** button opening a panel with its online/offline
session timeline. If the device has ever changed address, the panel also lists
every IP it has held and when each period began and ended — the current one
first — which is what you want when a DHCP pool is running dry or two devices
are fighting over a static address. Devices that have only ever had one address
show no list; a "same address since first seen" line would just be noise.
History before this feature existed is not reconstructed: a device that
predates it starts with the address it had at the time, dated from first seen.
Notes are separate: **Add note…** / **Edit note…** in the ⋯
menu opens a small dialog with free text for remembering what a device is
("garage ESP32 sensor", "kids' iPad, bedtime 9pm"). Ctrl+Enter saves, Escape
cancels, and **Clear** removes the note.

A 📝 appears next to the name when a note exists (hover to preview), and notes
are included in search. Like custom names, notes are bound to the MAC and
survive IP changes.

### The device panel

Everything about a device in one place, beside the list instead of in the ⋯ menu and a dozen separate dialogs. Under **Settings →
Appearance → Device panel** (off by default, kept in this browser like the row density; off, the rows are exactly as they were).

With it on, click a device row anywhere that isn't already a control (the name, the address link, a chip, the ⋯ menu and the
tick box keep doing what they did), or press the **›** button at the end of the row (the one way in the keyboard can reach: Tab to it, then Enter; pressed again it closes the panel), and a panel opens on the right; on a phone it fills the screen. The ‹ › buttons step
through the devices in the list, the selected row is marked, **Esc** closes it, and it follows the ten-second refresh without
disturbing a box you are typing in. It opens from the Devices list; other views hide it.

- **At the top:** the name (click it to rename; Enter or leaving the box saves, Esc puts it back), whether it is up and where,
  known, range and network, and the everyday buttons: **Known**, **Ignore**, **Snooze**, **Watch** and, for a device that is
  down, **Wake**.
- **Overview:** every address and MAC (a device with combined network cards lists each card), vendor, type, range, first and
  last seen, uptime and latency.
- **About it:** **tags** (× removes one, type in the box and press Enter to add one) and the **note** (saved when you leave the
  box) are edited right there; **HW specs** show their summary when that is on.
- **Network:** where it is plugged in, whether it is a gateway, its network cards, Wi-Fi, open ports and traffic.
- **Alerts and schedule:** its snooze and its off hours.
- **History:** the 24-hour strip and the timeline, with **Open the full history** for the rest.
- **Tools:** identify, ping, trace route, HTTP check and Show in 3D.

Name, tags and note save as you leave them. The rest, such as type, wiring, gateway, network cards, snooze, off hours and HW
specs, open the dialog they always did, from the section they belong to. A view-only login sees all of it and can change none of
it, and a device on another BAMF is shown but not changed. Nothing here adds an endpoint; it uses the ones the list and the
dialogs already do.

### Device HW specs

BAMF can also be the place you keep what you know about a device that the network can't tell it.
Switch on **Device HW specs** under **Settings → System** (it is off by default) and each device gets a **HW specs**
button in its ⋯ menu, and **Add HW specs…** / **Edit HW specs…** in the Map's right-click menu. The dialog holds:

- **Make, model, serial number and firmware.**
- **Purchased**, **Bought from** and **Warranty until**. The warranty field says how far off the date is ("Ends in 20 days",
  "Ended 30 days ago"); the whole of the last day counts.
- **Power draw** in watts.
- **Address**: static (set on the device), reserved (a DHCP reservation in your router) or dynamic. It is a note of what you set up; BAMF
  doesn't check it and doesn't change anything on your network.
- **Your own rows**, up to 20 a device, each a label and a value, for anything else: a GPU, an asset tag, a rack slot, a licence key's
  last four digits. Two rows can't share a label.

Everything is optional, and saving with everything empty clears it. A device that has details gets a 📋 beside its name, with a
summary when you hover. **Search finds devices by any of it**: the serial number, the model, a row's label or its value, and
`*` and `?` work as in any search. Details are kept with the device, so they follow it across address changes, and they are deleted
with it when you delete it permanently. Combining a device's network cards doesn't move them: put them on the device you keep.

**Export.** Under the switch in Settings, **Download the devices with details** saves a CSV with one row a device (name, address, MAC,
network, online, the fields above, its tags and note, when the details were saved) and a column for every label you used in your own
rows. **Download every device, to fill in** includes the devices that have nothing yet, to fill in in a spreadsheet. A cell that begins
with `=`, `+`, `-` or `@` gets a quote in front so a spreadsheet shows it as text instead of running it.

Switching it off takes the button, the 📋, the search and the export away, and keeps what you saved. Details are in BAMF's database,
so the nightly backup and **Backups** cover them. **Anyone who can open the dashboard can read them, the view-only password included**
(it can read, not change), so don't keep passwords there.

## Fun extras

- **24h sparkline** - each row shows a tiny bar strip of the host's online/offline
  pattern over the last day, built from event history.
- **Who's home board** - a tab showing your watched devices as presence tiles
  (green = home/online, grey = away/offline). Great for people-devices. Pick a
  tag instead to show one group of devices at a time.
- **Latency and uptime** - a Latency column with each device's round-trip time,
  a 24-hour latency chart in its History panel, and its uptime over the last 7
  and 30 days. See [Latency and uptime](#latency-and-uptime).
- **New tab** - every device first seen in the last 7 days (or as many as you
  set) that you haven't marked known yet, so a weekly check
  takes ten seconds.
- **Bandwidth per device** - with Npcap, bytes in and out per device: a Traffic
  column and a Top talkers card. See [Traffic, DHCP and DNS](#traffic-dhcp-and-dns).
- **DHCP and DNS watch** - an alert when a second DHCP server appears, or a
  device starts asking a DNS server it never used before.
- **Alert rules and quiet hours** - "kids' devices online after 10 pm", "the
  NAS offline for more than 15 minutes"; and quiet hours that hold every alert
  for one summary in the morning. See [Alert rules](#alert-rules-and-quiet-hours).
- **Port history and change alerts** - every port ever found open on a device
  is remembered, and a port that opens later is an alert. Optionally, a daily
  scan of every known device. See [Port history](#port-history-and-change-alerts).
- **A timeline per device** - first seen, every online and offline, each
  address move, ports opening and closing, and every alert that named it, in
  one list in the History panel.
- **Prometheus metrics** at `/metrics` - devices, presence, latency, uptime
  and traffic, for Grafana. See [Prometheus](#prometheus-metrics).
- **Inbound webhooks** - `POST /api/hooks/scan` and `/api/hooks/wake/{mac}`,
  so Home Assistant or a script can ask for a scan or wake a machine. See
  [Inbound webhooks](#inbound-webhooks).
- **Other BAMF servers** - watch another site's BAMF, read-only, under its own
  network tabs. See [Other BAMF servers](#other-bamf-servers).
- **Bandwidth history** - bytes per device per hour, kept for the retention
  window, so the History panel shows the week and reports say who used the most.
- **Scheduled reports** - a daily, weekly or monthly summary to your webhook:
  what's new, what went away, the flakiest, the longest offline, and over a
  month how the internet held up. See [Scheduled reports](#scheduled-reports).
- **Export and import the layout** - everything you recorded as one JSON file,
  keyed by MAC, for backup or a move to a new server. See
  [Export and import the layout](#export-and-import-the-layout).
- **Back up the database** - the whole thing as one file, from Settings, while
  BAMF keeps running, and put one back the same way. See
  [Back up the database](#back-up-the-database).
- **Home Assistant** - presence per device over MQTT, with discovery, so
  automations can fire when someone gets home. See [MQTT](#mqtt-and-home-assistant).
- **Tags** - group devices as "kids", "IoT", "work" or whatever fits, then
  filter the list and the Map by tag. See [Tags](#tags).
- **44 themes** - click the theme button for a picker, grouped into colours,
  animated and holidays: Dark, Light, Terminal, Amber CRT, Synthwave, Commodore
  64, Game Boy, Nord, Dracula, Solarized (dark + light), Gruvbox, High Contrast,
  Matrix, Blueprint, Hacker Red, Cotton Candy, Thunderstorm, Hotdog Stand,
  Steampunk, Waterworks, Aquarium, Goat, Goat Night, City Lights,
  Constellation, Claw Machine (dark + dusk), Laser Show, RGB, Data Centre, Power
  Plant, Departures, Factory (day + night shift), Spring, Summer, Winter,
  Woodlands, Harbour, Ant Farm, Model Railway, New Year and Thanksgiving. See [Theme](#theme).
  All but Dark, Light and High Contrast are folders you can add and remove, and
  the [theme gallery](../themes/README.md) shows them all.
  CRT themes get scanlines; each pick triggers a BAMF! splat. Choice persists.
  There are also two seasonal themes you won't find in the list. They unlock the
  way a friendly program would: just tell it its name. (On a phone, the logo is
  listening.) With reduced motion turned on in your system settings, their
  decorations stay still.

## Fonts and offline use

The dashboard's fonts — Space Grotesk and IBM Plex Mono — are **served from the
BAMF machine**, not a CDN. `wwwroot/fonts.css` plus `wwwroot/fonts/*.woff2`
(Latin subset, ~110 KB total) ship with the app.

That matters for where BAMF actually runs: monitoring boxes frequently sit on
segments with no internet, and a CDN font link would leave the dashboard
rendering in fallback fonts there. It also means loading the dashboard never
reports the viewer's IP to a third party — worth knowing if you run this
somewhere with privacy obligations.

Both fonts are licensed under the **SIL Open Font License 1.1**, which permits
redistribution, including commercially. To refresh or add scripts beyond Latin,
regenerate the files from Google Fonts and update `fonts.css`.

The dashboard has no other external dependencies: no CDN scripts, no analytics,
no outbound calls at all. The only network traffic BAMF originates is scanning
your subnets and, if configured, the vendor-registry download and your webhook.

## Theme

The ◑ button in the header opens the theme menu: Dark, Light, Terminal, Amber
CRT, Synthwave, Commodore 64, Game Boy, Nord, Dracula, Solarized, Solar Light,
Gruvbox, High Contrast, Matrix, Blueprint, Hacker Red, Cotton Candy,
Thunderstorm, Hotdog Stand, Steampunk, Waterworks, Aquarium, Goat, Goat Night,
City Lights, Constellation, Claw Machine, Claw Machine Dusk, Laser Show, RGB,
Data Centre, Power Plant, Departures, Factory, Factory Night Shift, Spring,
Summer, Winter, Woodlands, Harbour, Ant Farm, Model Railway, New Year and
Thanksgiving. Your choice is remembered in your browser.

The menu is grouped: **Colours** for the schemes where nothing much moves —
including Synthwave, Hacker Red and Cotton Candy, which are colour schemes
with a flourish rather than scenes — **Animated** for the ones with something
going on behind the dashboard, **Holidays** for the seasonal ones Holiday
Spirit uses, and **More** for themes you've added that don't say what kind
they are.

The menu offers the themes that are installed, and you choose which: see
[Adding and removing themes](#adding-and-removing-themes). The
[theme gallery](../themes/README.md) has a picture of every one.

Some themes have a little life in them:

- **Matrix**: digital rain falls behind the page, faint behind the panels so
  everything stays readable. Now and then a column spells out one of your
  devices' names or addresses. A new device nobody has marked known brings
  **an Agent** (see [Intruders](#intruders)); once it's known its name drops
  down the screen in white. The numbers decode when they change, and a row glitches when its
  device goes offline or changes address. On the Map, data flows along the
  cables you've recorded. Switching to Matrix plays a short intro, and every
  so often a white rabbit hops along the bottom. Follow it.
- **Terminal**: Battlezone. The green vector world of the 1980 arcade tank
  game lies behind the page, dimmed so the page stays readable: a ring of
  mountains with the volcano spitting lava and the crescent moon, turning
  slowly as you look around. Wireframe tanks prowl the plain, one for each
  unknown device (up to four), and a saucer drifts over now and then. A radar
  sweeps in the header with your score beside it. A finished scan fires a shell
  at the nearest tank, and a hit scores 1000. A new device nobody has marked
  known is traced and **quarantined** (see [Intruders](#intruders)); once it's
  known, **TARGET CLEARED**, and it rolls out onto the plain as a tank of its
  own. A device going offline cracks the glass, as taking a hit did in the
  arcade. Also a blinking block cursor.
- **Synthwave**: a neon grid rolling toward a striped sunset.
- **Amber CRT**: rounded glass at the edges, and a gentle phosphor flicker.
- **Blueprint**: drawn on grid paper.
- **Hacker Red**: the header glitches now and then.
- **Cotton Candy**: a few bubbles drift up.
- **Waterworks**: pipes, valves and water. A steel main runs under the
  header with water shimmering through it, and steel pipes line the sides.
  The counts sit in water-meter windows that roll when they change, and the
  next-scan bar is a glass sight tube filling with water. A tank in the header
  shows how much of your network is up, against the most seen online this
  session, with a ripple on top when everything's on. Water pulses along the
  Map's pipes to each device and stands still to one that's offline, and the
  Map fills from the bottom when you open it. A finished scan surges the
  water. A new device nobody has marked known is **a leak**, its section of
  pipe locked out (see [Intruders](#intruders)); once it's known a valve spins
  open and hangs a name tag. A device going
  offline springs a leak on its row, and watched devices carry a red shut-off
  valve that closes when they drop. Unknown devices get an inspection tag.
  Rows ripple when you point at them, the search box is a drain port, and
  rows get a wash as you type. With sound on (the 🔊 button beside the theme
  button, off until you click it) the drips plop, a leak sounds the pressure
  alarm, a new device's valve squeaks open, a device going offline leaks with a patter of drops, and a
  finished scan surges through the mains. A pipe bursting cracks and then
  hisses, and a relief valve lets off with a pssht. Behind the page, a whole
  plant: glass-lined mains with water running through them, up both sides,
  along the floor, across the top and through a manifold on the right, with
  tees at every junction and flanges along every run. Valves of every kind
  sit along the pipes: red gate wheels, ball valves with a lever, a yellow
  butterfly valve, a check valve and spring-loaded relief valves. Four
  pressure gauges read how much of your network is up, a pump hums on the
  floor main, and open pipe ends pour into the reservoir along the bottom.
  A few joints drip all the time and a seal mists. A scan turns the valve
  wheels, spikes the gauges and lifts every relief valve. Every half a minute
  or so a pipe bursts under high pressure: water jets out of the split, the
  pipes shudder, the nearest gauge slams into the red, and the nearest wheel
  spins shut on it. The main under the header carries valves of its own, and
  now and then it bursts too, spraying down over the page. A device going
  offline bursts a pipe, shuts a ball valve for a moment and spurts water
  out of its row. On the Map, the thin "on this network" lines are copper
  pipe.
- **Aquarium**: fish, bubbles, swaying weed and gravel behind the glass, with
  light rays drifting through, and now and then a shark cruising past. An
  octopus drifts through the tank with its arms curling, a crab sidles along
  the bottom of the screen with its claws working, and a scuba diver swims
  slowly across, finning, breathing out a few bubbles as he goes. A sea turtle
  glides past now and then, and jellyfish drift up through the water, pulsing.
  Along the bottom is **the seabed**: an anchor on its chain, a treasure
  chest, coral and anemones, a sea star, a clam, and **a sunken pirate ship**
  settled in the sand, its colours still flying and a moray eel living in one
  of its portholes. The seabed is solid and the page gets that much more room
  at the bottom, so the last rows scroll clear of it; the crab walks along it
  and the diver swims in front of the page. A new device nobody has marked
  known is **a shark** (see [Intruders](#intruders)); once it's known it swims
  in as a fish carrying its name. A finished scan sends up a column of bubbles and **pops
  the treasure chest open**, gold and all, a device going offline sinks for a
  moment and **brings the eel out of the wreck** to look, and one coming back
  **opens the clam** to show its pearl. Watched devices have a pet fish that swims
  beside their name and floats still when they're down. On the Map, bubbles
  drift up the pipes and a shell marks unknown devices. With sound on, the
  bubbles burble as they rise, a shark arrives in a flurry of them, and
  the pump hums quietly in the background; it stops in a background tab.
- **Goat**: an alpine pasture behind the page, with snowy mountains, pines,
  drifting clouds and a goat keeping watch from a crag, under a barn-red
  header. A herd lives along the meadow at the bottom of the page, and every
  goat has a mind of its own: it wanders, grazes, pronks and bleats. Now and
  then two of them square up, rear and butt heads (**BONK!**), and one leaps
  across the tops of the stats cards and takes a bite out of one. The bite
  grows back. The next-scan bar is grass being eaten, a goat munches beside
  the search box as you type, and one peeks over a stats card when you point
  at it. A new device nobody has marked known is **a wolf** (see
  [Intruders](#intruders)); once it's known it arrives as a kid goat pronking
  with its name. A finished scan gets a bleat, an offline device's row gets headbutted, watched devices
  wear a goat bell that rings while they're up, and when everything's online
  the herd celebrates. On the Map, cables are rope and a goat stands on the
  router, king of the hill.
  The goats can baaah out loud, too. The 🔊 button that appears beside the
  theme button in this theme turns their bleats on. They're made in the
  browser, with no audio files, and they're off until you click it. The choice
  is remembered in your browser. Idle bleats are kept to one every eight seconds
  or so, while new devices, scans, headbutts and the celebration always get
  theirs.
- **Thunderstorm**: rain falls behind the page, in gusts that swing its angle,
  with clouds drifting along the top and splashes along the bottom. Every 20 to
  60 seconds a forked bolt of lightning cracks across the sky, which brightens
  softly, and the header shakes with the thunder a moment later. It never
  flashes the whole screen. The storm follows your network: each device that
  goes offline makes it heavier and the lightning more frequent, and its row
  flickers like a power cut. As they come back, the storm eases. A new device
  nobody has marked known is **a stranger out in the storm**, struck by
  lightning (see [Intruders](#intruders)); once it's known a bolt goes off for
  it. On the Map, sparks run
  along your cables and offline devices drip.
  It can be heard, too. The 🔊 button that appears beside the theme button in
  this theme turns on rain, which gets heavier with the storm, and thunder
  after each strike: a sharp crack and a long rolling rumble when it's close,
  just a low far-off roll when it isn't. Like the goats, it's made in the
  browser with no audio files, off until you click it, and remembered in your
  browser. It goes quiet in a background tab.
- **Goat Night**: the Goat theme after dark. The same herd and the same
  jokes, on dark panels under a moonlit sky, with stars, a barn with a lit
  window and fireflies over the meadow. With sound on, crickets chirp between
  the bleats.
- **City Lights** (called Night Street before 1.46): a city block after dark.
  A skyline stands behind the page, and **windows go on and off all night**,
  the way a city does - someone home, someone to bed, the odd one flickering
  with a television - while the overall number lit follows how much of your
  network is up. **One tower stands over the rest**, running its windows as a
  colour wave, floor by floor, with lit bands at its crown and a red beacon on
  the mast; its lights are a show of their own and don't go out with the rest
  of the city. Street lamps pool light on the pavement: one always buzzes,
  and moths circle a couple of them. Cars go by along the road at the bottom.
  **An airliner crosses high up** with its wingtip lights and belly strobe,
  and **a helicopter comes over lower, sweeping a searchlight below it** - and
  it turns out to look whenever a device goes off the air. Both pass in front
  of the page, the way something overhead would. A new device nobody has
  marked known is **a car running with no lights**, chased and pulled over (see
  [Intruders](#intruders)); once it's known it arrives by taxi with its name on
  the roof sign. A finished scan brightens
  every lamp and the Map's wiring, and a device going offline puts a lamp out
  for a moment.
- **Constellation**: the night sky, with your network written in it. Every
  device is a star with its own place in the sky, and the stars are joined by
  faint constellation lines. Unknown devices shine red and offline ones dim.
  The moon's phase is how much of your network is up: full when everything is.
  Behind them are the Milky Way, nebulae, a slowly turning spiral galaxy and a
  ringed planet. Stars twinkle, a satellite blinks across now and then, and
  shooting stars streak by. A finished scan brings a meteor shower. A new device
  nobody has marked known is **a rogue comet** (see [Intruders](#intruders));
  once it's known it becomes a star of its own, with its name beside it for a
  moment. A device going offline collapses in a flash. On
  the Map, star dust twinkles along your cables.
- **Claw Machine**: the prize cabinet at the arcade. Marquee bulbs chase
  under the header, the counts glow in red LED windows like the credit
  display, the next-scan bar is a candy-striped timer, and the search box is
  the coin slot. Behind the glass there's a heap of plush prizes (bears,
  bunnies, ducks, cats, frogs, stars and capsules), a prize chute and neon
  tubes up the sides. The cabinet's own claw plays by itself every so often:
  it rides the rail, drops into the heap, grabs, and usually lets the prize
  slip on the way to the chute. When it does win, the chute flashes. The 🕹
  button in the header sends a claw down onto one of your devices' rows. It
  comes back up with the device's name on a tag and either carries it off to
  **WINNER!** or drops it with a **SO CLOSE!**. A new device nobody has marked
  known is a **TILT** and a mystery prize in the chute (see
  [Intruders](#intruders)); once it's known it's always a win: **NEW PRIZE!** A finished scan puts a coin in, races the marquee and sets
  the cabinet playing. A device going offline gets a **TRY AGAIN** stamp and
  drops its plush, and one coming back gets a **BONUS!** Watched devices
  carry a little bear that bobs while they run, and unknown devices are
  mystery capsules, in the list and on the Map, where bulbs chase along the
  cables. With sound on (the 🔊 button, off until you click it) you get the
  coin, the gantry motor, the clunk of the claw, a jingle for a win and a
  sad trombone for a miss.
- **Claw Machine Dusk**: the same cabinet after hours, for anyone who finds
  the arcade a bit much. Slate instead of purple, with dusty rose, teal and
  amber in place of the neon. The bulbs are dimmer and chase at half the
  speed, the counts glow soft amber, the neon tubes are turned down, and the
  prizes are faded pastels. Everything else plays the same, claw and 🕹
  button included.
- **Data Centre**: the room your network would live in if it were racked and
  patched. Six racks stand behind the page, each unit drawn out — servers with
  their drive bays, switches with banks of link lights, patch panels with their
  ports — under a cable tray with coloured bundles dropping into the rows, with
  fibre running between them that light chases along, a cooling unit whose fans
  turn, and a crash cart still logged in. Under the header a **hologram of your
  network** turns over its projector: a wireframe globe with a point for every
  device, packets arcing between them, and a HUD beside it counting the links
  over a trace of the core uplink. Light runs both ways along the cable tray,
  and a maintenance shuttle patrols the rail. Along the bottom is a **patch
  panel with a port for every device**, lit green when it's answering, amber
  when it's unknown and red when it's down, between an inlet temperature and
  power readout and a traffic scope; the header carries a **link panel**
  counting how many are up, with a light running along its edge. A finished scan
  lights the whole room for a moment, sends the fibre running and has the
  shuttle stop and sweep the racks with its laser. A new device nobody has
  marked known is **a breach**: the room goes to lockdown and its port is
  quarantined (see [Intruders](#intruders)); once it's known it slides in as a
  blade with its name on the faceplate. One that drops turns its port red and
  says its name, and the header's light and the HUD turn red. With sound on
  there's the hum of the room, a chirp as a port comes up and a lower one as it
  goes; it stops in a background tab.
- **Power Plant**: the dashboard as a generating station. Out of the window
  wall, the cooling towers steam, the stack's beacon blinks on top of the
  boiler house, and the line leaves the site on lattice pylons with current
  crawling along it. Inside, the gantry crane waits up in the roof, and down on
  the floor the boiler glows through its inspection door while the turbine set
  turns and drives its generator, with the step-up transformer at the end of
  the shaft. The hall's air is left dark, so the page reads over it. Along the bottom is **the control desk**: a
  **LOAD** gauge, an **OUTPUT** gauge, a busbar carrying **a breaker for every
  device** — closed and green while it answers, amber when it's unknown,
  tripped and red when it's down — and an annunciator panel of alarm tiles.
  The header carries the **grid frequency**, which sags from 60.00 Hz as
  devices drop off and goes red when a watched one trips. A finished scan is a
  load surge: the set runs up and **POLL RUNNING** lights. A trip stops the
  machines and lights **FEEDER TRIP**. A new device nobody has marked known is
  **an unauthorised load** whose breaker is locked out (see
  [Intruders](#intruders)). With sound on there's the hum of the
  hall, the clunk of a breaker closing or opening, and the two-tone klaxon on a
  trip; it stops in a background tab.
- **Departures**: the dashboard as an airport departures board. **Every
  device is a flight** - the vendor for the airline and the last part of its
  address for the number, so a Ubiquiti access point at `.1` is **UB 001** -
  and its status is spelled out on split-flap letters: **ON TIME** while it's
  up, **BOARDING** while it's up but not yet known, **DELAYED** when it has
  just gone quiet, and **CANCELLED** once it's been gone half an hour,
  blinking for a watched device. When a status changes, its tiles clatter
  round to the new word, left to right, the way a real board settles. A board
  in the header keeps the time on split-flap digits, with the totals on a wide
  screen. Behind the page the sun is down over the airfield: runway lights,
  approach lights running towards the threshold, the tower's beacon, the
  terminal lit, and every so often a plane rolling out and climbing away. A
  finished scan clacks every row on screen and sends a plane off. A new device
  nobody has marked known is **an unscheduled arrival** (see
  [Intruders](#intruders)); once it's known it flips onto the board from blank. Reduced motion changes the words
  without the clatter, with a plane waiting at the start of the runway.
- **Factory**: the dashboard as a shop floor. Lamps hang from a gantry across
  the roof, machines turn against the back wall, a welder throws sparks in the
  corner, and a conveyor runs along the bottom of the screen with crates on it,
  each stencilled with a device's name. A finished scan is a batch coming off
  the line: the belt speeds up, the press comes down and crates go out. A new
  device nobody has marked known is **a part that isn't on the manifest** (see
  [Intruders](#intruders)); once it's known it arrives as a crate of its own.
  One that goes off the air comes back
  down the belt stamped **REJECT**, the machines stop turning and the beacon
  goes red. The **andon board** in the header is the light over the floor —
  green running, amber for unknown devices, red when something watched is
  down. With sound on you get the belt's hum, the thump of the press, crates
  landing and the alarm; it stops in a background tab.
- **Factory Night Shift**: the same floor with the lights down and the lamps
  turned low, for a screen in a dark room. The beacons and the hazard tape stay
  bright, because they're what you can see at night.
- **Laser Show**: a club rig in a dark room. Two heads in the top corners throw
  fans of cyan and magenta through the haze, sweeping across each other, while
  a green projector traces a figure that leaves a fading trail behind its dot.
  A grid runs back to the horizon, and a beam plays along the bottom of the
  header. A finished scan snaps every beam into a starburst. A new device nobody
  has marked known is **a rogue droid** (see [Intruders](#intruders)); once it's
  known it beams out and one hard beam goes across the room.

  Along the bottom, on a lit floor of their own, two squads of droids are dug
  in behind barricades, cyan on the left and magenta on the right. They pop up
  to trade fire across the room, and every bolt comes out a colour of its own.
  A droid that's hit tumbles back in a shower of sparks and gets up a few
  seconds later. The network runs the fight: a finished scan or a device newly
  marked known starts a firefight, **a device dropping off takes a droid down and keeps it
  down until the device comes back**, and each squad always keeps one droid
  standing. The page gets room at the bottom so the floor never hides the last
  rows. Reduced motion lights the rig and holds it still, with the fight a
  still of itself: droids up and bolts caught mid-air.
- **RGB**: the dashboard as a gaming rig with every light on. A lit frame runs
  round the whole window with the light chasing round its edges; the stats
  cards have rainbow borders turning round them and rainbow numbers; a rainbow
  flows along under the header, under the active tab and through the scan bar;
  every card and the table have a rainbow edge; the hosts-on-segment strip is
  a keyboard with a wave rolling across it; and behind the page, colour drifts
  through the dark over a lit floor grid. Online, unknown and offline keep
  their own colours, so the lights never change what a colour means, and the
  text stays white. The lights answer the network the way RGB software does:
  **a scan runs the rig flat out** for a moment, a new device nobody has marked
  known plugs in as **an unknown stick** (see [Intruders](#intruders)) and
  **flashes it white** once it's known, a device coming back flashes it green,
  one dropping off red, and
  **while a watched device is down the frame breathes red** (for an hour,
  after which it's in the table and the rainbow comes back). Reduced motion
  lights it all and holds it still.
- **Spring**: a soft morning over rolling hills. A cherry tree in blossom
  leans in at the top right with a kite flying beside it, clouds and birds
  cross, and blossom drifts down over everything. Along the bottom, on a meadow
  of its own that the page scrolls clear of, grass, tulips and daffodils nod
  in front of a picket fence with a birdhouse, a snail makes its way along,
  butterflies flit through and now and then a rabbit hops past. A finished scan
  shakes a fresh handful off the tree and sends the rabbit across. A new device
  nobody has marked known is **a fox** after the hens (see
  [Intruders](#intruders)); once it's known it comes up as a flower. Reduced motion leaves the blossom lying where it fell.
- **Summer**: a hot afternoon at the beach. The sun turns its rays over the top
  of the page, clouds and gulls cross, and a hot-air balloon drifts over now
  and then. Along the bottom, on a shore of its own that the page scrolls clear
  of, a sailboat goes along the sea, and on the sand are a parasol planted
  beside a towel, a sandcastle flying its flag, a bucket and spade, a starfish,
  a beach ball, a palm and a crab sidling about. A finished scan sends a bigger
  set of waves in with a surfer riding one. A new device nobody has marked known
  is **a shark** offshore (see [Intruders](#intruders)); once it's known the
  ball bounces.
  Reduced motion holds the scene at one moment.
- **Winter**: snow falling past frost that reaches in from the edges of the
  screen, settling into a drift along the bottom. A finished scan blows a gust
  through. A new device nobody has marked known is **a yeti** in the drift (see
  [Intruders](#intruders)). Reduced motion leaves the snow settled.
- **Woodlands**: a forest late in the afternoon. Ridges of pine go back into
  the haze towards a low sun, light comes down through the trees in shafts,
  mist lies in the valley, leaves come down, and flocks cross high up. Big
  trees stand across it, their crowns meeting along the top. In the crown of
  one is **a bald eagles' nest**: the eagle sits with its white head over the
  rim, turning now and then, and every minute or so goes out to soar in wide
  circles before gliding home, while its eaglet pokes its head up to watch.
  On a branch to the right **a great horned owl watches over the page**,
  turning its head to follow your pointer, looking about when it's still, and
  staring wide-eyed when a scan sends a flock up. Its nest is **a plastic
  laundry hamper** wedged in a fork of the tree, a sock still hanging over the
  rim, with three fluffy owlets peeking out of it. Every minute or so the owl
  flies over and lands on the rim, and the owlets bob with their beaks open
  until it flies back to its branch. Draped over another branch
  is **a green tree snake**, its tail hanging and swaying, flicking its tongue.
  A vine runs along the top of the screen with
  songbirds perched on it - robins, bluebirds, goldfinches, chickadees and
  cardinals - hopping, flicking their tails and now and then singing. A trunk
  stands in each margin, with an owl blinking out of a hollow and a woodpecker
  drumming on one, and a squirrel running up and down the other. Along the
  bottom is a strip of forest floor, with ferns, mushrooms and a fallen log,
  where a deer or a fox comes through and stops to graze or sniff, a rabbit
  hops across, and a butterfly drifts by.

  **The birds on the vine are the network**: as many perches are taken as the
  share of your devices that are up, so a device dropping off sends a bird
  away and one coming back brings one in. A finished scan startles a flock
  out of the trees and wakes the owl. A new device nobody has marked known is
  **a bear** (see [Intruders](#intruders)); once it's known, someone new
  wanders into the clearing. The page gets room at the bottom so the floor
  never hides the last rows. Reduced motion holds the wood still, with a deer
  grazing and a rabbit sat up, and the vine still showing how much of the
  network is up.
- **Harbour**: a harbour at dusk. Under the header the sun is going down
  behind the hills, the town lit along them, sailboats and a ship on the
  horizon, gulls crossing, and a lighthouse on the breakwater sweeping two
  beams round, flashing as one swings to face you. Along the bottom is the
  quay. **Every device is a shipping container** in the stacks, its lamp
  green while it's online, amber while it's unknown and dark while it's
  offline; a watched device that drops blinks red. A new device nobody has
  marked known is **a ship with no lights** held off the breakwater (see
  [Intruders](#intruders)); once it's known, **its container is brought ashore
  by the gantry crane**: the trolley runs out over the ship at the berth,
  lowers, lifts a container off, carries it along the boom and sets it down in
  its place. Beyond the ship is a marina, sailboats, a launch and a
  fishing boat at a pontoon under warm lamps, their light shivering in the
  water, and the tug at its berth. **A scan sends the tug out** across the
  harbour and back, makes the lighthouse flare, and runs a ripple of lamps
  along the stacks. With sound on (the speaker beside the theme button) the
  water laps and gulls call, the ship sounds its horn for a scan, and the
  harbour bell rings when a watched device drops. Reduced motion holds the
  scene at one moment.
- **Ant Farm**: the classic glass ant farm, green frame and all, with the
  dashboard sitting in the earth behind the glass. On the surface under the
  header is the little farm on top, a barn, a silo and a windmill turning,
  and ants carrying crumbs from a sugar cube to their mound and down tunnels
  beside the page. Along the bottom, in pale sand, is the nest: the queen in
  the first chamber with her eggs, a store of seeds at the far end, and
  **a chamber for every device** off the main gallery, with eggs and a green
  lamp while it's online and known, **honey hanging from the roof while it's
  online and unknown** (these are honeypot ants), and sand fallen in while
  it's offline. A watched device that drops flickers red and ants rush to it.
  A new device nobody has marked known is **a beetle** that breaks in (see
  [Intruders](#intruders)); once it's known, its chamber is dug out fresh,
  sand flying. **A scan sends a stream of ants out through every tunnel**. With sound on there are crickets,
  the scratch of digging, a patter of feet for a scan and a clicking alarm.
  Reduced motion holds the colony still, the ants wherever they were.
- **Model Railway**: a train set run round the edges of the page, in daylight.
  Along the bottom is a baseboard with the main line on it and **a station for
  each network**, its nameboard showing the network (`192.168.30.0/24`), with a
  building, a canopy and a loop beside the platform so a train calling there is
  off the main line. Along the top runs the line back, where the trains go
  round smaller on their way to start again. Behind the page is a painted
  backscene: hills in the haze, a viaduct, a village with its church.

  **Each network has its train**, in its own livery, and **every device that's
  up on it is a wagon**, lettered with the last part of its address, up to
  seven with a `+N` on the last. The engines steam as they go. **A watched
  device going down puts its station's exit signal to red, and the train waits
  in the platform until it's back**; any device dropping off holds it there
  for a moment. A finished scan has every train whistle and put on speed. A
  new device nobody has marked known is **a rogue engine** shunted into a
  siding (see [Intruders](#intruders)); once it's known, its wagon lights up
  on its network's train. With one network there's a goods train running
  through as well. With sound on (the speaker beside the theme button) the
  engines whistle for a scan and the crossing bell rings for an intruder. The page gets room at the bottom so the baseboard
  never hides the last rows. Reduced motion stands each train at its station.
- **New Year**: fireworks over a city at midnight. Rockets climb from behind
  the skyline, burst, and the sparks fall and fade; a finished scan sets one
  off. A new device nobody has marked known is **a gatecrasher** held at the
  velvet rope (see [Intruders](#intruders)); once it's known a volley goes up.
  Reduced motion keeps three bursts hanging over the rooftops.
- **Thanksgiving**: a harvest dusk. A big orange moon comes up over a farm: a
  red barn, a silo and a house whose windows flicker and whose chimney smokes,
  with a scarecrow and two crows in the corn, shocks and hay bales, a fence
  along the hill and two maples in red and gold that shed leaves into a wind
  that comes and goes. Geese cross the sky in a V now and then, and every so
  often a turkey struts across the foot of the screen, tail fanned, dipping his
  head to peck as he walks. In front of the page: a garland of leaves and gourds
  along the top, a cornucopia and a stack of pumpkins in the corners, a crimped
  pie-crust edge on the cards with a sprig of leaves on the bigger ones, pennants
  under the header, a hay-rope scrollbar, and a title that shifts between the
  colours of the leaves. On the Map each device wears a pilgrim's hat. A
  finished scan blows a gust of leaves through, puffs the turkey up and
  startles the crows off the scarecrow. A new device nobody has marked known is
  **a raccoon** at the pie (see [Intruders](#intruders)). Reduced motion lays the
  leaves along the bottom, holds the scene still and leaves the turkey and the
  geese out of it.
- **Hotdog Stand**: a tribute to Windows 3.1's loudest colour scheme. It's
  mustard yellow with ketchup-red title bars, in the bold system font, with a
  striped awning under the header. The next-scan bar is a sausage sliding into
  its bun, and steam rises off the stats. Now and then a squeeze of ketchup and
  mustard zigzags across the page, and a hot dog cart rolls along the bottom. A
  new device nobody has marked known is **a seagull** that makes off with a hot
  dog (see [Intruders](#intruders)); once it's known it's "Order up!". A finished scan rings "Ding!", and a device that
  goes offline gets its row stamped **86'd** (diner slang for "we're out"). On
  the Map, online devices get a squiggle of mustard, unknown ones a 🌭, and the
  router a paper hat. With sound on (the 🔊 button, off until you click it) the
  ding is a real desk bell, the cart rings a bicycle bell, the ketchup squirts,
  a new device gets a little jingle, and one that goes offline gets the chord
  every Windows 3.1 owner remembers.
- **Steampunk**: walnut and leather, brass and copper. The name sits on a
  riveted brass nameplate, the panels have rivets in their corners, and the
  counts glow like nixie tubes. A copper steam pipe runs under the header, and
  the next-scan bar is a glass pressure tube filling with amber. Brass gears
  turn slowly behind the page, and now and then an airship drifts past. When a
  scan finishes, the gears lurch forward and the valve lets off steam. A new
  device nobody has marked known is **a pirate airship** (see
  [Intruders](#intruders)); once it's known it arrives by telegraph ticker tape, and a device that goes offline
  gets a hiss of steam on its row. On the Map, cables become copper pipes,
  running devices get a little turning cog, and the router wears a top hat.
  With sound on (the 🔊 button, off until you click it) the valve hisses when
  it lets off steam, the gears clank when a scan lands, a new device gets a
  steam whistle, a device that goes offline a dull clunk, and one that comes
  back a small bell. More brass fittings:
  - a **pressure gauge** in the header shows how much of your network is up,
    against the most seen online this session, and falls into the red and
    trembles if a lot drops off;
  - a **brass clock** keeps time on the Last scan card and chimes when a scan
    lands;
  - watched devices carry a **wind-up key** that turns while they run, and
    winds down when they go offline;
  - **Identify** feeds a punch card while it works, and a **port scan** spins a
    little orrery;
  - pointing at an address or MAC puts a **brass lens** over it;
  - the search box is a **telescope eyepiece**, and rows glint as you type;
  - **oil lamps** flicker softly in the corners;
  - the **Map** unrolls like drafting paper when you open it, and brass
    capsules shoot along its pipes with a thunk of air.

None of it runs while the tab is in the background. With reduced motion switched
on in your system settings, it all holds still: Matrix shows a still wall of
glyphs instead of rain.

### Intruders

In every animated and holiday theme, a new device nobody has marked known is an intruder, and the scene treats it as
one. First the alarm, then the scene holds it, in view and tagged with its
name, address and maker, until you mark it known:

| Theme | The intruder | The alarm | Held |
|---|---|---|---|
| Harbour | a ship with no lights and no flag | the lighthouse turns its light on it, the sky flushes red, the tug goes out on patrol | at anchor off the breakwater, in the light |
| Ant Farm | a beetle | red alarm spreads through the nest, soldiers pour out, the queen is walled in | sealed in the device's chamber, soldiers on guard |
| Model Railway | an engine with no livery | every signal to red, the trains brake hard, the crossing lights flash | shunted into the siding, against the buffers |
| Goat | a wolf | the herd bunches and bleats, bells clanging, and the ram charges it | lurking at the edge of the pasture |
| Aquarium | a shark | the fish scatter, the crab digs in, the eel pulls back, the water flushes red | prowling the bottom of the tank |
| City Lights | a car running with no lights | a police car gives chase, the city strobes red and blue, the helicopter holds its searchlight on it | pulled over at the kerb, the police car behind it |
| Factory | a part that isn't on the manifest | the line emergency-stops: belt, crates and arm frozen, the andon red, a beacon turning | in the reject bay at the end of the line |
| Power Plant | an unauthorised load on the grid | the frequency swings, a zone of breakers trips, the klaxon sounds, UNAUTH LOAD lights | its breaker locked out and padlocked |
| Steampunk | a pirate airship | the telegraph taps out a warning, bells ring, the pressure gauge drops into the red, the works let off steam | moored at the mast in the corner |
| Departures | an unscheduled arrival | the board's title flaps to SECURITY ALERT and every flight to HOLD; the take-off is aborted and the runway lights flash red | its row reads SECURITY, its flight number unknown |
| Matrix | an Agent | the rain turns red and INTRUSION DETECTED is typed across the screen | standing along the bottom, its name falling in red now and then |
| Woodlands | a bear | every bird bursts off the vine with alarm calls, the flocks scatter, the owl's eyes go wide | in the clearing, the owl fixed on it |
| Summer | a shark | its fin cuts in, the sea flashes red, the lifeguard runs up the red flag with a whistle | circling offshore, the flag flying |
| Claw Machine | a mystery prize nobody put in | TILT: the cabinet shakes and the marquee goes red | a black box glowing red in the prize chute |
| Constellation | a rogue comet | the constellation's lines blaze and every star flares | hanging in the sky under the header, its tail streaming |
| Data Centre | a breach of the network | the cage alarm: every rack light red, a red beacon sweeping the room, the HUD reads INTRUSION DETECTED, the hologram puts a reticle on it | its port on the patch panel caged in red, quarantined |
| Thunderstorm | a stranger out in the storm | lightning strikes where it stands, the sky flares red and the thunder rolls | along the bottom, smouldering, eyes lit under its hood |
| Winter | a yeti | the frost at the edges burns red and the snow whips round as it stomps in | knee-deep in the drift, its footprints behind it |
| Spring | a fox | the sky flushes red, the hens behind the fence scatter squawking in a burst of feathers, the birds overhead scatter | sitting in the meadow, a feather in its mouth |
| Waterworks | a leak | the main bursts, the pressure alarm sounds, every gauge slams into the red | its section of pipe isolated, the valve chained, padlocked and tagged DO NOT OPEN |
| Terminal | a target, traced | INTRUSION DETECTED flashes, the battlefield goes red, a trace runs | in a console along the bottom, QUARANTINED, its wireframe turning in red |
| Laser Show | a rogue droid in neither squad's colours | every beam turns red and swings onto it, and the fight stops | in no-man's-land, both squads holding it in their sights |
| RGB | an unknown stick plugged into the rig | every light on the rig turns red, the frame strobing, and the room goes red | in the bottom of the frame, its light pulsing red |
| Hotdog Stand | a seagull | it swoops on the cart and takes a hot dog, the bells ring, and a Windows 3.1 box says so | perched on the cart's umbrella, the hot dog in its beak |
| Halloween | a werewolf | the moon turns blood red, it howls, bats burst across the sky, the lanterns flare red | crouched by the graveyard gate, eyes burning |
| Thanksgiving | a raccoon | the page's edges glow red, the leaves whip up, and it's GOBBLE GOBBLE GOBBLE | sitting by the pie, a slice in its paws |
| Christmas | a green grump in a Santa hat, stealing presents | every bulb turns red and flashes, the whole night glows red, and the naughty list unrolls | standing in the snow, the sack of presents over his shoulder |
| New Year | a gatecrasher | the fireworks stop, the sky bursts red, NOT ON THE LIST | behind the velvet rope |

Mark the device known, anywhere, and the scene stands down: the tag turns
green, the intruder goes, and the device arrives the way that theme welcomes
one: its container lifted ashore, a kid goat, a taxi with its name on the roof,
a crate on the belt, a new star, and so on. What's held is the **New** tab, so every dashboard
holds the same ones, a reload doesn't lose them, and one that's ignored,
forgotten or simply past its days on the New tab is let go too. A device held
in front of the page gets room at the bottom so the page can scroll clear of it.

**Settings → Appearance → Show me an intruder** plays the scene on one of your
devices, marked TEST, and stands down by itself after 25 seconds. With reduced
motion there's no alarm: each intruder is simply shown, held.

### Holiday Spirit

Switch on **Holiday Spirit** under **Settings → Appearance** (or set
`HolidaySpirit` to `true` in `appsettings.json`) and every dashboard dresses up
for the holidays:

- **Halloween** from **October 1st** to **31st**, back to its own theme on
  November 1st;
- **Thanksgiving** for the week around the **fourth Thursday of November**, from
  the Monday to the Sunday after, so it moves with the holiday;
- **Christmas** from **December 1st** to **25th**;
- **New Year** from **December 26th** to **January 2nd**, back on January 3rd.

It goes by each browser's date and changes over by itself, even on a dashboard
left open. Your own theme isn't touched: it comes back when the season ends.
Pick another theme from the menu during a season and that browser keeps it
until the next season. Switching Holiday Spirit off puts every dashboard back
on its own theme. A season whose theme isn't installed is skipped.

The **Christmas** theme sets a winter night behind the dashboard: stars, a
moon with clouds crossing it, northern lights, mountains and pines, and snow
falling in three depths on a wind that comes and goes. In front of it stands a
house done up by someone who doesn't know when to stop: lights along every
eave, gable, window and garage door, icicles on the guttering, a wreath on the
door, lit windows, smoke from the chimney and a couple of trees in the snow.
Now and then Santa looks out of the chimney and waves. The bulbs twinkle on
their own clocks, and the whole place blazes for a second when a scan finishes.
The page wears it too: a candy-cane stripe and icicles on the header, snow along
the cards with holly in their corners, a candy-cane scrollbar, and a title that
shifts between the colours of the lights. Santa's sleigh, a gingerbread man and
shooting stars cross now and then. With reduced motion it all holds still, lit.

On **December 25th** the Christmas theme does more, by the browser's date:

- a **Merry Christmas** banner across the whole width, under the header, **up
  all day**. It sits in the page, so the page starts below it and nothing is
  covered, and it drops in with a few seconds of blizzard the first time on the
  day (at midnight on a dashboard left open, too). The letters are traced in
  coloured bulbs that take turns to glow, lights are draped across the top with
  glossy baubles hanging from them, and a wreath sits at each end. On a phone the
  words go on two lines. Close it with the ×; that is remembered for the day in
  that browser, and the report card has a button to bring it back;
- a **North Pole report** card: the gadgets that joined your network today,
  who is nice (known) and who is naughty (not marked known), and a stocking for
  each network with its device count. It folds to one button, and starts folded
  on a small screen;
- a **string of lights along the bottom** with a bulb for every device: lit
  while it is online, dark while it is offline, and a red flasher for one
  nobody has marked known;
- Santa's sleigh every half minute or so, always dropping a present and
  trailing a Merry Christmas banner, and **ornaments throughout**: every fourth
  bulb on the page's own strings of lights becomes a glossy bauble;
- **much heavier snow**: about four and a half times as many flakes behind the
  page, falling faster on a harder wind, five times as many in front of it, a few
  glints, and a drift that starts deeper and builds three times as fast.

Under **Settings → Appearance** there is a **Christmas Day** switch (per
browser, on by default), a **Christmas Day bells** switch for a short chime when
the day starts and when the sleigh passes (off by default, and silent until the
page has been clicked, as browsers require), and **Preview Christmas Day**, which
shows it on any day on the Christmas theme without changing the theme that
browser has picked. Ending the preview, or choosing another theme, puts that
theme back. Only the dashboard shows it: the wall page doesn't use themes.

On **January 1st**, by the browser's date, the **New Year** theme does a little
more too. At midnight (or the first time the dashboard is opened that day) a
volley of rockets goes up over the page, then four rockets climb and each bursts
into one digit of the new year, spelled out in glowing dots over a dark panel so
it reads against whatever is behind it. They hang there a few seconds and fade,
and a **Happy New Year** sign with the year in gold drops in under the header and
stays all day, with a line saying how many of your devices are online. Close it
with the ×; that is remembered for the day in that browser. The year comes from
the date, so it is 2028 next time. The background fireworks go up twice as often
all day. Under **Settings → Appearance** there is a **New Year's Day** switch (per
browser, on by default) and **Preview New Year's Day**, which shows it on any day
on the New Year theme, with the next year, without changing the theme that
browser has picked. Reduced motion skips the fireworks and shows the still sign.

The **Halloween** theme sets a haunted night behind the page: a big moon with
clouds crossing it, a haunted house on a hill with flickering windows, a
graveyard and dead trees. Lanterns light the corners and throw embers, slime
drips from the header and the headings are set in Creepster. Now and then a
bolt of lightning lights up the whole scene, a witch crosses the moon, a flock
of crows goes over, a ghost drifts up and a skeleton hand comes out of the
ground and waves. With reduced motion it all holds still, lit.

Each holiday theme has its own intruder (see [Intruders](#intruders)): a
werewolf at the graveyard gate for Halloween, a raccoon at the pie for
Thanksgiving, a present thief on the naughty list for Christmas, and a gatecrasher at
the velvet rope for New Year.

### Night mode

Switch on **Night mode** under **Settings → Appearance** and every dashboard
wears a night theme between two clock times, by each screen's own clock, then
goes back to its own theme in the morning. The defaults are 9 pm to 6 am and
**City Lights**; pick any hours and any installed theme. City
Lights, Goat Night and Constellation were made for it, and Dark is the quiet
choice for a screen in a bedroom.

It works like Holiday Spirit: your own theme isn't touched and comes back at
dawn, and an open dashboard changes over on its own, checked once a minute.
Pick another theme from the menu during the night and that browser keeps it
until the next night; pick the night theme again and Night mode takes over.
During a Holiday Spirit season the holiday theme wins. If the night theme
isn't installed, each screen keeps its own theme and Settings says so.

### Adding and removing themes

Dark, Light and High Contrast are built in. Every other theme is a folder in
BAMF's `themes` folder, and the theme menu offers what's there, so you choose
which themes it lists. All of them come with BAMF, and a new install has them
all.

Open **Settings → Appearance → Themes** to see every theme with its picture.
**Remove** takes one out of the menu for every dashboard; **Add** puts it back.
A removed theme stays removed through updates, a theme that's new in an update
turns up by itself, and each one you haven't changed is brought up to date with
the version it came with. The [theme gallery](../themes/README.md) on GitHub
shows the same pictures.

A theme someone shares is a `.zip`. Click **Add a theme from a .zip…** there,
or drop the `.zip` (or the folder in it) into the themes folder and reload the
dashboard:

| Install | Themes folder |
|---|---|
| Windows | `C:\BAMF\themes` |
| Linux | `/opt/bamf/themes` |
| macOS | `/usr/local/bamf/themes` |
| Docker and the Home Assistant add-on | `/data/themes`, on the data volume |

The card shows the exact path on yours, and `Bamf:ThemesPath` moves it. A zip
can hold one theme or a pack of them. Only a theme's own files are taken out
(`theme.json`, `theme.css`, `theme.js` and a preview picture), and one that
can't be added says why on the card. Removing a theme you added moves it into
`themes/.removed` rather than deleting it; a theme that came with BAMF is simply
removed, since BAMF still has it. If you edit one of BAMF's own themes in the
folder, updates leave your copy alone.

A theme's script runs in the dashboard, so add themes only from people you
trust. With a password set, only the full password can add or remove themes;
the view-only password can't.

The themes that come with BAMF are kept in `theme-library` beside the program,
which every update replaces; the themes folder is yours. How to make a theme,
with what `theme.json`, `theme.css` and `theme.js` hold and what a theme's
script can use, is in the [theme gallery](../themes/README.md#making-a-theme).

## Compact rows

**Settings → Appearance → Compact rows** halves the height of each device row so
a busy network fits on one screen. Nothing is hidden; the secondary lines just
get tighter. Like the theme, it's kept in the browser rather than on the
server, so each device you open BAMF on can choose for itself.

**Settings → Appearance → Hide the network name under a name you set** is another browser setting, off to start with. Under a
name you gave a device, the list shows in grey what the device calls itself on the network (a hostname such as
`U7-Pro-XG.localdomain`), which on a row of identical access points says the same thing four times. Turn it on to show only
your name. Hover the name to see the network name, and the search box still finds it.

## A network this machine isn't on

BAMF discovers devices through the ARP table, which only ever holds entries
for networks this machine has an interface on. A configured network it has
no address on is **skipped**: the log says so once, the network's tab carries
a **no interface** tag with no countdown, the Settings row says why, and the
header countdown ignores it. Nothing is probed there. Either remove it from
`Bamf:Subnets` or give the machine a NIC on that network; the moment one
appears, scanning starts on the next pass.

## Next scan, per network

The header's **next scan** countdown is the scanner's own schedule, not an
estimate. With several networks on different intervals it counts down to
whichever is due soonest and names it; pick a network tab and it counts down
to that one instead. Hover it for every network's figure. Each network tab
shows its own `~40s`, and the Settings table reads `every 90s · next in 62s`
per network, or `paused`. While a sweep is running it reads **scanning now**.
`GET /api/hosts` exposes the same as `subnetNextDue`, ISO-8601 UTC per
network.

### Scan now

Everything you can scan by hand is in the **Scan ▾** menu beside the
countdown:

- **Sweep for devices**: the scheduled scan, straight away. **Every network
  now**, or one network on its own when there are several. A paused network,
  or one this machine has no interface on, is listed but can't be picked. The
  countdown says **scanning now** while it runs, the table fills in as it
  goes, and a note says how many are online when it's done.
- **Scan ports…**: the port scan dialog, for chosen devices, a network or one
  address.
- **Health check**: the common ports of every online known device, a UPnP
  search for your router and every HTTPS certificate, in about a minute. What
  it finds is on the Network hygiene card under Activity.

A single device's ports are still in its own **⋯** menu. With the view-only
password the Scan menu isn't shown, since every scan sends packets.

## What's new

After an update, a strip under the header says **BAMF was updated to 1.50.10**
with its first change, and **What's new** lists what changed in every version
since the one that browser last saw. **Got it**, or closing the list, puts it
away until the next update. Each browser keeps its own place, so the wall
display and your phone each hear about an update once. A browser opening BAMF
for the first time starts at the current version, with nothing to show.

The version in the header opens the same list any time, with the last few
versions. The notes come with BAMF, in `wwwroot/whats-new.json`, so they work
on a network that never reaches the internet; **Every release ↗** opens the
full notes on GitHub.

## Screen saver

**Settings → Appearance → Screen saver** turns it on for that browser: after
5, 10 or 30 minutes or an hour with no mouse or keyboard, the dashboard fades
away and leaves the theme's scenery, which keeps answering the network: a scan
still sends the tug out or the ants running. A small card drifts slowly round
the screen, so nothing burns in, with the time, how many devices are online
out of how many, how many are unknown, when the last scan was, and in red any
watched device that's down. A theme without scenery gets your devices as
slowly drifting points of light instead, green, amber or dim as in the table.

### The watchtower

Pick **The watchtower** as the saver's style (beside how long it waits) for a
saver of its own, whatever the theme. It's night, with a full moon, and on a
watchtower with BAMF on the hut stands the watchman: fedora, trench coat, the
collar up, binoculars raised, a silhouette against the moon, with BAMF's star
on his hat band. Below him is the yard, and every device on your network
stands in it, green, amber or dim as in the table. His searchlight sweeps the
yard, naming each device as it passes, and his binoculars follow it; now and
then he lowers them and has a look round, his coat lifting in the wind and his
breath showing in the cold.

**A new device is a jailbreak.** The beacons on the hut spin up, the night
goes red, and the searchlight swings round and locks onto it, a reticle
closing in and its details beside it: its address, its vendor and what it
looks like, its MAC, when it was first seen and that it isn't on the known
list. **It stays that way until you deal with it**: move the mouse and the
pointer comes up (rather than the page waking) with **Mark known** and
**Dismiss** under the callout. Mark known marks the device known, as the table
would; Dismiss just clears the alert. Marking the device known in the table, or
ignoring it, clears it too. After the first fifteen seconds the alarm settles
to a steady red, so it isn't strobing all night. Several new devices queue up,
oldest first ("1 of 3 waiting"), with a red NEW ring on each still waiting.
The list is kept in that browser, so reloading the wall screen doesn't lose
it, and an alert that came in while you were at the dashboard is there the
next time the saver starts. **Show me an alert**, beside the saver's style,
starts the watchtower with a test alert on one of your devices, marked TEST,
with only Dismiss. A watched device dropping is LOST
CONTACT, and coming back REACQUIRED; a scan is a fast sweep of the yard. The
card sits in the corner and says ALERT while it's going on. **The watchtower,
with the siren** adds a siren to the jailbreak; otherwise it's silent. The whole
scene drifts a little over the minutes and the moon moves across, so a screen
left on it all night doesn't burn in.

Move the mouse or press a key to come back; the click or key that wakes it
goes no further, so it never presses a button by accident. It waits while a
dialog is open or you're typing, stops in a background tab, and holds still
with reduced motion. **Try it now** starts it straight away. It's kept per
browser, like the theme: the screen on the wall can have it while the one on
your desk doesn't. For a status board that never shows the dashboard at all,
see the [Wall display](#wall-display).

### The grid, in 3D

**The grid (3D)** is the watchtower's job done in three dimensions: your network as a place at night. Each network is a glowing platform
with its gateway at the centre, every other device a hologram of what it is (a router, a camera, a printer, a TV: forty-six models),
green, amber or dim as in the table, with traffic running along the links to the gateway and up to the internet. The camera never stops: a
wide orbit, then a low pass among the devices of one network, then a flight across all of them, then a look straight down, and round again,
so nothing sits in one place long enough to burn in.

It watches the way the watchtower does:

- **A scan** is a ring of light rolling out across each platform, lighting every device as it passes.
- **A new device** is the alarm: the night goes red, the camera swings round to it and circles it while a reticle closes in, with its
  details in a callout, until you **Mark known** or **Dismiss** it, with the same buttons, queue and test alert (**Show me an alert**).
- **A watched device dropping** is LOST CONTACT, and coming back REACQUIRED, with the camera taken over to look.
- **Something unusual** for a device gets a purple beacon and a ghost of its outline that jumps.

Pick **The grid (3D)**, **The grid, terminal green (3D)** (the sky, floor and light drained to one phosphor green) or **The grid, with the
siren (3D)**. It needs a browser that can draw 3D; where WebGL is off, the saver is the theme's scenery or the points of light instead. The
3D library (three.js) and the models are files BAMF carries and serves itself, so it works offline, and are only fetched when the saver
starts, not with the dashboard. Reduced motion holds the camera still and draws again only when something changes. Unlike the
watchtower, it uses the graphics card, so a wall tablet may prefer the watchtower.

## Linking to a tab

Each dashboard tab has its own address: `/#settings`, `/#activity`,
`/#home`, `/#forgotten`, `/#floor`. The Devices view is the bare URL. Bookmark or pin
one and it opens straight to that tab; Back and Forward move between tabs
you've visited. Handy for a phone home-screen shortcut that goes straight to
**Who's home**, or a pinned Settings page.

### Settings sections

Settings is in seven sections, picked from the list down the side (a row of
buttons across the top on a phone):

| Section | What's in it |
|---|---|
| **Scanning** | The default interval, offline after missed scans, probe concurrency and mDNS, each network's own interval and on/off, with **Save** and **Reset to file defaults**; adding and removing networks, which applies at once; then how BAMF looks, which applies at once: active ARP, randomised MACs, latency, IPv6 neighbours, the traffic monitor and the daily port watch |
| **Internet** | The internet watch: on or off, how often, the address it pings and what counts as slow; and the speed test's schedule |
| **Security** | Sign-in: the main and view-only passwords, and signing out; HTTPS; then the ARP watch, the certificate watch and the GreyNoise check |
| **Alerts** | Where alerts go: the main webhook with **Sends** and **Test**, more destinations and the scheduled report; unusual activity; then alert rules and quiet hours |
| **Your network** | Switches and routers, map icons and names from your router |
| **Appearance** | The theme, Holiday Spirit, Night mode, compact rows, the screen saver, the keyboard shortcuts, and which themes are installed |
| **System** | History retention, with its own **Save**, the update check, Home Assistant (MQTT), other BAMF servers, the inbound webhooks' token, backups (nightly, and by hand), and what's set in `appsettings.json` |

### First-run setup

On a new install, the first time the dashboard opens, BAMF asks:

1. **Which networks to watch.** It lists the networks this machine is on,
   the ones it would scan already ticked, and takes any other you type.
2. **A password.** Or, if you say so, none: then anyone who can reach BAMF can
   open it and change things, as it always was.

That's all. Everything it sets is in Settings afterwards, and it points at
**Settings → Alerts** for where alerts go. **Skip** leaves everything as it is.
It's only shown once, and only when BAMF made its database at that start: an
install updated from an older version never sees it. If a password is already
set in `appsettings.json` (or the Home Assistant add-on's options), BAMF asks
for it first, and setup doesn't ask for another.

### Networks

**Settings → Scanning → Networks** adds and removes the networks BAMF scans,
with one click for each network this machine is on. It applies at once, and a
new network is scanned straight away. The list saved there replaces
`Bamf:Subnets`; **Use appsettings.json's instead** (or **Reset to file
defaults**) hands it back to the file.

Only private networks can be added there (10.x, 172.16-31.x, 192.168.x,
100.64-127.x and 169.254.x), from /21 to /30. The port scans follow BAMF's
networks, so this keeps anyone who can open the dashboard from pointing them
at the internet, and a /21, 2,046 addresses, is as much as a scan covers.

A network's devices are filed under its name, and taking a network off the list
used to leave them there, with a tab for it. So there are two more buttons on
each row:

- **✎ Change it** turns a network into another range in place: a /22 into a
  /21, say, without removing it and adding the new one. The devices in the new
  range move with it, history and all, and so do the network's pause and its own
  scan interval. The box tells you how many will move before you save, and if some
  aren't in the new range it offers to forget them; otherwise they stay under the
  old name.
- **× Remove it** asks what to do with the devices under it: **keep** them as
  they are (as before; the network keeps its tab until nothing is under it),
  **move** the ones another network you scan holds into that network, or
  **forget** them, which hides them without deleting anything, and the Forgotten
  tab brings them back. A network with no devices just goes.

**A name of your own.** Each network row has a small **Name** box (up to 40 characters, saved as you leave it): Home, Guest,
IoT. A named network shows as `IoT · 192.168.30.0/24` on its tab, in the Network column and the address menu, on the Map
(the card titles, the colour key, and the network's own node, which carries the name with the range under it), on the Print
page and in the new-host toast, and the search box finds a device by its network's name. Empty goes back to the range
alone. It is only how the network is shown: devices stay filed under the range, nothing about scanning changes, and the name
is kept on the server so every browser sees it. Change a network's range and the name goes with it; remove the network and
the name goes too. MQTT, the webhook's data fields and the API keep using the range.

A network BAMF doesn't scan can be named too. One it lists devices on, read from your UniFi gateway or seen on before, appears
under **Networks BAMF isn't scanning**, just below the table, with the same Name box and how many devices it has. There is
nothing to switch or time for it, and nothing is scanned or changed.

**Names in alerts.** Under the Networks list, **Use the names in alerts** (off by default) makes the alerts that say where use
the name too: `IoT · 192.168.30.0/24` instead of `192.168.30.0/24`. It covers the new-device alert, a watched device going
offline or coming back (its Network field), a DHCP server answering again or going quiet, DHCP naming a different gateway,
a new DHCP server, IP conflicts, a changed gateway MAC, ARP spoofing, a full address pool, and the segmentation alerts. A
network with no name still shows its range, and with the switch off every alert reads as it did. The switch is part of the
settings you can export and import.

A forgotten device no longer keeps a network's tab on the list, so forgetting
what's left is also how to clear a tab left behind by an older removal.
`appsettings.json` can still list anything, but a network wider than a /21 there
is swept only from its first address on, for 2,046 addresses, and the log says
so once; list it as several smaller networks to cover the rest.

A big network works like a small one, with a few things to know. A sweep sends
one small packet to every address, so a /21 is 2,046 of them each pass, which is
quick, and BAMF then looks up the name of every device it finds, sixteen at a
time, so a device with no name record, which can take a couple of seconds to give
up, holds up its own lookup and not the rest. (Before 2.22.0 they were looked up
one after another, and a pass over a few hundred such devices could take
minutes.) On **Linux** the kernel keeps only 1,024 neighbour (ARP) entries by default, and a sweep of
more than that makes more, so devices can be missed; the log says so once when
that is the case. Raise it, and put the same lines in `/etc/sysctl.d` to keep
it. Windows has no such limit.

```bash
sudo sysctl -w net.ipv4.neigh.default.gc_thresh1=1024 net.ipv4.neigh.default.gc_thresh2=2048 net.ipv4.neigh.default.gc_thresh3=4096
```

Each section has its own address, such as `/#settings/internet`, so a link or a
bookmark opens that one; plain `/#settings` opens the last one you looked at.
**Find a setting**, above the list, shows every setting that matches what you
type, whichever section it's in.

## Wall display

**More → Wall display**, or open `/wall` directly: a status board for a TV
on the wall, a spare tablet on a shelf, or a monitor in the rack. Big clock,
how many devices are online out of how many, how many of those are unknown,
one square per device (green online, amber online and unknown, dark offline),
the last six comings and goings, and when the last scan ran. No controls, no
menus: a tap or a key press goes to the dashboard.

- `/wall?net=192.168.1.0/24` shows one network.
- It's black behind everything, so an OLED shows nothing where nothing is,
  and the board drifts a few pixels every minute so an older screen doesn't
  burn the numbers in. With reduced motion on it holds still.
- It refreshes every 15 seconds and says so if it loses BAMF. The pointer
  hides when it hasn't moved.
- Same password as the dashboard, if one is set. Kiosk browsers on a Pi or a
  Fire tablet work; so does "Add to home screen" on a phone.

**Show a floor plan instead of the squares** with `?floor=`:

```
http://<bamf>:8840/wall.html?floor=1            one floor, by its number
http://<bamf>:8840/wall.html?floor=Ground%20floor   or by its name
http://<bamf>:8840/wall.html?floor=all          every floor in turn, 20 seconds each
```

Each device is a dot where you put it, green for online, amber for online but
unknown, dark for offline, with its name under it. Uploaded plans and ones
drawn in BAMF both work. The clock, the counts and the events stay where they
are, and `?net=` still narrows it to one network.

## Desktop shortcut (Windows)

Run `windows\Install-DesktopIcon.bat` once. It puts a **BAMF** shortcut on your
Desktop with the burst icon; double-clicking it opens the dashboard, silently
starting the service first if it isn't running (no admin prompt when the
service is already up). The launcher and icon are copied to `C:\BAMF`, so
the shortcut survives updates.

## What an update preserves

Both updaters are built so an update never costs you anything. Your settings
live in three places, and it helps to know which is which:

| What | Where it lives | On update |
|---|---|---|
| Subnets, password, webhook URL, scan interval, ping tuning, as set in the file | `appsettings.json` | Copied aside and restored. The version's fresh defaults are written next to it as `appsettings.new.json` so you can merge in any new options. |
| Custom names, notes, watch stars, ignored/known flags, all online-offline and address history, **and everything saved from the Settings tab** | `bamf.db` | Never touched, and snapshotted to `backups/` first (the last 5 of those are kept; the nightly backups keep their own, 7 by default). |
| The HTTPS certificate made in Settings | `bamf-https.pfx`, beside `bamf.db` | Never touched. |
| Theme choice | your browser's localStorage | Not on the server at all, so nothing can disturb it. |

The second row is the one people don't expect: settings changed in the
dashboard are stored in the database, not the config file, and the database
value **overrides** `appsettings.json`. So if a setting seems to ignore your
config after an update, that's why - change it in the Settings tab, or use
**Reset to file defaults** there to hand control back to the file.

### Rolling back

The snapshots in `backups/` are ordinary SQLite files - restoring one is a copy:

```powershell
# Windows
Stop-Service BAMF
Copy-Item C:\BAMF\backups\bamf-20260808-231500.db C:\BAMF\bamf.db -Force
Start-Service BAMF
```

```bash
# Linux
systemctl stop bamf
cp /opt/bamf/backups/bamf-20260808-231500.db /opt/bamf/bamf.db
systemctl start bamf
```

To roll the *config* back instead, your previous `appsettings.json` is the one
still in place - it's `appsettings.new.json` that holds the incoming defaults.

## One-click updates (Windows)

On Linux, updating is the same one command as installing:
`bash /opt/bamf/install.sh /root/BAMF.zip` — it preserves your config and
database and snapshots the DB into `/opt/bamf/backups` first.

The `windows` folder contains `Update-BAMF.bat` + `update.ps1`. One-time setup:
copy both files somewhere permanent (the Desktop is fine). The updater builds
from the zip via a temp folder, so the only folder BAMF keeps on disk is
`C:\BAMF` - app, config, database, and backups all live there.

**Installs from before 1.2.2 lived in `C:\BAMFApp`, and the updater moves them
to `C:\BAMF` automatically**, once. It moves the whole folder, so your config,
database and backups come along untouched, then repoints the Windows service
and retargets the desktop shortcut. If a leftover `C:\BAMF` source folder from
an old version is in the way it's renamed to `C:\BAMF.old-<timestamp>` rather
than deleted; if `C:\BAMF` already holds a working install, the migration is
skipped and your existing folder is left alone.

From then on, updating is:

1. Download the new `BAMF.zip` (to Downloads).
2. Double-click `Update-BAMF.bat`. It elevates, stops the service, swaps the
   source, rebuilds, restores your `appsettings.json`, and restarts the service.
3. Ctrl+F5 the dashboard.

**Which source it builds:** an explicit `-ZipPath` is used as given. Otherwise
every candidate is ranked by the version it declares and the **highest wins**:
the source tree the script is sitting in (if it is one) and each `BAMF*.zip`
in Downloads. Versions are read from the `BAMF.csproj` inside each, so a
misleading filename can't win; a version in the filename is the fallback, and
a source too old to declare one ranks last. Ties go to the tree, which needs
no extracting. With more than one candidate it lists them and marks its choice:

```
==> Found 3 sources; choosing the highest version
     -> BAMF-1.19.0.zip                         version 1.19.0
        source tree C:\Users\you\Downloads\BAMF-1.17.0\BAMF   version 1.17.0
        BAMF-old.zip                            version unknown
```

Earlier versions of the script let the tree win outright whenever it sat
inside one. That quietly rebuilt an old extracted tree every time, reported
success, and ignored the newer package sitting next to it. Ranking by version
closes that.

**It never goes backwards by accident.** Rebuilding the version already
installed is allowed (that's how a config-only change is picked up), but if
the best source it can find is *older* than what's running it stops before
touching anything and says where to put the newer zip. To install an older
version on purpose, pass `-AllowDowngrade`. The script prints the version it's
about to install and the one it replaces, e.g.
`Installing version 1.19.0 (replacing 1.17.0)`.

The updater **follows the installed service**: it reads the service's binary
path and updates that folder, rather than assuming `C:\BAMF`. Older installs
often live elsewhere, and building into the default while the service still
pointed at the old folder used to look like a successful update that changed
nothing. It also verifies the build produced an exe and a `wwwroot`, prints the
version it installed and the path it's running from, and warns loudly if the
service still points somewhere else.

Your database and dashboard settings are never touched, and every update
snapshots `bamf.db` into `C:\BAMF\backups` first (the last 5 of those are kept; the nightly backups keep their own, 7 by default; the first update with this rule removes the older copies). If an update ships new
config options, the fresh defaults are saved as `appsettings.new.json` next to
your kept config so you can merge anything interesting.

## Install as a Windows Service

Most people should just double-click `windows\Install-BAMF.bat`, which does all
of this. The manual route, if you want control over the location or the service
account:

Copy the `publish` folder somewhere permanent, e.g. `C:\BAMF`, then in an
elevated PowerShell:

```powershell
sc.exe create BAMF binPath= "C:\BAMF\BAMF.exe" start= auto obj= "NT AUTHORITY\LocalService"
sc.exe description BAMF "LAN host discovery and monitoring"
sc.exe start BAMF
```

Notes:
- `LocalService` is a low-privilege account and is sufficient: ping, `arp -a`,
  and DNS all work without admin rights. If you hit permission issues writing
  the database, grant that account modify rights on `C:\BAMF`, or run as
  `LocalSystem` (remove the `obj=` argument).
- Logs go to the Windows Event Log (source: BAMF / .NET Runtime) when
  running as a service.

Open the firewall so other machines can reach the dashboard:

```powershell
New-NetFirewallRule -DisplayName "BAMF UI" -Direction Inbound -Protocol TCP -LocalPort 8840 -Action Allow
```

Uninstall:

```powershell
sc.exe stop BAMF
sc.exe delete BAMF
```

## Install as a systemd service (Linux)

`linux/install.sh` does the whole job as root — installs libpcap and the .NET 10
SDK (one-time), builds a self-contained binary to `/opt/bamf`, installs
`linux/bamf.service`, enables it, and starts it:

```bash
bash linux/install.sh              # from inside the source tree
bash linux/install.sh /root/BAMF.zip   # or straight from the zip
```

Notes:
- Everything lives in `/opt/bamf` — binary, `appsettings.json`, `bamf.db`, and
  `backups/`. Re-running the script updates in place and keeps all of it: your
  `appsettings.json` is restored afterwards (the version's fresh defaults are
  left as `appsettings.new.json`) and the database is snapshotted into
  `/opt/bamf/backups` first. See [What an update preserves](#what-an-update-preserves).
- If a `bamf.service` already exists pointing somewhere other than `/opt/bamf`,
  the script updates *that* folder and rewrites the unit to match, so an update
  can't silently install next to the copy you're actually running.
- The unit runs as `root` with `AmbientCapabilities=CAP_NET_RAW CAP_NET_ADMIN`
  so active ARP scanning works.
- Logs: `journalctl -u bamf -f`. Control: `systemctl {status,restart,stop} bamf`.
- If a firewall is in the way, open TCP 8840 (e.g. `ufw allow 8840/tcp`).

### The download as a service, without the installer

The `linux-x64` and `linux-arm64` downloads (a Raspberry Pi, for one) carry the same `bamf.service`, so they
can run as a service without building anything. As root, from the folder the download is in:

```bash
tar xzf BAMF-*-linux-arm64.tar.gz -C /opt          # or linux-x64
mv /opt/BAMF-*-linux-arm64 /opt/bamf
cp /opt/bamf/bamf.service /etc/systemd/system/
systemctl daemon-reload && systemctl enable --now bamf
```

Then open `http://<this machine>:8840`; the first time, it asks which networks to watch and for a password.
Install `libpcap0.8` first for the active ARP scan and the traffic monitor (`apt install libpcap0.8`); without
it BAMF still runs on ping sweeps. It starts at boot once the network is up, comes back after a crash (systemd
waits five seconds, then BAMF starts up: about eleven seconds in all on a Raspberry Pi 3), and stops in under a
second. Logs: `journalctl -u bamf -f`.

To update, keep the database and settings and swap the program:

```bash
systemctl stop bamf
mv /opt/bamf /opt/bamf.old
tar xzf BAMF-NEW-linux-arm64.tar.gz -C /opt && mv /opt/BAMF-NEW-linux-arm64 /opt/bamf
cp -a /opt/bamf.old/bamf.db* /opt/bamf.old/appsettings.json /opt/bamf.old/oui.csv /opt/bamf.old/themes /opt/bamf.old/backups /opt/bamf/ 2>/dev/null
systemctl start bamf
```

Delete `/opt/bamf.old` once it looks right. `linux/install.sh` does all of this for you, and snapshots the database
first, but it builds from source, which takes a few minutes and about 1 GB on a small board; this doesn't.
Tried on a 1 GB, 2-core ARM64 Debian 13 virtual machine: it started, survived a `kill -9`, came back after a
reboot, and an update kept the devices and settings. Tried on a real Raspberry Pi 3 Model B (1 GB, 64-bit Pi OS
on Debian 13, wired Ethernet) it did the same: downloaded and unpacked in under half a minute, started in about
eight seconds, found 28 devices in a two-second ARP scan (31 with the ones it learned of otherwise) with a name and
a maker for each, saw the network's DHCP server with the traffic monitor, used about 150 to 180 MB, and started by itself after a reboot. Its names arrive even
with the desktop's `avahi-daemon` running. Wi-Fi was not tried.

On a Raspberry Pi, use a proper power supply (5 V and at least 2.5 A for a Pi 3, and a good cable). With a weak one the
kernel logs `Undervoltage detected!` under load, and the Pi throttles itself and can damage the SD card;
`vcgencmd get_throttled` should read `0x0`.

Uninstall:

```bash
systemctl disable --now bamf && rm /etc/systemd/system/bamf.service && systemctl daemon-reload && rm -rf /opt/bamf
```

## Home Assistant add-on

This repository is also a Home Assistant add-on repository. In Home Assistant,
go to **Settings → Add-ons → Add-on Store → ⋮ → Repositories** and add
`https://github.com/rhc52980/BAMF_Network_Monitor`. Then install **BAMF**,
set your networks on its **Configuration** tab (or leave them empty to scan
every network the host is on), start it, and **Open Web UI**.

It runs the same image as [Docker](#docker), on the host's network with raw
network access, and keeps its database in the add-on's own storage, so it's
in your Home Assistant backups. Its options cover the networks, the scan
interval, a dashboard password, the webhook, active ARP, the traffic monitor
and MQTT. Set **MQTT broker** to your Home Assistant's own address to see
every device as a presence sensor. Anything changed in BAMF's own Settings
wins over the options. The add-on's own documentation is in
`homeassistant/bamf/DOCS.md`.

Outside Home Assistant, the same options can be tested by pointing
`BAMF_ADDON_OPTIONS` at an options file.

## Docker

An image is published to GHCR with every release, for amd64 and arm64 (so a
Raspberry Pi works). It runs on the **host's network**: ARP only sees the
network the process is actually on, and a bridged container is on Docker's
network, not yours.

```bash
docker run -d --name bamf --restart unless-stopped \
  --network host --cap-add NET_RAW --cap-add NET_ADMIN \
  -v bamf-data:/data \
  -e Bamf__Subnets__0=192.168.1.0/24 \
  ghcr.io/rhc52980/bamf:latest
```

Then open http://localhost:8840. Or with Compose: copy `docker-compose.yml`
from the repo, edit the subnet, and `docker compose up -d`.

- **Configuration** — every key in `appsettings.json` can be an environment
  variable, with `__` in place of the colon: `Bamf__ScanIntervalSeconds=30`,
  `Bamf__Password=secret`, `Bamf__WebhookUrl=https://…`, a second network as
  `Bamf__Subnets__1=…`. Or mount your own file over `/app/appsettings.json`.
  Whatever you change in the Settings view is saved in the database, so it
  survives a new image.
- **Data** — the database lives in `/data` (the `bamf-data` volume above), and so does the
  vendor-name list (`oui.csv`).
  Keep that volume across updates: `docker pull` the new tag, remove the old
  container, run the same command again.
- **Capabilities** — `NET_RAW` and `NET_ADMIN` are what the active ARP scan and
  the traffic monitor need; without them BAMF still runs on ping sweeps.
- **One BAMF at a time** — the container runs on the host's network, so it needs port 8840 on the machine, the
  same as a BAMF installed as a service (or a second container). Turn the other one off first (`systemctl disable
  --now bamf`): if both start at boot, whichever is first keeps the port and the other stops with "address already
  in use".
- **On a Raspberry Pi** — tried on a real Pi 3 Model B (1 GB, 64-bit Pi OS, `docker.io` from Debian): the
  command above as written ran it, found 30 devices, kept them across a restart, an update and a reboot, and the
  container started by itself after the reboot. The Pi OS kernel starts with `cgroup_disable=memory`, so `docker
  stats` shows no memory and a `--memory` limit does nothing; BAMF itself is not affected (it used about 180 MB).
  The image also logs a line saying port 8840 overrides its default of 8080, which is harmless.
- **Themes** — the themes folder is `/data/themes`, on the same volume, so the themes you add or remove survive a new image.
- **Tags** — `ghcr.io/rhc52980/bamf:latest` follows the newest release;
  `:1.39.0` pins a version. There's a `Dockerfile` in the repo if you'd rather
  build it yourself: `docker build -t bamf .` from the repo root.
- **On a Firewalla** — BAMF has been run in Docker directly on a Firewalla Gold Plus (Ubuntu
  22.04, Docker 20.10, host network, `NET_RAW` and `NET_ADMIN`, the data volume on the box's
  own disk), with the active ARP scan and the dashboard working. A Firewalla added under
  Firewalls is read through its cloud service whether or not BAMF runs on the box.
- **Health** — the container checks `/health` every minute, so `docker ps` shows it
  healthy or not, with or without a dashboard password. (Older images asked for
  `/api/hosts`, which a password turns into a 401, so a working BAMF showed as
  unhealthy; a container started from one keeps that check until it is recreated
  from a new image. A `healthcheck` of your own in a compose file is used as it is.)

## Using the API

Plain HTTP on the same port as the dashboard - no SDK, no tokens, no
negotiation. Everything below works from `curl`, a browser, a script, or
anything that speaks HTTP.

**Base URL**: `http://<server>:8840`

**Auth**: none unless there's a password (set in Settings or as
`Bamf:Password`). If there is, every route needs it: a browser signs in once
(see [Signing in](#signing-in)), and anything else sends HTTP Basic auth with
*any* username and that password:

```bash
curl -u x:yourpassword http://192.168.1.10:8840/api/hosts
```

With the view-only password instead, every GET works except the port scans,
and every POST and DELETE answers `403` with an `X-BAMF-ViewOnly: 1` header.
`/api/hosts` says which you are in `role`: `admin`, `viewer`, or `open` when
no password is set.

### Signing in

One address is open without a password: **`GET /health`**, for a container's health check, a
status page or any monitor. It answers `{"status":"ok"}` (HTTP 200) while BAMF is up and can
read its database, and `{"status":"unavailable"}` (503) when it can't, and says nothing else:
no version, no counts, nothing about your network. It answers HEAD too. (`/api/health` is the
Disk and database card, and needs the password like the rest.)

With a password, a browser that opens BAMF gets a sign-in page. Once signed
in, it stays signed in for 30 days, renewed while it's in use, so a wall
display or a dashboard left open doesn't get signed out. Scripts, other BAMF
servers, Home Assistant and anything else that isn't a browser send the
password with every request, with HTTP Basic auth, exactly as before.

**Settings → Security → Sign-in** sets, changes and removes the passwords.
Changing or removing one takes the current main password. They're kept in the
database, hashed, and one set there replaces the same one in
`appsettings.json`; a password from the file can be replaced there but only
removed from the file. Changing a password signs out every browser that used
the old one. **Sign out** is there too.

Five wrong passwords from the same address within 15 minutes lock that
address out for 15 minutes, whether they came from the sign-in page or a
script, and send a security alert saying so.

**Alert on a sign-in from a new address**, under **Settings → Security →
Sign-in** (off by default), covers the other half: when BAMF is signed into
with a *right* password from an address that has never signed in before, a
security alert says which address. Each of your phones and laptops is new once,
so expect a few at the start. BAMF remembers up to 200 addresses, whether or
not the alert is on, so switching it on later doesn't treat every device you
already use as new; this machine itself doesn't count.

#### A forgotten password

To take a password off, open **Settings → Security → Sign-in** and use
**Remove**; that takes the current main password. If it's been forgotten, it's
reset on the machine BAMF runs on, which only someone who can already change
`appsettings.json` can do. It clears the passwords set in Settings: BAMF is
then open (or asks for the password in `appsettings.json`, if there is one)
until a new one is set.

- **Windows, Linux or macOS:** create an empty file named `reset-password` in the
  folder with BAMF's database (`C:\BAMF`, `/opt/bamf` or `/usr/local/bamf`), then restart BAMF
  (`Restart-Service BAMF`, `systemctl restart bamf`, or on a Mac
  `sudo launchctl kickstart -k system/com.bamf`). BAMF clears the
  passwords and deletes the file. On a Mac the folder belongs to root, so create the file with `sudo touch`.
- **Docker:** run it once with `-e Bamf__ResetPassword=true`, then without.
  Or put the `reset-password` file in the `/data` volume and restart.
- **Home Assistant:** switch on **Reset a forgotten password** in the add-on's
  Configuration, restart it, then switch it off again.

`Bamf:ResetPassword` clears them once each time it's switched on, and says so
in the log while it's still on. A password in `appsettings.json` itself is
changed or removed there.

### A view-only password

Set a view-only password as well as the main one (in Settings, or
`Bamf:ViewerPassword` with `Bamf:Password`), and there are two ways
in. The main password opens everything, as before. The view-only one opens
the same dashboard, with every device, the Map, Activity and Settings, but
nothing can be changed: no renaming, no editing the Map, no settings, and no
port scans or Wake-on-LAN, since those send packets. A **View only** chip sits
in the header, the ⋯ menus and edit buttons are gone, and Settings is shown
but greyed out. It's for family, for a wall display, or for another BAMF
reading this one as a remote. Set on its own, without `Bamf:Password`, it does
nothing, because the dashboard would be open to everyone anyway; BAMF logs a
warning.

**Who changed what.** Every change made in Settings (and setup, restoring a
backup, and adding or removing a theme) is listed on the Activity tab under
**Settings changes**: when, what, with which password (the main one, the
view-only one, or none set), and from which address. Only the name of each
setting is kept, never what it was set to, so a password, a token or a
webhook URL never ends up in it. It ages out with the rest of the history
(`Bamf:HistoryRetentionDays`).

**How long alerts stay, and clearing them.** The **Alerts** card on Activity shows the newest dozen of what BAMF raised, and each is kept for the
same history window as everything else, 90 days unless you change it under Settings, then deleted. The ones the traffic monitor raises (a new
DHCP or DNS server and the like) are the newest 50, with no age limit. **Clear** on the card removes them all after you confirm. That also
takes them out of each device's history and stops them counting toward the network score's "security alerts this week", so the score
goes up; what was sent to your webhook isn't touched, and what BAMF has already alerted about is still remembered, so the same thing doesn't
come straight back. The view-only password doesn't get the button.

**What is new since you last looked.** A small number on the **Activity** tab counts the alerts and problems that have appeared
since this browser last opened Activity, so you can tell at a glance whether anything needs a look. Opening Activity clears it.
Wake notes (a Wake-on-LAN BAMF sent on a rule) aren't counted. Where you last looked is kept in this browser, so each device counts for
itself, and the very first visit counts nothing rather than everything. Switch the number off with **Count what is new on Activity**
under **Settings → Appearance**, which is also a browser setting.

The number says how many, not which. **Mark what is new on Activity**, just below it and off until you switch it on, tags them: when you
open Activity, each alert in the **Alerts** card and each row in **Problems** that appeared since you last looked gets a **new** tag and a
tint, and a line above the list says how many and since when. The tags stay for as long as you stay on Activity and are gone the next
time you come back, when "since you last looked" is the visit you just made. If more are new than the Alerts card lists, it says how
many are older than the ones shown. It reads the same "last looked" time as the number, in this browser, and stores nothing on the server.

**What went wrong inside BAMF.** The **Problems** card on the Activity tab lists BAMF's own warnings and errors since it
started: an alert a webhook refused ("wasn't taken by Discord: it answered HTTP 403"), a router that wouldn't take its password,
another BAMF that stopped answering, a scan that failed. Before, these went only to a log file on the server, so "did my alert
actually go out?" meant logging in there. A problem that repeats is one row with a count and when it began, newest first, and
**Clear** empties the list. It is kept in memory, so it starts empty after a restart, and only BAMF's own code is listed,
not the web server's. Any web address in a message is cut back to where it goes (`https://discord.com/…`), so a
webhook's secret path never appears on screen. `GET /api/problems` and `POST /api/problems/clear` do the same from a script.

**Reading.** `GET /api/hosts` is the full JSON picture - devices plus scan
metadata (`version`, `buildDate`, `subnets`, `lastScan`, per-network scan
modes). Each device carries an `id`, which is what the per-host routes take:

```bash
curl http://192.168.1.10:8840/api/hosts
curl http://192.168.1.10:8840/api/hosts.txt      # same devices, plain text
curl http://192.168.1.10:8840/api/events         # recent online/offline events
```

**Changing things.** POST with a JSON body:

```bash
# name a device (empty string clears it back to the DNS name)
curl -X POST http://192.168.1.10:8840/api/hosts/16/name \
  -H "Content-Type: application/json" -d '{"name":"Kevin PC"}'

# approve it, watch it for downtime, hide it
curl -X POST http://192.168.1.10:8840/api/hosts/16/known   -H "Content-Type: application/json" -d '{"known":true}'
curl -X POST http://192.168.1.10:8840/api/hosts/16/watch   -H "Content-Type: application/json" -d '{"watched":true}'
curl -X POST http://192.168.1.10:8840/api/hosts/16/ignore  -H "Content-Type: application/json" -d '{"ignored":true}'

# no body needed
curl -X POST http://192.168.1.10:8840/api/hosts/16/wake
curl -X POST http://192.168.1.10:8840/api/hosts/16/identify
```

**Scanning** is `GET` - it returns results rather than changing state:

```bash
curl "http://192.168.1.10:8840/api/hosts/16/portscan?ports=22,80,443"
curl "http://192.168.1.10:8840/api/portscan/ip?ip=192.168.2.50"
curl "http://192.168.1.10:8840/api/portscan/pattern?ip=*.245"
curl "http://192.168.1.10:8840/api/portscan?subnet=192.168.2.0/24"
```

### Handing the network to a script or an AI agent

Point it at `GET /api/hosts.txt` and nothing else. One request returns a
complete, current picture; the output is sorted by network then numeric IP, so
two fetches diff cleanly; and **every route that changes anything is a POST or
a DELETE**, so a consumer restricted to that one GET cannot rename, wake,
scan, or delete a thing.

## API

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/hosts` | All hosts + scan metadata (includes the running `version`). Each host has `addresses`: every address it answers on, main first, each with `subnet`, `firstSeen`, `lastSeen`, `current` and `linkUrl` |
| GET | `/api/hosts.txt` | The same devices as a plain-text fixed-width table — no JSON, no markup. For `curl`, a terminal, or pointing a read-only agent at |
| POST | `/api/hosts/{id}/identify` | On-demand device fingerprint: one ICMP echo for the TTL plus a short fingerprint-port probe. Returns the guess, TTL, and open ports, and saves the guess |
| POST | `/api/hosts/{id}/known` | Body `{"known": true}` — approve/unapprove a host |
| POST | `/api/webhook/test` | Send a test notification to `Bamf:WebhookUrl` (**Test** under Settings → Alerts). Returns `{ok:true}` or `{ok:false,error:"…"}` |
| POST | `/api/destinations/{id}/test` | Send a test to one destination: `main` for the main webhook, or another's `id`. Returns `{ok:true}` or `{ok:false,error:"…"}` |
| POST | `/api/settings/webhookkinds` | Body `{"kinds": ["devices", "status"]}` — which kinds of alert the main webhook gets: `devices`, `status`, `unusual`, `security`, `internet`, `reports`. `GET /api/settings` returns it as `webhookKinds` |
| POST | `/api/settings/destinations` | Body `{"destinations": [{"id": "…", "name": "Phone", "url": "https://…", "format": "ntfy", "kinds": ["security", "internet"], "tags": ["kids"], "notTags": []}]}` — replace the destinations besides the main webhook, up to 8. `id` blank adds one; a saved one sent with `url` empty keeps its URL. An optional `token` sets the destination's access token (sent as `Authorization: Bearer`); empty or left out keeps the saved one, `"clearToken": true` removes it, and `hasToken` in `destinations` says whether one is saved, never what it is. `GET /api/settings` returns them as `destinations`, URLs masked. `format` is `auto`, `ntfy`, `gotify`, `slack`, `telegram`, `json` or `discord`, or `email` for a destination whose `url` is `smtp://[user:password@]host[:port]/?to=a@x.com,b@x.com[&from=…][&tls=0]` (encrypted unless `tls=0`). `tags` and `notTags` (lists, any case) route by the tags on the device an alert is about: only those, never those; left out they are kept, an empty list clears them |
| POST | `/api/settings/webhookroute` | Body `{"tags": ["kids"], "notTags": []}`, either — the same routing for the main webhook. `GET /api/settings` has it as `webhookTags` and `webhookNotTags` |
| POST | `/api/settings/networks` | Body `{"networks": ["192.168.1.0/24"]}` — the networks to scan, replacing `Bamf:Subnets`, and scan them now. Private networks from /21 to /30 only; see [Networks](#networks). `GET /api/settings` returns them as `editable.networks`, with where they come from and the ones this machine is on |
| POST | `/api/settings/networks/reset` | Hand the networks back to `appsettings.json` |
| GET | `/api/settings/networks/usage?network=192.168.0.0/22&to=192.168.0.0/21` | What is filed under a network: `devices` (not forgotten), `online`, `forgotten`, the other networks scanned that hold some of them (`moveTo`), and, when `to` is given, how many the new range holds (`fitsNew`) |
| POST | `/api/settings/networks/edit` | Body `{"from": "192.168.0.0/22", "to": "192.168.0.0/21", "forgetLeft": false}` — change a network in place, keeping its place in the list, its pause and its interval, and moving the devices the new range holds. `forgetLeft` forgets the ones it doesn't. Replies with `moved`, `forgotten` and `left` |
| POST | `/api/settings/networks/remove` | Body `{"network": "192.168.0.0/22", "devices": "keep", "moveTo": null, "forgetLeft": false}` — `devices` is `keep`, `move` (into `moveTo`, one of the networks that stay) or `forget`. The last network can't be removed |
| POST | `/api/settings/mqtt` | Body `{"server": "10.0.0.2", "port": 1883, "username": "bamf", "password": null, "tls": false, "discovery": true, "topicPrefix": "bamf"}` — the MQTT broker, replacing `Bamf:Mqtt`, and connect now. `server` empty turns MQTT off. `password` null keeps the saved one, but only for the same server and port. `GET /api/settings` returns it as `editable.mqtt`, with `password` only saying whether one is saved |
| POST | `/api/settings/mqtt/reset` | Hand MQTT back to `appsettings.json` |
| POST | `/api/settings/remotes` | Body `{"remotes": [{"name": "Cabin", "url": "http://10.0.0.5:8840", "password": null}]}` — the other BAMF servers, replacing `Bamf:Remotes`, up to 8, and read them now. `password` null keeps a saved one while the name and URL stay the same. `GET /api/settings` returns them as `editable.remotes` |
| POST | `/api/settings/remotes/reset` | Hand the other BAMF servers back to `appsettings.json` |
| POST | `/api/settings/hooktoken` | Body `{"action": "generate"}` makes a new inbound-webhook token, replacing `Bamf:HookToken`, and returns it this once as `{"token": "…"}`; `{"action": "reset"}` hands it back to `appsettings.json` |
| GET | `/api/auth` | Whether BAMF asks for a password, the role you have, and where each password comes from (`settings`, `file` or none) |
| POST | `/api/settings/https` | Body `{"action": "create"}` makes a self-signed certificate for this machine, served over HTTPS on `Bamf:HttpsPort` from BAMF's next start; `{"action": "remove"}` takes it away. `GET /api/settings` returns the state as `editable.https`: `state` (`off`, `restart`, `on`, `problem` or `file`), the port, what the certificate covers, when it expires and its fingerprint |
| GET | `/api/settings/https/certificate` | That certificate alone, without its key, as `bamf.crt`, to install as trusted on a device |
| POST | `/api/settings/password` | Body `{"role": "admin"\|"viewer", "current": "…", "password": "…"}` — set, change or (with `password` empty) remove a password. `current` is the main password, needed once there is one |
| POST | `/api/signin` | Body `{"password": "…"}` — sign a browser in: sets a cookie good for 30 days. `401` for a wrong password, `429` while locked out. Open to anyone |
| POST | `/api/signout` | Sign this browser out |
| GET | `/api/setup` | Whether the first-run setup is due, with the networks and whether a password is set |
| POST | `/api/setup` | Body `{"networks": [...], "password": "…", "open": false, "skip": false}` — finish the first-run setup; `409` once it's done |
| POST | `/api/settings/active-arp` | Body `{"enabled": true}` — toggle active ARP scanning at runtime |
| POST | `/api/settings/auto-ignore-random` | Body `{"enabled": true}` — toggle auto-ignoring of randomized MACs at runtime |
| POST | `/api/settings/webhook` | Body `{"url": "https://..."}` — save the notification webhook (empty string clears it, and its access token with it). Returns a masked form; the full URL is never read back. A saved access token is dropped, and `tokenDropped` says so, if the address moves to another server |
| POST | `/api/settings/webhooktoken` | Body `{"token": "…"}` or `{"clear": true}` — the main webhook's access token, sent as `Authorization: Bearer` with every alert. 400 until a webhook is saved, or if the token has spaces or special characters or is over 500 characters. `GET /api/settings` and `/api/hosts` say only `webhookHasToken`; the token is never read back |
| POST | `/api/settings/update-check` | Body `{"enabled": true}` — toggle the daily GitHub update check. Turning it on checks immediately and returns the result |
| POST | `/api/hosts/{id}/watch` | Body `{"watched": true}` — watch a host for downtime (star toggle in the UI) |
| POST | `/api/hosts/{id}/tool` | Body `{"tool": "ping"}` (or `trace`, `path`, `dns`) — run it at that device's own address from this machine: `{"tool", "target", "ok", "lines", "summary"}`. `409` when switched off, `429` while another tool runs. `GET /api/hosts` carries `networkToolsEnabled`; `POST /api/settings/network-tools` with `{"enabled": false}` switches it |
| GET | `/api/tools` | What the Tools tab may do: `{"enabled", "anywhere", "gateways", "dnsServers", "wanTarget", "gapSeconds", "maxPorts", "commonPorts": [{"port", "service"}]}`. `anywhere` is whether an address that was typed is allowed |
| POST | `/api/tools/ping` | Body `{"hostId": 12}` or `{"target": "8.8.8.8"}` — one echo, for the live ping: `{"ok", "ms", "address", "from", "status"}` (`status` is `ok`, `timeout`, `unreachable` or `error`). `409` when switched off, or for a typed target while that is off; `429` when too many are going at once |
| POST | `/api/tools/run` | Body `{"tool": "trace", "hostId": 12}` or `{"tool": "http", "target": "https://example.com"}`; `tool` is `trace`, `path`, `dns`, `http` or `port` (`"ports": "22,80,8000-8010"` for the last). Returns `{"tool", "target", "address", "note", "data"}`; `data` for a trace or path ping is `{"hops": [{"n", "address", "name", "ms"…}], "summary", "finding"}` (path ping hops carry `lossPercent`, `min`, `avg`, `max` and `silent`), for `dns` `{"reverse", "compare": {"answers": [{"label", "server", "ms", "addresses", "status"}], "agree", "summary"}}`, for `http` `{"steps": […timings…], "cert", "summary", "ok"}`, for `port` `{"tested", "open", "ms", "summary"}`. A device BAMF knows needs no switch; a typed target needs **Tools to any address** (`409`), is checked (`400` with the reason), and waits `gapSeconds` between runs (`429`) |
| POST | `/api/tools/diagnose` | The "Why is it slow?" check: `{"steps": [{"key", "label", "target", "status", "ms", "detail"}], "level", "verdict"}`, `status` being `ok`, `slow`, `fail` or `skipped` and `level` `ok`, `warn` or `bad` |
| POST | `/api/tools/anywhere` | Body `{"tool": "trace", "target": "8.8.8.8"}` (`tool` is `ping`, `trace` or `path`; `target` an IPv4 address or a name) — run it at an address that was typed, from this machine: `{"tool", "target", "ok", "lines", "summary"}`. `400` with the reason for a target that isn't acceptable, `409` while it is switched off, `429` while another tool runs or less than eight seconds after the last. Main password only |
| POST | `/api/settings/trace-anywhere` | Body `{"enabled": true}` — switch ping and trace to any address on or off (off by default). `GET /api/hosts` carries `traceAnywhereEnabled` |
| POST | `/api/hosts/{id}/snooze` | Body `{"minutes": 120}` — hold back that device's alerts for a while, up to a week; `0` ends the snooze. Returns `{"snoozedUntil"}`, which `/api/hosts` also carries per device |
| POST | `/api/hosts/{id}/ignore` | Body `{"ignored": true}` — hide a host from main views and suppress its alerts/history |
| POST | `/api/hosts/{id}/note` | Body `{"note": "..."}` — save a free-text note (max 500 chars) |
| POST | `/api/hosts/{id}/link` | Body `{"link": "8006"}` — per-host link override: bare port, `:port/path`, or a full URL with an optional `{ip}`. Empty clears it. Returns the resolved `linkUrl` |
| POST | `/api/hosts/{id}/name` | Body `{"name": "Kevin's PC"}` — set a friendly name (empty string clears it). In the UI, click a host's name to edit it. |
| POST | `/api/hosts/{id}/wake` | Send a Wake-on-LAN magic packet to the host (button appears on offline hosts) |
| GET | `/api/hosts/{id}/portscan` | On-demand port check for one host. Optional `?ports=22,80,8000-8100` for a custom set (default: 34 common ports) |
| GET | `/api/portscan` | On-demand port scan across online hosts. Optional `?ports=...` and `?subnet=...` |
| GET | `/api/portscan/ip` | On-demand port check for any IP: `?ip=192.168.1.50`, optional `?ports=...`. The address need not be a known host; private ranges only (400 otherwise) |
| GET | `/api/portscan/pattern` | Wildcard scan: `?ip=*.245`, optional `?ports=...`. Expands only across configured subnets, capped at 256 addresses |
| GET | `/api/events` | Network-wide activity feed (recent online/offline events, all hosts) |
| GET | `/api/hosts/{id}/events` | One host's online/offline event history |
| GET | `/api/settings/export` | The portable settings as one JSON file: `{"bamfSettings": 1, "settings": {...}, "alertRules": [...], "remotes": [...]}`. No secrets, nothing about this site, no rules about one device. See [Export and import the settings](#export-and-import-the-settings) |
| POST | `/api/settings/import` | Body: such a file. Applies what it holds and leaves the rest, answering `{"applied", "rules", "rulesSkipped", "remotes", "ignored"}`; a file BAMF can't use is a 400 and changes nothing |
| GET | `/api/layout` | The recorded layout as one JSON file: switches and their kinds, uplinks and port labels; each device's placement, name, note, link, flags, type, tags and combined cards; declared gateways; type icons; Map positions. Devices are keyed by MAC and switches by their place in the file |
| POST | `/api/layout` | Body: a file from `GET /api/layout`. Replaces the recorded layout. Returns `{"devices", "switches", "skipped"}`, `skipped` being the MACs this server hasn't seen, whose settings wait for a later import |
| GET | `/api/hosts/{id}/presence?weeks=4` | When a device is usually online: `grid`, 7 rows (Monday first) of 24 hours, each the share of that hour it was online over the last `weeks` (1 to 12), or `null` before BAMF first saw it. Server's local time |
| GET | `/api/changes?days=7` | What changed over the last `days` (1 to 90): `arrived`, `left`, `moved` (with `detail` "old → new"), `opened` and `closed` ports, and `alerts` counted by kind |
| GET | `/api/hosts/{id}/timeline` | One device's story, newest first: `[{"at", "kind", "text"}]`, kinds `first`, `online`, `offline`, `address`, `port`, `portclosed` and `alert:<kind>` |
| GET | `/metrics` | Prometheus text exposition: see [Prometheus metrics](#prometheus-metrics). `/api/prometheus` redirects here |
| POST | `/api/scan` | A sweep now, of every network or `?subnet=192.168.1.0/24`: the Scan menu's. Returns `{ok, networks}`, or 400 for a network BAMF doesn't scan |
| POST | `/api/hooks/scan` | Ask for a scan now, of every network or `?subnet=192.168.1.0/24`. See [Inbound webhooks](#inbound-webhooks) |
| POST | `/api/hooks/wake/{mac}` | Send a Wake-on-LAN packet to a MAC (`AA:BB:…`, `AA-BB-…` or `AABB…`), known to BAMF or not |
| GET | `/api/remotes` | The other BAMF servers being watched, their status, and their devices |
| GET | `/api/settings/log` | The last 50 changes made in Settings, newest first, each `{"at", "what", "who", "address"}` |
| GET | `/api/unusual` | What unusual activity has been noticed: open now, and anything from the last day, each `{"id", "hostId", "kind", "at", "title", "detail", "resolvedAt", "open", "normal"}`; `kind` is `offline`, `hour` or `slow`. With `enabled`, and how many devices are `watching` and `learning` |
| POST | `/api/unusual/{id}/normal` | "That's normal": that kind of finding isn't raised for that device for 30 days, and this one is closed |
| POST | `/api/settings/unusual` | Body `{"enabled": false}` — switch unusual activity off, or back on |
| GET | `/api/score` | The network score: `{"enabled", "value", "word", "reasons": [{"text", "points"}], "history": [{"date", "value"}]}`, the history one reading a day for a month |
| POST | `/api/settings/score` | Body `{"enabled": false}` — switch the network score off, or back on |
| GET | `/api/all-quiet` | The daily note: `{"enabled", "hour", "lastSent", "next", "timeZone"}` |
| POST | `/api/settings/all-quiet` | Body `{"enabled": true, "hour": 8}`, either or both — the daily note's switch and hour (the server's local time) |
| GET | `/api/all-quiet/preview` | What today's note would say: `{"title", "text", "quiet"}` |
| POST | `/api/all-quiet/send` | Send today's note now, to every destination that gets reports |
| GET | `/api/flows` | Where devices talk on the internet: per device `{"mac", "hostId", "name", "ip", "networks", "newThisWeek", "bytes", "firstSeen", "learning", "watched", "top": [{"net", "sample", "bytes", "lastSeen"}]}`, biggest first; with `enabled`, `spikeAlert`, `firstWeekReport`, whether the traffic monitor is `listening`, `learnDays` and `maxKnownForAlert` |
| POST | `/api/settings/flow-watch` | Body `{"enabled": false}` — stop watching where devices talk and noticing scans, or start again |
| POST | `/api/settings/spike-alert` | Body `{"enabled": false}` — switch the bandwidth spike alert off, or back on |
| GET | `/api/flows/map` | Where devices talk, from the other end, and scans said lately, for the 3D tab: `{"enabled", "destinations": [{"net", "sample", "firstSeen", "lastSeen", "bytes", "isNew", "devices": [hostId]}], "scans": [{"hostId", "what", "count", "target", "at"}]}`, the most recently used first, at most 24 destinations; scans are kept in memory for two hours and listed for thirty minutes |
| GET | `/api/compare` | The last so many days against the same number before them: `?days=` one to 45, default 7. `{"days", "now": {"from", "to"}, "before": {"from", "to"}, "metrics": [{"key", "label", "now", "before", "unit", "better"}], "summary"}`; `better` is `up`, `down` or null for which way is the good one, `summary` the sentence the report uses |
| GET | `/api/traffic/usage` | What each device has moved, for the 3D usage skyline: `?hours=` one to 720, default 24. `{"hours", "since", "devices": [{"hostId", "rx", "tx"}]}` in bytes, biggest first, from the hourly traffic history (a machine's extra cards added to it); devices that moved nothing are left out |
| GET | `/api/timeline` | The days to replay: `?hours=` one to 720 (30 days), default 24. `{"from", "to", "hosts": [{"id", "first", "online0"}], "events": [{"h", "type", "at"}], "outages": [{"start", "end", "local"}], "unusual": [{"hostId", "at", "resolvedAt", "title"}]}`. `online0` is whether the device was online at `from`; events are oldest first |
| GET | `/api/service-watch` | The service watch: `{"enabled", "max", "bucketMinutes", "failsToAlert", "services": [{"id", "hostId", "name", "device", "ip", "kind", "port", "path", "https", "slowMs", "state", "strip", "uptime", "ms", "error", "downSince", "lastDown": {"at", "minutes"}, "checks"}], "suggestions": [{"hostId", "device", "ip", "name", "kind", "port", "https", "path"}], "devices": [{"id", "name", "ip"}]}`. `state` is `up`, `slow`, `down`, `off` (its device is off) or `waiting`; `strip` is 48 characters, half an hour each, oldest first: `u` up, `d` down, `s` slow, `o` device off, `n` no readings |
| POST | `/api/service-watch` | Body `{"hostId", "kind": "web" or "port", "port", "path", "https", "name", "slowMs"}` — watch a service on a device BAMF knows; 409 if it is already watched or thirty are |
| POST | `/api/service-watch/try` | The same body; checks once without saving and answers `{"ok", "ms", "slow", "error", "url", "summary"}` |
| DELETE | `/api/service-watch/{id}` | Stop watching a service, and drop its readings |
| POST | `/api/settings/service-watch` | Body `{"enabled": false}` — switch the service watch off, or back on |
| GET | `/api/watchlists` | The watchlists: `{"enabled", "max", "maxPatterns", "defaultCooldownHours", "minCooldownHours", "maxCooldownHours", "keepDays", "log": {"path", "set", "reading", "error", "archiveError", "lastRead", "connectionsReading", "connectionsError", "newestDns", "newestSsl"}, "lists": [{"id", "name", "on", "patterns", "scope", "devices", "except", "cooldownHours", "alert", "hits7d", "lastHit"}], "devices": [{"mac", "name", "ip"}], "recent": [{"id", "at", "listId", "list", "mac", "ip", "device", "domain", "pattern", "alerted", "kind"}]}`. `scope` is `all` or `some`; `devices` and `except` are MAC addresses; `alert` is `lookups`, `connections` or `both`; `kind` is `lookup`, `connected`, `incomplete` or `sinkholed` |
| GET | `/api/watchlists/hits` | The history, newest first: `?list=` one list's id, `?limit=` up to 1000, default 200. The same rows as `recent`; a connection's row has `destIp`, `destPort` and `tls` (empty, `null` and empty when unknown) |
| GET | `/api/watchlists/hits.csv` | All the history kept, newest first, as a CSV file: time (UTC), list, device, IP and MAC address, domain, matched pattern, what happened, whether it was alerted, and for a connection the destination address, port and TLS version |
| POST | `/api/watchlists` | Body `{"name", "patterns": "one name per line", "scope", "devices": [mac], "except": [mac], "cooldownHours", "alert", "on"}` — make a list. 400 with `{"error"}` in plain words when something is wrong; 409 at 20 lists |
| PUT | `/api/watchlists/{id}` | The same body — change a list |
| DELETE | `/api/watchlists/{id}` | Delete a list and its history |
| POST | `/api/settings/watchlists` | Body `{"enabled": true}` — switch the watchlists on, or back off. Off by default |
| GET | `/api/syslog` | Firewall events: `{"enabled", "port", "defaultPort", "allow": [ip], "mostAllowed", "alertBlocks", "keepDays", "alertWaitHours", "listening", "error", "since", "stats": {"received", "refused", "lastRefused", "rateLimited", "notUnderstood", "passed", "blocks", "noDevice", "overflow"}, "unrecognised": [{"at", "from", "text"}], "recent": [{"hour", "last", "mac", "ip", "device", "dst", "port", "proto", "iface", "count"}]}`. The counts and `unrecognised` are in memory since it was switched on |
| GET | `/api/syslog/blocks` | What the firewall blocked, newest first: `?device=` a device's MAC (or its address when it has none), `?limit=` up to 1000, default 200. The same rows as `recent` |
| GET | `/api/syslog/summary` | For a script or an assistant to read: `?hours=` (1 to 336, default 24) gives `{"hours", "since", "devices": [{"device", "mac", "ip", "blocks", "last", "top": [{"dst", "port", "proto", "count", "last"}]}]}`, busiest device first, its five busiest destinations each |
| POST | `/api/settings/syslog` | Body any of `{"enabled", "port", "allow": "one IPv4 address per line", "alertBlocks"}`; what is left out is kept. The answer is the same as `GET /api/syslog`, so it says whether the port opened. 400 with `{"error"}` in plain words for a bad port or address |
| GET | `/api/dhcp-probe` | The DHCP check: `{"enabled", "hours", "alertOnSilence", "nextDue", "clientMac", "last": {"at", "error", "networks": [{"subnet", "selfIp", "error", "offers": [{"server", "mac", "offered", "mask", "gateways", "dns", "domain", "leaseSeconds", "ntp"}]}]}}` |
| POST | `/api/settings/dhcp-probe` | Body `{"enabled": true, "hours": 24, "alertOnSilence": true, "alertOnGateway": true}`, any of them — on or off, how often (1 to 168 hours, 24 by default), whether to alert when a network's DHCP goes quiet, and whether to alert when an offer names a different gateway |
| GET | `/api/off-hours` | `{"enabled", "devices": [{"hostId", "from", "to", "days", "text"}]}`: every device with hours it should be off. `GET /api/hosts` gives each host's `offHours` (the same, or null) |
| POST | `/api/hosts/{id}/off-hours` | Body `{"from": "23:00", "to": "07:00", "days": 127}` — the hours a device should be off, in the server's local time; `days` is a bitmask of the days the window starts on, Monday 1 to Sunday 64 (127, every day, if left out). An empty `from` clears them. 400 with `{"error"}` for times that aren't `HH:mm`, the same start and end, no days, or a device that is gone |
| POST | `/api/settings/off-hours-alert` | Body `{"enabled": false}` — the alert for a device found on in its off hours. On by default |
| GET | `/api/clock` | The clock check: `{"enabled", "server", "serverSetting", "maxSeconds", "last": {"at", "server", "offsetSeconds", "roundTripMs", "error"}}`. `offsetSeconds` is positive when this machine's clock is behind |
| POST | `/api/settings/clock-check` | Body `{"enabled": true}` — the clock check on or off; switching on asks at once. Off by default |
| POST | `/api/settings/clock` | Body `{"server": "time.example.org", "maxSeconds": 30}`, either — the time server (blank for the default; a name or address) and how many seconds out the clock may be (1 to 3600, 30 by default) before it alerts |
| POST | `/api/clock/run` | Ask now, whatever the schedule; 429 if asked less than ten seconds ago |
| GET | `/api/ddns` | The dynamic DNS hook: `{"enabled", "hasUrl", "url", "updated", "last": {"at", "ip", "ok", "status", "reply", "error"}, "externalIp"}`. `url` is only where it goes (`https://www.duckdns.org/…`), never the token or password in it; `updated` is the address last accepted |
| POST | `/api/settings/ddns` | Body `{"enabled": true, "url": "https://…?ip={ip}"}`, either — the switch and the update URL (400 if it isn't an http or https URL, or if switched on without one). An empty `url` forgets it and switches the hook off. Switching on updates at once |
| POST | `/api/ddns/run` | Update now, whatever the address and the schedule; 409 without a URL, 429 if updated less than ten seconds ago |
| POST | `/api/dhcp-probe/run` | Ask now, whatever the schedule, and answer as `GET /api/dhcp-probe` does; 429 if asked less than ten seconds ago |
| POST | `/api/settings/first-week-report` | Body `{"enabled": false}` — switch a new device's first-week report off, or back on |
| GET | `/api/alerts` | Alerts BAMF raised, newest first: rules, ports, DHCP and DNS, each `{"at", "kind", "title", "detail", "key", "acked", "escalated"}`. `key` names the alert for `/api/alerts/ack`; `acked` and `escalated` are when it was acknowledged and when it was sent on, or null |
| POST | `/api/alerts/ack` | Body `{"key": "a:12"}` for one alert (a `key` from the list), or `{"all": true}` for every alert showing — acknowledge them, so they are never escalated. `{"acknowledged": n}` |
| GET | `/api/escalation` | Escalating unacknowledged alerts: `{"enabled", "minutes", "to", "toName", "kinds", "groups", "waiting"}`. `waiting` is how many watched alerts raised since it was switched on are not acknowledged or sent on yet |
| POST | `/api/settings/escalation` | Body `{"enabled": true, "minutes": 15, "to": "<destination id>", "kinds": ["security"]}`, any of them. `to` is `main` or an id from the destinations; `kinds` are `security` and `status`; 1 to 1440 minutes. 400 for anything else, or for switching on without a destination or a kind. Only alerts raised after it is switched on count |
| POST | `/api/alerts/clear` | Empty the Alerts card: every alert BAMF has kept and the ones the traffic monitor raised. Answers `{"cleared": n}` |
| GET | `/api/settings/rules` | The alert rules, quiet hours and port watch: `{"rules": [...], "quiet": {"from", "to", "digest", "now", "held"}, "portWatch"}` |
| POST | `/api/settings/rules` | Body: the whole rule list, each `{"id", "name", "kind": "offline"\|"online"\|"hours", "target": "any"\|"watched"\|"tag:kids"\|"host:12", "minutes", "from", "to", "enabled"}`. `id` empty for a new rule |
| POST | `/api/alerts/pause` | Body `{"minutes": 60}` — hold every alert for that long (up to 4320, three days) and send what was held as one summary when it ends; `0` ends a pause now. `409` when Pause alerts is switched off. `GET /api/hosts` carries `pauseEnabled` and `alertsPausedUntil` |
| POST | `/api/settings/pause` | Body `{"enabled": false}` — switch the Pause alerts control off or on; off also ends a running pause |
| POST | `/api/settings/restart-alert` | Body `{"enabled": false}` — switch the alert for BAMF starting again after stopping unexpectedly off or on. `GET /api/hosts` carries `restartAlertEnabled` |
| GET | `/api/settings/alert-behaviour` | How alerts are sent: `{"retry", "cascade", "flapAlert", "flapHold", "flapDrops", "retryQueued"}` — `retryQueued` is how many alerts are waiting to be tried again |
| POST | `/api/settings/alert-behaviour` | Body with any of `{"retry": true, "cascade": true, "flapAlert": true, "flapHold": false, "flapDrops": 4}` (3 to 20); what is left out stays as it was. See [When alerts fail, or come in bunches](#when-alerts-fail-or-come-in-bunches) |
| POST | `/api/settings/quiet` | Body `{"from": "23:00", "to": "07:00", "digest": true}` — quiet hours in the server's local time; empty times clear them |
| POST | `/api/settings/port-watch` | Body `{"enabled": true}` — scan every online known device's common ports daily at 4 am |
| POST | `/api/settings/night` | Body `{"enabled": true, "from": "21:00", "to": "06:00", "theme": "nightstreet"}` — Night mode: every dashboard wears that theme between those clock times. `GET /api/settings` returns it as `editable.night`; `GET /api/hosts` as `night` |
| GET | `/wall` | The wall display page. `?net=<cidr>` shows one network. See [Wall display](#wall-display) |
| POST | `/api/settings/arp-watch` | Body `{"enabled": false}` — the ARP watch: IP conflicts, the gateway's MAC changing, another device claiming the gateway. On by default |
| POST | `/api/settings/cert-watch` | Body `{"enabled": false}` — the certificate watch: HTTPS certificates read every morning, with expiry alerts. On by default |
| GET | `/api/ipv6` | The IPv6 watch: `enabled`, `lastRead`, `error`, and `onlyIpv6`, MACs seen over IPv6 this week that never answered the IPv4 scan. Devices' own IPv6 addresses are `ipv6` in `/api/hosts` |
| POST | `/api/settings/ipv6-watch` | Body `{"enabled": false}` — turn the IPv6 watch off or on. On by default |
| POST | `/api/settings/takeover-alert` | Body `{"enabled": false}` — the address takeover alert: a device found at an address another device, still online, was answering at. On by default |
| POST | `/api/settings/ra-watch` | Body `{"enabled": false}` — turn the router advertisement watch (an alert for a new IPv6 router) off or on. On by default |
| POST | `/api/settings/dns-bypass-watch` | Body `{"enabled": false}` — the card on Activity listing devices that ask a DNS server other than the network's own. On by default |
| POST | `/api/settings/dns-bypass-alert` | Body `{"enabled": true}` — an alert, once per device, the first time it asks such a server. Off by default |
| POST | `/api/settings/same-device-hints` | Body `{"enabled": false}` — the Same phone, new address? suggestions. On by default |
| GET | `/api/dns-filter` | The Pi-hole, AdGuard Home or NextDNS reader: `{"enabled", "configured", "provider", "url", "profile", "user", "hasSecret", "insecure", "clientLog": {"on", "path", "gateway", "error", "lines", "archive", "archiveError", "archiveFiles"}, "last": {"at", "provider", "total", "blocked", "percent", "error", "clients": [{"ip", "name", "hostId", "queries", "blocked", "mac", "viaLog"}], "domains": [{"domain", "reason", "count"}], "log": {"gateway", "attributed", "several", "notFound", "before", "capped", "since", "error", "gaps", "archiveError"}}}`. `last` is null until it has read. The password or key is never returned; `hostId` is the device BAMF knows at that address (or, for a NextDNS device with no address, by that name; for a `viaLog` device, by its MAC), or null; `viaLog` marks a device named by the router's own DNS log, and `log` says how its blocks were sorted (null with the log off); `domains` is the names blocked most, with the list or rule NextDNS gave as `reason` |
| POST | `/api/settings/dns-filter` | Body `{"enabled": true, "provider": "pihole", "url": "http://192.168.2.5", "user": "", "secret": "…", "insecure": false}`, any of them. `provider` is `pihole`, `adguard` or `nextdns`; a trailing `/admin` is dropped; 400 for an address that isn't http or https or carries a login, or for switching on without one. For `nextdns` give `profile` (the ID, or the address of its page on my.nextdns.io) and the API key as `secret`. An empty `url` or `profile` forgets it and switches reading off; an empty `secret` forgets the password. For the router's log give any of `clientLogPath` (the whole path of the file; empty forgets it and switches it off), `clientLogGateway` (the router's name or ID in NextDNS) `clientLogArchive` (the whole path of the folder of the router's older log files; empty forgets it) and `clientLogOn` (400 without a path). Changing the provider forgets the saved password (unless a new one comes in the same request), the last read, and switches reading off, so a Pi-hole password is never sent to NextDNS. Switching on reads at once |
| GET | `/api/dns-filter/blocks?mac=&ip=` | What one device had blocked, from the router's DNS log (by MAC address, else IP address; 400 with neither): `{"on", "asOf", "blocked", "events": [{"at", "domain", "type", "reason", "more"}]}`, newest first, at most 500. `on` is false, and `events` empty, while the router's log is off. Only lookups that exactly one device asked for. Kept in memory, never stored |
| GET | `/api/dns-filter/blocks/unattributed` | The blocked lookups the router's log could not give to one device: `{"on", "asOf", "held", "totals": {"several", "notFound", "before"}, "events": [{"at", "domain", "type", "reason", "more", "why", "candidates": [{"mac", "ip", "name"}]}]}`, newest first, at most 500. `why` is `several`, `notfound` or `before`; `candidates` is only for `several`. Kept in memory, never stored |
| GET | `/api/dns-filter/blocks/unattributed/export` | The same as a CSV (UTF-8, with the reason in words and who could have asked). 409 while the router's log is off |
| GET | `/api/dns-filter/blocks/export?mac=&ip=` | The same lookups as a CSV (UTF-8, newest first): one device with `mac` or `ip`, or every device that has some with neither. 409 while the router's log is off; a name that starts like a spreadsheet formula is made text |
| POST | `/api/dns-filter/run` | Read now, whatever the schedule and even with the switch off; 409 without an address, 429 if read less than ten seconds ago |
| GET | `/api/same-device` | `{"enabled", "groups": [{"key", "name", "keepId", "members": [{"id", "mac", "ip", "subnet", "online", "ignored", "firstSeen", "lastSeen"}]}]}`: records with a made-up MAC that share a name, are never online together and aren't combined already. `groups` is empty with the switch off |
| POST | `/api/same-device/combine` | Body `{"key": "…"}` (a `key` from the list) — combine the group into one device: the others become network cards of `keepId`, the one seen most recently. `{"combined", "error"}`; 400 for a suggestion that isn't on offer any more |
| POST | `/api/same-device/dismiss` | Body `{"key": "…"}` — stop offering that group; it is offered afresh if another record joins it |
| GET | `/api/notes` | The Notes card on Activity: `{"text", "updatedAt", "max"}`. `updatedAt` is empty until something has been saved |
| POST | `/api/notes` | Body `{"text": "…", "based": "<updatedAt>"}` — save the notes (20,000 characters at most; 400 over that). With `based`, a save is refused with 409 and `{"error", "text", "updatedAt"}` if the notes were saved since that stamp; leave `based` out to write regardless |
| GET | `/api/free-ips?days=90` | For each IPv4 network: `size`, `used`, `free`, the longest `runs` of free addresses and a `suggestion`. Used means seen in the last `days` (default 90), plus every device's current address, the gateway and this machine |
| GET | `/api/router-import` | Router import status: `kind`, `host`, `enabled`, `lastRun`, `count`, `error`, and for UniFi's traffic counts `traffic`, `trafficAt`, `trafficClients`, `trafficError` |
| POST | `/api/router-import/run` | Read the router's list now; `502` with the status if it failed |
| POST | `/api/router-import/apply` | Body `{"overwrite": false}` — copy router names into BAMF's own names, only for devices without one unless `overwrite`. Returns `{ "named": 3 }` |
| GET | `/api/greynoise` | The GreyNoise check: `enabled`, and the last `result` (`ip`, `noise`, `riot`, `classification`, `lastSeen`, `message`, `error`, `checkedAt`) |
| POST | `/api/settings/greynoise` | Body `{"enabled": true}` — turn the daily GreyNoise check on (it checks straight away) or off. Off by default |
| GET | `/api/dns` | The DNS watch: `enabled`, the `canaries` (names and their fixed addresses), and the last `result`: `{"checkedAt", "servers", "server", "wrongAnswers": [{"name", "got", "expected"}], "inventsAnswers", "invented", "newServers", "error"}` |
| POST | `/api/settings/address-watch` | Body `{"enabled": true}` and/or `{"minutes": 1440}` — alert when the public IP address changes: checks every 15 minutes unless `minutes` is 30, 60, 360, 720 or 1440 (anything else is a 400), once now when switched on, which also takes today's address as the starting point. What is left out is left as it was. Returns `{"enabled", "minutes", "externalIp", "error"}`. Off by default |
| POST | `/api/settings/sign-in-alert` | Body `{"enabled": true}` — a security alert when BAMF is signed into from an address that never has been. Off by default |
| POST | `/api/settings/dns-watch` | Body `{"enabled": true}` — turn the hourly DNS watch on (it checks straight away) or off. Off by default |
| POST | `/api/dns/check` | Ask the questions now; 409 while the watch is off |
| POST | `/api/settings/wan-quality` | Body `{"enabled": false}` — switch the internet quality alerts (lost pings, jitter, slow DNS) off, or back on |
| POST | `/api/settings/latency-alert` | Body `{"enabled": true, "ms": 250}`, either or both — the alert for a watched device slow to answer, and the ms it has to reach (20–5000) |
| POST | `/api/greynoise/check` | Check GreyNoise now; `409` while the check is off |
| GET | `/api/security` | What the hygiene card needs beyond `/api/hosts`: `certs` (per device and port: `subject`, `issuer`, `notAfter`, `selfSigned`, `error`), `upnp` (routers that answered a UPnP search), `gatewayMacs` (each network's gateway and the MAC last seen for it), `checkedAt` |
| POST | `/api/security/check` | The health check: scans every online known device's common ports, searches for UPnP routers and reads every HTTPS certificate. Returns the same as `GET /api/security`; `409` if a check is already running |
| POST | `/api/ports/watch` | Run that scan now; returns how many newly open ports it found |
| GET | `/api/hosts/{id}/ports` | Every port found open on a device, open now or once: `{"port", "service", "firstSeen", "lastSeen", "open"}`. A port scan (`/api/hosts/{id}/portscan`, which now returns `{"ports", "newlyOpen"}`) records here |
| GET | `/api/hosts/{id}/traffic` | Bytes per hour for a device over the last 7 days (`?days=` for more): `[{"hour", "rx", "tx"}]` |
| POST | `/api/settings/backup` | Body `{"enabled": true, "hour": 3, "keep": 7, "copyTo": "\\\\nas\\bamf"}`, any of them: the nightly backups. `copyTo` empty means no second copy; a folder is checked by writing there before it's saved. `GET /api/settings` returns them as `editable.backup`, with the last one's result and how many are kept |
| POST | `/api/settings/backup/copyto/reset` | Hand the second folder back to `Bamf:Backup:CopyTo` in `appsettings.json` |
| POST | `/api/settings/backup/run` | Take tonight's backup now |
| GET | `/api/backup/saved` | The backups in `backups/` beside the database, newest first, each `{"name", "kind", "at", "size"}`; `kind` is `nightly`, `before an update` or `before a restore`. Refused with the view-only password |
| POST | `/api/backup/saved/restore` | Body `{"name": "nightly-20260930.db"}` — put one of those back, keeping the database it replaces. Only a file name in that folder is accepted |
| GET | `/api/backup` | The whole database as one SQLite file, named `bamf-YYYYMMDD-HHMM.db`, taken while BAMF runs. Refused with the view-only password, since it carries the saved webhook URL and the MQTT and other servers' passwords |
| POST | `/api/settings/alertnudge` | Body `{"off": true}` — hide the dashboard's "Alerts are off" banner; `false` brings it back |
| POST | `/api/backup/restore` | The body is a backup file. Checked, then swapped in for the database; the one it replaces is kept in `backups`. Answers `{"ok": true, "kept": "bamf-before-restore-….db"}`, or `400` with the reason it was turned down |
| POST | `/api/settings/report` | Body `{"schedule": "daily", "hour": 8, "day": 1}` — the scheduled report: `off`, `daily`, `weekly` or `monthly`, the hour (0–23, the server's local time) and, for weekly, the day (0 Sunday to 6 Saturday). Monthly goes out on the 1st |
| POST | `/api/reports/send` | Send the report now, whatever the schedule; returns what was sent |
| GET | `/api/reports/preview` | The report as it would be sent |
| GET | `/api/traffic` | The traffic monitor's status, the switches and router counting traffic (`sources`), the top talkers with their strips and `source`, the DHCP and DNS servers and IPv6 routers (`ra`) seen, `dnsBypass` (`enabled`, `alert`, `known`, the network's own DNS in `own`, and the `devices` asking another with each server and its lookups) and the watch alerts. `GET /api/hosts` carries each host's `traffic` (`rx`, `tx` bytes per second; `rxTotal`, `txTotal`; `source`: `capture`, `switch` or `router`, with `where`) and `dns` (the servers it asks) |
| POST | `/api/traffic/trust` | Body `{"kind": "dhcp", "ip": "192.168.1.1", "trusted": true}` — trust a DHCP or DNS server so it never alerts, or forget it so it counts as new again. For an IPv6 router, `"kind": "ra"` and its MAC as `ip` |
| GET | `/api/hosts/{id}/latency` | One host's latency samples over the last 24 hours (`?hours=` for more): `[{"at", "ms"}]`, `ms` null where the echo went unanswered. `GET /api/hosts` carries each host's latest as `latencyMs`, and its uptime over 7 and 30 days as `uptime7` and `uptime30` (percent) |
| POST | `/api/settings/device-details` | Body `{"enabled": true}` — switch the Details section on or off (off by default). Saved details are kept when it is off |
| GET | `/api/hosts/{id}/details` | One device's details: `{"make", "model", "serial", "firmware", "purchased", "boughtFrom", "warranty", "watts", "address", "custom": [{"label", "value"}], "updated"}`, or `{}`. 409 while the feature is off. `GET /api/hosts` carries each host's `details` (null when none) and `deviceDetailsEnabled` |
| POST | `/api/hosts/{id}/details` | Body as above, replacing what was saved; dates are `YYYY-MM-DD`, `address` is `""`, `"static"`, `"reserved"` or `"dynamic"`, `watts` 0 to 100000, up to 20 `custom` rows with distinct labels. All empty clears it. 400 with `{"error"}` when something can't be kept; 409 while the feature is off |
| GET | `/api/details/export` | The details as a CSV, one row a device with a column for each custom label. `?all=1` includes every device. 409 while the feature is off |
| POST | `/api/hosts/{id}/tags` | Body `{"tags": ["kids", "IoT"]}` — replace a device's tags (up to 20, each up to 24 characters, no commas). `GET /api/hosts` lists each host's `tags` |
| GET | `/api/hosts/{id}/ips` | One host's address history: each main address it has had, with when it began and ended |
| POST | `/api/hosts/bulk` | Body `{"ids": [3, 7], "action": "known", "tag": "kids", "minutes": 60}` — one change to up to 500 devices. `action` is `known`, `unknown`, `watch`, `unwatch`, `ignore`, `unignore`, `forget`, `restore`, `snooze` (needs `minutes`, up to a week), `unsnooze`, `tag` or `untag` (need `tag`). Answers `{"done", "missing", "failed": [{"id", "error"}]}`; a device that can't take it doesn't stop the rest. `409` when Select mode is switched off. `GET /api/hosts` carries `bulkEnabled` |
| POST | `/api/hosts/bulk/restore` | Body `{"states": [{"id": 3, "known": true, "watched": true, "ignored": false, "forgotten": false, "tags": ["kids"], "snoozedUntil": null}]}` — put each device back to that state (the dashboard's Undo): `{"done", "missing", "failed"}`. Up to 500; `409` when Select mode is switched off |
| POST | `/api/settings/bulk` | Body `{"enabled": false}` — switch Select mode off or on |
| POST | `/api/hosts/{id}/forget` | Body `{"forgotten": true}` — soft-delete to the Forgotten tab (reversible) |
| DELETE | `/api/hosts/{id}` | Permanently delete a host and its history (from the Forgotten tab) |
| POST | `/api/switches` | Body `{"kind": "switch", "name": "Office SG108E", "ports": 8, "subnet": "192.168.1.0/24", "hostId": 0, "uplink": "switch", "uplinkSwitch": 1, "uplinkPort": 16}` — add a switch, router or access point to the recorded layout. `kind` is `switch` (the default), `router`, `ap`, `virtual`, `ssid` or `vpn`; a virtual switch takes `runsOn` (the id of the machine it runs on) instead of a device, uplink or port count, and a wireless SSID takes `runsOn` as the id of its access point (a switch record of kind `ap`), with an optional `subnet` for its own network. Devices on a virtual switch, SSID or VPN are recorded with port 0. `uplink` is `""` (not recorded), `"router"` or `"switch"`. With a `hostId`, the network comes from that device. Returns the switch, or 400 with `{"error": "…"}` |
| POST | `/api/switches/{id}` | Same body — update a switch. Refuses loops and ports that would strand recorded devices |
| DELETE | `/api/switches/{id}` | Delete a switch. Devices recorded on it go back to unrecorded; switches plugged into it lose that uplink |
| GET | `/api/cutover` | The snapshots kept (`id`, `name`, `at`, `devices`, `online`) and how many are kept |
| POST | `/api/cutover` | Body `{"name": "Before the new gateway"}` (optional): take a snapshot of every device now. 400 if BAMF knows none yet |
| GET | `/api/cutover/{id}/compare` | The snapshot against now: `wasOnline`, `wasOffline`, and the lists `back`, `moved`, `missing`, `added` and `sameName` (a missing device and a new one of the same name) |
| DELETE | `/api/cutover/{id}` | Delete a snapshot |
| GET | `/api/segmentation` | `enabled`, `alert`, `rules`, the `networks` a rule can name, and the `findings`: the devices that break a rule, with `why` each matched |
| POST | `/api/settings/segmentation` | Body, any of `{"enabled": true, "alert": true, "rules": [{"label": "Cameras", "words": ["cam"], "tag": "", "type": "", "where": "on", "network": "192.168.20.0/24"}]}`. `rules` replaces them all; `where` is `on` (belong on) or `off` (never on) |
| GET | `/api/pools` | `enabled`, `alert`, `percent`, the `pools` with `size`, `used` and `percent`, the ones you entered as `manual`, and whether the `controller` could be read |
| POST | `/api/settings/pools` | Body, any of `{"enabled": true, "alert": true, "percent": 85, "pools": [{"network": "192.168.1.0/24", "name": "Main", "start": "192.168.1.100", "end": "192.168.1.250"}]}`. `pools` replaces the ones you entered |
| GET | `/api/ranges` | The address ranges: `enabled`, `check`, `alert`, the ones you made as `stored`, and while it is on the `ranges` in use with `size`, `used`, `online`, `percent` and `nextFree`, a `bars` entry for each network (the span its bar covers), and the `findings` (devices not where their range says) while the check is on |
| POST | `/api/settings/ranges` | Body, any of `{"enabled": true, "check": true, "alert": true, "ranges": [{"network": "192.168.1.0/24", "name": "Servers", "kind": "static", "start": "201", "end": "240"}]}`. `kind` is `infrastructure`, `dhcp`, `static`, `unreserved` or `custom`; `start` and `end` are either the last part of the address or the whole of it. Overlaps, a second DHCP pool for a network, and addresses outside the network are refused with `{"error": ...}`. Replies like `GET /api/ranges` |
| GET | `/api/gear` | Network gear: `features` (`map`, `wifi`, `health`), `unifi` (`configured`, `fromRouterImport`, `url`, `user`, `hasSecret`, `site`, `verify`; never the password), `sources` (what each last said), `drawn`, `gear` (each piece with `issues`), `wifi` (each Wi-Fi device, weakest first) |
| POST | `/api/settings/gear` | Body, any of `{"map": true, "wifi": true, "health": true, "unifiUrl": "https://192.168.1.1", "unifiUser": "…", "unifiSecret": "…", "unifiSite": "", "unifiVerify": false}`. Switching one on reads at once; switching it off takes back what it made. An empty `unifiUrl` forgets the controller and what it gave |
| POST | `/api/settings/gear` (more) | Also `{"vlans": true, "vlanNetworks": ["192.168.10.0/24"], "events": true, "eventWan": true, "eventThreats": true}`. `vlanNetworks` replaces the list; one taken off has its devices hidden |
| POST | `/api/gear/run` | Read now; 409 with no feature on or a read already running, 429 within ten seconds of the last |
| GET | `/api/switches/snmp` | Each switch and router's traffic counters: `enabled`, `address`, `hasCommunity`, `lastPoll`, `error`, `portsRead`, `mapping`, `counted`, and `ports` — every port's number, the switch's `name` for it, the `device` it counts or a `note` saying why not |
| POST | `/api/switches/{id}/snmp` | Body `{"enabled": true, "address": "192.168.1.2", "community": "…"}` — switch a switch's counters on or off. `address` blank uses its linked device's; `community` null or blank keeps the saved one. Reads the switch straight away and returns its status as above |
| POST | `/api/switches/{id}/ports` | Body `{"ports": [{"hostId": 3, "port": 1}, {"hostId": 4, "port": 2}], "labels": [{"port": 1, "label": "Living Room"}]}` — set everything on one switch at once. Hosts listed are placed on it (moving off any other switch; `port` 0 = not recorded), and hosts on it that aren't listed come off it. `labels`, when given, replaces the ports' locations (up to 40 characters; blank clears one); leave it out to keep them. Each switch in `GET /api/hosts` carries them as `portLabels` |
| POST | `/api/hosts/{id}/blink` | Body `{"seconds": 30}` (optional, 5–60) — "Find port": send the device bursts of UDP traffic, one second on and one second off, so its switch-port light pulses. Private addresses only; replaces any blink already running. Returns `until` |
| GET / POST / DELETE | `/api/map/layouts` | Named layouts for one map. `GET ?subnet=192.168.1.0/24` lists them (`name`, `created`, `nodes`, `positions`, oldest first); `POST {"subnet": "...", "name": "Rack view", "positions": {"h:7": [120, 140]}}` saves one, replacing the same name; `DELETE ?subnet=...&name=...` removes one. Switching to a layout is the browser saving its positions through `/api/map/positions` |
| POST | `/api/map/positions` | Body `{"subnet": "192.168.1.0/24", "positions": {"s:1": [120, 140], "h:7": null}}` — save where nodes sit on the topology Map for one network. Keys are `h:<host id>`, `s:<switch id>`, `gw`, `self`, `net` and `box`. A null position forgets that node, so it goes back to the automatic layout. `GET /api/hosts` returns them all as `mapPositions` |
| DELETE | `/api/map/positions?subnet=…` | Arrange → "Reset to automatic": forget every saved position on one network |
| GET | `/api/connections` | BAMF's own connections: `{"items": [{id, group, name, state, detail, at, section}]}`, where `state` is `ok`, `warn`, `error`, `waiting` or `off`. Status only; no addresses or keys |
| GET | `/api/externalip/history` | Every public address BAMF has seen, newest first: `{"trackedSince", "now", "changes": {"d30", "d90", "d180", "d365"}, "rows": [{"ip", "firstSeen", "lastSeen", "observedHours", "inUseHours", "current"}]}`. Observed is first to last seen; in use runs to the next address (or now, for the current one). The first address learned is not a change. Kept for good |
| GET | `/api/externalip/history/export` | The same as a CSV (UTF-8, oldest first, with both durations in hours) |
| POST | `/api/externalip/lookup` | Finds the public address now, with one request to Cloudflare for a file of no bytes. Answers `{externalIp, changed}`, or 502 with `{error}` if Cloudflare can't be reached or doesn't say. Two calls within five seconds share one answer |
| GET | `/api/settings/tidy` | The tidy-up: `{"enabled", "days", "would", "wouldNames", "last": {"at", "count", "names"}}` — `would` is how many devices would be forgotten now |
| POST | `/api/settings/tidy` | Body `{"enabled": true, "days": 60}` — switch the daily tidy-up on or off and set the days (14 to 730) |
| POST | `/api/tidy/run` | Forget the stale devices now, whether or not the daily tidy-up is on: `{"count", "names"}` |
| GET | `/api/settings/heartbeat` | The heartbeat: `{"enabled", "minutes", "configured", "masked", "last": {"at", "ok", "error"}}`. `masked` is where the address goes, never the address |
| POST | `/api/settings/heartbeat` | Body `{"enabled": true, "url": "https://hc-ping.com/…", "minutes": 5}` — `url` left out keeps the saved address, `""` clears it; 1 to 1440 minutes; switching on needs an address |
| POST | `/api/heartbeat/test` | Visit the saved address once now: `{"ok", "error", "at"}` |
| GET | `/api/activity/unseen` | What is new on Activity after `?since=<time>`: `{"alerts", "problems", "now"}`. Without `since` it counts nothing and just returns the server's `now`, which the dashboard keeps as "seen" |
| GET | `/api/health` | The Disk and database card: `{"databaseBytes", "backupBytes", "backups", "historyRows", "volumes": [{"role", "totalBytes", "freeBytes", "freePercent", "low"}], "alert": {"enabled", "percent", "minFreeBytes"}}`. A server path is never in the answer |
| POST | `/api/settings/disk-alert` | Body `{"enabled": true, "percent": 10}` — the low disk space alert, on or off, and under what percentage free it speaks (2 to 50) |
| GET | `/api/problems` | BAMF's own warnings and errors since it started: `{"since", "rows": [{"source", "level", "message", "count", "first", "last"}]}`, newest first. Web addresses in the messages are cut back to where they go |
| POST | `/api/problems/clear` | Empty that list |
| GET | `/api/views` | The saved views: `{"max", "views": [{"name", "tab", "network", "status", "guess", "tag", "query"}]}`. `tab` is `devices` or `forgotten`, `status` one of `all`, `online`, `offline`, `unknown`, `new`, `ignored`, `guess` empty for every type or `__none__` for devices with no guess |
| POST | `/api/views` | Body: one view as above. Saves it, replacing the one with the same name (any case); up to 20. Answers the list |
| POST | `/api/views/delete` | Body `{"name": "Kids offline"}` — removes a view; 404 if there isn't one |
| GET | `/api/wan` | The internet watch: `{"state", "samples", "outages", "slow", "quality", "qualityAlert", "qualityProblems", "externalIp"}` — `quality` is the last hour as `{"samples", "lossPercent", "jitterMs", "dnsMs", "dnsMeasured", "dnsFailed"}` and `qualityProblems` the ones being reported now (`loss`, `jitter`, `dns`); each sample carries `dns` ms (-1 failed, -2 not measured); `externalIp` is the home's public address, `{ip, source, at, since, previous, changedAt}` (`source` is `speedtest`, `greynoise` or `lookup`), or null until one of them has learned it; the last reading (with `slowMode`, the limit in force as `slowMs`, the `usualMs`, and whether it's `slow` now), a day of one-a-minute readings, the outage log and the slow spells, each with its `worst` ms |
| GET | `/api/wan` | The internet watch: `{"state", "samples", "outages", "slow", "externalIp"}` — `externalIp` is the home's public address, `{ip, source, at, since, previous, changedAt}` (`source` is `speedtest`, `greynoise` or `lookup`), or null until one of them has learned it; the last reading (with `slowMode`, the limit in force as `slowMs`, the `usualMs`, and whether it's `slow` now), a day of one-a-minute readings, the outage log and the slow spells, each with its `worst` ms |
| GET | `/report/internet` | The internet report as one printable HTML page for sending to the provider. `?days=` 1 to 365 (default 30). See [Report for your provider](#report-for-your-provider) |
| POST | `/api/settings/wanwatch` | Body `{"enabled": true}` — switch the internet watch on or off |
| POST | `/api/settings/wantarget` | Body `{"target": "8.8.8.8"}` — which address it pings |
| POST | `/api/settings/waninterval` | Body `{"seconds": 60}` — how often it pings, 20 to 3600 |
| POST | `/api/settings/wanslow` | Body `{"mode": "auto"}`, `{"mode": "off"}` or `{"mode": "fixed", "ms": 200}` — what counts as slow |
| GET | `/api/speedtest` | The speed test: `schedule` (`off`, `daily` or `6h`), whether one is `running` and its `progress` (`phase`: `ping`, `download` or `upload`, and the `mbps` so far), the `usual` `down` and `up`, and the last 90 days of `results`, oldest first (`at`, `down`, `up`, `ping`, `jitter`, `server`, `mb`, `manual`, and `error` for one that didn't finish) |
| POST | `/api/speedtest/run` | Start a test now, whatever the schedule. Returns `{started:true}`, or 409 if one is already running. Watch `/api/speedtest` for how it goes |
| POST | `/api/settings/speedtest` | Body `{"schedule": "daily"}` — `off`, `daily` (4:10 am) or `6h` |
| GET | `/api/floors` | `{"floors": [{"id", "name", "width", "height", "updated"}], "places": [{"hostId", "floorId", "x", "y"}]}`. `x` and `y` are shares of the image, 0 to 1 |
| GET | `/api/floors/{id}/image` | That floor's image |
| POST | `/api/floors?name=…&width=…&height=…` | Body: the image itself (PNG, JPEG or WebP, up to 12 MB), with its size in pixels in the query. Adds a floor and returns `{"id"}`, or 400 with `{"error": "…"}` |
| POST | `/api/floors/{id}?name=…` | Renames a floor. With an image as the body (and `width` and `height`), replaces its image; the pins stay where they were |
| GET | `/api/floors/{id}/plan` | The drawing behind a floor you drew in BAMF: `{"Width", "Height", "Unit", "Step", "PerStep", "Items"}`, each item a wall, door, window or label |
| POST | `/api/floors/plan?name=…` | Body: a drawing in that shape. Adds a floor drawn rather than uploaded, and returns `{"id"}`. Everything is checked and written back out from what was checked |
| POST | `/api/floors/{id}/plan` | Replaces a floor's drawing; the devices keep their spots |
| DELETE | `/api/floors/{id}` | Deletes a floor and takes its devices off it |
| POST | `/api/floors/{id}/places` | Body `{"hostId": 7, "x": 0.4, "y": 0.62}`: puts a device on that floor, or moves it there |
| DELETE | `/api/floors/places/{hostId}` | Takes a device off its floor |
| DELETE | `/api/blink` | Stop a running Find port blink. While one runs, `GET /api/hosts` reports it as `blink` (`hostId`, `started`, `until`) with the server's `serverTime`; bursts are on for [2k, 2k+1) seconds after `started` |
| POST | `/api/hosts/{id}/typename` | Body `{"type": "Kids' tablet"}` — set the device type in your own words, up to 40 characters; empty goes back to BAMF's guess. It's what the list shows and the type chips group by. `GET /api/hosts` returns it as `typeName` |
| POST | `/api/hosts/{id}/type` | Body `{"type": "nas"}` — set a device's Map icon, overriding the automatic one. Types: `router`, `switch`, `ap`, `camera`, `printer`, `tv`, `speaker`, `phone`, `tablet`, `laptop`, `desktop`, `server`, `nas`, `vm`, `game`, `iot`, `light`, `plug`, `streamer`, `soundbar`, `display`, `projector`, `doorbell`, `dome`, `thermostat`, `lock`, `garage`, `sprinkler`, `vacuum`, `fridge`, `washer`, `purifier`, `ac`, `charger`, `car`, `vr`, `watch`, `handheld`, `ereader`, `printer3d`, `modem`, `mesh`, `minipc`, `pi`, `device`. Empty goes back to the automatic icon. `GET /api/hosts` returns it as `deviceType` |
| POST | `/api/settings/type-icons` | Body `{"icons": {"Linux": "server"}}` — the icon for every device of a guessed type; an empty icon clears it. Returned in `GET /api/hosts` as `typeIcons` |
| POST | `/api/settings/network-names-in-alerts` | Body `{"enabled": true}` — alert text names a network as you named it, `IoT · 192.168.30.0/24`. Off by default; the webhook's `subnet` field, MQTT and the API keep the range |
| POST | `/api/settings/network-label` | Body `{"network": "192.168.30.0/24", "label": "IoT"}` — name a network (up to 40 characters; an empty label takes the name away). Replies with every name. `GET /api/hosts` returns them as `networkLabels`. Display only: devices stay filed by range |
| POST | `/api/hosts/{id}/combine` | Body `{"parentId": 12}` — combine the device into another as one of its network cards; `parentId` 0 separates it again. `GET /api/hosts` gives each host's `interfaceOf` (0 for a device of its own). Returns 400 with `{"error": "…"}` for a device combined with itself, or one that's a switch's own device |
| POST | `/api/hosts/{id}/gateway` | Body `{"ip": "192.168.1.1", "enabled": true}` — declare the device the gateway of the network that address is on (one of its own addresses), or stop declaring it. One gateway per network. `GET /api/hosts` lists them as `gateways`: `[{"subnet", "hostId", "ip"}]`. Returns 400 with `{"error": "…"}` for an address the device doesn't have, or a VPN's device |
| POST | `/api/hosts/{id}/plug` | Body `{"switchId": 1, "port": 3}` — record which switch port a device is plugged into. `switchId` 0 clears it; `port` 0 means "port not recorded". `GET /api/hosts` returns each host's `switchId` and `switchPort`, and the layout as `switches` |

## Device links and port check

Each host's IP is a link to that device's web UI - handy for routers, NAS
boxes, printers, and cameras.

**Where it points is configurable**, because a real network rarely runs
everything on port 80:

- **Per device** - **Set link…** in a host's ⋯ menu. Accepts a bare port
  (`8006` → `http://<ip>:8006`), a port with a path (`:8006/admin`), or a full
  URL with an optional `{ip}` placeholder (`https://{ip}:8443`). A small ⇗
  marks devices with their own link. Like names and notes, it's bound to the
  MAC, so it survives the device changing IP.
- **For everything else** - `Bamf:DeviceLinkTemplate` in `appsettings.json`,
  default `http://{ip}`. Set it to `https://{ip}` or `http://{ip}:8080` and
  every device without its own link follows.

Only `http` and `https` links are accepted; anything else falls back to
`http://<ip>` rather than becoming a clickable link. The **Ports** button
runs an on-demand check of 34 common service ports (HTTP, HTTPS, SSH, SMB,
RDP, print, Plex, camera streams, AirPlay, Home Assistant, databases and so on)
for that one host and shows what's open; web ports
become clickable links with the right scheme.

Four ways to scan:
- **Per host, common ports** - click **Ports** on a host row.
- **Per host, custom ports** - **Shift+click** Ports and enter a spec like
  `22,80,443,8000-8100`.
- **Network-wide** - **Scan ▾ → Scan ports…** at the top of the page opens a dialog:
  choose all online hosts or one network, common or custom ports.
- **One specific IP** - in that same dialog pick **Specific IP address…** and
  type an address. It doesn't have to be a host BAMF knows about, which makes
  it useful for something that never answered a scan, a device you just plugged
  in, or an address on a subnet you aren't monitoring. If the address does
  match a known host, the result is labeled with that host's name.
- **A wildcard pattern** - the same field accepts `*` and `?`. `*.245` scans
  that address on every configured network, `192.168.2.*` walks a subnet, and
  `192.168.2.1?` covers `.10`-`.19`. Patterns only expand across networks in
  your `Subnets` config, are capped at 256 addresses (so `*.*` is refused
  rather than becoming a sweep), and the result shows how many addresses were
  scanned.

  Only private addresses can be scanned this way (RFC1918, loopback,
  link-local, CGNAT). The dashboard can be exposed without a password, and this
  keeps it from being used as an internet port scanner.

All on-demand, never automatic. Single ranges are capped at 2000 ports and
host concurrency is bounded, so a scan can't turn into a network flood.

Results open in a **dockable panel** on the right that stays until you close
it, and keeps a log of every scan you run (newest on top) so you can compare
hosts. Web ports are clickable links. The panel is never wiped by auto-refresh.

## Device identification

Each device gets a best-effort guess at what it actually is, shown in small
text under the vendor in its row. There are two tiers, kept separate so nothing
probes your network unless you ask it to.

### Tier 1 — passive, automatic, zero packets

After every scan cycle BAMF fills in guesses for devices that don't have one,
using only data it already holds: the vendor (from the MAC's OUI), the
hostname (from reverse DNS or NetBIOS), and the services a device has announced
over mDNS. A device saying what it is outranks a guess from its vendor alone,
so an Apple-vendor device that announces `_airplay._tcp` and
`_companion-link._tcp` becomes "Apple TV / HomePod (mDNS)" rather than "Apple
device (vendor)".

| Signal | Guess |
|---|---|
| `Nest Labs`, `Google` | Google/Nest device |
| `HP Inc.`, `Canon`, `Epson`, `Brother` | Printer or HP device |
| `Espressif` | ESP32/ESP8266 IoT |
| `Raspberry Pi` | Raspberry Pi |
| `Ubiquiti`, `MikroTik`, `TP-Link`, `Netgear`, `Cisco`, `Aruba` | Network gear |
| `Synology`, `QNAP` | NAS |
| `Apple` | Apple device |
| `Amazon` | Amazon device |
| `Vizio`, `Roku`, `Samsung Electronics`, `LG Electronics` | TV or media device |
| hostname contains `iphone` / `ipad` / `android` | that device |

**No packets are sent for this**, so the never-automatic-scanning rule holds.
Devices that already have a guess are skipped, so repeat scans cost nothing. On
a typical home network this identifies well over half the devices for free.

### Tier 2 — active, on demand only

**Identify device** in a host's ⋯ menu (or `POST /api/hosts/{id}/identify`)
does the real work:

**1. One ICMP echo, to read the reply's TTL.** Each OS starts packets at a
characteristic TTL, and a device on your own LAN is 0–1 hops away, so what
arrives is essentially what it sent:

| TTL observed | Suggests |
|---|---|
| ≤ 64 | Linux, Unix, Android, iOS, most IoT |
| 65–128 | Windows |
| > 128 | Network gear, BSD, some printers |

**2. A probe of eleven telling ports** — chosen for what they reveal rather
than for coverage: 445 and 139 (SMB), 3389 (RDP), 22 (SSH), 9100 and 631
(print), 62078 (iOS lockdown), 32400 (Plex), 80, 443, and 5900 (VNC).

**3. Combine, with ports overriding the TTL** where they're more specific: port
62078 means iOS whatever the TTL suggested, 9100 means printer, 3389 means
Windows.

The result always names its own evidence, so you can judge it yourself rather
than take it on faith:

```
Windows (TTL 128, SMB)
Linux/Unix (incl. Android, iOS, most IoT) (TTL 64)
Printer or HP device (vendor)          ← answered nothing; fell back to tier 1
```

Results appear in the scan panel alongside port scans, and the guess is saved.

### Where the guess shows up

Under the vendor in the device row, in `/api/hosts` as `osGuess`, in the
`DEVICE GUESS` column of `/api/hosts.txt`, and in the CSV export. It's also
**searchable** — `*Windows*` in the search box finds every device fingerprinted
as Windows, which is a quick way to audit what's on the network.

### Limits worth knowing

- **It's a heuristic, not nmap.** No TCP/IP stack fingerprinting, no service
  banner parsing, no version detection.
- **A silent device stays unidentified.** One that answers neither ICMP nor any
  probed port keeps whatever the vendor suggested — which is often still right,
  but no better than free.
- **TTL can be changed.** It's a normal OS setting and some appliances alter
  it, so treat it as evidence rather than proof.
- **Vendor matching is substring-based**, so an unusual OUI spelling simply
  won't match instead of producing a wrong answer.

The bias throughout is to report "Unknown" rather than invent something
confident and false.

### Select several devices

**Select**, beside the filters on the Devices tab, puts a tick box on every row and a bar along the top of the list. Tick the devices
(shift-click ticks a run of them, and the bar's box ticks everything the list is showing), then pick one thing to do to all of them:

- **Known** or **Unknown**, **Watch** or **Unwatch**, **Ignore** or **Unignore**;
- **Tag…** or **Untag…**, which asks for the tag (or takes one already in use) and adds it to each device or removes it,
  keeping their other tags;
- **Snooze…** their alerts for 30 minutes up to a day, or until the morning;
- **Forget**, which asks first. On the Forgotten tab the bar offers **Restore** instead.

Each does exactly what the same choice in a device's own ⋯ menu does, one device at a time, so a device that has gone, or has
all its tags already, is counted and reported while the rest are done. What is selected is what the list is showing: change the
filter, the network or the search and the ticks that fall out of view are dropped, so nothing is changed out of sight.
Another site's devices have no tick box, since they can't be changed from here, and a view-only password doesn't get Select mode.

**Undo.** After a change, the message that says what was done has an **Undo** button, and the bar gets an **Undo: 3 devices forgotten**
button that stays for ten minutes or until the next change. Undo puts each of those devices back exactly as it stood: known or not,
watched, ignored, forgotten, its tags and its snooze. That includes the watch that forgetting a device drops, which a plain "Restore"
wouldn't bring back. It only undoes the last change, only for the devices that change touched, and is gone once you leave the page.

It is on by default. Untick **Select several devices** under **Settings → System** to take the button out for every dashboard.
Up to 500 devices at a time.

## Search

The search box does substring matching across name, hostname, IP, MAC, vendor,
note, and device guess. Add `*` or `?` and it becomes a wildcard match against
each field on its own.

A search looks at every status: the Online, Offline, Unknown, New and Ignored tabs are for browsing, so while you type they
step aside and an ignored device shows up marked **ignored**. The network tab, the type chips and a tag you picked still
narrow it, and a device you have forgotten stays in the Forgotten tab. Clear the box and the tab you were on filters again.

| Query | Finds |
|---|---|
| `*.245` | any IP ending in `.245`, on every network |
| `192.168.2.*` | everything on that subnet |
| `192.168.2.1?` | `.10` through `.19` |
| `*Windows*` | everything fingerprinted as Windows |
| `HP*` | vendors starting with HP |

The same wildcards work in the port scan dialog's **Specific IP address…**
field, where they expand into addresses to probe rather than filtering the
list — see [Device links and port check](#device-links-and-port-check).

Press `/` anywhere on the page to jump to the search box. `Esc` in the box
clears the filter; elsewhere it closes whatever is open — a dialog, a row
menu, the More menu, an expanded row.

## Network map

The **Map** tab draws each network as a diagram. Pick a network tab to see
just that one. It has its own address, `/#map`, like the other tabs. There are
two layouts, chosen above the map and remembered in your browser:

- **Topology** (the default): the router at the top and BAMF's own machine
  beside it. Your recorded switches sit below, chained as they're cabled, each
  with its devices listed underneath in port order and labelled with the port
  and its location (`6 · Living Room`). Everything not recorded on a switch is
  in an **On this network** box. Every device has an icon for its kind (router,
  switch, access point, camera, printer, TV, speaker, phone, tablet, laptop,
  desktop, server or NAS, smart-home gadget), taken from its device guess and
  its names.
- **Radial**: each network drawn around itself, devices round the edge grouped
  by type. This was the original map.

Hover anything for details. Click a device to record where it's plugged in,
or a switch to open its Ports dialog.

**The whole network at once.** With **All networks** picked, a second toggle
switches between **Per network** (a card each) and **Whole network**: one
diagram of your entire setup, drawn by the cabling you recorded rather than by
network. One switch often carries devices from several networks, and this is
where that shows.

- Each network has a colour, listed under the legend, and every device carries
  a dot in its network's colour (a device on several networks, one dot each).
- Nothing is drawn twice. BAMF, and a router with an address on every network,
  appear once.
- Each network's router or gateway is a top of its own, side by side. Networks
  that share a router hang from it together. A second router recorded on a
  switch's port is drawn there, with its network hanging from it.
- Devices not recorded on a switch go in a box per network, named after it.
- It has its own saved arrangement, so dragging things there doesn't move them
  on the per-network cards. Dropping a device on a switch or in a box works as
  it does anywhere else.

It's a topology drawing only: picking it switches Radial back to Topology.
Your choice is remembered in your browser.

**One router, several networks.** Declare a router the gateway of more than
one network (see [Gateways](#gateways)) and, with **All networks** and
**Per network** picked, those networks get one card between them instead of
one each: **Networks behind** the router, with every one of them hanging off it,
each in its own colour. It works like the whole-network view, but only for
that router's networks and the switches on them, and it keeps its own saved
arrangement. Networks with a gateway of their own keep their own cards.

**For the closet door.** **Print** on any topology map opens a clean white
page: the whole drawing fitted to one landscape sheet, black lines and text, a
title, the date and device count, and a legend. Nothing a theme adds comes
along. The browser's print dialog opens on it; save it as a PDF from there if
you'd rather. (If the page doesn't appear, the browser blocked the pop-up:
allow pop-ups for BAMF.)

**Room to see it all.** A topology map grows as tall as its drawing needs,
up to nearly the height of the window, so a big network isn't squeezed into a
strip. **⛶ Full screen** on any topology map fills the whole screen with it,
and Esc or **Exit full screen** puts it back.

**Arranging the topology.** Drag anything wherever you like. It's saved on the
server per network, so the layout is the same in every browser. Anything you
haven't moved by hand follows the node it hangs from, so dragging a switch
brings its devices along. Zoom with Ctrl + scroll, a pinch or the − / +
buttons; a plain scroll wheel keeps scrolling the page, so you can scroll past
one network's map to the next. Drag the background to pan,
**Fit** shows everything. On a big network the whole map is small, so as it zooms out the names
of the gateway, switches and access points grow, up to twice their size, to stay
readable; devices keep their size, and zooming in brings everything back to normal.
A network with nothing left on it (every device forgotten) gets no map, unless it's
still on the list of networks BAMF scans.

**Getting it tidy: Arrange, Snap and Undo.** Drag things roughly where you want them, ideally
in **⛶ Full screen** where there's room, then let BAMF straighten it. **Arrange** on a map's
toolbar has:

- **Tidy up** straightens what you've placed. Switches, access points and boxes that sit about level
  become one row, each row is spaced evenly with nothing overlapping, rows that start (or are centred)
  about together are made to start together, and the router is centred over them. It keeps your rows and
  their order; it only evens them out.
- **Compact** reflows everything into rows the shape of the frame, instead of one long strip. A network
  whose switches and access points all hang from the router comes out roughly as wide as it is tall;
  open it in full screen first and it fits that shape. Lines to the lower rows run down the left, clear
  of the device lists above them.
- **Snap to grid** puts everything you placed, and each switch or router, on a grid.
- **Undo** (or **Ctrl+Z** on the Map) puts back the last move or arrange, as far back as this browser
  session goes. Dragging a device or switch is undoable too. **Redo** (**Ctrl+Shift+Z** or **Ctrl+Y**) does it
  again, and the toast after each arrange has an Undo link.
- **Reset to automatic** is the old Auto-arrange: it forgets everywhere you put things on that map. It no
  longer asks first, because Undo brings every place back.
- The menu works from the keyboard: Enter opens it, the arrow keys move down it, Escape closes it. An arrange
  fades in rather than jumping (not with reduced motion on).

A switch moves as one with the devices recorded on it, and what you had placed inside it moves with it.
Only the switch's own place is saved; its devices follow, so a device that turns up later still lands
where it should. **Snap**, beside Arrange, is a switch that makes a drag line up with a neighbour's row
or column (a dashed line shows which) and otherwise land on the grid; hold **Alt** to drag one thing
free. Snap is off until you turn it on, and your choice is kept in the browser. None of it changes what
BAMF knows: only where things are drawn.

**Lining several things up.** Hold **Shift** and click things to pick them, or hold Shift and drag a box round them
(the **Select** button next to Snap does the same without Shift, which suits a tablet: a drag on the background draws
the box and a tap picks or lets go). Picked things get a ring and a bar appears over the map: **align** their left
edges, centres or right edges, or their tops, middles or bottoms, and **space them evenly** across or down (three or
more; the two at the ends stay put). Dragging one picked thing takes all of them. Pick a switch and one of its
devices and they count as one: the switch, with its devices. **Esc** or a click on the background lets go, **Ctrl+A**
picks everything but the router, and **Shift+Enter** picks the focused thing from the keyboard. Every align,
spread and group move is one step in Undo.

**Compact Wi-Fi.** An access point normally has each of its SSIDs hung beside it, and each SSID has its own
fan of devices, so a few access points broadcasting the same four SSIDs make a drawing several times wider than the
rest of the network. The **Compact Wi-Fi** button on the Map toolbar (shown when the map has an access point; off until
you turn it on, and your choice is kept in the browser) draws them differently: the SSIDs go under the access point,
each SSID that has devices is drawn with its devices in one list, and an SSID with no devices recorded on it is only a
small tag under the access point's name (hover for the full name; more than two rows of tags end in a "+N").
Dragging a device onto an SSID works as ever; an SSID with no devices has no node to drop on, so record a device on it
from the device's Plugged into dialog. Nothing you recorded changes: only how it is drawn. Anything you dragged to a
place by hand keeps that place.

**Signal colours.** When your network gear reports how well each Wi-Fi device hears its access point (the **Wi-Fi**
setting under Network gear, any brand BAMF can read), the **Signal colours** button on the Map toolbar (shown once there
is a reading; off until you turn it on, and your choice is kept in the browser) colours each such device's tile and the
line to it: green for excellent and good, amber for fair, red for weak (the same cut-offs as everywhere else: -67 dBm or
better is strong, down to -75 is fair, below that is weak). Four small bars at the tile's corner say it again without
colour, one filled for weak up to all four for excellent. It follows each refresh, so a device that wanders off to a weak
corner turns red on the Map, and one that is offline has no colour (what it last heard says nothing now). Hover a device
for the dBm and the access point; the Print page carries the colours and a key. Nothing else about the Map changes.

**Right-click menu.** The **Right-click menu** button on the Map toolbar (off until you turn it on, and your choice is kept
in the browser; off, the browser's own menu appears as ever) puts what you would do to a thing under your pointer. Right-click
a device, or focus it and press the menu key or Shift+F10, for: open it in the devices list, where it is plugged in (and unplug
it, when you recorded it yourself rather than the gear reporting it), its Map icon and type, a note, snooze, known or ignored,
Show in 3D, Ping and Trace route, copy its IP or MAC address, and **Put back in its automatic place** if you had dragged it
(Undo brings the place back). A switch, access point or SSID offers its ports or devices, Add a wireless SSID, Traffic counters
and Edit. With several things picked, right-clicking one of them offers the align and space-out choices for the lot and
puts them all back in their automatic places. These are the same dialogs a click or the device list's "..." menu opens; someone
with the view-only password gets only the items that change nothing. Arrow keys move down the menu, Esc closes it.

**Slide into place.** The **Slide into place** button on the Map toolbar (off until you turn it on, and your choice is kept
in the browser) makes Tidy up, Compact, Snap to grid, Align, Space out, Undo, Redo, Put back and Reset to automatic glide
each thing from where it was to where it goes, with the lines following, in under half a second, instead of redrawing the
map in one go. When the view re-fits, it eases there too. Press, scroll or type on the map and it lands at once. Off, the
map fades in as it did; if your system asks for reduced motion nothing moves either way. Where things end up is the same
with it on or off.

**Named layouts.** The **Layouts** menu beside Arrange keeps how a map is arranged under a name, so you can switch between
arrangements of the same map and come back: a wide one for the screen, a tidy one for printing, a rack view. **Save this
layout...** names where everything you have placed sits now (the same name replaces the old one, and each map keeps up to 30);
picking a saved one switches the map to it, and the one the map is on carries a tick. Switching is saved and drawn like Tidy up
or Compact: it slides if Slide into place is on, and Undo (the toast, Arrange, Ctrl+Z) puts the map back as it was. A thing you
had placed that the layout has no place for goes back to its automatic place; a thing the layout has that is no longer on the
map (a forgotten device, a deleted switch) is skipped, and the toast says how many. Layouts are kept on the server, so every
browser sees them, and belong to one map: the whole-network map and each network's card have their own. They are in the database
backups but not in the layout file (**Settings -> Export layout**), which names devices by MAC and carries only the places in use now.
Nothing changes until you save or pick one.

**Find a device.** The **Find a device on the map** box above the maps (press `/` on the Map to jump to it) matches what you
type the way the search above the list does: name, address, MAC, vendor, note, tag, network name, and `*` and `?` wildcards.
The matches stay lit and everything else on the map fades. A list under the box shows each match with its address, network
and whether it is online; pick one, or press Enter for the first (the arrow keys move down the list), and the map scrolls to
its card, pans and zooms to it and pulses it. If a network tab or tag filter has left it off the map, Find looks at every
network. Ignored devices are not drawn on a map, so they are listed as "ignored, so not drawn", and a device on another BAMF
server as on that server. Esc clears the box. It only changes how the map is shown: nothing is moved or saved, and a
reduced-motion setting makes the zoom instant. There is no switch for it, as it does nothing until you type in the box.

**Wiring it up by dragging:**

- **Drop a device on a switch** to record it there. The Plugged into dialog
  opens with that switch picked, so you choose the port, or use Find port.
- **Drop a device in the On this network box** to unplug it.
- **Drop a switch on another switch, or on the router,** to set what it's
  plugged into.

Cancelling any of these leaves things as they were.

It is deliberately honest about what BAMF knows. ARP says which devices are
**present** on a network, not how they're cabled, so a thin line on the map
means "on this network" and nothing more. BAMF never works out on its own that
one device plugs into another. Two things are marked:

- **the gateway**: the one you declared, or else the one in this machine's own
  routing table (see [Gateways](#gateways)), and
- **this machine** (BAMF), from its own address on the network. It's drawn even
  when a ping sweep never sees it, which it usually doesn't. Record which switch
  it's plugged into and it's drawn there, with that switch's devices, labelled
  **BAMF**, instead of on its own beside the gateway.

### Gateways

BAMF on its own only knows one kind of gateway: the **default gateway in this
machine's routing table**. That's the router this machine sends its traffic
through, and only on the network it does that on. On any other network, BAMF
has no idea which device is the gateway. (A device whose guess says "router" or
"gateway" is only offered **Make this a router…** in its ⋯ menu; that's a hint,
not a gateway.)

So you can say. **Gateway…** in a device's ⋯ menu lists each of its addresses
with a checkbox: tick one to declare the device the gateway of that address's
network.

- A router with an address on each of your networks is the gateway of each:
  tick them all, and the Map draws those networks together, hanging off it.
- Each network has one gateway. Declaring another device there replaces the
  first. A declared gateway wins over the routing table.
- The dialog shows each network's gateway now, and where BAMF got it.
- Port scans go easy on a declared gateway, as they do on the routing table's.
- A VPN is never a gateway: a VPN's device can't be ticked, and a declared
  gateway can't be made a VPN.

A network with more than sixty devices switches to several rings and moves the
names into the tooltips, so the drawing stays readable. `GET /api/hosts` carries
the same facts as `networkPlaces`: per network, this machine's `selfIp` and
`selfMac` there, and the routing table's `gateway` on it. Declared gateways are
in `gateways`.

### Switches and cabling, as you record them

If your gear is a UniFi controller's, or a managed switch, BAMF can draw all of this
itself: see [Network gear](#network-gear-the-map-wi-fi-quality-and-health-from-the-gear-itself),
off until you switch it on. What follows is for everything else, and for anything you
would rather say yourself.

What BAMF can't discover, you can tell it. Add your switches, and your router
and access points, under **Settings → Your network → Switches and routers**, or with
**+ Switch / router** on a network's card on the map, which picks that network
for you. Each one has:

- a **type**: switch, router, access point, virtual switch, wireless SSID or
  VPN;
- a name, and how many ports it has (not asked for an access point, an SSID,
  a virtual switch or a VPN);
- what it's plugged into: the router, a port on another switch or router, or
  not recorded.

They all work the same way, with ports, locations, the Ports dialog and Find
port. The type sets the icon, and one thing more:

- **A router linked to the network's gateway becomes the top of the map,** with
  its own LAN ports. Devices and switches plugged straight into it get their
  port and location on the cable, like a switch's. Pick **Router** in the dialog
  and the gateway device BAMF sees is filled in for you.
- **An access point's devices with no port** are drawn as its Wi-Fi clients.

### Access points and wireless SSIDs

An access point isn't asked for a port count or its devices: devices reach it
over the air. Instead, give it a **wireless SSID** for each network it
broadcasts, like "Home" and "Guest". Use **Add a wireless SSID** in its dialog,
**Add SSID** beside it in Settings, **Add a wireless SSID…** in its device's ⋯
menu, or pick the **Wireless SSID** type and choose its access point.

- An SSID has its own network, since a guest SSID usually puts its devices on
  a different one from the main SSID. It defaults to the access point's.
- Its **Devices** dialog is a checklist of every device BAMF sees, from any
  network, like a virtual switch's VMs. **Plugged into…** on a device offers
  SSIDs too, with no port to pick.
- **On the Map** an SSID works like a virtual switch: it hangs off its access
  point on a dashed link, with its devices listed under it. Each device is
  connected by a **lightning bolt**, to show it's wireless.
- Deleting an access point deletes its SSIDs, and their devices go back to not
  recorded. An access point can't be changed to another type while it has SSIDs.

### VPNs

A VPN server is a device, like a router, and like a router it can answer on
several addresses at once: its LAN address and its tunnel address, say. Record
it with the **VPN** type. Pick it as its device and record what it's plugged
into, as for any switch. Then tick its **clients** in its **Clients** dialog:
devices on any network, each with however many addresses it has.

- **On the Map** its clients hang off it on dotted **tunnel** lines, not cables.
- On another network's card, a VPN with clients there stands on its own, marked
  with the network it's on, and nothing it's plugged into comes with it.
- **A VPN is never a network's gateway, and it doesn't join networks
  together.** It's never the top of a map, its device can't be declared a
  gateway, and nothing can be cabled into it.

### Virtual switches and VMs

A Proxmox or ESXi box, or a Hyper-V host, has a switch *inside* it: Proxmox's
`vmbr0`, ESXi's `vSwitch0`, a Hyper-V external switch. Its VMs plug into that,
not into a physical port. Record it as a **Virtual switch**, from
**Add a virtual switch on this…** in the host's ⋯ menu, or with that type in
the usual dialog. You pick the machine it **runs on**; there's no port count,
device or uplink to fill in, because its traffic leaves through that machine's
cable.

- **On the map** it hangs off its machine with a dashed link. Its VMs are listed
  underneath and labelled **VM**, so a Proxmox box plugged into your switch
  reads `switch → port 3 → proxmox → vmbr0 → VMs`.
- **Its VMs dialog** is a checklist, not a port list. It lists devices from
  every network, the machine's own first: a hypervisor often bridges VMs onto
  other networks or VLANs. A VM on another network is drawn on that network's
  Map under the virtual switch, labelled with the machine it runs on.
- **Find port** on a VM pulses the port of the machine it runs on, which is the
  physically true answer.

**Recognising VMs.** Hypervisors give virtual network cards well-known MAC
prefixes: Proxmox `BC:24:11`, QEMU/KVM `52:54:00`, VMware `00:50:56` and
`00:0C:29`, Hyper-V `00:15:5D`, VirtualBox `08:00:27`, Xen `00:16:3E`,
Parallels `00:1C:42`, and Docker `02:42`. A device with one of them gets a
device guess such as *Virtual machine (Proxmox MAC)* and a VM icon. The VMs
dialog marks those devices and lists them first, with **Tick suggested** to
take them all in one click. It's a suggestion; nothing is recorded until you
save.

QEMU/KVM and Docker use *locally administered* MACs, the same kind a phone
makes up when it randomises its address. So they're now named as virtual NICs
and never taken for randomising phones. Before 1.28, with **Ignore devices with
randomised MACs** on, such VMs were filed under Ignored. Any already there stay
until you unignore them.

**What BAMF can't see:** only *bridged* VMs, the ones with their own address on
your network, appear at all. VMs behind NAT, or on an internal-only switch,
never show up on the LAN, so no scanner can find them.

If one has an address BAMF sees, pick it as its device, and the map shows it
online or offline. A device that is itself one of these has
**Make this a switch or router…** in its ⋯ menu.

To say what's plugged in where, **click a switch on the map**, or use **Ports**
next to it in Settings. Its Ports dialog lists every port with a picker of your
devices, grouped by network, and saves the whole switch at once. A device
already on another switch is labelled with where it is, and moves when you
save. Picking one device on two ports is caught before anything is saved. A
new switch opens its Ports dialog as soon as you add it.

Each port also has a **Location**: where its cable goes, like "Living Room" or
"Play Room". It belongs to the port, not the device, so it stays put when you
move a device. It shows wherever a port does: `port 3 · Living Room` in the port
pickers, the map's tooltips and a switch's uplink, in brackets in
`/api/hosts.txt`, and as `portLocation` in the CSV export. If you lower a
switch's port count, the locations on the ports that go away are kept, and come
back if you raise it again.

For one device at a time, **click it on the map**, or use **Plugged into…** in
its ⋯ menu, to pick its switch and port. **Find in list** in that dialog jumps
to the device.

**Don't know which port it's on?** Use **Find port** in the Plugged into dialog,
**Find port…** in the device's ⋯ menu, or the picker at the top of a switch's
Ports dialog. For 30 seconds BAMF sends that device bursts of traffic, one
second on and one second off. A switch sends a device's traffic only out of
that device's own port, so its activity light pulses in a steady rhythm you
can spot against normal flicker. Pick that port and save.

Two things to know. The port BAMF's own machine is plugged into, and any cable
towards the router or another switch, pulse too, because the traffic passes
through them. And a Wi-Fi device pulses its access point's port. This works on
any switch with activity lights, unmanaged ones included, and needs no switch
password. It's small UDP packets to the device's discard port (9), a few hundred
a second, and only while a Find port is running. Only devices on a private
address can be blinked, one at a time.

**The dashboard pulses in step.** The bursts run on a fixed schedule from the
moment the blink starts, and BAMF tells every open dashboard when that was. So
while the switch light pulses, the device's dot on the Map gets a ring that
fills on each burst, its row in the list pulses the same way, and so does the
dot next to the countdown. Look from the switch to the screen, and if they
pulse together, you're looking at the right port. Closing the dialog leaves
the blink running so you can watch the Map. A small bar at the bottom of the
screen keeps the countdown and a **Stop** button, and Esc stops it too. A blink
started from another browser, like your phone, pulses here as well.

On the map, switches sit inside the ring, and every device you've recorded sits
in its switch's arc in port order, joined by a heavier **cable** line. Devices
you haven't recorded keep the thin "on this network" line to the middle, so the
map only shows cabling where you've said what it is. The port pickers show
what's already recorded on each port, so they double as a port list.

This is your record, not a measurement. Nothing here connects to a switch or
stores switch credentials, and BAMF can't tell when a cable moves. It works
with any switch, including unmanaged ones and budget "smart" switches such as
TP-Link's Easy Smart line, which can't report which device is on which port.
Only switches with SNMP or a visible MAC address table can, and BAMF doesn't
ask them.

## The 3D tab

The **3D** tab, beside Map, draws the network as a place you can look around. It reads the same data as the other tabs (the devices, their kinds and
names, each network's gateway, what is unusual and who is using the most traffic), so it needs nothing set up.

- **One platform per network**, a radar disc with its gateway at the centre and every other device on a ring round it, grouped by kind. The networks sit
  round a circle, or, with **Stacked**, on top of each other as floors, the biggest at the bottom. Above them is the internet, with a curved line of
  light from each gateway.
- **A model for each device**, forty-six in all. BAMF takes the kind the Map gives a device and makes it more specific from what its name, vendor and type
  say (a Roku is a streamer, a Nest Hub a display, a Sonos Beam a soundbar, a Roomba a vacuum). Anything it can't place is a plain box.
- **Colour is state**: green online, amber online but not yet marked known, grey offline, and a purple beacon, with a ripple, a beam and a ghost of its
  outline that jumps, on a device with something unusual open (see [Unusual activity](#unusual-activity)).
- **Traffic** as pulses along each link, more of them and faster for the devices the traffic monitor says are busiest.
- **Looking around**: drag to turn, scroll or pinch to zoom, **W A S D** or the arrow keys to glide, **Q** and **E** to go down and up, **Reset view** to come back. Click a device and the camera flies to
  it and a card gives its network, vendor, kind, status, latency and whether it's approved, any unusual finding, and **History**, which goes to its row
  on the Devices tab. **Names** and **Traffic** switch the labels and the pulses off, **Slow turn** the idle spin, and **F** or **Full screen** fills the
  display (and **Esc** leaves it). The choices are kept per browser.
- **Move freely** is for when turning about the middle isn't what you want. With it ticked, a drag slides across the scene (a finger on a touch screen
  too), a right-drag turns about the point you're looking at, two fingers pinch and twist, and the wheel zooms toward the pointer; the keys glide the
  view along the way it faces, faster with **Shift**. Nothing pulls it back to the middle, and it is kept inside a box round the scene so it can't be
  lost. A click then picks a device and shows its card without taking the camera, and **Fly to it** on the card does. Left unticked, the view orbits
  the middle as before. The keys only act while the pointer is over the view or it has the focus, never while something is being typed into.

### Finding and acting in 3D

These are there whenever the tab is, with nothing to switch on.

- **Find a device.** The box at the top left takes words: every word has to be
  somewhere in a device's name, address, MAC, vendor, kind or tags, so `living tv`
  finds `living-room-tv`. What doesn't match dims, its name goes, and the count
  says how many are shown. **Enter** flies to the best match, a name before an
  address before anything else; **Esc** clears it. The chips under it narrow to
  **Offline**, **Not approved**, **Unusual**, **Service down**, **Watched** or
  **Slow**, any of the ones on, and a tag menu appears once any device has one.
  Words, chips and tag all have to agree.
- **Needs attention.** Under the search, a list of what is wrong now, most urgent
  first: a watched device that is down, a service that is down, a device that is
  scanning the network, something unusual, a device online that isn't approved,
  and a device answering slowly. Each is one click: the camera flies to the
  device. Nothing wrong, no panel.
- **What a card can do.** Beside **History**: **Open page** where a web port is
  open (443, 8443, 80, 8080, 8123 or 5000, in that order), **Ping** and **Trace**
  (the Tools tab, run on that device), **Mark known** or **unknown**, **Watch**
  or **Stop watching**, **Snooze…**, **Wake** for a device that's off, and
  **Copy IP**. They are the ones in the device's ⋯ menu on the Devices tab, so
  they do what they do there, and the ones that change something aren't offered
  to the view-only password. A device with traffic measured shows its rate in
  bits, and its tags are listed.
- **What is plugged into what.** Where you have recorded what a device is plugged
  into on the Map, and that switch or access point is itself a device on the same
  network, its line runs to that device instead of to the gateway; a device on a
  wireless network goes to the access point that broadcasts it. Pick a switch or
  access point and its card says how many devices are behind it and how many of
  those are offline, and **Show what's behind** lights them. A loop in what was
  recorded is ignored rather than followed.
- **Traffic as measured.** With the traffic monitor on, the pulses on a device's
  line and its brightness follow the rate it is actually moving (a log scale: 1
  kB/s is a trickle, 1 MB/s is as busy as it is drawn), where before they followed
  only its rank among the busiest. Devices it isn't measuring keep the rank.
- **Place devices from the house.** In **Your house**, **Place devices** opens a
  list of the devices that aren't on a plan. Pick one, then click where it goes
  on the floor; click a placed device to move it. It is saved the same way the
  Floor plan tab saves one.
- **What if it dies?** On a device's card. It shows what would stop if that device died, as a picture and in words, and changes nothing. A switch or
  access point takes with it everything recorded as plugged into it (they go dark red and lose their lines); the gateway leaves every device on its
  network cut off from the internet (they go amber) while still reaching each other; any other device is only itself. The banner counts the devices,
  the watched services that would go down and the watched devices that would show offline, and **End simulation** (or **Esc**) puts it all back. It
  follows the cabling you recorded on the Map, and a device with none recorded hangs from its gateway.
- **Today's briefing.** A button in the panel. The camera flies through what has happened, stop by stop, with a caption at each: what is wrong now,
  devices that went down in the last day (and whether they came back), devices that joined, internet outages, and alerts about the network such as a new
  DHCP server. Worst first, nine stops at most, about six seconds each, with a first stop saying how many devices there are and a last one closing it.
  **Back**, **Pause**, **Next** and **Stop** (or **Esc**) steer it. On a quiet day it says so. Nothing is changed by it.
- **A link to a device.** Picking a device puts `#3d/12` (its id) in the address,
  so a bookmark, a reload or a link opens the tab already flown to it.
  **Show in 3D** is in a device's ⋯ menu, on Unusual findings and on each service
  in the service watch.

### More to see in 3D

Beside the platforms, the tab can draw what else BAMF knows. Each of these has its own switch, and **More to see** in the panel holds them. None of them
needs anything set up beyond the watch it reads from.

- **Your house.** The floor plans you drew in BAMF stand up as glowing walls, with doors in amber and windows in blue, one storey for each plan and the
  room names floating in them. Each device sits where you placed it on its plan, drawn smaller so the rooms read. A plan that is a picture rather than a
  drawing becomes the floor, scaled so its longest side is about thirty-two feet. **Your house** in the panel switches to it; it only appears once there
  is a plan. Devices that were never placed aren't shown in the house, and a note says how many.
- **Services.** A small tower beside a device for each service the [service watch](#service-watch-is-the-thing-working) is checking on it (up to four):
  green when it answers, amber when slow, red and flickering when down, grey when its device is off. A device with a down service says so in its name,
  and its card lists every service with its uptime.
- **Strain.** A device that is slow to answer rides higher and flickers faster the slower it is: nothing under 40 ms, as strained as it is drawn at
  400 ms or more, with the time in its name past about half of that. A struggling switch or a weak Wi-Fi spot shows as a cluster you can see.
- **Destinations.** Each outside network a device has talked to in the last week is a satellite round the internet, nearer in the more recently it was
  used, with a faint beam to the devices using it right now. One that is new today to a device that has learned its habits is magenta and says so. It
  reads the [flow watch](#unusual-activity), so it is empty with that off.
- **Scans.** When the flow watch says a device is scanning the network, the device gets a red ring and fires rays at the others on its platform for as
  long as the scan is recent, twenty minutes at most.
- **Replay.** A bar with a play button, how far back to go (the last day, 3 days, 7 days or 30 days), a slider and a speed (the whole range in 12 seconds,
  a minute or three minutes). What it plays back is what BAMF recorded: devices arrive and go grey, the internet goes red while it was down, and a purple
  beacon is there while something was unusual. Small marks along the slider show when each internet outage (red), unusual finding (purple) and new
  device (amber) happened, so a day you want is easy to find; hover one for what it was. Drag the slider to any moment; **Back to now** returns. A device
  is shown from the first time it was seen, and a range over a day and a half is labelled with the weekday as well as the time. Changing the range while
  it plays starts it again from the beginning of the new range.
- **Usage skyline.** Off until ticked. A tower beside each device as tall as what it has moved over a window you pick, **about 2 hours**, **24 hours** or
  **7 days** (kept by the hour, so two hours is the shortest), cyan for what it took in and magenta for what it sent out, with the total at the top of
  the biggest few. A square root sets the height, so a quiet device is still a stub beside a busy one. A list at the bottom lists the biggest five (click
  one to fly to it) and the total, and a device's card gives its bytes in and out. It reads the hourly traffic BAMF keeps, from the traffic monitor or
  from the switches' and router's counters, so it is empty with neither, and says so. A machine's extra network cards count towards it.
- **Exposure.** Off until ticked. A ring on the platform round each device that has something worth flagging, and under it small badges saying what: red for
  Telnet, FTP, VNC or Remote Desktop open, a certificate that has expired, or a router that answers UPnP; amber for a certificate that expires within two
  weeks. The gateway and any DHCP or DNS server get a badge for the job they do, whether or not anything is wrong. Everything with nothing to flag is
  dimmed back, so what is exposed stands out. A device's card lists each flag in words. It reads what the port watch, the certificate watch and the UPnP
  search already found, so a device that was never scanned has nothing flagged; **Check now** on Activity runs them.
- **Weather.** On unless unticked. The sky over the scene follows the [network score](#network-score): clear at 90 and up, fair from 75, overcast with
  rain from 50, and under that a storm with lightning, the cloud thickening and the light turning colder as it falls. A flash and a bolt of lightning
  say an alert has come in since the last look, whatever the weather. A line in the key says what it is. It uses the score, so it is a fair sky when the
  score is switched off; it isn't drawn in the replay; and with reduced motion the sky is tinted and clouded but nothing falls or flashes. Untick it for
  the plain night sky.
- **Walk around.** Drops the camera to ground level, at the edge of the house or the biggest platform. **W A S D** or the arrow keys move, a drag looks
  round, **Shift** hurries and **Esc** stops.
- **Enter VR.** Appears where the browser and a headset offer WebXR. It starts a headset session standing in the middle of the scene, drawn without the
  glow effects, and the names (which are page elements) don't come with it. This is the one part that has not been tried on a headset.
- **Sound.** Off until ticked, and a click is what lets the page play any: a low hum, and a soft blip for a device arriving, leaving, dropping off,
  coming back, something unusual, a service failing or recovering, a scan and a new destination. It is made by the browser, so nothing is fetched. It
  isn't saved between visits, and the screen saver doesn't use it.

`GET /api/flows/map` has the destinations (`net`, `sample`, `firstSeen`, `lastSeen`, `bytes`, `isNew`, `devices`) and recent scans (`hostId`, `what`,
`count`, `target`, `at`), and `GET /api/timeline?hours=24` (up to 720) has what the replay plays: `from`, `to`, each device's first-seen and whether it was
online at the start, every online and offline since, internet outages and unusual findings. Hours are one to 720.

Nothing is fetched until the tab is first opened: the 3D library (three.js) and each model come from BAMF itself, so it works offline, and a model is
only fetched when a device needs it. The tab stops drawing when you leave it or while the screen saver is up. With reduced motion it holds still and the
pulses slow; above **150 devices** it drops the glow and shows names only where they matter; and where the browser has no WebGL it says so, and the Map
and Devices tabs show the same network. The grid screen saver is this scene with the camera on its own, and uses the same library and models.

## Floor plan

The **Floor plan** tab puts your devices on a picture of your home, so
"the camera is offline" becomes a pin by the back door. Each floor is a tab of
its own, and there are two ways to make one:

- **+ Upload a plan** takes a PNG, JPEG or WebP image: a photo of a sketch, an
  estate agent's plan, or a screenshot from a floor planning app.
- **✎ Draw a plan** opens a drawing board, for when you haven't got a picture.

### Drawing a plan

The board has a grid, and a scale you set yourself: **1 square =** so many feet
or metres. Everything you draw is measured against it.

- **Wall** - click each corner in turn. A wall straightens to the nearest right
  angle or diagonal, and its ends snap to walls you've already drawn, so rooms
  close properly. The length shows as you go, and the box under the last wall
  takes an exact number: type `12`, press Enter, and the wall becomes 12 feet,
  with anything joined to that corner coming along. **Esc** or a double-click
  ends a run.
- **Room** - drag out a rectangle and it becomes four walls, with its size
  shown as you drag.
- **Door** and **Window** - click a wall. The opening is cut into it, a door
  gets the quarter circle it swings through, and a window a thin blue line.
- **Label** - click where a room's name goes and type it.
- **Erase** removes whatever you click; **Undo** (or Ctrl+Z) takes back the
  last piece.

### How big a plan can be

Two controls, beside the scale:

- **Area** grows the sheet in steps, from a flat to a site: 1200×800 up to
  6000×4000 of the grid. What that covers depends on the scale — at 1 foot a
  square it's 30 by 20 feet, at 5 feet a square it's 750 by 500. The readout
  between the buttons always says what the sheet covers in feet or metres, so
  you can set it to a garden, a yard, a paddock or a small industrial estate.
- **Zoom** is just how big it looks: **−**, **+**, and **Fit** for the whole
  plan on screen. **Ctrl** and the wheel zooms too. Zoomed out, walls and
  measurements are drawn heavier so they stay readable instead of thinning
  away to nothing.

Growing the area doesn't move anything you've drawn, and devices already on
the floor keep their spots against the walls: their positions are adjusted by
the same ratio when you save.

**Save plan** keeps it. Afterwards **Edit drawing** opens it again, and the
devices keep their spots. It works on a phone by touch.

### Placing a roomful at once

In the editor, devices that aren't on a floor yet are grouped by where you
recorded them: the switch they're plugged into, or the SSID they're on.
Things on one access point are usually in one part of the house, so each group
has a **place all** button: press it, click where they go, and they land in a
block you can then drag apart. Devices you haven't recorded anywhere are listed
on their own, to be placed one at a time.

**Place devices** opens the editor:

- Pick a device from the list on the right, then click where it goes on the
  plan. **Esc** cancels.
- Drag a pin to move it.
- Click a pin, then its **✕**, to take it off the plan.
- **Rename floor**, **Replace image** and **Delete floor** are there too. A new
  image keeps the pins where they were, so redraw it to the same framing.

A device is on one floor at a time. Its spot is stored as a share of the
image's width and height, so pins stay put at any screen size. Outside the
editor each pin is green, amber or grey for online, unknown and offline.
**Show** narrows the plan to offline devices, and clicking a pin opens that
device in Devices.

Images and drawings are both stored in BAMF's database. Backups include them,
but the layout export (Settings → Your network → Switches and routers) doesn't. SVG isn't
accepted for an upload, since an SVG can carry script, and images are capped at
12 MB. A drawing is kept as its walls and labels rather than a picture, so it
stays editable, and BAMF writes back only the pieces it recognises. With the
view-only password, the floor plan is visible but can't be changed or drawn.

## Setting a device's type and its Map icon

BAMF guesses what each device is, and draws a Map icon from that guess. Two
options in a device's ⋯ menu overrule it, and each changes one thing:

**Device type…** is what the device *is*, in your own words: "NAS", "Kids'
tablet", "Doorbell", up to 40 characters. Click the grey line under the vendor
in the device list for the same thing. It suggests the types you've already
used. A device type:
- shows in the device list in place of BAMF's guess, as "NAS · your type";
- decides which **Device type** chip it's counted under;
- is found by search;
- shows in `/api/hosts.txt` and the CSV export;
- gives the device a Map icon when it names one ("Printer", "NAS", "Camera"),
  unless you've picked an icon yourself.

**Back to BAMF's guess** in the same dialog clears it.

**Map icon…** is only the picture the device gets on the Map; it changes
nothing in the device list. Click the device's **icon** on the topology Map for
the same picker (clicking its name still opens Plugged into; with the device
focused, **T** does the same). Pick from Router, Switch, Access point, Camera,
Printer, TV / media, Speaker, Phone, Tablet, Laptop, Desktop, Server, NAS,
Virtual machine, Game console, Smart home, Light, Smart plug, Streamer, Soundbar, Smart display, Projector,
Doorbell, Dome camera, Thermostat, Smart lock, Garage door, Sprinkler, Robot vacuum, Fridge, Washer / appliance,
Air purifier, Air conditioner, EV charger, Car, VR headset, Watch, Handheld, E-reader, 3D printer, Modem, Mesh node,
Mini PC, Raspberry Pi or Other.
**Automatic** uses the icon your device type names, else BAMF's guess.
BAMF's guess reads a device's name and vendor as well as its type: a Roku is drawn as a streamer, not a TV; an
Ecobee as a thermostat, a Roborock as a robot vacuum. A name only sharpens a plain guess (a TV, a speaker, a smart
home device); it never turns a router into a thermostat.

Before these were two options, the icon was the device type as well. On the
first start of the version that split them, every icon you'd picked also
becomes the device's type ("NAS"), so the device list looks just as it did.

**One icon for a whole guessed type.** Tick "use this icon for every *Linux*
device" in the Map icon picker, and every device BAMF guesses as Linux gets
that icon. **Settings → Your network → Map icons** lists these choices, with **Change** and
**Reset**. An icon picked for one device, or one its device type names, wins
over them.

## Filtering by device type

Under the status tabs, a **Device type** row lists the types actually
present in what you're looking at (your own device type where you've set one,
else BAMF's guess), each with a count: `Apple device 4`,
`Printer 2`, `no guess 26`. Click one to show only those, click it again (or
press `Esc`) to clear. The counts come from the network and status filters
already applied, so they don't collapse as you move between chips.

The chips are the guesses themselves with their evidence trimmed off -
`Apple device (vendor)` and `Apple device (mDNS)` are one chip - so there's no
separate category list to get out of step with what BAMF actually reports.
The row is hidden when everything in view shares one type. **no guess** is the
useful one: it's the list of devices worth pointing **Identify** at.

## Saved views

Set the device list up the way you want it (a network, a status tab, a device type, a tag, a search) and **Views ▾ → Save this view…**
keeps that combination under a name: "Kids' devices offline", "Unknown on the guest network", "Everything on the NAS shelf". Picking a view
from the Views menu sets all of it at once and goes to its tab (Devices or Forgotten); the × beside one deletes it. Saving under a name that
exists replaces that view. Up to 20 views, names up to 40 characters.

A view says what to show and nothing more: it never changes a device. Views are kept on the server, so every dashboard has the same ones, and a
view-only password can use them but not make or delete them. A view names its network and tag as they are written, so one for a network or tag that no
longer exists just shows nothing. They are not part of a settings export, since the networks and tags belong to the site.

## Plain-text device list

`GET /api/hosts.txt` returns the whole device table as fixed-width plain text —
no JSON, no buttons, nothing to parse around:

```bash
curl http://<server>:8840/api/hosts.txt
```

Rows are sorted by network then numeric IP, so two fetches diff cleanly. Handy
in a terminal, and a tidy read-only way to hand an AI agent an accurate picture
of the network. It respects `Bamf:Password` like every other route.

## Notifications

**Settings → Alerts → Notifications** — paste a webhook URL, pick a format, hit
**Save & test**. No config edit, no service restart. **Test** sends another test
to the saved webhook, without pasting it again.

Until alerts have somewhere to go, a banner across the top of the dashboard says
**Alerts are off**: BAMF still notices everything, but nothing is being sent
anywhere. **Set up alerts** goes straight to the phone setup below. **Don't
remind me** hides it for good, in every browser; it only comes back if you save
a webhook and later remove it. The view-only password never sees it, since it
can't save a webhook anyway.

Six formats, chosen in the dialog (or with `Bamf:WebhookFormat`), and a seventh, email, for the destinations below it:

| Format | What BAMF sends | Your URL |
|---|---|---|
| **Auto** (default) | A rich Discord embed for a Discord URL; the generic JSON body for anything else | either |
| **ntfy** | Plain text with `Title`, `Priority` and `Tags` headers, the way ntfy expects | your topic, e.g. `https://ntfy.sh/bamf-alerts` — if the topic needs a token, put it in the **Access token** box below rather than in the address |
| **Gotify** | Gotify's `{title, message, priority}` JSON | your server's `/message?token=…` |
| **Slack** | `{"text": …}` with the title in bold, the way Slack's incoming webhooks expect. **Auto** picks it for a `hooks.slack.com` URL | the **Incoming Webhook** URL from a Slack app, `https://hooks.slack.com/services/…` |
| **Telegram** | `{"text": …}` through the Bot API's `sendMessage`, plain text, cut at Telegram's 4096-character limit. **Auto** picks it for an `api.telegram.org/bot…` URL | `https://api.telegram.org/bot<token>/sendMessage?chat_id=<id>`: make a bot with @BotFather for the token, message it once, and read your `chat_id` from `https://api.telegram.org/bot<token>/getUpdates` |
| **Generic JSON** | `{content, message, mac, ip, …}` — `content` and `message` both carry the text, so most simple endpoints show it | anything |

**Access token (optional).** Under the format, on the main webhook and on every extra destination
except email. When one is saved, BAMF sends `Authorization: Bearer <token>` with every alert to that
destination, so the secret stays out of the address, and so out of the access logs of your ntfy
server or the reverse proxy in front of it, which record the whole address they are asked for.
ntfy and Gotify take a Bearer token, and so do many generic endpoints. Discord, Slack and Telegram
keep their key in the address and don't need one. It is stored like the webhook address, shown
only as "token saved", left out of the settings export, and never written to the log. Leave
the box empty to keep a saved token; **Remove token** clears it. A token stays with its server: if
you change a saved address to another server, the token is dropped rather than sent there, and
you add it again if it needs one. An address with `?auth=…` in it keeps working as before. If the
address is `http://`, the token would travel unencrypted, and the dashboard says so. A destination
that answers 401 or 403 says so on Test, with a hint to add a token or check the one saved.

Priorities, by kind of alert, on ntfy's 1 to 5 scale (Gotify gets double): **security** alerts are
**5**, the top (the ARP watch, a gateway's threats, a Firewalla's alarms); a new device, a device
offline, a port opened, a certificate, the internet, and your own alert rules are **4**, high; a
device back, unusual activity, a report and a test are **3**, normal. So a security alert already
stands out from the routine ones. The priority goes by the kind, not by destination: it isn't
something you set per destination. ntfy alerts carry emoji tags so the notification shows a 🔴
for offline and a 🟢 for recovered without any setup on your side.

### More than one destination

The webhook above is the main destination. **More destinations** under it adds
others alongside it, up to eight: your phone and Discord both, or security
alerts to one place and comings and goings to another. Each has a name, its own
URL and format, and its own choice of what it gets. So does the main webhook,
with the **Sends** tickboxes under it; it gets everything until you untick
something. (A kind added in a newer BAMF, like **Unusual activity** in 2.0,
isn't ticked on a main webhook whose tickboxes you'd already changed: tick it
to have it.)

Every alert is one of six kinds:

| Kind | What it covers |
|---|---|
| **New devices** | A device BAMF hasn't seen before |
| **Offline and back** | Watched devices going offline and coming back, watched services failing and answering again, alert rules, and a snooze ending with the device the other way round |
| **Unusual activity** | A device off far longer than it ever is, on at an hour it never is, or answering much slower than usual. See [Unusual activity](#unusual-activity) |
| **Security** | ARP spoofing and IP conflicts, the gateway's MAC changing, new DHCP or DNS servers, newly open ports, certificates, GreyNoise |
| **Internet** | The internet watch: down, back, slow and back to normal. A scheduled speed test well under the usual |
| **Reports** | The scheduled report |

An alert goes to every destination that takes its kind. **Test** beside each
sends it a test whatever it takes, and **Save & test** does the same when you
add or change one. URLs are shown masked, like the main webhook's: editing a
saved destination leaves the URL box empty, and leaving it empty keeps the one
it has.

Quiet hours hold an alert once, not once per destination, and the summary when
they end goes to each destination with just the held alerts of its own kinds:
a phone that only takes Internet gets "the internet is back", and not the
devices that came and went overnight.

**Which devices.** Kinds say *what* a destination gets; **Devices** under them says
*whose*. Give a device a tag (its ⋯ menu, **Details → Tags…**: "kids", "servers", or
one for a single device) and a destination can be set to take **only tagged**
devices, or **not tagged** ones. Say your phone is set to *only tagged `kids`* and
the main webhook to *not tagged `kids`*: the kids' tablet going offline or running
slow alerts the phone alone, and everything else alerts the main webhook alone. Leave
both empty, the default, and a destination gets every device.

- It applies to an alert about **one device**: it going offline or back, an alert
  rule, a newly open port, a certificate, an off-hours alert, a slow device, a
  device that keeps dropping, a device that took over an address, and a device that
  talks somewhere new or moves far more data than usual.
- **An alert that isn't about one device**, such as the internet being down, a new
  DHCP server, or a new device appearing (it has no tags yet), is never held back by
  *not tagged*, and is not taken by a destination that is *only tagged*. So the kids'
  phone isn't woken by the internet going down unless you also give it a rule for that
  elsewhere, and the main webhook still hears about everything network-wide.
- A tag is matched whatever its case, and **when the alert is sent**: retag a device
  and its next alert goes to the new place. A held quiet-hours alert goes in the
  summary of the destinations it would have gone to.
- **Test** and an escalated alert go to the destination you picked whatever its tags.

The main webhook's is the **Devices** row under its **Sends** tickboxes; an extra
destination's is in its form. `POST /api/settings/webhookroute` and the `tags` and
`notTags` of each destination in `POST /api/settings/destinations` are the API.

### Alerts by email

A destination can be an **email address**: under **More destinations**, pick
**Email (SMTP)** as the format and the URL box gives way to a mail server (host,
port, whether it's encrypted, and a user name and password if it asks), an
optional From address and up to ten addresses to send to. Each alert goes as
one email, subject `[BAMF] ` and the alert's title, the text in the body, and
everything above still holds: it takes the kinds you tick, quiet hours hold its
alerts and send the summary at the end, a mail server that is down gets the
usual retries, and **Test** sends one straight away.

- **Encryption.** **Encrypted (STARTTLS)**, the default, is what port 587 means
  at Gmail, Outlook, Fastmail and most providers. **Not encrypted** is for a
  relay on your own network that takes plain SMTP on port 25. Implicit TLS on
  port 465 isn't supported by the mail client .NET ships; use 587.
- **Gmail** needs an **app password** (Google Account → Security → 2-Step
  Verification → App passwords), not your Google password: server
  `smtp.gmail.com`, port 587, your address as the user.
- **The password is kept on this machine** with the rest of the destination, and
  is never shown again: the dashboard shows only `smtp://smtp.example.com`. While
  editing, leave every box empty to keep what's saved. Settings export doesn't
  carry destinations.

### Alerts on your phone, without Discord

**On your phone, without Discord…** in the Notifications card walks the whole
way through it:

1. Install **ntfy** on your phone. It's free and open source, and it's on the
   App Store and on Google Play.
2. BAMF picks a topic for you — `bamf-` and twelve random characters. Subscribe
   to it in the app.
3. **Use this topic** fills the webhook box with `https://ntfy.sh/<topic>`, sets
   the format to ntfy, saves it and sends a test. It arrives on the phone in a
   second or two.

A topic on the public ntfy.sh is open to anyone who knows its name, which is
why BAMF picks a long random one rather than letting you type `home`. Don't
shorten it and don't post it anywhere: your alerts carry device names, MACs and
addresses. If you'd rather nothing left your network at all, run
[your own ntfy](https://docs.ntfy.sh/install/) or a Gotify server and paste its
URL in the box instead — everything above works the same way.

### Alert rules and quiet hours

Watched devices alert the moment they drop or return. **Settings → Alert
rules and quiet hours** adds patience, groups and hours:

- **Offline for more than N minutes**, for any device, the watched ones, a
  tag, or one device. "The NAS offline for more than 15 minutes" alerts once
  per outage, not for a blip.
- **Back online**, for the same targets.
- **Online between** two times of day. "Devices tagged kids online between
  22:00 and 06:00" alerts once per device per day.
- **Wake at** a time of day, every day, on weekdays or at weekends: "wake the
  NAS at 07:00 on weekdays". It sends a Wake-on-LAN packet to one device, a
  tag or the watched devices, at most once a day each, and leaves a device
  alone if it's already up. Each wake shows under Activity → Alerts, but
  isn't sent to the webhook.

Each rule can be paused or deleted, and every alert it raises shows under
**Activity → Alerts** as well as going to the webhook.

**Quiet hours** hold every alert BAMF would send (new device, watched device,
rules, ports, DHCP and DNS) between two times of day, then deliver what was
held as one summary when the quiet ends: "While it was quiet: 3 alerts". Untick
the summary if you'd rather they were dropped. Scheduled reports keep their
own hour. Times are the server's local time.

**Snooze** one device instead, from its ⋯ menu → **Snooze alerts…**: 30
minutes, an hour, two, eight, a day, or until 8 in the morning. It's for
"don't tell me about the NAS while I reboot it". While it's snoozed, the alerts
about that device aren't sent: going offline and coming back, the rules that
match it, and its port watch. Everything else carries on as normal. The row
shows 💤 and when the snooze ends; click that to change it or end it early.
Rule and port alerts still appear under Activity → Alerts, marked as not sent.

When a snooze runs out, a watched device that has ended up the other way round
from when you snoozed it gets the alert it missed: "went offline, and was still
offline when its snooze ended". A reboot that never came back isn't lost in the
snooze, and one that did come back says nothing.

**Pause alerts** is for when you are about to take something down: the **Pause alerts** button in the header
holds every alert, for everyone, for 30 minutes up to three days (or until the morning). Like quiet hours
it holds rather than drops: what comes up meanwhile is sent as one summary when the pause ends, so a
switch you reboot on purpose doesn't send you an alert for everything behind it. A bar across the
dashboard says alerts are paused, and **Resume now** ends it early and sends the summary. Alerts still
show under Activity. It is on by default; untick **Pause alerts in the header** in the same Settings
card to remove it, which also ends a pause that is running. A view-only password can see that alerts
are paused but can't start or end one.

**When BAMF itself was cut off.** After a power cut, a crash or the machine being switched off, BAMF starts again on its own,
and nothing said it had been blind for a while. Now it does: the first thing it sends after such a start is one alert,
"BAMF started again after stopping unexpectedly", with when it was last running and how long that is. It tells a cut-off from
a normal stop by writing down once a minute that it is alive, and writing down at a clean shutdown that it was clean, so
stopping the service, updating, or restarting on purpose stays quiet. It goes to the destinations that take security alerts, and shows
under Activity → Alerts. On by default; untick **Say when BAMF starts again after stopping unexpectedly** in **Settings → Alerts**
(the quiet hours card) to switch it off. It is the other half of the [heartbeat](#heartbeat): that one tells a monitoring service
when BAMF goes quiet, this one tells you once it is back.

### When alerts fail, or come in bunches

Three things in **Settings → Alerts** (the quiet hours card) make alerts more dependable and less noisy. Each has its own switch.

**Try an alert again when it didn't go out** (on by default). If a destination refuses an alert or can't be reached, BAMF used to log it and lose
the alert. Now it tries again a minute later, then 5, 15 and 30 minutes after that, and only then gives up, with a line in the **Problems** card on
Activity saying it did. The first failure is in Problems at once ("wasn't taken by Discord: it answered HTTP 503"). A retry waits while alerts are
paused or in quiet hours, an alert for a destination you have since removed is dropped, and the waiting alerts are kept in memory, so a restart
forgets them (at most a hundred are kept, none for more than two hours). A test message is never retried.

**One alert when a switch takes devices down** (on by default). BAMF knows what is plugged into which switch, access point or router if you recorded it under
[Switches and routers](#switches-and-cabling-as-you-record-them). When one of those goes offline and the watched devices behind it go with it, you get
one alert, "Rack switch went offline, and 14 devices behind it", with the first few names, instead of fifteen. It works up a chain (a rack switch
behind a dead core switch is said under the core switch) and says the same when they come back together. It can only use wiring you recorded and a
switch that has its own device record; a device with no recorded place, or behind a switch BAMF can't tell is down, alerts on its own as before, and so
does a single device behind a dead switch that isn't watched itself. A snoozed device says nothing, as always.

**Say when a device keeps dropping** (on by default). A device that has gone offline a set number of times in an hour (4 to start; 3 to 20) gets one alert
saying so, "kitchen plug keeps dropping: 6 times in the last hour", once an hour at most. A weak Wi-Fi signal, a bad cable or a failing power supply do
this, and each drop used to alert. **Hold back a flapping device's own alerts** (off unless you choose) goes further: while it flaps its offline and
back-online alerts are held, and if it is still offline 15 minutes later BAMF says so after all, so holding them back can never hide a device that stayed down.

### Acknowledging alerts, and sending on the ones nobody does

An alert sent to a channel nobody is watching is an alert nobody got. **Settings → Alerts → Escalate alerts nobody
acknowledges** is the second chance. **Off by default**, and it needs a destination first.

With it on, each alert in the **Alerts** card on Activity has an **Acknowledge** button (and the card an **Acknowledge
all**), and says how many are waiting and where an unacknowledged one will go. An alert still waiting after the time you set
(15 minutes to start with, 1 to 1,440) is sent, **once**, to the destination you pick, titled "Not acknowledged after 15 min:
…", whatever kinds that destination was set to take. Say a Discord channel gets everything, and your phone gets only what
nobody answered.

- **Only what you ask it to watch.** **Security** (new DHCP or DNS servers, ARP, newly open ports, certificates) is ticked to
  start with; **Rules and checks** adds alert rules, off hours, the clock check, backups and the dynamic DNS update. A wake is BAMF
  doing something, not a warning, and is never sent on.
- **Only what is new.** Alerts raised before you switched it on are not sent, so turning it on doesn't send yesterday's.
- **Quiet when told to be.** During quiet hours or a pause nothing is sent on, and one that has waited more than six hours is
  too old to be worth sending. An alert that was never sent in the first place (one for a snoozed device) is not sent on either.
- **Calm.** Ten at most go out at a time, each at most once, and an acknowledged one never does. Clearing the list forgets
  what was acknowledged.
- A view-only password can see what is waiting but can't acknowledge anything.

The API is `POST /api/alerts/ack`, `GET /api/escalation` and `POST /api/settings/escalation`.

### Port history and change alerts

Every port scan now leaves a record: each port found open on a device, when
it was first and last seen open, and whether it was open at the last scan.
The History panel lists them, with ports that have since closed struck
through. When a scan finds a port open that wasn't open the last time, that's
an **alert**: "New open port on camera: 23 (Telnet)", under Activity → Alerts
and to the webhook.

**Watch ports daily** (off by default, since a scan is active rather than
passive) scans every online known device's common ports at 4 am, so a port
that opens is noticed without anyone running a scan. **Scan ▾ → Health check**
at the top of the page runs the same scan on demand, with the UPnP search and
the certificates.

### Prometheus metrics

`GET /metrics` serves the text format Prometheus scrapes, under the same
password as the dashboard if one is set:

- `bamf_devices_total` and `bamf_devices_online`, per network;
- per device (labels `mac`, `name`, `ip`, `network`): `bamf_device_online`,
  `bamf_device_latency_ms`, `bamf_device_uptime_7d_percent`, and
  `bamf_device_rx_bytes_total` / `bamf_device_tx_bytes_total` while the
  traffic monitor runs;
- `bamf_last_scan_timestamp_seconds`, `bamf_traffic_monitor_running`, and
  `bamf_info{version}`.

A scrape every 30 or 60 seconds is plenty; nothing here is computed on the
scrape beyond reading what the last scan left.

### Inbound webhooks

The way in, to go with MQTT going out:

- `POST /api/hooks/scan` makes every network due now, or one with
  `?subnet=192.168.1.0/24`. The scanner wakes straight away.
- `POST /api/hooks/wake/{mac}` sends a Wake-on-LAN magic packet to that MAC,
  directed at its network's broadcast address when BAMF knows the device.

Give them a token and both require it, as an `X-BAMF-Token` header or
`?token=`. **Settings → System → Inbound webhooks → Make a new token** makes
one and shows it once, to copy; after that the dashboard only says there is
one. Making another stops the old one working. (`Bamf:HookToken` in
`appsettings.json` works too; one made in Settings replaces it.) With a
password set as well, the token stands in for the password on these two
endpoints, so a Home Assistant `rest_command` needs only the token. Without a
token they're as open as the rest of the dashboard.

```yaml
rest_command:
  wake_desktop:
    url: "http://bamf.local:8840/api/hooks/wake/AA:BB:CC:DD:EE:FF?token=…"
    method: post
```

### Other BAMF servers

A BAMF at another site can show in this dashboard, read-only. Add it under
**Settings → System → Other BAMF servers**: a name, the address it opens at,
and its password if it has one. It's read straight away. Up to eight; the ×
beside one removes it and its devices. Or list them in `appsettings.json`:

```json
"Remotes": [
  { "Name": "Cabin", "Url": "http://10.0.0.5:8840", "Password": "" }
]
```

A list saved in Settings replaces the file's; **Use appsettings.json's
instead** hands it back. A saved password is never shown again, and it stays
with its server only while the name and address do: change the address and
the password has to be typed again, so it can't be sent somewhere new.

BAMF fetches each remote's `/api/hosts` once a minute. If the remote has a
view-only password, use that: reading is all this server ever does there. Its devices appear
under network tabs named after it ("Cabin · 10.0.0.0/24"), with a **remote**
tag on the tab and a site chip in place of the ⋯ menu, since nothing can be
changed from here. **All networks** stays this server's own. A remote that
can't be reached keeps its last answer and its tab says **stale**; the
**Other BAMF servers** card shows each one's state. The Map draws
this server's networks only.

The **Sites** card at the top of the Activity tab (shown once you add one) puts this
site and every other side by side: devices online of the total, when it last scanned, the BAMF
version, and a line when something needs a look: it has stopped answering, it has unknown devices
on it, or a watched device is offline. Click a site to open its devices.

A server that has been answering and then misses three polls in a row (about three minutes) raises an alert like
any other, "Cabin isn't answering", to the same destinations as security alerts, and another when it
is back. One that has never answered is taken for a wrong address, not an outage, and stays quiet.

### Scheduled reports

Under **Settings → Alerts → Scheduled report**, pick **daily**,
**weekly** or **monthly**, a day for weekly, and an hour (the server's local
time). Weekly goes out on the day you pick, monthly on the 1st. At that time
BAMF sends a summary to the same webhook the alerts use:

- how many devices there are and how many are online;
- **new devices** first seen in the period (the last 24 hours, the last 7 days,
  or the last 30);
- devices that **went away**: went offline in the period and are still off;
- the **flakiest** device, the one that dropped most often;
- the **longest offline** known device, and for how long;
- the **least reliable**, by 7-day uptime, or 30-day uptime in the monthly
  report;
- devices that **moved address**, and ports that **opened**;
- any **security** or **certificate** alerts;
- any DHCP or DNS **watch alerts**;
- the **top talkers**, when the traffic monitor is running;
- in the monthly report, **how the internet held up**: how many outages, how
  many minutes in total and the longest one, from the outage log the
  [internet watch](#internet-watch) keeps. Outages that took your router down
  too are counted separately, and slow spells get a line of their own;
- the [speed test](#speed-test), if it ran: the result for a daily report, or
  the average and the slowest test for a weekly or monthly one.

On Discord it's an embed with a field per item; on ntfy, Gotify and generic
webhooks it's text. **Preview** shows what would go out, and **Send now** sends
it straight away. The API has `/api/settings/report`, `/api/reports/send` and
`/api/reports/preview`.

### Notes: a free-form card

The **Notes** card on Activity is a plain text box for whatever you want to keep
with this network: what you meant to do about that camera, why a switch is wired
the way it is, which phone is the unknown one. There is nothing to press: it
**saves as you type** (a moment after you stop, and when you click away or leave the
page), and the line under it says "Saved" and how long the notes are. Up to
20,000 characters.

- **It lives on the server**, in BAMF's database, so every browser and phone sees
  the same notes, and they are in a backup of BAMF. They are not in the settings
  export, which is for things that mean the same at another site.
- **Two browsers can't quietly overwrite each other.** Each save says which version
  it was made from. If the notes were saved from somewhere else in the meantime, the
  save is refused, nothing is lost, and the card offers **Use the saved version**
  (take theirs) or **Keep mine** (save yours over it).
- **The refresh that runs while Activity is open never touches the box while you are
  in it.** A change made elsewhere shows up the next time it is idle.
- **Anyone who can open the dashboard can read them**, the view-only password
  included, so keep passwords and keys out. The view-only password sees the notes
  but can't change them.
- It is a card like the others: fold it, move it, or **Hide** it from **Arrange cards**
  (below) if you don't want it. The API is `GET` and `POST /api/notes`.

### Arranging the Activity cards

The Activity tab is a lot of cards, and you may only want some of them. Every
card has a small arrow in front of its heading: click it to **fold** the card to
just its heading, and again to open it. **Arrange cards**, at the top right of
the tab, is for the rest:

- **Move.** Each card gets a strip with a **Move** handle: drag it onto another
  card and it goes before that one if you drop it on the upper left half, after
  it on the lower right. The **◀** and **▶** buttons move a card one place (and
  the arrow keys do too, with the handle focused), which is the way on a phone,
  where dragging isn't offered.
- **Hide** takes a card off the tab. While you are arranging it stays where it
  was, dimmed, with **Show** in its place; once you press **Done** the tab says
  how many are hidden and leaves them out.
- **Reset layout** puts every card back in its original place, unfolded and shown.

It is kept in this browser, not on the server, so it changes the tab for you and
nobody else, and a different browser or device has its own. A card an update adds
turns up straight after the card that comes before it in the default order, so
nothing you arranged is shuffled. A card the tab only shows sometimes (Sites, Only
on IPv6) still appears only when it has something to say, wherever you put it.

### Arranging the Settings cards

Each Settings section is a stack of cards, and the one you use most may be the
last. The same controls work there: the arrow in front of a card's heading folds
it, and **Arrange cards**, at the top of the section, gives each card a **Move**
handle and **◀ ▶** buttons. Two differences, on purpose: there is **no Hide**, since
a setting you can't find is worse than one in the wrong place, and a folded card
**opens by itself while you search** with Find a setting, so a match is never
behind a closed card. The Save and Reset under the networks stay with the
Networks card wherever it goes. It is kept in this browser, one layout per
section (`bamf-settings-layout:scanning` and so on), and **Reset layout** puts the
section back.

### Network score

One number for the network, **0 to 100**, from what BAMF already knows, with
the reasons it isn't 100. It starts at 100 and loses points for each thing
worth fixing, each kind capped so one bad category can't zero it on its own:

| Reason | Points |
|---|---|
| Your public address seen scanning the internet (GreyNoise) | 20 |
| Your DNS giving a wrong answer for a name with a fixed address (DNS watch) | 15 each name, up to 15 |
| The internet down now | 10 |
| A disk BAMF writes to running low | 10 |
| A security alert this week (the ARP watch, a new DHCP or DNS server, a device changing DNS server, a new IPv6 router, a network whose DHCP went quiet, an address taken over) | 8 each, up to 24 |
| Telnet open on a device | 8 each, up to 16 |
| The router answering UPnP | 8 |
| A certificate expired | 6 each, up to 12 |
| A watched device down | 5 each, up to 15 |
| A watched service down (service watch) | 4 each, up to 12 |
| Nobody set to hear alerts (no destination) | 5 |
| FTP or VNC open on a device | 4 each, up to 8 |
| An unknown device online | 3 each, up to 15 |
| Your DNS making up answers for names that don't exist | 3 |
| The internet dropping packets, jittery or with slow DNS right now (quality alerts) | 3 each, up to 9 |
| Unusual activity still open | 3 each, up to 9 |
| An internet outage this week | 3 each, up to 12 |
| A certificate expiring within a fortnight | 2 each, up to 6 |
| A slow internet spell this week | 2 each, up to 6 |

**90 and up is healthy, 75 fine, 50 needs attention**, under that in trouble.
The **Network score** card on Activity shows the number, the word, what's
taking points off (biggest first) and which way it's going against the last
reading; one reading a day is kept for a month. With the score on, scheduled
reports open with it, and so does the daily note below. On by default;
**Settings → Alerts → Score the network** switches it off. `GET /api/score`
has the number, the reasons and the history.

### Compared with last week

The **Compared with** card on Activity sets the last 7 days (or 30, from its menu)
beside the same number of days before them: the network score on average, how
many devices BAMF knew and how many were new, how many times a device went
offline, internet outages and the minutes without, slow spells, the data moved,
the alerts raised and the security ones among them, unusual findings, and ports
that opened. Each row has the number for the recent period and how far it moved,
green where it moved the good way (fewer drops, a higher score) and red the other
way; a subtitle says it in one sentence, "2 more internet outages, 1.3 GB less of
data moved". It reads what BAMF already keeps, so the first week it has only one
side to show, and anything the history window (90 days by default) has dropped
is gone from it.

The weekly and monthly scheduled reports open with the same sentence, "Compared
with the week before: …", or "much the same" when nothing moved. The daily report
doesn't; a day against the day before says little. `GET /api/compare?days=7` has
the numbers.

### The daily all-quiet note

Silence from a monitor means one of two things: the network is fine, or the
monitor is dead. **Settings → Alerts → Daily all-quiet note** tells them
apart: one short message a day, at the hour you pick (the server's local
time), to every destination that gets **Reports**, like the scheduled report.

- When nothing happened: **"All quiet: 23 of 24 devices up"**, with no alerts
  in the last 24 hours, all watched devices up, the internet up, and the
  network score.
- When something did: **"Yesterday: 3 alerts"**, listing them, and anything
  still wrong named — a watched device down, the internet down, unusual
  activity still open — so the note is never a false all-clear.

**Preview** shows what would go now; **Send now** sends it. Off by default. A
scheduled daily report says more; this says less, on purpose, every day.

### Discord

In Discord: *Server Settings → Integrations → Webhooks → New Webhook*, pick a
channel, **Copy Webhook URL**, paste it in. BAMF saves it, immediately fires a
test message, and tells you whether the endpoint accepted it — so a typo shows
up right there instead of the first time something happens on your network.

You'll then get:

- an **amber** card when a new unknown device appears
- a **red** card when a ⭐ watched device goes offline
- a **green** card when it comes back, with how long it was down

A device isn't called offline the first time a scan misses it. **Offline after
missed scans** in the Settings tab (default 2) is how many consecutive scans of
its network must miss it first, so a laptop waking or a phone dropping Wi-Fi
for one sweep doesn't fire a red card and a green one a minute apart. It's
counted in scans rather than minutes, so it means the same thing whatever a
network's interval is; set it to 1 for the old first-miss-counts behaviour.

**Remove** clears it and turns alerts off.

Notes:

- The URL is stored in the database and **overrides `Bamf:WebhookUrl`** in
  `appsettings.json`, the same way every other Settings-tab value overrides its
  config setting. The config setting still works if you'd rather manage it that way.
- The dashboard only ever shows a **masked** form of the URL
  (`https://discord.com/api/webhooks/1234567890/AbC••••••••`). The token is the
  credential, and anyone who can load the dashboard could read it otherwise —
  so the full URL is never sent back to the browser.
- Non-Discord endpoints work too; they receive generic JSON with a `content`
  field instead of Discord's embed format.
- An `http://` URL is accepted but flagged, in the dialog and at startup:
  alerts would travel in plaintext.

## Security watch

Three things BAMF watches for on its own, and a card that puts them together
with what the port scans have found. Security alerts go to Activity → Alerts
and to the webhook, like every other alert, and wait out quiet hours.

### ARP watch

On by default, under **Settings → Security**. It sends nothing: it reads
what the scans and the traffic monitor already see.

- **IP conflicts.** Two devices answering for one address in the same scan
  fight over it, and connections to it break at random. Usually one has a
  static address inside the range DHCP hands out. When the address is your
  gateway's, the alert says so: one of the two is your router, and the other
  is either misconfigured or pretending to be it.
- **The gateway's MAC changing.** BAMF remembers which MAC answered for each
  network's gateway. If a different one answers, that's an alert. It's
  expected if you replaced the router, and worth a look if you didn't.
- **Another device claiming the gateway, between scans.** With the traffic
  monitor running, BAMF sees every ARP frame on the wire, and one that claims
  the gateway's address from a different MAC raises an alert at once. That is
  the classic sign of ARP spoofing, where a device puts itself between the
  rest of the network and the router to read or change the traffic.

Conflicts can only be seen with active ARP scanning. The ping sweep reads the
operating system's ARP table, which keeps one MAC per address. The gateway
checks work either way. Each problem is one alert: a conflict at most once a
day, a gateway claim at most every six hours.

### Network hygiene

A card on the **Activity** tab lists what's worth fixing, worst first. Click
a finding to jump to its device.

| Finding | Severity |
|---|---|
| Telnet open (port 23) | high |
| A certificate expired, or expiring within 7 days | high |
| The router answers UPnP, so any device can open ports to the internet | high |
| An IP conflict or gateway alert from the ARP watch in the last week | high |
| FTP (21) or VNC (5900) open | medium |
| File sharing (SMB) on something that isn't a computer or file server | medium |
| A router, switch, access point, camera, printer or NAS with a settings page over plain HTTP only | medium |
| A certificate expiring within 30 days | medium |
| Remote Desktop (3389) open | medium, or low on a computer |
| Any other web page over plain HTTP only; unencrypted MQTT (1883) | low |

The card works from what BAMF already knows: the ports any scan has found
open, the certificates it has read, and the UPnP search. It scans nothing by
itself. The **health check**, under **Scan ▾** at the top of the page, does
all three in about a minute: it scans every online
known device's common ports, sends one UPnP search for an internet gateway on
each network, and reads every HTTPS certificate it can find.

### GreyNoise: has your address been seen scanning the internet?

The ARP watch and the hygiene card look inside your network. This is the one
check that looks at it from outside. GreyNoise runs sensors all over the
internet and records every address that scans them. If your home's public
address shows up, something behind it has been probing the internet: often a
hacked camera, NAS or router in a botnet. It can't say which device, only your
address as a whole.

- The hygiene card has a link to GreyNoise's check page. It checks whatever
  network your browser is on, so it's only right from home. BAMF sends nothing
  for it. Under it is what BAMF's own daily check last found.
- **Check your public address with GreyNoise**, under **Settings →
  Security**, has BAMF check once a day by itself. It's **off by default**,
  because it's a call out to the internet: BAMF asks `api.ipify.org` for your
  public address, then asks GreyNoise's free lookup, which needs no account.
  What they learn is your public address. Switching it on checks straight
  away, and so does the health check while it's on. If your address has been seen
  scanning, that's a security alert and a **high** finding on the hygiene card.

Two caveats. If your internet provider shares one address between many homes
(carrier-grade NAT), a neighbour's device can flag you. And clean isn't
proof: GreyNoise only knows about scanning, not a device quietly sending your
data somewhere else.

### DNS watch: is your resolver telling the truth?

Every name a device looks up goes through the DNS server this network uses,
usually the router, which passes the question on to your provider or whatever
it was pointed at. Whoever controls that resolver can send any site's traffic
anywhere, which is why a hijacked router, or malware that quietly changed the
DNS setting, is one of the oldest tricks there is. **DNS watch**, under
**Settings → Security**, asks it three questions once an hour:

- **Names whose addresses never change.** `dns.google` is 8.8.8.8 and 8.8.4.4,
  `one.one.one.one` is 1.1.1.1 and 1.0.0.1, `dns.quad9.net` is 9.9.9.9 and
  149.112.112.112; their owners publish them and they don't move. A resolver
  that answers with anything else is lying: a **security** alert (once a day)
  and a **high** finding on the hygiene card, with what it said and what the
  answer is. A filtering DNS service you set up on purpose can trip this; the
  alert says so.
- **A name that doesn't exist.** Something like `bamf-7f3a….example.com` has
  one honest answer, "no such name". A resolver that gives an address instead is
  making answers up: some providers do it to put adverts on mistyped
  addresses, and so does some malware. A **security** alert once a week and a
  **low** finding, since it's more often the provider than an attacker.
- **Which DNS servers this machine is using at all.** BAMF remembers the set.
  A new one that was never seen before is a **security** alert, and the alert
  says whether it's an address out on the internet rather than your router.
  Expected if you changed the router's DNS; worth a look if you didn't.

It's **off by default**, because the lookups leave the house: three small DNS
questions an hour. Switching it on checks straight away, and so does the health
check while it's on. What it last found is under the switch in Settings and in
`GET /api/dns`. BAMF builds the DNS packets itself rather than asking the
operating system, so the answer is the resolver's and not a cached one.

### Clock check: is this machine's clock right?

BAMF puts a time on everything: alerts, timelines, the hours of quiet hours and off
hours, and it reads HTTPS certificates' dates against it. A machine whose clock
has drifted, or whose time service has stopped, gets all of that quietly wrong.
**Clock check**, under **Settings → Security**, asks a time server one SNTP
question every six hours and reads how far **this machine's** clock is from it
(the round trip is taken out of the reckoning, as NTP does). If it is out by more
than you allow (30 seconds unless you change it), it raises an alert, once a day,
saying how far, which way and what to check. It is off by default, because the
question leaves the house: one 48-byte UDP packet to port 123, with the answer
checked to be to that very question and from a server that says it is in step.

- **Which server.** The one you type under **Time server and allowance**; else a
  time server the network's DHCP hands out (the DHCP check reads those, option 42);
  else `pool.ntp.org`. Blank goes back to the default.
- **Check now** asks at once, on or off, so you can try it before switching it on;
  the status line says what it found, or why it couldn't ask. A server that doesn't
  answer is shown there and is not an alert.
- It reads this machine's clock, not other devices'. It sets nothing and never changes the time.

The switch, server and allowance are in the settings export, and the API is
`GET /api/clock`, `POST /api/settings/clock-check`, `POST /api/settings/clock` and
`POST /api/clock/run`.

### Internet watch

Off by default. Switch on **Watch the internet connection** under
**Settings → Internet** and once a minute BAMF pings two things: your router,
and one address out on the internet — `8.8.8.8` unless you change it, which is
one of Google's public DNS servers.

That second ping is a packet leaving your house every minute. It's an echo
request like any other ping, and nothing about your network goes with it, but
it's outbound traffic on a timer, so it's off until you ask for it. With the
update check, the GreyNoise check, the [speed test](#speed-test) and the
[heartbeat](#heartbeat), that's everything BAMF sends outside.

What you get for it:

- **An alert when the line goes down**, after three missed pings in a row, and
  another when it comes back saying how long it was out and between which
  times. Both sit in the Alerts card on Activity with their timestamps.
- **Which side of the wall the problem is on.** If your router answered while
  the outside address didn't, it's your provider, the modem or the cable to it.
  If your router went quiet too, it's something in here.
- **An alert when the line is slow**: up, but taking far longer than usual to
  answer. It's called after five slow readings in a row and over after three
  normal ones, and both alerts say how slow, against what's usual, and whether
  your router was slow to answer as well (then the delay is in here: something
  filling the connection, or the router struggling). A lost ping counts as a
  slow reading, since losing some is part of a bad line; three lost in a row is
  still an outage.
- **An Internet card on Activity**: what it is now, a bar per few minutes over
  the last day, and the outage log underneath — when each one started, when it
  ended and how long it lasted. Slow spells are listed with them, with the
  worst reading of each. On the bar, red is down, full-height amber is down
  with your router too, shorter amber is slow and grey is BAMF not watching.
  Anything still going is listed first, as "still down" or "still slow".
- **The line's quality**, from the same readings plus one timed DNS lookup a
  reading (`dns.google`, through the DNS server this machine is set to use).
  The card shows the last hour: the share of pings lost, the **jitter** (how
  much the time varies from one ping to the next, which is what makes calls
  stutter and games lag while the average looks fine) and how long a DNS lookup
  takes (every page starts with one). With **Internet quality alerts** on,
  under **Settings → Internet**, each becomes an alert when it goes wrong over
  a quarter of an hour and another when it's over: a tenth of the pings
  unanswered while the line is up ("The internet is dropping packets"), the
  ping varying by 50 ms or more ("The internet is jittery"), and lookups
  taking 300 ms or more or a third of them failing ("DNS lookups are slow").
  Nothing is said while the line is down, and the same problem isn't raised
  again within six hours. On by default, but nothing happens without the
  internet watch itself.

- **An alert when your public address changes**, with **Alert when your public
  IP address changes** under **Settings → Internet**. Off by default, because
  it's the one thing that looks outward on a timer: every 15 minutes, one
  request to Cloudflare for a file of no bytes (the one the speed test and the
  **Look it up** button use), whose answer says which address the request came
  from. When it differs from the last one that's a security alert, "Your public
  IP address changed", with the old and the new: the modem restarting or your
  provider moving you, and it breaks anything that reaches this network by its
  address, such as a port forward, a VPN back home or a dynamic DNS name. A
  change the speed test or the GreyNoise check notices is announced too, and
  switching the watch on takes today's address as the starting point. **How
  often** it asks is a choice beside the switch: every 15 minutes (the default),
  30 minutes, 1 hour, 6, 12 or 24 hours. A change takes effect within a minute, and
  **Check now** on the Network services card always asks at once. A day is plenty for
  keeping a record of how often the provider moves you, and cuts the requests from
  35,040 a year to 365. (**Dynamic DNS update** keeps its own 15 minutes, because it
  has to catch a change quickly.)

- **Dynamic DNS update**, under **Settings → Internet**, goes with it. If a name
  at DuckDNS, No-IP, Dynu or Cloudflare points at this network, give it the update
  URL your provider hands you (`https://www.duckdns.org/update?domains=home&token=…&ip={ip}`,
  with `{ip}` where the address goes) and BAMF calls it whenever the address
  isn't the one it last updated. It is **off by default**, and needs a URL before
  it can be switched on. Every 15 minutes it asks Cloudflare which address this
  network is at, the same one-request question as above; it doesn't need the alert
  switched on. It goes by what was last **accepted**, not by what changed: a refused
  or unreachable update is tried again 15 minutes later, a 200 answer whose body says
  `badauth`, `nohost`, `abuse` or `KO` counts as a refusal, and switching it on
  updates once even if nothing has moved. Three failures in a row raise one
  alert. The URL is kept like a password: once saved it is never shown again (the
  box says where it goes, and **Forget** removes it), it isn't in the settings export,
  and a `user:password@` in it is sent as a Basic login rather than left in the address.
  **Update now** updates whatever the address; the provider's own words are shown
  beside the result.

**How often** it checks is **Settings → Internet → Check the internet every**,
from 20 seconds to an hour, a minute by default (`Bamf:WanIntervalSeconds`
sets the same thing). An outage is called after three misses in a row, so the
setting decides how quickly you hear: about three minutes at a minute apart,
about one at twenty seconds.

**What counts as slow** is **Settings → Internet → Call the internet slow**.
**Automatic**, the default, is four times your usual ping and at least 100 ms
more than it, where the usual is the middle of the last day's readings; it
starts once there are half an hour or so of them. You can set your own limit in
ms instead (`Bamf:WanSlow` takes `auto`, `off` or a number), or switch it off.
This times the ping the watch already sends. It doesn't test your download
speed (the [speed test](#speed-test) does), but a line that's slow to answer is
what makes pages and calls lag.

The minute-by-minute readings are pruned with your history retention, but
**each outage and slow spell is written down when it ends and kept**, so the
history of what your connection has done doesn't disappear with them.

### Report for your provider

When the line is the problem, the **Report for my provider** link at the bottom of the Internet card
(Activity tab) opens one printable page of the last 30 days: how many outages there were on the line
and how long they lasted, the slow spells, the median and the range of the speed tests, and how it was
measured. Outages where your router kept answering are the line's; the ones where it went quiet too are
listed apart and not counted against the provider, so the page doesn't blame them for your power or your
router. **Print or save as PDF** at the top turns it into a file to attach to a complaint, and the links
beside it show the last 7 or 90 days instead. It only shows what BAMF kept: the outage log and speed tests
run from when you switched them on. Times show in your browser's time zone.

### Speed test

How fast is the line, and are you getting what you pay for? The Internet card
on Activity has a **Speed** section with a **Run now** button: BAMF times a
download and an upload against Cloudflare's speed test (`speed.cloudflare.com`)
and shows the result as it goes. It runs from the machine BAMF is on, not from
your browser, so a server on a cable measures the connection itself rather than
the Wi-Fi of whatever you're holding.

- **Download and upload** are four transfers at once, the way speed test sites
  do it, timed from once they've got going to when the first finishes, so a
  slow start doesn't drag the number down.
- **Ping** is the round trip to Cloudflare as Cloudflare measures it on the
  connection (its TCP round-trip time), which is the line and nothing else, with
  its jitter beside it.
- **It's capped at about 125 MB**: 100 MB down and 25 MB up, and 15 seconds a
  direction. A fast line finishes early instead of pouring gigabytes through;
  a slow one stops at the time limit and uses less.

To test on a schedule, set **Settings → Internet → Test the internet speed**
to **every day at 4:10 am** or **every 6 hours** (12:10 and 6:10, am and pm).
`Bamf:SpeedTest` in `appsettings.json` sets the same thing (`off`, `daily` or
`6h`). A slot missed by more than an hour, with BAMF switched off, is skipped
rather than run late in the day. A scheduled test that fails, say because the
machine has just woken and its network isn't back yet, is tried twice more,
five minutes apart, within the same hour. Once a day is about 4 GB a month; mind that if
your plan has a data cap. Off by default.

What you get for it:

- **The latest result**: download, upload, ping and jitter, which Cloudflare
  site answered, how much data it took, and what's usual for you: the middle of
  your last ten tests.
- **A month of tests as a chart**: a bar for each download, a line through the
  uploads, and a red mark for any test that didn't finish, with why.
- **An alert** when a scheduled test comes in at under half your usual download
  or upload, saying both against the usual. It's an **Internet** alert, so it
  goes to the destinations that take those. A test you ran yourself doesn't
  alert; you're looking at it.
- **A line in the scheduled report**: the test for a daily report, or the
  average and the slowest for a weekly or monthly one.
- **Home Assistant sensors** over MQTT, if you've set that up: download,
  upload and ping.

While a test runs the line is full on purpose, so the [internet
watch](#internet-watch) sits that minute out rather than calling the line slow.
Results are kept for a year.

Cloudflare says in each answer which address the request came from, which is
this home's public address. BAMF keeps it (see [Network
services](#network-services)); nothing extra is sent to learn it.

### Network services

The **Network services** card on the Activity tab is the one place that lists
what BAMF has seen providing a service on your network. It asks nothing new of
the network: it draws together what BAMF already knows.

- **Internet address**: your public address, with where it was learned (the
  speed test, the daily GreyNoise check or the **Look it up** button, whichever
  is newest), when it was last confirmed, how long it has been this address and,
  if it changed, what it was. **Look it up** (**Check now** once there is an
  address) asks Cloudflare once for a file of no bytes and reads which address
  it came from, so it works without running a speed test. Nothing asks on a
  timer. A Copy button puts the address on the clipboard. If this machine
  reaches the internet over a VPN, it's the VPN's address that's shown.
  **Click the address** for every address this network has had: when each was first
  and last seen, how long it was **observed** (first to last time BAMF saw it) and how
  long it was **in use** (until the next address turned up, so it can be longer: it
  counts the time between looks; for the current one it is so far), and how many
  times it changed in the last 30, 90, 180 and 365 days. The first address BAMF learns
  is not counted as a change. **Download CSV** gives the same list for a spreadsheet.
  Every address is kept for good, independently of the normal history retention, in a
  small table (a change happens a few times a year at most). It grows whenever
  anything learns the address (the speed test, the daily GreyNoise check, a lookup,
  the address watch), so for a daily record switch the watch on at 24 hours. A server
  that knew its address before this existed starts the history from that address:
  older changes were never kept and can't be recovered.
- **Gateway**: each network's gateway, with the device's name and how fast it
  answers.
- **DHCP** and **DNS**: the servers the traffic monitor has heard, with how many
  offers or queries, and the **Trust** and **Forget** buttons that decide whether
  a new one alerts. This is what the **Network watch** card used to show. Without
  the traffic monitor on (it needs Npcap) the card says so. With the
  [DHCP check](#dhcp-check-who-hands-out-addresses) on, each DHCP server also
  says what its offer tells a client to use (the gateway, the DNS servers, the
  domain, the mask and the lease), a gateway the offers name that the routing
  table doesn't is added to **Gateway**, and the DNS servers the offers hand out
  are added to **DNS** even before any device has been heard asking them. That
  part works without Npcap. The servers heard are kept in BAMF's database, so
  a restart or an update doesn't empty the card until a device asks for an
  address again; one not heard from in 90 days is dropped. A server you trust
  that hasn't been heard since the list was last saved is still listed, marked
  "trusted · not heard yet", until **Forget** removes it.
- **IPv6 routers**: the devices that have announced themselves as IPv6 routers,
  with **Trust** and **Forget**; a new one alerts (see below).
- **UPnP**: a router that answered the last health check's UPnP search, which
  means any device can ask it to open ports to the internet.
- **mDNS (Bonjour)**: how many devices announce a name or services this way.
- **On your devices**: each service found, with the devices that offer it, from
  the ports a scan found open (web, SSH, file sharing, printing, remote desktop,
  MQTT, Plex and the other common ones) and what devices announce over mDNS
  (AirPlay, Google Cast, HomeKit, Matter, Sonos and more). Click a device to jump
  to it. The Network tabs above it narrow the card to one network.
- **BAMF's own connections**, under a line of its own: what BAMF reads from
  (a router import, SNMP switches, other BAMF servers, the traffic monitor, mDNS,
  the IPv6 watch), sends to (alert webhooks, MQTT, the scheduled report, the
  nightly backup) and calls out to (the internet watch, the speed test, the
  GreyNoise check, the update check). Each is working (green), not working (red),
  needs a look (amber), on with nothing back yet (grey) or off. A row says what it
  last did and how long ago, and the name links to the Settings section that holds
  it. What isn't set up is one quiet line with links, rather than a row each. For a
  webhook BAMF doesn't keep whether the last alert arrived, so it says to use Test in
  Settings. The list is `GET /api/connections`; it holds status only: no address, key,
  password or webhook, so it's safe for the view-only password.

The default port scan grew from 18 to 34 ports: camera streams (RTSP), AirPlay,
Google Cast, Sonos, Home Assistant, Node-RED, Jellyfin, DLNA, NFS, MySQL,
PostgreSQL, Redis, MongoDB, MQTT over TLS, OpenVPN and Winbox. BAMF alerts when a
port newly opens, so a device that already had one of the added ports open would
have looked like news the first time it was scanned for it. It's recorded
quietly that once, per device, and alerts as normal after.

### Certificate watch

On by default, under **Settings → Security**. Every morning at 4:30 BAMF
opens each HTTPS port it has found open on a device and reads the
certificate: who it's for, who issued it, and when it expires. It warns 14
days and 3 days before a certificate runs out, and again once it has. It
trusts whatever it's shown, because it's reading the certificate rather than
relying on it: a self-signed certificate on a NAS is normal. Only ports that a
scan has already found open are touched: 443, 8443, 5001, 9443, 10443 and
4443.

BAMF's own certificate, if you made one under **Settings → Security →
HTTPS**, is read from its file on the same run and warned about the same way,
with what to do: make a new one and restart BAMF. A new certificate starts
the warnings over.

With **Watch ports daily** on, the morning run also sends the UPnP search.
Both are active checks, and the port watch is already the one you switched on
for that.

### Service watch: is the thing working?

A device answering a ping doesn't mean what it runs is working: a NAS can be up
with its web page hung, a Home Assistant box up with Home Assistant stopped. The
**Service watch** card on Activity checks the services you pick, every minute,
and keeps the answers for three days so it can draw the last 24 hours.

**Add a service** opens a panel. Under it are the open ports BAMF has already
found on your online devices (a web page on port 80, 443, 8080, 8123 and the
like; SSH, file sharing, MQTT, RTSP and a few more as plain ports), one click
each to fill the form, or pick a device and type a port. There are two checks:

- **A web page**, over http or https. BAMF asks for the path, follows redirects,
  and counts a normal answer, 200 to 399, as working. A self-signed certificate
  is fine, since most things on a home network have one. An answer of 404 or 500
  counts as failing, with the status in the message.
- **A port that answers**, which is enough for SSH, MQTT, a camera stream or a
  database: does it accept a connection within three seconds.

**Try it now** runs the check once, without saving, so a wrong port or path is
found before it's watched. A service can also have a **slow limit** in
milliseconds, off by default, for the page that is up but crawling.

Each service shows a coloured light, its name and device, the share of checks
that passed in the last 24 hours, how fast it answered last, and a strip of 48
bars, half an hour each: green up, red when two or more checks in that half hour
failed, amber when the answers were over the slow limit, grey where there was
nothing to say. A service that is down says since when and why; one that was down
earlier today says for how long and when.

An alert goes out when a service has **failed two checks in a row**, and another
when it **answers again**, saying how long it was down. A service with a slow
limit alerts when five answers in a row are over it and again when three are back
under, like a watched device that is slow to answer. They are of the **Offline and
back** kind, so they go to the destinations that take that, and quiet hours hold
them. Three things keep it quiet when it should be: a device BAMF has marked
offline is not asked (its own alert says so, and a service on it can't be
expected to answer, so those readings are grey and don't count against the
uptime), a snoozed device is not alerted about, and an ignored or forgotten
device is not checked at all.

Only devices BAMF already knows can be watched, so there's no way to point it at
an address you type; for that, the Tools tab does a one-off check. At most thirty
services are watched. A service that is down takes 4 points off the network score,
up to 12. **Settings → Alerts → Watch services** switches the whole thing off.
It's on by default, but it does nothing until a service is added, and each check
is one small request to a device on your own network.

### Destination watchlists: who looked up what?

Some things on a network talk to places you'd like to know about: the hosts a
gadget calls home to, a service you've blocked in your head but not on the
router. A **watchlist** is a short list of domain names, and BAMF tells you
when a device looks one up, or when it finishes a secure connection to one.

It reads your router's own logs, the Zeek files that a Firewalla keeps: the
`dns.log` at the path you gave under **Settings → Scanning → The router's DNS
log** (the same file the DNS filter card uses), and the `ssl.log` that sits in
the same folder. They are read the same way: read only, with the folder of
finished log files too if you gave one. BAMF follows each log as it grows,
checks each line against your lists, and keeps nothing but the matches.

**A lookup is not a connection.** A lookup shows that a device asked for the
name. It doesn't show that the device connected, and the alert and the history
both say so. A **connection** is a line in `ssl.log` where the device started
a secure (TLS) connection to a server of that name and the handshake finished.
BAMF can see that it was made, and when, and by which device. It can't see what
was sent over it.

A connection also shows **where it went**: the server's address and port, and
the TLS version when the log gives one (a connection that didn't complete
usually has no version yet). They're in the history, in the CSV and in a
connection's alert. A lookup has none, because `dns.log` only shows the DNS
server the device asked. A catch is one per wait, so it shows the address of
that one connection; a service that keeps changing address will have gone to
others too.

Each list says what it tells you about: **lookups** (the default, and what every
list made before this did), **connections**, or **both**. A lookup and a
connection to the same name each have their own wait. Each shows in the history
with a label: **Looked up**, **Connected**, **Didn't complete** or **Answer
blocked**.

- **Answer blocked.** A lookup the filter answered with `0.0.0.0` (or `::`) went
  nowhere. Every list keeps it in the history and none alerts about it.
- **Didn't complete.** A secure connection that began and, after two minutes,
  still hadn't finished. It's kept in the history and never alerted. BAMF can't
  tell from the log why it stopped, so it never says "blocked".

What the connections can't see: only TLS over TCP that names the server (QUIC
and HTTP/3 aren't in `ssl.log`, and neither is a connection that hides its
server name), and a connection the router drops before the handshake leaves no
line at all. The `ssl.log` has the device's address and not its MAC, so the device
is found by its address in BAMF's list; one BAMF doesn't know shows as its
address only, and can't be matched by a list that names devices.

A list has:

- **Domain names**, one per line. `example.com` is only that name.
  `*.example.com` is every name under it, at any depth (`a.b.example.com`), but
  not `example.com` itself; write both to catch both. Addresses and ranges aren't
  supported yet. Up to 100 names a list, and up to 20 lists.
- **Which devices.** All of them, or only the ones you tick, and a short list of
  devices to leave out whatever else it says. Devices are held by their MAC
  address, so a list still applies when one changes address.
- **What it tells you about:** lookups, connections or both.
- **A wait**, one hour to a week, a day unless you choose otherwise. After a device
  has been caught on a name, BAMF stays quiet about that device and that name for
  the wait. Another device, or another name, is told straight away.
- **A switch of its own**, so a list can be kept without listening.

The alert names the device the way every other alert does (its name, its address
once), the name it looked up or connected to, and the list. It's a **Security** alert, so it goes
to the destinations that take those, and quiet hours hold it. A snoozed device is
recorded but not alerted about, and an ignored device is skipped. If more than ten
match in one round (a list of names that a device suddenly asks for all at once),
ten alerts go out and one more says how many were left.

**Recent catches** on the card is the history: when, what it was (looked up,
connected and so on), the device, the name, where a connection went, the list,
kept for 90 days. The card
shows the newest 50; **Export CSV** downloads all that is kept, with the times in
UTC. It isn't a count of every lookup: a repeat inside a list's wait is not
stored. A list that is deleted takes its history with it. A
lookup from before BAMF began following the log is never alerted, so a restart
doesn't read out the last day (a few minutes of grace aside), and the history
remembers what was said, so a restart doesn't say it again.

The card also says how old the **newest entry** in `dns.log` is, and in
`ssl.log` for a list that wants connections, taken from the time inside the line
(the router's clock). If a log has had nothing new for over an hour, the card
says so in words: the router may have stopped logging. It doesn't send an alert
about it.

It's **off by default**: **Settings → Alerts → Watch for these names** switches
it on, and lists made while it's off start working then. Nothing else about BAMF
changes when it's off. If the log's path isn't set or can't be read, or the
`ssl.log` isn't beside it for a list that wants connections, the card says so and
what to check, in plain words.

### Firewall events: what did the firewall stop?

A firewall that keeps a filter log (OPNsense and pfSense do, and write it the same
way) can send it to another machine over syslog. BAMF can be that machine, for one
purpose: to tell you when the firewall **blocked** something one of your devices
sent. It is not a log store. It keeps no log lines, and it isn't a replacement for
the log server you may already run.

What it keeps is one row for each device, destination and hour: the device, where it
was going (the address, the port and TCP, UDP or whatever it was), how many times,
and when last. That is **Recent blocks** on the card, for 14 days, and it's what the
summary endpoint gives a script or an assistant. A block of a packet that came *from*
the internet (a scan) is not kept, since it says nothing about a device, and neither
is anything that isn't a block. IPv6 blocks are counted but not yet matched to a
device, which BAMF finds by its IPv4 address.

**Settings → Alerts → Firewall events (syslog)** is the card, and it is **off by
default**. While the switch is off BAMF opens no port. Switching it on opens a UDP
port (5514 unless you choose another; ports below 1024 need extra rights), switching
it off closes it again straight away, and neither needs a restart. A listening port is
a door, so it's narrow:

- **Only the senders you list.** Give it the firewall's own address, such as
  `192.168.1.1`. A datagram from any other address is counted, dropped without
  being read, and the last such address is shown so you can see a mistake. With no sender
  listed, everything is refused. Up to 20 IPv4 addresses.
- **A rate limit.** At most 1,000 lines a second, from all senders together, and at most
  5,000 different blocks held at once; what is over is counted and dropped.
- **Written once a minute**, not as lines come, so a small SD card isn't written to for
  every packet.

On the firewall, add BAMF as a remote syslog destination: under **System → Settings →
Logging** on OPNsense (a *target*; older versions call it *Remote*), under **Status → System
Logs → Settings → Remote Logging Options** on pfSense. The menu names change a little between
versions. Send the **firewall** (filter) events, over **UDP**, to BAMF's address and port. Both syslog formats (RFC 3164 and 5424) are read. The time the line
arrived is used, not the firewall's own clock. In Docker, BAMF's compose file already uses
host networking, so the port is open on the machine; on a plain bridged container
publish it with `-p 5514:5514/udp`. The Home Assistant add-on doesn't expose it yet.

**Lines BAMF didn't understand.** Anything the firewall sends that isn't a filter
log line (DHCP leases, logins, other services) is counted, and the last 50 are shown
under **Lines BAMF didn't understand**, newest first, so BAMF can be taught to read a new kind of line from a
real one. They're held in memory only, never written, and gone when the switch is turned off or BAMF
restarts. They can contain names and addresses from your network, as logs do, so look at
them with the dashboard's login in mind.

**Alert when a device is blocked** is a second switch, off by default. With it on,
the first block of a device to a destination sends one **Security** alert ("the
camera was blocked from reaching 203.0.113.9"), and BAMF doesn't say it again for that
device and destination for 6 hours, even across a restart. A snoozed device is recorded
and not alerted about, an ignored device isn't recorded, quiet hours hold the alert,
and more than five new blocks in a minute become five alerts and one saying how many
were left.

### Unusual activity

BAMF learns what's normal for each device from the history it already keeps,
and says when something isn't. It looks every five minutes for three things:

- **Off far longer than usual.** A device that's almost always on (95% of the
  time, over at least two weeks) has been off at least three times longer than
  it ever was in the last four weeks, and at least half an hour: "garage-cam
  has been off for 47 minutes. It's almost always on: in the last 28 days it
  was never off for more than 5 minutes." It's open until the device is back.
  Watched devices are left out; they already alert the moment they drop.
- **On at an unusual hour.** A device that comes and goes came online at an
  hour it hasn't been on, or within an hour either side of it, on any day in
  the last four weeks: "living-room-tv came online at 3:12 am. In the last 27
  days it was never on between 2 am and 5 am." Once a day at most for each
  device.
- **Much slower than usual.** A device's last five pings took four times its
  usual time over the last week, and at least 50 ms more. It's open until it's
  back under twice its usual.

A device needs **two weeks of history** before anything is said about it. Each
thing noticed is on the Activity tab's **Unusual** card, and is an alert of the
**Unusual activity** kind, held by quiet hours like any other. **That's
normal** beside one stops that device being flagged for the same thing for 30
days.

Before it shipped, it was replayed over two weeks of a real home network's
history, 40-odd devices: it would have spoken up three times, each a device on
at an hour it never is. It's on by default; **Settings → Alerts → Unusual
activity** switches it off.

### Off hours: when a device should be off

The Unusual card notices a device behaving unlike itself. Off hours is the plain
version, for when you know the rule: the TV should be off between 23:00 and 07:00,
the kids' tablet on school nights. Open a device's **⋯ menu, Off hours…**, give it
the hours (and which days they start on) and Save. If a scan finds that device
**on** inside those hours, BAMF raises one alert for the night ("living-room-tv is
on in its off hours", with the time it answered and the hours you set), whether one
scan found it or fifty did, and again the next night if it is still at it.

- **Times are the server's local time.** Hours can cross midnight, and belong to
  the day they start on: Friday 23:00 to 07:00 runs into Saturday morning, and
  Friday-only does not cover Saturday night.
- **It never learns and never guesses.** A device with no hours set is never
  touched, and one that is offline, ignored, forgotten or snoozed is left alone.
- **Nothing is turned off.** It tells you; it does not cut the device off.
- The alert goes to the destinations that take status alerts (the ones a watched device going offline goes to), and is listed on
  Activity's Alerts as an off-hours alert. **Alert when a device is on in its off
  hours** under Settings → Alerts switches it off for every device (on by default),
  or `POST /api/settings/off-hours-alert`. The hours themselves stay.
- A device with hours shows them in its menu ("Off 23:00–07:00…"), and in
  `GET /api/hosts` as `offHours`.

### What devices do: where they talk, scans, spikes and a first week

From the packets the [traffic monitor](#traffic-dhcp-and-dns) hears, BAMF watches
what the devices are doing, not just whether they're there. Four things come
of it, each with its own switch under **Settings → Security → What devices
do**, all on by default:

- **Where devices talk.** Every packet from a device here to an address on the
  internet is counted against that device and the outside network (a /24) it
  went to. The **Where devices talk** card on Activity lists each device heard,
  how many outside networks it has talked to, how many of those are new this
  week, and its three biggest. After a device has been watched for **seven
  days**, one whose habits are small (**25 or fewer** outside networks, the
  way a camera, a plug or a thermostat behaves) raises a **security** alert the
  first time it talks to somewhere new, with the address and its name when it
  has one: "garage-cam has talked to 4 outside networks in 12 days of
  watching, and today reached 185.220.101.4". Once a day per device at most. A
  laptop or a phone talks to hundreds of places and is never called out for
  one more. Where devices talk survives a restart: it's kept in the database
  and pruned with the rest of the history.
- **Scans.** A device that reaches **40 or more** different local addresses,
  or **40 or more** ports on one of them, inside a minute is reported as
  scanning: malware looking for a way to spread, or a guest being nosy. One
  **security** alert, once an hour per device. BAMF's own scans and the
  router's don't count, and neither does a device that's ignored or snoozed.
  An **answer** isn't a probe either. A DNS server replying from port 53 to each
  of the many random ports a run of lookups came from, or a device sending a
  reset back to each connection BAMF's own port check made, reaches many
  different ports of one address and would count as a scan. So BAMF remembers
  who asked whom, from which port and over which protocol, for half a minute,
  and a packet that is the other end of one is left out of the count. Traffic
  from port 53 that answers nothing it saw asked still counts, so a scanner
  using 53 as its source port is not let off.
- **Bandwidth spikes.** Once an hour, each device's last 24 hours is set
  against its previous days from the traffic history. **Five times** the median
  of at least **three** prior days, and at least **500 MB**, is a spike: one
  **security** alert a day, with the usual day for comparison. A backup or an
  update does this once; a camera that has started uploading constantly, or
  something sending your data out, does it every day. Needs the traffic monitor
  to have been counting for three days first.
- **A new device's first week.** Seven days after a device first appeared, one
  alert of the **New devices** kind sums it up: "doorbell-cam, a Ring device,
  has been here a week. It was online 99% of the time, has open ports 80, 443,
  and talked to 3 outside networks, moving 1.2 GB." A device still marked
  unknown is told so. Once per device; a device already older than eight days
  when this arrived isn't written up.

What's heard depends on where BAMF's machine sits. On a switched network it
hears its own traffic plus whatever devices broadcast, so the cameras and
plugs that chatter to their clouds show up, and a scan of the network (which
is mostly broadcast ARP and probes aimed everywhere) shows up well. On a
mirrored switch port it hears everything. The card says which. The packet path
keeps no locks for long and never touches the database; what was counted is
written every five minutes.

## Backups

BAMF backs itself up **every night**, while it keeps running: at 3 am unless
you pick another hour under **Settings → System → Back up the database**, a
copy of the database goes into `backups/` beside it as
`nightly-YYYYMMDD.db`, with `appsettings.json` beside it as
`nightly-YYYYMMDD.appsettings.json`, so a restore gets the networks, the
webhook and any password set there back too. It keeps the newest **7** (change
it in the same card), and **Back up now** takes one straight away.

- **No scheduled task, and no stopping.** The copy is taken the way
  **Download a backup** takes one: SQLite's `VACUUM INTO`, from one read
  transaction, so it's whole even if a scan lands halfway through.
- **A machine that was off at the hour** backs up once it's back.
- **Updates don't touch them.** The updaters keep their own snapshot from
  before each update (`bamf-YYYYMMDD-HHMM.db`, the newest 30); the nightly
  ones have their own name and their own count.
- **A second folder**, so a failing disk doesn't take the backups with it: put
  one in **A second copy in**, a NAS share say (`\\nas\bamf`, `D:\Backups`
  or `/mnt/nas/bamf`), and each night's copy goes there too, pruned to the same
  count. BAMF checks it can write there when you save, and only ever writes and
  deletes its own `nightly-` files in it. As a Windows service, BAMF reaches a
  share as the computer itself, so the share has to let that computer in.
  `Bamf:Backup:CopyTo` in `appsettings.json` works too; one saved in Settings
  replaces it.
- **A night that fails** is an alert, through wherever status alerts go, and
  the card says why. The last good backup is still there.
- On by default, except in the **Home Assistant add-on**, whose data is
  already in Home Assistant's own backups; switch it on there if you want both.

### By hand, from the command line

The scripts that scheduled backups before BAMF did it itself still take one
now, stopping the service for the moment it takes to copy:

```powershell
powershell -ExecutionPolicy Bypass -File C:\BAMF\Backup-BAMF.ps1
```

```bash
sudo bash /opt/bamf/bamf-backup.sh
```

On Linux, `install.sh` no longer sets up `bamf-backup.timer`, and switches off
one an earlier version set up, since BAMF's own backup replaces it. On
Windows, if you registered the **BAMF Backup** task with `-Install`, it's no
longer needed:
`Unregister-ScheduledTask -TaskName 'BAMF Backup' -Confirm:$false`.

### Syncing backups to cloud storage

Point your sync client at the **`backups`** folder, never at `bamf.db` itself.
Snapshots, nightly ones included, are written once and never touched again, so
they are safe to sync. A live database is not: sync clients can capture a
half-written file, and some lock or replace files underneath the process
holding them.

| | Windows | Linux |
|---|---|---|
| Safe to sync | `C:\BAMF\backups\` | `/opt/bamf/backups/` |
| Do **not** sync | `C:\BAMF\bamf.db` | `/opt/bamf/bamf.db` |

### Restoring

**Settings → System → Backups on this machine** lists the backups in
`backups/`, newest first (the nightly ones, the updaters' from before each
update, and the ones kept before a restore), each with a **Restore** button.
**Restore from a backup…** beside it takes a file from your computer instead.
Either puts one back while BAMF keeps running, after checking it's a sound BAMF
backup, and keeps the database it replaces, so a restore can be undone the same
way. Or by hand: stop the service, copy a snapshot over `bamf.db`, start
it again - see [Rolling back](#rolling-back).

## Feedback and bug reports

The **Feedback** link beside the version in the header, and **More ▾ →
Feedback / report a bug…**, both open a new GitHub issue with the version and
build date already filled in — the one fact every bug report needs and everyone
forgets.

It carries **nothing about your network**: no device names, addresses, MACs or
counts. Just the BAMF version, the build stamp, and your browser string.

The link follows `Bamf:UpdateRepo`, so a fork sends reports to its own tracker
rather than upstream's.

## Down alerts (watch)

Click the ☆ **star** on any host to watch it. Watched hosts fire a Discord
alert when they go offline (red card) and again when they recover (green card,
with how long they were down). Ideal for a NAS, cameras, or a server you want
to know about the moment they drop. Requires `WebhookUrl` to be set. Watching
is stored per host (survives restarts) and is independent of known/ignored.

## Wake-on-LAN

Offline hosts get a **Wake** button that broadcasts a WoL magic packet (to the
global broadcast and the device's subnet directed-broadcast). For it to work:
the target must have Wake-on-LAN enabled in its BIOS/UEFI and OS network
adapter settings, and the BAMF server must have an interface on the target's
subnet (magic packets are layer-2 broadcasts and don't route). Give a woken
device a minute to boot; it'll flip to online on the next scan.

To wake something on a schedule, add a **Wake at** rule under **Settings →
Alerts → Alert rules and quiet hours**: see [Alert rules and quiet hours](#alert-rules-and-quiet-hours).

## Find a free address

**More → Find a free address…** shows how full each network is, with a
gauge, and the longest runs of addresses no device has used in the last 30
days, 90 days or year, with one suggestion to copy. That's the address to
give a new printer or server a static IP without colliding with anything.
BAMF counts every address a device has answered on in that window, each
device's current address however old, the gateway and this machine. It only
knows the devices it has seen, so keep a static address outside the range
your router's DHCP hands out.

## Names from your router

Your router hands out the addresses, and it usually knows each device by the
name it asked for, or one you gave it in the router's own pages. BAMF can read
that list every hour. A router's name for a device is shown when BAMF has no
other name for it: after your own name and the resolved hostname, and before
an mDNS name. **Settings → Your network → Names from your router → Use as names for unnamed
devices** copies them into BAMF's own names, for devices that don't have one.

It's off until you set it up in `appsettings.json`, since it needs the
router's credentials:

```jsonc
"RouterImport": {
  "Kind": "openwrt",               // openwrt, opnsense, pfsense or unifi
  "Url": "https://192.168.1.1",
  "Username": "root",              // OpenWrt and UniFi
  "Password": "",
  "ApiKey": "",                    // OPNsense and pfSense
  "ApiSecret": "",                 // OPNsense
  "Site": "default",               // UniFi
  "IntervalMinutes": 60,
  "VerifyCertificate": false,      // routers usually have a self-signed certificate
  "Traffic": true                  // UniFi: each client's bytes, once a minute
}
```

| Router | What it needs |
|---|---|
| **OpenWrt** | A user that can call `luci-rpc` over ubus (the `rpcd-mod-luci` package, which LuCI installs). `root` works. BAMF reads `getDHCPLeases`. |
| **OPNsense** | An API key and secret (System → Access → Users → API keys) for a user allowed the DHCP lease pages. Works with the ISC DHCP server and with Kea. A description you set on a lease wins over the device's hostname. |
| **pfSense** | The pfSense REST API package, and an API key. |
| **UniFi** | A local account on a UniFi OS console (UDM, UDR, Cloud Key Gen2 and later) or a classic Network controller. A name you gave a client in UniFi wins over its hostname. It also gives every client's traffic: see [Traffic, DHCP and DNS](#traffic-dhcp-and-dns). |

**Import now** reads the list straight away and says how many names it got,
or why it couldn't. Names without a real name behind them (`*`, `unknown`) are
skipped, and a hostname's domain is dropped.

## Multi-network setups

BAMF discovers hosts via ARP, which is layer-2 and does not route between
subnets. To watch multiple networks the server needs an interface on each one
(e.g. one `netX` per subnet on a Proxmox LXC). BAMF binds its discovery probes
to the correct local interface per subnet, so a multi-homed host scans every
network on every cycle. If a subnet in your config has no matching local
interface, the log warns you and that subnet's hosts will appear offline.

### Bandwidth history

The traffic monitor's counters used to start from zero each time BAMF
started. Now it writes bytes per device per hour to the database every five
minutes, kept for the history retention window. The History panel shows
**Traffic this week** as a bar per hour with the totals in and out, and the
scheduled report's top talkers are counted over the report's own period.
`GET /api/hosts/{id}/traffic` has the numbers.

### Latency and uptime

After each scan, BAMF pings every online device on the networks the scan
covered, once, and keeps the round-trip time. It's one small packet per device
per scan; switch it off under **Settings → Scanning** (or `Bamf:LatencyProbe`)
if you'd rather it didn't.

- The **Latency** column shows each device's last round-trip time, green under
  20 ms, amber over 100 ms, red over 300 ms. A device that's online but didn't
  answer the ping says **no reply**: plenty of devices drop ICMP while working
  perfectly. Click the column heading to sort by it.
- A device's **History** panel has a chart of the last 24 hours, with the
  average and range, and a red tick wherever a ping went unanswered.
- **Uptime** sits above the chart: the share of the last 7 and 30 days the
  device was online, from the same online/offline history the timeline uses.
  It counts from when the device was first seen, so a week-old device's 30-day
  figure is over its own week, and it can only see as far back as the history
  retention window. "The printer was down 6% of the month" is the number to
  look for.

Samples age out on the same window as events (`HistoryRetentionDays`).

**A watched device that's slow to answer** is an alert: with **Alert when a
watched device is slow to answer** on under **Settings → Scanning** (it is by
default), a watched device that has taken **250 ms** or more, or whatever you
set, to answer **five** pings in a row gets one alert saying so, and another
when it has answered three in a row under the limit, with the worst reading of
the spell. A ping with no reply counts neither way. Watched devices only: they
are the ones whose going down already alerts, and a phone or a laptop on Wi-Fi
is often slow for no reason worth hearing about. The [unusual-activity
watch](#unusual-activity) separately notices any device much slower than its
own usual.

### When it's online

A device's **History** panel has a week of hours under the uptime line:
seven rows, Monday to Sunday, of 24 hours each, darker the more of that hour
the device was online over the last four weeks. A laptop that's home on
weekday evenings, a console that only wakes at weekends, a camera that drops
every night at 2 am: the pattern shows at a glance. Point at an hour for its
share. It's built from the same online and offline history as uptime, in the
server's time zone, and an hour before BAMF first saw the device is left
blank.

### What changed

The **What changed** card on the **Activity** tab sums up the last 24 hours,
7 days or 30 days:

- devices that **arrived**, first seen in the period;
- devices that **left**: went offline in the period and are still off;
- devices that **moved address**, from which address to which;
- **ports opened**: found open in the period on a device that had been scanned
  before, so a device's first scan doesn't count as everything opening at once;
- **ports closed**: open at an earlier scan, not at a later one;
- how many **alerts** of each kind were raised.

Click a device to jump to it. The scheduled report carries the address moves,
new open ports and security and certificate alerts too.

### IPv6 addresses

BAMF finds devices with ARP, which is IPv4's. Devices have IPv6 addresses
too, and a few talk mostly or only IPv6. With **Watch IPv6 neighbours** on
(the default, under **Settings → Scanning**), every five minutes BAMF sends
one ping to the all-nodes address on each network it scans, which every IPv6
device answers, and reads this machine's neighbour table: IPv6's version of
the ARP table. With the traffic monitor running, it also picks up neighbour
discovery on the wire as it happens.

- A device with IPv6 addresses gets a small **v6** chip beside its IPv4
  address. Point at it for the addresses, and they're listed in its History
  panel too. Search finds a device by any of them.
- A device seen over IPv6 this week that never answered the IPv4 scan is
  listed on **Activity → Only on IPv6**: often a sleeping smart speaker, or a
  phone with a private address.
- Only the network cards on networks BAMF scans are looked at. Addresses not
  seen for the history retention window are dropped.

On Windows it reads `netsh interface ipv6 show neighbors`; on Linux,
`ip -6 neigh` (the Docker image includes it).

### Traffic, DHCP and DNS

With the Npcap driver installed (the same one active ARP uses), BAMF can watch
the wire, receive-only, and never sends a packet for it. Switch it under
**Settings → Scanning** or with `Bamf:TrafficMonitor`; it's on by default and
does nothing without Npcap.

**Bytes per device.** Every frame's source and destination are counted, so
each device gets bytes in and out. The device list gains a **Traffic** column
with the rate over the last ten seconds (sortable), the History panel shows
totals and a five-minute strip, and the **Activity** tab opens with a **Top
talkers** card: the devices that moved the most bytes since the monitor
started, each with its strip.

What this machine can see depends on where it sits. On an ordinary switched
network it sees its own traffic plus broadcast and multicast, so the numbers
are "traffic with the BAMF server" rather than the whole network's. Plug the
server into a **mirrored (SPAN) port** on a managed switch, or an old hub,
and it sees everything. The card says so. The same goes for the DHCP and DNS
watch below: on a switched network it covers this machine and any broadcast
DHCP offers; on a mirrored port it covers every device.

Two things see every device's traffic without a mirrored port, and where
either counts a device, its figure replaces what the capture saw (they work
without Npcap, too):

- **A managed switch**, over SNMP. See [Traffic from your switches](#traffic-from-your-switches).
- **A UniFi controller**, which counts every client's bytes, wired and
  wireless. With [names from your router](#names-from-your-router) set up for
  UniFi, BAMF reads those counts once a minute (`"Traffic": false` in
  `RouterImport` turns it off). OpenWrt, OPNsense and pfSense don't keep a
  count per device in the APIs BAMF uses, so from them it's names only.

The Traffic column's tooltip and the History panel say who counted each device
("counted by Rack switch, port 4"), and **Top talkers** says which switches
and router are counting. When both a switch and UniFi count a device, the
switch wins: it's the wire itself. The hourly history comes from whichever
counted it, never both, so nothing is counted twice.

### DHCP check: who hands out addresses?

Listening only hears a DHCP server when a device happens to ask for an address,
and only with Npcap. The **DHCP check** asks for itself. Once a day (every 6
hours, 12 hours or week if you'd rather, or never, under **Settings →
Scanning**) BAMF sends a DHCP DISCOVER on each network it is on and listens for
five seconds.

- **Every server that answers is noted** as a DHCP server, the same way one
  overheard is: it appears on the **Network services** card, can be trusted or
  forgotten, and a server not seen before is an alert. The first servers seen
  while BAMF has none on record are learned quietly.
- **The offer is read.** Its gateway (option 3), DNS servers (6), domain (15),
  mask (1), lease (51) and NTP servers (42) are kept with the address it would
  have leased, and shown on the card against the server.
- **It asks as a made-up client.** The hardware address is `02:ba:4d:44:48:43`,
  the same every time, a locally administered address that no real adapter has.
  BAMF never sends the REQUEST that would take an offered address, so nothing is
  leased and nothing has to be released; because the client is always the same, a
  server offers it the same address each time and its pool doesn't fill with
  ghosts. It is separate from the address this machine uses, static or leased.
- **It needs UDP port 68** to listen on, which it shares with the system's own
  DHCP client. Where that isn't allowed, because something holds the port
  exclusively or BAMF hasn't the rights, the card and Settings say so rather than
  showing an empty answer. **On Windows the firewall has to let BAMF receive
  there**, which it doesn't by default for a program it has no rule for:

  ```powershell
  New-NetFirewallRule -DisplayName "BAMF DHCP check" -Direction Inbound -Protocol UDP -LocalPort 68 -Program "C:\BAMF\BAMF.exe" -Action Allow
  ```

  Without that rule the check finds nothing on Windows, but the traffic monitor,
  if it is running, still hears the offers.
- **Only networks with an interface on this machine** are asked, since the
  question is a broadcast. A network BAMF reaches through a router is listed as
  not asked.
- **Some servers ignore a client they don't know**, or rate-limit; "nothing
  answered" means just that, not that there's no DHCP server.

**When DHCP goes quiet.** A network where a server has answered the check
before, and then doesn't, means the server is down or its pool is full, and any
device that needs an address there won't get one. BAMF doesn't take one silent
check for that, since a server can miss a single question: it asks again ten
minutes later, and if that is silent too it raises an alert ("No DHCP server is
answering on 192.168.30.0/24"), once. When a server answers again it says so.
A network where nothing has ever answered is left alone, as is a check that
couldn't ask at all (no address on that network, port 68 unavailable): those say
nothing about the server. The switch is **Alert when DHCP goes quiet** under
Settings → Scanning → DHCP check, or `"alertOnSilence"` in
`POST /api/settings/dhcp-probe`, and is on unless you switch it off.

**When an offer names a different gateway.** Every offer says which gateway a
device should use to get out. BAMF keeps the gateways each network's offers have
named: the first ones are learned quietly, and one that turns up later (an offer
naming `192.168.30.99` on a network that always named `192.168.30.1`) is a
**security** alert, once, saying who offered it and what the network named before.
It is then learned too, so moving to a new router is one alert and not a standing
one, and an old gateway coming back is not new either. A device handing out a
gateway of its own is a quiet way to put itself in the middle of every other
device's traffic, and it does it in the offer, before anything shows on the wire.
This is on top of the alert for a DHCP server nobody had heard before: it also
catches your own server changing its answer. The switch is **Alert when DHCP names
a different gateway** under Settings → Scanning → DHCP check, or `"alertOnGateway"`
in `POST /api/settings/dhcp-probe`, and is on unless you switch it off.

**Ask now** in Settings runs it at once, at most once in ten seconds.
`GET /api/dhcp-probe` has the last result and the schedule.

### Network gear: the Map, Wi-Fi quality and health from the gear itself

Your switches, access points and router know things BAMF can't see from outside:
which port or Wi-Fi network each device is on, how well each Wi-Fi device hears its
access point, and how the gear itself is doing. Under **Settings → Your network →
Network gear** there are five switches, **each off until you switch it on**, so a
network with nothing special on it is unchanged:

- **Draw the Map for me.** Adds your switches, access points and router to the Map,
  how they're cabled (what each is plugged into, and which port of the switch above
  it), a **wireless SSID** under each access point for every Wi-Fi network it
  broadcasts, and puts each device on the port or the SSID it's on. Wired devices get
  their port, so Find port, the switch dialog and the traffic counters work with no
  recording. The Map's tooltip says where a placement came from.
- **Wi-Fi quality.** Each Wi-Fi device's signal in dBm, in words (excellent from
  -55, good from -67, fair from -75, weak below), its speed in each direction, its
  band and channel, the access point and SSID it's on, the controller's own
  "experience" score, and when it moved from one access point to another. It's on
  the device's row, and **Settings** lists the weakest first. A reading is marked
  *as of* when the controller hasn't listed the device for fifteen minutes, which is
  what a device that has gone to sleep looks like.
- **Gear health.** For each piece of gear: whether the controller says it's up, its
  firmware and whether a newer one is out, how long it has been up and how many
  restarts BAMF has seen (an uptime that went down), CPU and memory, temperature, PoE
  drawn against the budget, and ports linked at 10 or 100 Mbps on a switch whose other
  ports run at a gigabit. Things that need a look are marked (a restart in the last
  day, a PoE budget nearly spent, a device the controller says is offline); the rest
  are for information. **It sends no alerts**: it's a list. A switch or access point
  that goes offline is already an alert like any other device's.

- **Devices on other networks.** For VLANs and guest networks BAMF can't scan from the
  machine it runs on (scanning needs an interface on the network, because ARP doesn't
  cross a router), BAMF asks the gateway or router which devices it holds on them
  instead. You add each network yourself, and the box suggests any /24 the gateway lists
  devices on that you haven't added. Those devices appear like any others, under a tab of
  their own marked *via gateway* on the Map; a device is online while the gateway lists
  it, and goes offline after as many reads missed (one a minute) as a scanned network
  allows missed scans. A device that turns up after the network was first read raises the
  usual new-device alert; the ones already there when you add it are learned quietly, so
  adding a network with forty devices doesn't send forty alerts. A network BAMF scans
  itself can't be added, so nothing is read twice, and the scanner never judges these
  devices offline itself. Switch it off, or take a network off the list, and its devices
  are **hidden, not deleted** (the Forgotten list brings them back): a name or note you
  gave one is still there when it returns.
  Below the network list, **Listed by the gateway, not in BAMF** shows the devices the
  gateway lists as online that BAMF has no record of: on a network BAMF scans, where its scan
  didn't find them (a device that was asleep when BAMF looked, or one that ignores ARP), or on a
  network BAMF neither scans nor reads, which the buttons above offer to read. It names each
  one by the gateway's name, else its vendor, else its MAC address, shows up to fifty and counts
  the rest, and drops a device from the list as soon as BAMF has it. A device you forgot or
  ignored is a record, so it isn't listed. It only reads what the gateway said; it changes
  nothing and sends no alerts. `GET /api/gear` gives it as `vlans.unseen`.
- **Gateway events.** What the gateway itself reports, kind by kind, each **off until
  ticked** even with the switch on, so nothing starts sending by surprise:
  - *Internet connection changes*: a connection down or back, and traffic moving from one
    connection to another (a failover to a backup or a return to the main line), as
    **internet** alerts. BAMF's own internet watch still tells you when the internet is
    down; this adds what only the gateway knows, such as a failover while the internet
    stayed up. The first read only remembers how things are, so a restart doesn't announce
    what was already so.
  - *Threats*: what the gateway's intrusion detection saw, blocked or not, as **security**
    alerts. A scan from the internet can log hundreds in a minute, so it's **at most one
    alert every ten minutes**, saying how many, which signatures were most common, and
    how many were only detected. What was logged before you ticked it is history, not
    news.

  All of it goes through your alert destinations, tag routing, quiet hours and digest
  like any other alert; each kind can be taken by one destination and not another. The
  Settings card lists the last few it told you about.

**At a glance.** What each kind of gear can give. A dash means it can't (or not yet); every
feature is still off until you switch it on, and each source has its own switch and login.

| Source | Map | Wi-Fi quality | Gear health | Devices on other networks | Gateway events | Names | Totals |
|---|---|---|---|---|---|---|---|
| **UniFi controller** | Yes | Yes | Yes | Yes | Internet connection changes, threats | From Router import | Each client's bytes (Router import, *Traffic*) |
| **Firewalla** (cloud) | - | - | - | Yes | Threats (its alarms, linked to the device they were about) | Its own, if you switch them on | Bandwidth over the last 24 hours, with an optional daily history; daily totals per country you pick, with a first-contact alert |
| **OPNsense** | - | - | - | Yes | Internet connection changes, threats | From Router import | - |
| **pfSense** (REST API package) | - | - | - | Yes | - | From Router import | - |
| **Managed switch** (SNMP) | Yes | - | Yes | - | - | - | Port counters |
| **Router with SNMP** | - | - | - | Yes | - | - | - |
| **OpenWrt** | - | - | - | - | - | From Router import | - |

A **Pi-hole**, **AdGuard Home** or **NextDNS** isn't network gear: it has its own card (see
[Reading a Pi-hole, AdGuard Home or NextDNS](#reading-a-pi-hole-adguard-home-or-nextdns)) and gives each device's
DNS lookups. Where the table says a feature is there, it was written from the maker's documentation
and tried against stand-ins unless a section below says it was tried on real gear.

**Where it reads from.** Five kinds of source, and a feature uses whichever can give it:

- **A UniFi controller**: a Cloud Gateway, Dream Machine, Cloud Key or a classic
  controller. It gives all three. Give BAMF its address (the console's own, such as
  `https://192.168.1.1`) and a **local** account: in UniFi, Admins & Users, make one
  with the **View Only** role on the Network application, since BAMF only reads. If
  you've already set `Bamf:RouterImport` to `unifi` in appsettings.json, that login is
  used until you save another here. A console on a home network has a certificate it
  signed itself, so BAMF accepts it unless you tick **check its certificate**. The
  password is kept like a webhook's: never shown again, not in the settings export.
  **Forget** removes it, and takes back what the controller drew and read.
- **An OPNsense firewall**, with the API key and secret saved under **Firewalls** or already
  given to Router import (`Kind` `opnsense` in appsettings.json). It gives **other networks** (its ARP table, which
  holds every device on every network it routes) and **gateway events** (its gateway
  status, and the intrusion detection alerts it has logged, if Suricata is on). Its user
  needs the privileges for those pages.
- **A pfSense firewall**, added under [Firewalls](#firewalls-a-firewalla-an-opnsense-and-a-pfsense-firewall) or already
  given to Router import (`Kind` `pfsense`), through the pfSense REST API package. It gives **other networks** (its ARP
  table) only: it has no gateway connection state or intrusion alerts here, so no gateway events.
- **A Firewalla**, added under [Firewalls](#firewalls-a-firewalla-an-opnsense-and-a-pfsense-firewall)
  and read through Firewalla's cloud service. It gives **other networks** (the devices it lists
  as online) and, for **Threats**, its security alarms; it has no gateway connection state, so
  it gives no connection-change events.
- **Any managed switch**, of any make, over SNMP: the ones you've switched
  **Counters** on for under [Traffic from your switches](#traffic-from-your-switches).
  BAMF reads the standard tables every managed switch has (the bridge table of which
  MAC address it has learned on which port, uptime, PoE and port speeds), so **Draw the
  Map** puts devices on its ports and **Gear health** reports it, whether it's a
  Cisco, an Aruba, a MikroTik, a Netgear or a UniFi switch. The switch must already be
  recorded under Switches and routers, with its device linked. Reading it every two
  minutes adds a few more requests to the minute's counter read; it still only ever reads.
  A **router** with SNMP on also gives **other networks**: its ARP table (the standard
  IP-MIB one) lists every device on every network it's on, VLANs included, on a router of
  any make.

Wi-Fi quality, drawing the access points and the SSIDs, and the controller's intrusion events need a controller for now:
there is no standard way to ask an access point how well it hears a device. Other makes
of controller can be added as readers of their own without changing any of this.

**What it won't do to what you've recorded.**

- A **switch you recorded for a device** is left exactly as you made it. BAMF uses it
  (and plugs the gear it reports into it), and doesn't draw a second one.
- A **device you placed yourself** stays where you put it, whatever the gear says.
- A **gateway** has one drawing, not two. Its LAN side usually has a MAC of its own, not the
  one the controller lists, so BAMF finds it as the device at the address the controller
  says the gateway holds on a network, and draws the controller's gateway as that device.
- What BAMF draws is marked as drawn by it. **Edit a drawn switch** and it becomes
  yours. A placement made by hand does the same. Switching **Draw the Map** off, or
  **Forget**, takes back everything BAMF drew, **except** what you've built on it: a
  switch with a device you placed on it, or another switch you plugged into it, stays,
  as yours.
- **Delete a drawn switch, access point or SSID** you don't want to see and it isn't
  drawn again, although the controller still lists it. Switching **Draw the Map** off and
  on again starts afresh.
- A wireless network is put on the network most of its devices are on, so a guest SSID
  lands on the guest network.
- Gear the controller stops listing comes off the Map, and the devices on it go
  unplaced. A controller that can't be read leaves what was drawn as it was, and says
  why in **Network services**.
- Where a controller and a switch both place a device, the controller wins, since it
  also knows the Wi-Fi.
- A port that has learned another switch's or an access point's own address leads on
  to that gear, so BAMF places nothing on it from the table alone; and a device is put
  on the port that has learned the fewest other addresses, which is the one it's
  really plugged into rather than the ones that lead on. If two ports tie, it's left
  alone rather than guessed.

**It was written from UniFi's, OPNsense's and the standard SNMP tables' documentation, and tried
against stand-ins, not against every make of gear.** UniFi keeps intrusion events with its
alarms in the versions this was written for; a controller that keeps them elsewhere, or has
Threat Management off, lists none, and the card says so. If a controller or a switch says
something BAMF reads differently, the **Network services** card shows the error, and
what it drew before stays. If you hit one, an issue with what it said helps.

The API is `GET /api/gear` (the switches, the sources and what each last said, what has
been drawn, the gear and its issues, and the Wi-Fi devices), `POST /api/settings/gear`
(any of `map`, `wifi`, `health`, and `unifiUrl`, `unifiUser`, `unifiSecret`,
`unifiSite`, `unifiVerify`; an empty `unifiUrl` forgets the controller) and
`POST /api/gear/run` (read now; 409 with nothing switched on, 429 within ten seconds of
the last). Also in `POST /api/settings/gear`: `vlans`, `vlanNetworks` (the whole list of
networks to read from the gateway; a network that overlaps one BAMF scans, isn't private or is
wider than a /21 is refused), `events`, `eventThreats` and `eventWan`. `GET /api/gear` adds
`vlans` (the networks with their device counts, and suggestions) and `events` (the kinds on,
and the last few alerts told); `GET /api/hosts` lists a network read from the gateway in
`scanModes` as `gateway`. `GET /api/hosts` gives each device `switchAuto` (`unifi`, `snmp` or empty
for one you recorded) and `wifi` when there's a reading.

### Firewalls: a Firewalla, an OPNsense and a pfSense firewall

Under **Settings → Your network → Firewalls** you can add a firewall BAMF asks which
devices it knows about, including ones on networks BAMF can't scan from where it runs, and
what alarms it has raised.
**Nothing is connected until you add one and switch it on**, and BAMF only ever reads: it
never changes anything on the firewall. Three are here, **Firewalla**, **OPNsense** and **pfSense**; the card is
made so that others can follow, each with its own switch and login. UniFi and a router over SNMP
keep their own settings (Network gear above, and Switches and routers), and are unchanged.

Under each firewall's status a **last read** line says when it was last really asked and answered, and how often
it should be: *Last read from Firewalla: 3 min ago, about every 5 minutes.* That is the time of the read itself,
not of BAMF's last look at the answer it was holding, which happens every minute whatever the interval. A read
that is overdue (three times its interval, and at least ten minutes) says **Last good read** instead, with
*something is wrong*, so a firewall that has gone quiet shows, even if its status line still says it's on. A
Firewalla's alarms have a time of their own on that line. `GET /api/firewalls` gives it as `lastRead` (and
`alarmsLastRead`), with `every` in seconds.

**pfSense** is read over your own network, through the **pfSense REST API package**: a community add-on that
you install on the firewall yourself (its own install guide is at pfrest.org). It is not part of pfSense and Netgate doesn't support it.
Give BAMF the firewall's address (`https://192.168.1.1`) and an **API key** (System, REST API, Keys). **A key has the
privileges of the user who makes it**, so make it as a user allowed only to read the ARP table, not as admin: the
package gives each of its pages a privilege of its own. BAMF reads `GET /api/v2/diagnostics/arp_table`, which holds every
device on every network the firewall routes, VLANs included, and uses it for the networks you add under **Devices on
other networks** (which must be switched on), as it does an OPNsense's: a device is online while the table lists it,
and an entry that isn't resolved yet (no MAC address) or that has only an IPv6 address is skipped. It gives devices
and nothing else, with no alerts and no connection events. The key is kept like a webhook's: never shown again, not in
the settings export, and not in the log. A firewall on a home network has a certificate it signed itself, so **check
its certificate** is off until you tick it.

**pfSense counts a wrong key against its login protection**, which blocks an address that keeps sending one. So when
a read fails BAMF waits **five minutes** before it tries again, and when the key is refused (401 or 403) **fifteen**,
and the card says what happened; a new address or key starts afresh, and **Test connection**, which only runs when you
press it, doesn't start the wait. It is off until you switch it on, and **Remove pfSense** forgets it. A login already
in `appsettings.json` under Router import (`Kind` `pfsense`) is used and shown here as such until you save one here,
which then wins. Device names from its DHCP leases still come from Router import.

**It was written from the package's published API reference (`pfrest.org`), and tried against a stand-in, not a
real pfSense.** The field names are the ARP table's own (`ip_address`, `mac_address`, `hostname`); if a real answer
reads differently the card shows the error.

**OPNsense** is read over your own network, not through a cloud. Give it the firewall's address
(`https://192.168.1.1`), and the API key and secret of a user: in OPNsense, open **System, Access,
Users**, pick or make a user, and under **API keys** press **+**, which downloads a file with both.
Give that user only what BAMF reads. The secret is kept like a webhook's: never shown again, not in the
settings export, and not in the log. Home firewalls usually have a self-signed certificate, so
**check its certificate** is off until you tick it; use `https` where you can, since the key and secret
travel with every request. It reads what it always has, for the features you switch on in Network
gear: the devices in its ARP table (**Devices on other networks**), and its internet connections and
intrusion detection alerts (**Gateway events**). It is off until you switch it on, **Test connection**
tries a login without saving it, and **Remove OPNsense** forgets it. A login already in
`appsettings.json` under Router import is still used, and shown here as such, until you save one here,
which then wins. Device names from its DHCP leases still come from Router import.

**Firewalla is read through its cloud service, not the box.** A Firewalla reports to
Firewalla MSP, and BAMF asks MSP, so this one connection leaves your network and needs a paid
MSP plan. It is listed with the others under **Calls out to the internet** on Activity, and in
the table above. You give it two things:

- **The address you sign in to MSP with**, like `https://mydomain.firewalla.net`. Only
  Firewalla's own addresses over HTTPS are accepted.
- **A personal access token.** In MSP, open your account name, **MSP Settings**, **MSP API**,
  **Create New Token**, and choose **Read Only**: BAMF never needs more, and a token that can't
  change anything is the safe one to hand over. The token is kept like a webhook's: never shown
  again, not in the settings export, and never written to the log.

**What it gives:** the devices Firewalla lists as online, on every network it manages, with the
name and vendor it has for each. They are used for the networks you add under **Devices on
other networks** (Network gear above, which has to be switched on), exactly as a UniFi
controller's or an OPNsense firewall's are: a device is online while Firewalla lists it, a new one
raises the usual new-device alert, and a network BAMF scans itself can't be added, so nothing
is read twice. A device on a network you haven't added is left alone. VPN clients, which have no
MAC address, and devices with only an IPv6 address are skipped.

**Security alarms** (a switch of its own, off until you switch it on) are Firewalla's alarms for
**security activity, abnormal upload, large upload and open ports**, from the last day. They are
sent as **security alerts** the way a gateway's intrusion events are, so they go through your alert
destinations, quiet hours and digest, in a batch of at most one alert every ten minutes, and need
**Gateway events** above switched on with **Threats** ticked. Alarms already there when you switch
them on are history, not alerts, and none is told twice. Left out on purpose: a new device, a device
back online or offline (BAMF alerts on devices itself), video, gaming and porn activity (that is
content filtering, not security), and bandwidth and data-plan alarms. Firewalla doesn't say whether
it stopped what it saw, so the alert says it raised an alarm and claims nothing about blocking.

The alarm list doesn't say which device an alarm was about, but each alarm's own record does, so for an
alarm that is **news** (after the place BAMF had got to; what was there when you switched alarms on is
history and costs no lookups) BAMF asks Firewalla for that one alarm, once, at most 20 in a read. The
alert then names the device, **by BAMF's own name for it** (matched by MAC, then Firewalla's name, then its
address) and says where it was talking to and which way, for example: *Device: Lounge TV (192.168.1.11).
Remote: examplebotnetdomain.com (US), outbound.* A batch of several alarms lists the devices it was
about. When a batch is about **one** device BAMF has seen, the alert is routed by that device's tags like
any other alert about one device. If a lookup fails the alert goes out as Firewalla's own message, and
BAMF tries that alarm again on the next reads, up to three times. A Read Only token can read an alarm's
record.

Two more switches, each off until you switch it on, change what is done with the alarms:

**Quiet repeated alarms** tells only the first alarm of a kind each day for the same device **and the same
destination** (the remote domain, or its address when there is no domain). The same again that day is held
back, and the next alert says how many: *Plus 3 repeats of alarms already told, held back since the last
alert.* A new destination, a different kind of alarm or a different device is told at once, and an alarm
BAMF could not match to a device (its lookup failed) is always told: only an alarm that is surely a repeat is
held back. A day is the local day, and at most 2,000 kinds are remembered a day; past that nothing more is held.

**Alarm history** keeps every alarm BAMF reads, told or held back, for 30 days, with its time, kind, device,
destination and country, Firewalla's message, and whether it was told, held back as a repeat, or already
there when BAMF started reading (*earlier*: no device is looked up for those). It is the **Firewalla alarms**
card on Activity (Today, 7 days or 30 days, with a CSV download), and it works with or without the quiet
switch. Switching it off, or removing Firewalla, forgets what it kept. It is read from
`GET /api/firewalls/alarms?days=1|7|30` and `GET /api/firewalls/alarms/export` (409 while it is off); the
list stops at the newest 1,000.

An alert about exactly one device is **kept with that device**. On **Activity**, its row has a **Show
device** button that opens it, and in that device's **History** it is listed with its detail (where it was
talking to, and which way), not only its title. A device's history matches such an alert exactly, so a
neighbour whose address merely begins the same way (`192.168.1.1` and `192.168.1.11`) no longer picks it
up. An alert about several devices, or about one BAMF hasn't seen, is on no device's row, but each
device it names is still found in its history by the address in its words, as every alert always was.
Alerts kept before this are read as they were. `GET /api/alerts` gives each alert a `hostId` (0 when it
was about no one device).

**Device names** (a switch of its own, off until you switch it on) uses the names you gave your devices
in the Firewalla app as the name BAMF shows for a device that has none of its own. It works for devices on
networks BAMF **scans itself**, which is the usual single-network home and BAMF running on the Firewalla
itself, and needs no network added under Devices on other networks: the names are matched to BAMF's own
device records by MAC address, so nothing is duplicated and BAMF's own scan stays the source of truth for what
is online and at which address. They are the same kind of name as the ones from Router import: shown after a
name you set and after the name the device calls itself, never in place of either, and a name from Router
import wins if you use both. **Use as names for unnamed devices** under *Names from your router* copies them into
BAMF's own names. A name that is only the device's address or MAC, or "Unknown", is not a name and is skipped.
Switch it off, switch Firewalla off or remove it, and the names it supplied go; a name you set, or one you
copied across, stays. A VPN client, which has no MAC address, has none to match.

**Bandwidth totals** (a switch of its own, off until you switch it on) shows how much each device
downloaded and uploaded **in the last 24 hours, as Firewalla counted it**: a card on Activity called
*Bandwidth, last 24 hours*, with the busiest 25 devices and the totals for all of them, and a line in the
scheduled report naming the busiest three. Firewalla sees everything it routes, which BAMF's own capture
on a switched network can't, and the totals match BAMF's devices by MAC address, so it works for devices
on networks BAMF scans itself and needs nothing under Devices on other networks. It is a rolling day's
total, not a rate, so it has a card of its own and is never mixed into Top talkers, whose figures BAMF
measures itself. A device is shown by BAMF's own name for it, then the name Firewalla has, then its
address; one BAMF hasn't seen shows by Firewalla's name and can't be opened. Only the latest read is
kept, unless you also switch on the daily history below. The same device read serves the names and the
totals, so asking for both is still one request an interval. Switch it off, switch Firewalla off or
remove it, and the card and the report line go.

**Daily history of the totals** (another switch, off until you switch it on, and only with Bandwidth
totals on) keeps each day's last reading, so the card can show **24 hours, 7 days or 30 days** (the one
you pick is remembered in that browser). Firewalla only counts a rolling 24 hours, so readings can't be
added up; a day's figure is the last reading BAMF took that day, which covers the 24 hours up to then, and
seven of them tile into a week. A day BAMF wasn't reading is a gap, never filled in with zero, and the
card says how many days it has ("the 3 days kept so far", "Only 3 of the last 7 days have a reading"). A
day is the server's own calendar day. A reading that says what the last one did isn't written again, so
the first reading after midnight can't copy the day before. History starts when you switch it on and
ages out with the history window (90 days unless you changed it). Switch it off and it stops recording
and the card goes back to the last 24 hours; what was kept stays until it ages out, and is there again
if you switch it back on. Removing Firewalla forgets it. It lives in its own table, so older databases
need nothing done to them.

With the history on, a device's **History** panel also draws **what the firewall counted for it, day by day**
over the last 14 days: one bar a day, sized against its busiest day, with each day's download and upload in the
bar's tooltip and the busiest day named under it. A day BAMF wasn't reading is a **dashed outline, not a bar**,
and the line says how many of the days were read, so a gap isn't mistaken for a quiet day; a day it was read
and the device isn't in is a sliver, because it moved nothing. The scheduled report gains **Busiest by
Firewalla, last 7 days (4 of 7 days read)** beside the 24-hour line, from two days on. Neither shows while the
history is off. The panel's figures are `GET /api/hosts/{id}/bandwidth` (`?days=7`, `14` or `30`; any other
value is 14), which gives `series` with `day`, `read`, `down` and `up`, and says `enabled: false` with the history off.

**Watch countries** (a switch of its own, off until you switch it on) watches the traffic between your
devices and a few countries you name, and keeps **one total per device, country and day**: bytes sent and
bytes received, nothing about addresses, domains or individual connections. Add up to ten under
**Countries to watch**: type a name or a code (`Germany`, `DE`, even `UK` or `USA`) and pick it from the list.
Each one is a chip with a cross to take it off, and both are saved as you do them. They are Firewalla's own
two-letter codes, so the United Kingdom is `GB`; a code that isn't in the list can still be added by typing
exactly its two letters. The list comes from `GET /api/countries` (every country BAMF can name, as `code` and `name`, by name).
BAMF asks Firewalla for the sums rather than for the flows: one request every 15 minutes, grouped by device
and country on Firewalla's side, so a busy network is a few dozen rows. A day's figure is Firewalla's total
for the whole day so far, **set, not added**, so two reads of the same window never count anything twice;
it never goes down if Firewalla remembers less than a day; and just after midnight BAMF reads the day before
once more so its last stretch isn't lost. A day is the server's own calendar day. The **Countries** card on
Activity lists each device and country, busiest first, for today, 7 days or 30 days, and says how many days
it really has.

**Alert on first contact** (its own switch, off until you switch it on) raises a security alert the first
time a device talks to a watched country: it names the device, the country and how much it moved so far
that day, and is kept with the device, so on Activity it has a **Show device** button and it is routed by
that device's tags like any alert about one device. A read that finds several new devices makes one alert
that lists them. What already exists when you start watching, or add a country, is **learned quietly**: BAMF
reads the past week for that country once and takes what it finds as already known, so the alert is for what
happens afterwards. **Leave out** takes devices, or every device with a tag, out of the alert and the card;
they are still read, so taking one off the list later doesn't raise a flood. Switch **Watch countries**
off, or remove Firewalla, and everything it kept is forgotten; switch it on again and it starts by learning.
Traffic Firewalla blocked is counted if Firewalla lists it as a flow, and BAMF can't tell the two apart.

A device's **History** panel also draws its last 30 days to the watched countries: a bar for each day, sized by
what it sent, with the countries and what went to each listed above it. A day nobody was reading is a dashed
outline, not a bar, so a gap in the record isn't mistaken for a quiet day. It shows only for a device that has
talked to one of them, and not for one you left out.

**Where did it go?** is a button under each device and country on the Countries card. Pressing it asks Firewalla
for that device's flows to that country over the span the card is on (today, the last 7 days or the last 30), and
lists the places they went: the host name or address, the port, how much was sent and received, and how many of
the connections Firewalla blocked, so you can tell a device that was refused from one that got through. It is the
one place BAMF shows addresses and host names, and it keeps none of it: the answer is held for five minutes so
opening and closing the list doesn't ask again, and then it is gone. It reads at most six pages of 500 flows,
the newest first, so a very busy device over a long span shows only its latest stretch. It says so, and says how far
back that stretch reaches and, from the daily totals BAMF keeps, how much of what the device sent over the span the
flows it read account for ("They cover 412.0 MB of the 1.20 GB sent in the last 7 days"). When it read everything
but Firewalla's flows only start part-way into the span, it says when they start, which is how much history
Firewalla keeps. A quiet device, such as a smart-home hub, usually fits in a page or two even over 30 days.
Switching Watch countries off, or removing Firewalla, takes it away.

A **Places | Ports** switch above the list shows the same read by port instead of by place: one row for each
protocol and port, named where it is a well-known one (UDP 123 is NTP, UDP 443 is QUIC), with its share of the
connections and its share of the traffic (the bytes sent and received), the biggest by bytes first, ten of them
and the rest as one row. A share that is there but under one percent reads "<1%". It is worked out from the flows
already read, so it costs Firewalla nothing. Under the list, **Download the places as CSV** (or **the ports**, on
that view) saves what that read found, every place or port rather than the busiest few: the places with their
host, address, port, protocol, bytes sent and received, connections and blocked connections; the ports with
their service, connections, blocked, bytes and both shares to one decimal. It is the same read as the panel, so
a cut-off read gives a cut-off file, and the link says so. The file is made when you ask and not kept, and a name
a spreadsheet could read as a formula gets a quote in front of it. The two downloads are
`GET /api/firewalls/countries/destinations/export?mac=…&region=CN&days=7&view=places` (or `view=ports`), and the
panel's own answer, `GET /api/firewalls/countries/destinations`, now has `ports`, `portCount` and `portsOther`.

**Download as CSV**, under the Countries card, saves what the card is showing (today, 7 or 30 days) for a
spreadsheet: a row for each device, country and day, with the day, the device's name, address and MAC, the
country, and the bytes sent and received as plain numbers so they can be added up. It has the same countries
and devices as the card, nothing left out, and every row rather than the busiest few. A name that a
spreadsheet could read as a formula gets a quote in front of it.

Two more alerts, each with its own switch and off until you switch it on, watch how much a device **sends**
to a watched country. Each is sent once for a device, a country and a day, names the device and how much it
sent so far that day, and is kept with the device like the first-contact one. A read that finds several makes
one alert that lists them, and devices you left out never raise either.

**Alert on a large upload** compares a device's upload for the day with a limit: 100 MB unless you change
it, with different limits for a single device, for every device with a tag (a few kB or MB suits a
smart-home hub that sends almost nothing), or for one country (20 MB to China, say). A limit is a whole number
of kB, MB or GB, from 1 kB to 100 GB. A device's own limit wins; otherwise the lowest limit among its tags;
otherwise the country's; otherwise the one for everything. Every device, tag and country stays in its list
with its limit beside it, so to change one you press its name in the list of limits (it moves into the boxes
above), change it, and press the same button again; the cross takes a limit away. The countries are named
("China (CN)") wherever you pick one. Limits saved before 2.65.0 were whole megabytes and are kept as that many
million bytes, so a saved "100 MB" is now 100,000,000 bytes (it was 104,857,600 before, so about 5% lower). In the API a limit is
`bytes` (`countryLimitBytes` for the one for everything); the old whole-megabyte `mb` and `countryLimitMb` are
still accepted, and still answered, rounded.

**Alert on a large total** adds up what all devices together have sent a country in a day and alerts when
that reaches a total: 1 GB unless you change it, from 1 kB to 1000 GB, in whole kB, MB or GB. It is for what the
per-device limits miss, many devices each under their own limit. Each watched country is counted on its own, so
the amount is a day's total to each country, not one sum over all of them; devices you left out are not counted.
It is one security alert for the country and day that says how much was sent, names the five biggest senders and
counts the rest, and it is about the network rather than one device, so it goes to every destination that takes
alerts not about one device. If the devices that have already raised their own upload alert account for the whole
total between them, those alerts have said it and this one stays quiet; it still fires if what the others send
brings the rest over the amount later that day. Off by default. In the API it is `countryTotal` (the switch) and
`countryTotalBytes`; `GET /api/firewalls` answers both, with `countryTotalDefaultBytes` and `countryTotalMost`.

**Alert on more than usual** fires when a device has sent a country more than three times its
biggest day of the past fourteen, and at least 1 MB. It stays quiet for the first seven days of totals while
there is something to learn from, and for a device with no recent days to compare with (a first contact is the
other alert's business). A device that trips both is one alert, the upload one. Both use the daily totals
already kept, so neither asks Firewalla for anything more.

BAMF asks every five minutes by default (one, five or fifteen), because Firewalla names no
rate limit; after a failure it waits a whole interval before trying again, and a read that fails
never makes every device look offline. **Test connection** tries an address and token without
saving them and says how many boxes and devices it found. **Remove Firewalla** forgets the
address and token; devices it already found stay until you take their network off the list.

**It was written from Firewalla's published API documentation (`docs.firewalla.net`) and first
tried against stand-ins. A tester has since run it on a real Firewalla Gold Plus, with BAMF in
Docker on the box, and checked the native alarms and their alerts and the country watch: the day
totals matched Firewalla's own, and the first-contact and large-upload alerts, the history graph,
*Where did it go?* and the CSV all worked.** Not yet tried on real hardware: the quiet repeats and
alarm history switches, device names and per-device bandwidth, other Firewalla models, and every
other make of gear below. If it says something BAMF reads differently, the card shows the error.
An issue with what it said helps.

The API is `GET /api/firewalls` (what can be added, and each one's address, interval, state and
whether a token is saved, never the token, and how its alarms are doing), `POST /api/settings/firewalls`
(`id`, and any of `on`, `alarms`, `alarmQuiet`, `alarmHistory`, `names`, `totals`, `totalsHistory`, `url`, `token`, `minutes` and `remove`; for `"id":"opnsense"`, `on`, `url`, `key`, `secret`, `verify` and `remove`), `GET /api/firewalls/totals` (the last 24 hours per device, busiest first; `?days=7` or `?days=30` adds up the days kept while the history is on and says `daysRecorded` and the first day, `since`; any other value is the last 24 hours), and `POST /api/firewalls/test` (`id`, and a `url` and
`token` to try instead of the saved ones; 429 within ten seconds of the last).

### Checks on your network: before and after a change, segmentation, address pools

Three checks on how your network is laid out, under **Settings → Your network → Checks
on your network**. The snapshot is a button; the other two are **off until you switch them
on**, and an alert for each is a second switch, also off. None of them changes anything on
your network.

**Before you change your network (the cutover check).** About to swap the router or move to
VLANs? **Take a snapshot** first: every device BAMF knows, with its address and network.
After the change, **Compare with now** says how it went, matched by MAC address:

- **Not back**: devices that were on and still aren't, with when each was last seen.
- **Probably the same device, new hardware address**: a device that hasn't returned with a
  new one of the same name beside it. A phone with a private Wi-Fi address on a new network
  is a new MAC to BAMF.
- **Back at a new address or network**: the device is on, but not where it was.
- **New since the snapshot**, and **Back, unchanged** (a count you can open).

Devices that were already off when the snapshot was taken aren't expected back, and
devices you ignore are left out. BAMF keeps the five newest snapshots; **×** deletes one.

**Segmentation check.** Rules that say which devices belong on which network, or never on
one: cameras belong on the IoT network, smart plugs are never on the main one. A rule has a
name, a way to pick devices, **belong on** or **never on**, and a network. It picks devices by
any of: **words** in the device's name, vendor or BAMF's guess (whole words, so `cam` picks
`garage-cam` and not `camera-less`), a **tag** you gave it, or the **device type** or Map icon
you set. **Add a rule** offers starting points (cameras, TVs and streamers, printers, smart
speakers, smart home, game consoles) that you can change. Devices that break a rule are listed
under the rules, and each opens the device. Tick **Alert me when a device newly breaks a rule**
for a security alert: one per device, or one summary when more than three turn up at once.
Switching the alert on says nothing about what already breaks a rule (that is in the list),
a device put right and then wrong again is news again, and ignored or hidden devices are
skipped.

**Address pool pressure.** A network that runs out of addresses to hand out stops giving
them, and the next device to join gets none, which looks like the Wi-Fi being broken. A pool
is the range of addresses a router hands out; BAMF counts the devices it has seen at an
address in the range over the last day (a lease outlasts the device being on, so one that has
just gone still holds its address) and shows how full that is. The ranges come from a **UniFi
controller**, which knows them, or you **enter them** from the router's DHCP settings, so it
works with any router; a range you enter replaces the controller's for the same network.
Tick **Alert me when a pool is more than _n_ % used** (50 to 99, 85 by default) for one alert on
crossing the limit, and again only after it has eased five points below it; as with the
segmentation alert, a pool that is already over the limit when you switch it on is not
announced. It counts devices BAMF can see, so a pool shared with devices on another network,
or leases held by devices BAMF doesn't know about, make it an estimate that errs low.

The API is `GET /api/cutover`, `POST /api/cutover`, `GET /api/cutover/{id}/compare` and
`DELETE /api/cutover/{id}`; `GET /api/segmentation` and `POST /api/settings/segmentation`
(`enabled`, `alert`, `rules`); and `GET /api/pools` and `POST /api/settings/pools` (`enabled`,
`alert`, `percent`, `pools`).

### Address ranges

Under **Settings → Your network → Checks on your network → Address ranges** (off until you switch it on; nothing is
changed on any device or router). Name the stretches of a network's addresses the way you lay them out on paper. In
192.168.1.0/24, say, 1 to 9 is infrastructure, 10 to 200 the DHCP pool, 201 to 240 static hosts and 241 to 254 unreserved. A range
has a name, a network, a kind (infrastructure, DHCP pool, static hosts, unreserved or custom), and a first and last address,
typed as just the last part (`10` and `200`) or in full. Ranges in one network can't overlap, and a network has one DHCP pool.

What it gives you while it is on:

- **On each device**, a small chip next to its address with the range's name, in the colour of its kind. Click it to search for
  the devices in that range; search finds a device by its range's name or kind too.
- **On a network's tab** (not on All networks), a bar of the network's addresses split into its ranges, with the gaps between
  them shown hatched, a legend with how many addresses of each range are in use, and, for every kind but the DHCP pool, the
  **next free address**. A device holds an address while BAMF knows of it, offline or not, except in a DHCP pool, where it
  holds one for a day after it was last seen (a lease outlasts the device). The network's own address and its broadcast
  address are never counted. BAMF only knows of devices it has seen answer, so check before you give a "free" address to a
  device.
- **The DHCP pool, entered once.** A range of the DHCP pool kind is what **Address pool pressure** reads for that network, in
  place of a pool entered there or the one a UniFi controller reports. Switching address ranges on turns the pools you entered
  under Address pool pressure into DHCP-pool ranges (where they fit among the ranges you've made), and a pool a controller
  reports shows in the list until you press **Keep as my range**. Switching it off hands the pool check its own entry back.
- **A check of its own** (a second switch, off by default) that lists the devices that aren't where their range says: an
  unknown device in an infrastructure or static range, a device in a range you set aside as unreserved, and, when
  **HW specs** are on, a device recorded as having a static address that sits inside the DHCP pool, or one recorded as
  getting its address from DHCP that sits in a fixed range. A reserved address in the pool is normal and not listed.
- **An alert for it** (a third switch, off by default): one alert for each device that newly turns up out of place (an unknown
  device in a fixed range as a security alert, the rest as rule alerts), or one summary when several do. What is already out
  of place when you switch the alert on is only listed, and what has been put right alerts again if it comes back.

The API is `GET /api/ranges` and `POST /api/settings/ranges`; `/api/hosts` carries each device's `range` (null when it is in
none, and always null while this is off) and `rangesEnabled`.

### Traffic from your switches

A managed switch counts every byte in and out of every port, and will tell
BAMF over SNMP. You've already recorded which port each device is plugged
into, for the Map, so BAMF can read those counts once a minute and give each
port's traffic to the device on it: real usage for every device, with no mirror
port.

**It needs a switch with SNMP**, which means a managed one. Unmanaged switches
have none, and nor do some of the cheaper "smart" ranges, which are configured
from a web page or an app and stop there: **TP-Link Easy Smart** (TL-SG105E,
TL-SG108E, TL-SG116E, TL-SG1016DE and the like) and **Netgear Plus**
(GS105E, GS108E, GS116E and the like) have no SNMP to switch on, so
**Save and test** can only say "No SNMP answer". TP-Link's JetStream and
Omada switches, Netgear's Smart Pro and managed lines, and most business
switches from Cisco, HP/Aruba, Ubiquiti, MikroTik and others do have it. If
the switch's settings have an SNMP page, it'll work. If yours has no SNMP but
can mirror a port, mirroring every port to the one BAMF's server is plugged
into gets the same result through the traffic monitor instead (see above).

1. In the switch's own settings, switch on **SNMP v2c**, read-only. Its
   community is its password: `public` unless you change it, which you should.
2. In BAMF, **Settings → Your network → Switches and routers → Counters** beside the switch
   (or **Traffic counters…** in the switch's own ⋯ menu). Tick **Read
   counters**, give the community, and the address if the switch isn't linked
   to its device (add `:port` for an agent that isn't on 161).
3. **Save and test** reads it straight away and lists every port: which device
   it counts, or why not.

A port counts only when exactly one device is recorded on it. A port with
several, or with another recorded switch or access point plugged in, carries
more than one device's traffic that BAMF can't split, so it's left out and the
dialog says so. Recording what's behind it as a switch of its own, with its own
counters, covers those too.

Which counter is which port: most switches name their ports with the number
at the end (`gi1/0/5`, `Port 5`), and BAMF uses that; otherwise the physical
ports in the switch's own order are 1, 2, 3 and so on. The dialog shows the
switch's name beside each port so you can check. The 64-bit counters are used
where the switch has them; the older 32-bit ones roll over every few minutes at
gigabit speeds, and a minute's reading still counts one rollover correctly.

BAMF only ever reads: it sends SNMP GetBulk requests for the interface table
and nothing else, once a minute per switch you switch on. The community is kept
in the database and never shown again, not even to the dashboard.

**DHCP servers.** Every DHCP offer or acknowledgement names the server that
sent it. The **Network services** card on the Activity tab lists every DHCP
server seen, with its MAC, how many offers, and when. A second DHCP server
appearing is the classic sign of a rogue router or a misconfigured box, so a
server not seen before is an **alert**: in the card, in the log, and to your
webhook. The first servers seen while BAMF has none on record are learned
quietly.

**Changes to a device.** A scan that finds a device's name changed (a real new
name, not a lookup that failed or a name that is only its MAC), finds it on
another network, or finds it at an address a different device, still online, was
answering at a moment ago, writes that down: a line in the device's **History**
timeline ("Name changed to garage-pc (was study-pc)", "Moved to 192.168.209.0/24",
"Took over 192.168.30.40 from brother-mfc, which was still online") and a
**Changed** section in Activity's **What changed**. The last of those is the one
that can matter: a lease DHCP hands on looks like it only when the old device has
just gone, but a device that copies another's address to stand in for it looks
the same from outside, so it **alerts**, once a day per device and address, to
the destinations that take security alerts, and counts toward the score's
security alerts. An address a device that was already marked offline left behind
isn't a takeover, and nor is a phone with a fresh private address taking the one
its old address had (the two look alike by vendor). **Address takeover alert**
under Settings → Security switches the alert off; the lines in the story stay.

**DNS servers.** Every DNS query names the server the device asked. The card
lists every DNS server in use with how many devices ask it, and each device's
History panel says which it asks. Two things alert:

- a DNS server no device on the network had used before;
- a device that starts asking a server it never used before ("phone changed
  DNS server: it now asks 8.8.8.8; before it used 192.168.1.1").

Both are classic signs of a device whose settings were changed behind your
back. **Trust** a server in the card so it never alerts, or **Forget** one so
it counts as new again. Known servers are remembered across restarts, and each
alert fires at most once a day per server or device.

**Devices that skip your DNS.** A smart TV or a camera that always asks `8.8.8.8`
never "changes" its DNS, so neither alert above says anything about it, yet it
goes round whatever filtering or logging your own DNS does. The **Devices that
skip your DNS** card on Activity lists each device that has asked a DNS server
other than the network's own, with that server and how many lookups it made.
"The network's own" is what the DHCP check heard the network hand out (the DNS
servers and gateways in its offers) and any gateway you declared; a server that is
itself a device on your network, such as a Pi-hole, counts as the network's own
too, and so does anything that isn't a routable IPv4 address. Until one DHCP check
has run, BAMF doesn't know what yours are and the card says so rather than
guessing. It is not always a fault, which the card says: a lot of ordinary gear
does this. With the traffic monitor on a switched network it hears this machine
and broadcasts only, so the list is what that covers, unless a switch port mirrors
the rest. **Devices that skip your DNS** under Settings → Scanning switches the
card off (on by default); **Alert when a device skips your DNS**, off by default,
raises one alert (in place of the "new" or "changed DNS server" ones) the first
time each device asks such a server, to the destinations that take security
alerts. Neither sends anything.

**IPv6 routers.** An IPv6 router announces itself every few minutes with a
router advertisement, and every device on the network that hears one is offered
it as a way out to the internet. Anything on the network can send one, which
makes a fake router a quiet way to put a device in the middle of everyone's
traffic. With the traffic monitor on, the **IPv6 routers** block of the Network
services card lists each device that has announced itself, with its MAC, how many
advertisements and when, and a router not heard before **alerts**: in the card,
in the log and to your webhook. It is told by its MAC, since its addresses change.
The first routers heard are learned quietly, as are any in the monitor's first
five minutes when nothing was ever recorded, so a mesh with several nodes
doesn't alert on a first run; **Trust** one to stop it alerting, **Forget** one to
make it new again. An advertisement with a lifetime of zero says "don't use me as
a router" and is ignored. Routers are remembered across restarts, and a router
not heard for 90 days drops off the list. The switch is **Router advertisement
watch** under Settings → Scanning, or `POST /api/settings/ra-watch`; it is on
unless you switch it off, and sends nothing.

### The New tab

**New**, in the device list's status tabs, shows every device first seen in the
last 7 days that you haven't marked known yet, with a count on the tab while
there are any. It's the list of devices you haven't dealt with: anything here
that you don't recognise wants a name, a note or a closer look, and marking it
known takes it off the list. How many days a device counts as new is
**Settings → Your network → The New tab**, from 1 to 90 (`POST
/api/settings/newdays` with `{"days": 14}`; `GET /api/hosts` returns it as
`newDays`).

### Tags

**Tags…** in a device's ⋯ menu gives it any tags you like: "kids", "IoT",
"work", "guest". Type them separated by commas, or click a tag already in use
to add or remove it. Tags show as small chips under the device's name.

- A **Tag** chip bar appears above the device list once any device has a tag.
  Click a tag to see only those devices; the **Map** shows only them too, on
  every layout, with your switches still drawn.
- **Who's home** has a **Show** picker: your watched devices, as before, or
  every device carrying one tag, so the board can show "kids" one moment and
  "IoT" the next.
- Search matches tags as well.

### Tidy up old devices

Old guests' phones and tablets pile up in the list for good, because only your history is pruned.
**Settings → System → Tidy up old devices** forgets the ones that have been gone a long time and that nobody has taken
any notice of: **Tidy up every day** (off by default) does it once a day for devices not seen for more than the days you
set (60 to start with, 14 to 730), and **Tidy up now** does it on the spot, after showing you which.

It is careful about what it touches. A device is left alone if it is online, known, watched or ignored, or if you gave it a
name, note, link, tag, device type or Map icon, placed it on a switch port or a floor plan, combined its network cards,
or recorded it as a switch or router. What is left is a device you never did anything with, which has been gone for months.
The card says how many would be tidied now, and which.

Tidied devices are **forgotten**, not deleted: they go to the Forgotten tab, each can be brought back from there with
its history, and one that turns up on the network again is no longer forgotten by itself. The card shows the last tidy.

**Hide devices unseen for a while** (Settings → System, off by default) is the gentler version: it only leaves the old ones out of
the Devices list, and forgets nothing. Pick 7 days to a year and devices offline for longer step out of the list; a chip beside the
tabs says how many are hidden ("12 unseen 30+ days hidden · Show") and brings them back for now. It is a setting of this browser,
not the server: the devices stay in the counts, on the Map, in reports and in alerts. A device you watch is never hidden, since a
watched device being down is what you want to see, and neither is one that is online. Searching always finds them, and the Ignored
tab is untouched.

### The Tools tab: ping, trace route, DNS, web and port checks

When something is flaky, the question is "can BAMF reach it, and by what path?". The **Tools** tab, beside Activity, answers it without a terminal.
Everything runs from the machine BAMF is on. Pick a device from the box (or type its name or address), then press a tool; the quick buttons under the
box fill it in with this machine's router, its DNS server, the internet watch's address and the targets you used last. The same tools are in a
device's **⋯ menu → Tools**, which opens the tab on that device.

- **Ping** runs live: one echo a second, with the last, average, fastest and slowest time, the share lost and the jitter, and a line of the last
  minute with a red tick where one was lost. **Pause** stops it; it stops by itself after ten minutes, or when you leave the tab.
- **Trace route** is a table of hops: each router's name (a reverse lookup, where it has one), address and time, with a bar for each, and a line
  in words about where the time jumps: still inside your own network, the first step past your router (your provider or the line to them), or out
  on the internet beyond your provider. After five hops in a row with no answer it gives up. It can take half a minute.
- **Path ping** is a trace followed by a few pings of every router that answered it, with the fastest, average and slowest time and how many each
  lost, like `pathping` or `mtr`. A router that answers a trace but never a ping is shown as **answers a trace, not a ping**, not as lossy, because
  many routers ignore pings; loss that begins at one hop and carries on to the end is real, and loss at only one hop usually isn't, and the line
  under the table says which it is. It takes a minute or two.
- **DNS lookup** of a name asks it of this network's own DNS server and, for a name you typed, also of Cloudflare (`1.1.1.1`) and Google (`8.8.8.8`),
  and puts the answers side by side. Big sites hand different addresses to different places, so different addresses are not proof of anything; one
  resolver finding a name that the others say doesn't exist is, and the line under the table says so. A device's own name is only ever asked of your
  own DNS server, so it doesn't leave the house. Given an address it does the reverse lookup instead.
- **HTTP check** makes one request to a web address (`example.com`, `https://example.com/health`, `http://192.168.30.1/`) and times each step: DNS,
  connecting, the TLS handshake and the first byte. It shows the status, follows up to three redirects (each is a row), and for an HTTPS address reads
  the **certificate**: who it is for, who issued it, whether this machine trusts it, and how many days are left. It sends a plain `GET` with no body, no
  login and nothing of yours, and doesn't download the page.
- **Port check** tries to connect to the common ports (the same 34 the port watch uses), or ports you type (`22,80,443` or `8000-8010`, up to 200),
  and shows which answered and what they usually are. A port that doesn't answer is closed or blocked by a firewall; BAMF can't tell which.
- **Why is it slow?** is the one button that needs no target. It pings this machine's router, asks its DNS server a question, pings the internet
  (the internet watch's address, `8.8.8.8` by default) and looks up a web name, in that order, marks each fine, slow or failed, and says in a sentence
  where it breaks: "Your router answers, but nothing beyond it does: the line out of the house, the modem or your provider", or "your DNS server doesn't
  answer, so web names won't open". A router over 30 ms, the internet over 150 ms and a DNS lookup over 300 ms count as slow.

**Copy** puts what is on the screen on the clipboard, and **Recent**, under the result, keeps the last eight runs in this browser (they aren't sent
anywhere); click one to run it again.

They are careful by design. They run inside BAMF without starting any program, and nothing typed ever reaches a command; one runs at a time (a second is
told to try again); each is bounded in time; and a view-only password doesn't get them, since it can't send anything. On by default; untick **The Tools tab**
under **Settings → System** to remove the tab and the entries in a device's menu.

#### An address you type

A device BAMF knows (picked from the box, or typed as its address) needs nothing more. For **"is the problem my network or my provider?"**, or something
BAMF doesn't know, **Settings → System → Tools to any address** lets the tab take an IPv4 address or a name you type, such as `8.8.8.8`, `example.com` or
`nas.local`, for every tool above: the DNS lookup is then also asked of Cloudflare and Google, and a typed web address or address for a port check works
too. Private addresses are allowed, so it can reach a device on a network BAMF doesn't scan; a name is looked up first and its first IPv4 address is used,
and the result says which.

This is the one place BAMF sends to something you typed, so it is **off by default** and held tighter than the rest:

- it needs the **main password**: a view-only password can't use it (it can't send anything), and with no password set, anyone who can open BAMF can;
- what is typed is checked: only letters, digits, dots, dashes and underscores in a name, or four numbers in an address; a web address may not carry a
  user name or password. Nothing typed ever reaches a command. `0.0.0.0`, the broadcast address, multicast addresses and this machine itself are refused;
- one at a time, and at least eight seconds between two of them (the live ping, one echo a second, is exempt but limited to a few at once), so it
  can't be used to hammer anything;
- each is bounded in time, and a trace gives up after five silent hops in a row;
- switching off **The Tools tab** switches this off too.

Expect rows of `*` in a trace to the internet: many routers answer a trace's probe but not a ping, and some firewalls block it. IPv6 is not traced.

### Disk space

BAMF runs unattended, and a disk that filled up used to show only as backups failing or BAMF stopping. The **Disk and database** card on the
Activity tab shows the database's size and how many history events it holds, how big the backups are and how many are kept, and how much is free on
the drive they are on (and on the **second copy** of the backups, if you set one), as a bar that turns red when it is low.

When a drive has **under 10% free, or under half a gigabyte whichever comes first**, BAMF raises an alert (to the destinations that take security
alerts, and under Activity → Alerts) saying how much is free and what BAMF is using. It says so again each day it stays low, and once more when there is room
again. The percentage is yours to set, 2 to 50, and the whole alert can be switched off, under **Warn when disk space is low** in **Settings → System**.
Free space is only read: nothing is written or deleted, and only the drives BAMF's own files are on are looked at. Docker and the Home Assistant add-on report the
volume their data is on. Freeing space is up to you: keep fewer backups (Settings → System), lower the history retention, or move the data.

### Back up the database

**Settings → System → Back up the database → Download a backup** saves everything BAMF
knows as one file, `bamf-YYYYMMDD-HHMM.db`: every device and its history, the
names, notes and tags, the Map, the floor plans, alert rules, and the settings
saved in the dashboard. Those include the webhook URLs and the passwords for
MQTT and other BAMF servers, so keep the file somewhere private.

It's taken while BAMF keeps running. SQLite's `VACUUM INTO` writes a fresh,
compacted copy from one read transaction, so the file is whole even if a scan
lands halfway through - which copying a live database byte for byte can't
promise.

**Restore from a backup…**, beside it, puts one back while BAMF keeps running.
BAMF checks the file first: it has to be a database, pass SQLite's integrity
check, and have BAMF's own tables, and anything else is turned down with the
reason. The database it replaces is kept in `backups` beside it, as
`bamf-before-restore-YYYYMMDD-HHMMSS.db`, so a restore can be undone by
restoring that. A backup from an older BAMF is brought up to date as it goes
back in. The page reloads onto the restored data; nothing needs restarting.

By hand, it's the same as it always was: stop BAMF, put the file in place of
`bamf.db` (in `/data` for Docker and the Home Assistant add-on), and start it
again.

The file carries your saved webhook URL, and that URL is the credential for a
Discord channel or an ntfy topic, so keep backups somewhere private. For the
same reason the view-only password can't download one. The Windows and Linux
updaters keep their own copy from before each update as well, in `backups`
beside the database; this is for a copy you keep somewhere else.

`GET /api/backup` and `POST /api/backup/restore` (the file as the request
body) do the same from a script.

### Export and import the layout

**Settings → Your network → Switches and routers** has **Export layout** and **Import
layout…**. Export downloads one JSON file with everything you recorded:

- switches, routers, access points, SSIDs, VPNs and virtual switches, what
  each is plugged into, and every port label;
- which port each device is on;
- each device's name, note, link, known/watched/ignored flags, type and tags;
- combined network cards, declared gateways, type icons, and where you dragged
  things on the Map.

Devices are keyed by **MAC** and switches by their place in the file, so the
file means the same thing on another server. Keep it as a backup, or use it
to move BAMF to a new machine: install, let it scan, then import.

**Import replaces the recorded layout wholesale**; the devices themselves and
their history aren't touched. A device in the file that this server hasn't
seen yet is skipped, and the import says so; import again once BAMF has seen
it and its settings are filled in. `GET /api/layout` and `POST /api/layout`
do the same from a script.

### Export and import the settings

To set up a second BAMF the way the first one is, **Settings → System → Export settings** downloads the
settings that make BAMF behave as you've set it, and **Import settings…** applies such a file on any BAMF:
the scan and watch switches (ARP, certificates, ports, IPv6, traffic, unusual activity, the internet watch
and speed tests), how long a device counts as new, quiet hours, night mode, the scheduled report, nightly backups,
which kinds of alert the webhook sends, **alert rules**, and the list of **other BAMF servers**.

What the file never holds:

- **Anything secret**: webhook and ntfy addresses, the MQTT password, other servers' passwords, the inbound token,
  and BAMF's own passwords. Type those in again. A server that is already in the list at the other end keeps the
  password saved for it.
- **What belongs to the site**: its networks, gateways, and the DHCP and DNS servers it trusts.
- **Alert rules about one device**, which name it by a number that means nothing on another server (rules for
  everyone, the watched devices or a tag come along). The import says how many it left out.
- **The devices and their history**, which the [database backup](#back-up-the-database) carries, and the
  [layout](#export-and-import-the-layout) for the Map.

Settings the file doesn't mention are left as they are. A file that isn't a settings file, or has a rule or
server BAMF can't use, is turned down and nothing changes. `GET /api/settings/export` and
`POST /api/settings/import` do the same from a script, and the import shows in the Activity tab's
settings changes.

### Heartbeat

BAMF can tell you about everything except itself going quiet. **Settings → System → Heartbeat** takes the
address a monitoring service shows you (a [Healthchecks.io](https://healthchecks.io) ping URL, an Uptime Kuma push
monitor's URL, anything that expects a visit) and BAMF asks for it every few minutes, from 1 up to 1440. When the
visits stop, that service is the one that tells you, by whatever way you set it up, so you hear that BAMF or the machine it
runs on has stopped. **Send one now** visits once straight away and says how it went, so a wrong address is found while
you are looking at it.

It is off by default, and it is one more thing BAMF sends out of the house (see [What BAMF talks to](#what-bamf-talks-to)):
a plain request to that address with nothing about your network in it. The address is a credential, because the secret is
usually in its path, so it is saved like a webhook: never shown again in full (only where it goes, like `https://hc-ping.com/…`),
never in an API answer or a settings export, and it can be cleared with **Clear the address**. Switching the heartbeat off
keeps the address, so switching it on again needs nothing typed. It carries on during a Pause alerts or quiet hours, because
its whole point is to be noticed when it stops. Its state is on the Network services card under BAMF's own connections.

### MQTT and Home Assistant

Give BAMF an MQTT broker and every device becomes a presence entity in Home
Assistant, so automations can run when someone gets home or the last phone
leaves. Set it under **Settings → System → Home Assistant (MQTT)**: the
broker's name or address, its port, a username and password, TLS, discovery
and the topic prefix. **Save** connects straight away, and the card says
whether it's connected and how much it has published. A blank broker turns
MQTT off.

The password is never shown again once saved; leave the box blank to keep it.
It only goes to the broker it was saved for: point BAMF at another broker or
port and it has to be typed again. Or set it all in `appsettings.json`; one
saved in Settings replaces it, and **Use appsettings.json's instead** hands it
back:

```json
"Mqtt": {
  "Server": "homeassistant.local",
  "Port": 1883,
  "Username": "bamf",
  "Password": "…",
  "TopicPrefix": "bamf",
  "Discovery": true
}
```

- Each device (not ignored, not forgotten) gets a retained `home` or
  `not_home` on `bamf/<mac>/state` (the MAC without colons, lower case), and
  its details (`ip`, `name`, `vendor`, `network`, `last_seen`, `latency_ms`,
  `known`, `watched`) as JSON on `bamf/<mac>/attributes`. `bamf/status` says
  whether BAMF itself is connected, with a last will of `offline`.
- With **Discovery** on (the default), BAMF publishes Home Assistant's MQTT
  discovery config for each device, so each shows up as a `device_tracker`
  under **Settings → Devices & services → MQTT** with no YAML. Turn it off if
  you'd rather write your own.
- Presence is published within a few seconds of a scan, and only when it
  changed. A device you ignore, forget or delete is taken back off the broker.
- The latest [speed test](#speed-test), if one has run, is a retained JSON
  message on `bamf/speed` (`download` and `upload` in Mbps, `ping` and `jitter`
  in ms, `server`, `tested_at`), and with Discovery on it's three sensors,
  Download speed, Upload speed and Speed test ping, on a device called BAMF.
- The network as a whole is a retained JSON message on `bamf/network`:
  `online` and `total` (devices BAMF tracks, so not ignored or forgotten),
  `unknown` (those not marked known) and `unknown_devices` (their names). With
  Discovery on, that's three more sensors on the BAMF device: Devices online,
  Devices and Unknown devices, the last with the names as an attribute.
- While the [internet watch](#internet-watch) is on, `bamf/internet` is `up`
  or `down`, and with Discovery on it's an Internet connectivity sensor on the
  BAMF device. Turning the watch off takes the sensor away.
- `Tls: true` (or the **TLS** switch) for a broker on 8883.

For example, a notification on your phone when a device BAMF doesn't know
joins the network, or when the internet goes down:

```yaml
automation:
  - alias: Unknown device on the network
    trigger:
      - platform: state
        entity_id: sensor.bamf_unknown_devices
    condition: "{{ trigger.to_state.state | int(0) > trigger.from_state.state | int(0) }}"
    action:
      - service: notify.mobile_app_your_phone
        data:
          message: "New on the network: {{ state_attr('sensor.bamf_unknown_devices', 'devices') | join(', ') }}"
  - alias: Internet down
    trigger:
      - platform: state
        entity_id: binary_sensor.bamf_internet
        to: "off"
        for: "00:02:00"
    action:
      - service: notify.mobile_app_your_phone
        data:
          message: "The internet has been down for two minutes."
```

Home Assistant names the entities after the BAMF device, as above. If yours
come out differently, pick them from the list under **Settings → Devices &
services → MQTT → BAMF**.

BAMF speaks MQTT 3.1.1 itself (connect, publish, ping), so there's no extra
dependency, and it never subscribes to anything.

### One device, several addresses

A router usually has an address on every network it routes, and a server can
have a second IP. That's one MAC answering on several addresses at once, and
BAMF keeps them all:

- The device keeps one **main address**, the one it was first seen at. It stays
  put while it still answers, so the device no longer flips between addresses
  on every scan.
- Its other addresses show as a **+N** chip beside the IP. Click it for the
  full list: each address, its network, and when it last answered. Each one
  opens the device's link on that address.
- The device is listed on **every network tab** it has an address on, and drawn
  on each network's **Map** at its address there. Search finds it by any of
  its addresses.
- Its **History** panel lists the addresses it answers on now.
- An address stops counting after as many missed scans as it takes a device to
  go offline (`Bamf:OfflineAfterMissedScans`). Only then does the main address
  move to one that still answers, and only that is recorded as a change of
  address. An ordinary DHCP move looks the same: the new address appears, the
  old one stops answering, and the device moves.
- Six or more addresses on one MAC usually means **proxy ARP**, a router
  answering on behalf of other devices, and the list says so.

### One device, several network cards

A machine with a network card on each of your networks is a different case.
Each card has its own MAC, so BAMF sees one device per card. BAMF's own server
is the usual example: it has a card on every network it scans. **Network
cards…** in a device's ⋯ menu combines them into one device:

- Pick the device that's another card of this one and click **Combine**.
  BAMF's own other cards, and devices with the same name, are suggested first.
- The combined device answers on every card's addresses, with the card's MAC
  shown beside each address that isn't its own. It's online if any card is. It
  has one row in the device list.
- **The row says how many cards it has.** A **+N** beside its MAC (like the one beside its
  address) opens a list with a line for each card: its MAC, its address and its network. A
  card that isn't answering at the moment is still named, at the address it last had, and
  the search box finds the device by any card's MAC.
- Its **traffic is every card's added together**: in the Traffic column, in
  **Top talkers** on Activity (one line, marked "2 cards"), in the History
  panel's week of traffic, and in the scheduled report's top talkers. The
  Prometheus `/metrics` endpoint still reports each MAC on its own.
- On the **Map** it's drawn once. For BAMF that means once, under the switch
  it's plugged into, on every network's map.
- Where the card was plugged in and what it was declared the gateway of pass to
  the device it joins. A card that is a switch's or router's own device can't
  be combined into another; combine the other way round.
- **Separate** in the same dialog makes a card a device of its own again. The
  cards' own records are kept as they were, so nothing is lost.

### Reading a Pi-hole, AdGuard Home or NextDNS

If you use a DNS filter, it knows what BAMF can't learn on a switched network:
every device that uses it, how often each asks, and how much of that it blocked.
**Settings → Scanning → Read a Pi-hole, AdGuard Home or NextDNS** lets BAMF ask it, and a
**DNS filter** card on Activity shows the answer beside the devices BAMF already
knows. **It is off by default**, for people who run one, and the card isn't
there until you switch it on.

Give it the address of its web page (`http://192.168.2.5`; for AdGuard Home with
its port, `http://192.168.2.5:3000`) and the login: for a **Pi-hole 6 or newer**, an
app password (Settings → Web interface / API in the Pi-hole) and no user name; for
**AdGuard Home**, its user name and password. **Check now** tries it before you
switch it on, and the status line says what it found or why not. Tick
**self-signed HTTPS** if the address starts `https://` and its certificate is one
you made yourself.

- **What it shows.** The filter's totals for the last day (lookups, blocked, the
  share blocked), its busiest clients (each with its lookups and how many were
  blocked, under the name BAMF gives the device, and a click goes to that device)
  and the ten names it blocked most. A client BAMF has never seen is shown by its
  address. NextDNS also says which list or rule blocked a name. A Pi-hole or AdGuard
  Home that won't say its most-blocked names just leaves that list out.
- **How often.** Every five minutes, one login (Pi-hole) and three or four small
  requests to the address you gave, and nowhere else. It only reads: it never changes a
  setting, a list or a block on the filter. A Pi-hole login is closed again after
  each read, so BAMF never holds one of Pi-hole's few login seats.
- **What it can't see.** A device that doesn't use the filter isn't in it, which is
  what [Devices that skip your DNS](#traffic-dhcp-and-dns) is for. And a filter's own
  history is its own: BAMF shows the last read, not a record of its own.
- **AdGuard Home blocks** are counted from the most recent thousand blocked lookups
  in its query log, because its statistics don't split blocks by device, so on a busy
  network a device's blocked count is of the recent ones.
- **The password** is kept like a webhook's: never shown again (the box says
  *saved*), not in the settings export, and **Forget** removes the address and it.
  It sits in BAMF's database in the clear, as the webhook does, so give BAMF a
  Pi-hole app password rather than your admin one.
- If a read fails, the card says why (a refused password, an older Pi-hole, a wrong
  port) and keeps what it read before.

**NextDNS** is in the cloud, so for that one BAMF calls out to `api.nextdns.io`
instead of your network. Choose NextDNS in the list, give the **profile ID** (the
six letters and numbers in the address of your profile's page on my.nextdns.io; the
whole address works too) and your **API key** (Account, on my.nextdns.io). Every
five minutes BAMF asks for these from the last day: the totals, the devices, the
newest thousand blocked lookups, and then each device's own blocked total (one small
request per device, at most 30). Only the key and the profile ID go out,
nothing about your network, and NextDNS's certificate is always checked (the
self-signed switch doesn't apply). It is also listed under **Calls out to the
internet** on the Network connections card.

- **The key is not read-only.** NextDNS doesn't offer a read-only key that I know of,
  so the key BAMF holds could change or clear your profiles. BAMF only ever reads, but
  it keeps the key in its database in the clear, like the other passwords, so treat
  that file and its backups accordingly.
- **Names depend on how you use NextDNS.** A device is named only if NextDNS can tell
  it apart: its app or client on the device, or a router set up to report clients.
  Queries from a router that doesn't report them all arrive as one **Not identified**
  row. A device with a local address in NextDNS's log is matched to BAMF's device by
  that address; one with only a name, by the name.
- **Blocked counts** per device are NextDNS's own totals for that device, so they add
  up to the blocked count for the day. The **Blocked most** list is different: it is
  counted from the newest thousand blocked lookups, and its heading says so. If NextDNS
  won't give the per-device totals, BAMF falls back to counting each device's blocks
  from those thousand lookups and the card says that they add up to less than the whole
  (an AdGuard Home card says the same, because it always counts them that way).
- **Switching filter** forgets the saved password and the last read and switches reading
  off, so a Pi-hole password is never sent to NextDNS. Type the new login and switch on.
- It was written from NextDNS's published API documentation (still marked beta) and
  tried against stand-ins, not a real account. If the card shows an error you think is
  wrong, the message says which of the three requests failed.

#### Name the devices behind your router (NextDNS)

When a router such as a Firewalla forwards every lookup to NextDNS, NextDNS sees them all as one
device, the router, so its card can't say which of your devices asked for a name that was blocked.
The router itself knows: it keeps its own DNS log. **Settings → Scanning → Name the devices behind
your router (NextDNS)** (shown with NextDNS chosen, **off by default**) has BAMF read that log, read
only, and match each blocked lookup to the device that asked, by name, type and time (within two
seconds either way). The card then lists those devices under the router, with what each was blocked.

- **The log** is Zeek's DNS log in JSON, one lookup a line with the asking device's address and MAC.
  A **Firewalla** keeps one, at `/log/blog/current/dns.log` (also `/bspool/manager/dns.log`); anything
  else that writes Zeek's JSON `dns.log` works too. Give BAMF the path of the file, and the name (or
  ID) NextDNS shows for your router in its devices, which the box suggests from the list.
- **In Docker**, the log's folder has to be inside the container: add a read-only mount such as
  `-v /bspool/manager:/dns-log:ro` and give the path as `/dns-log/dns.log`. On a Firewalla,
  `/log/blog/current` is a link to that folder, and a link that leads outside the mount can't be
  followed, so mount the folder it leads to (`ls -l /log/blog` shows where). BAMF only ever opens
  the file to read it.
- **Every blocked lookup ends up in one place**, so the parts add up to NextDNS's own count: given to
  the device that asked; **asked for by more than one device** at that moment (BAMF doesn't guess, and
  a router that answers a second device from its cache can cause this); **not in the log**; or **older
  than the log**. Whatever isn't given to a device stays on the router's row, and the card says how
  many of each.
- **Older log files (optional).** A Firewalla starts a new `dns.log` every three minutes and keeps
  the finished ones, gzipped, in a folder for each day (`/log/blog/2026-12-23/dns.18:42:00-18:45:00.log.gz`).
  BAMF looks at NextDNS about every five minutes, so on its own it misses what was asked between two
  looks, and after a restart it only knows the last few minutes. Give it **the folder of older files**
  (mount it read only too, such as `-v /log/blog:/dns-archive:ro`, and give `/dns-archive`) and it
  also reads the gzipped files from the last day, oldest first and each once, so nothing falls
  between two looks and a restart is filled in from the last day. It looks in the three newest dated
  folders (or in the folder itself if the files are loose), reads only `dns*.gz`, and skips a file
  it can't unpack or that unpacks to more than 64 million characters. Leave it empty and nothing
  changes. Without it, the card says when it noticed the router start a new file, since some
  questions may be missing.
- **What each device had blocked.** Click the **blocked count** on a device found through the log to
  see the lookups it is made of, newest first: when, the name, its type (`A`, `AAAA`, `HTTPS`…) and
  what blocked it (the first list or setting NextDNS names, with "+N more" when it names several).
  The same list is in the device's **History**, under "Blocked by your DNS filter". Only lookups that
  exactly one device asked for are listed, so a device is never given another's; the ones the card
  puts under "asked for by more than one device", "not in the log" or "older than the log" are not.
  BAMF keeps the newest 500 of a device's, and says when its count is more than that. It is the
  same read as the card, so it is as fresh as the card's "Read … ago".
- **By domain, and a CSV.** The list says how many lookups it holds and how many **distinct domains**
  they are, and the device's row on the card says the same ("186 blocked · 9 domains"; a plus when only
  the newest 500 are held). Above the list, **By domain** groups the lookups by name: each name with
  its lookup count, its query types (`A ×11, AAAA ×10`), what blocked it, and when it was first and last
  asked. Sort the names by **Most lookups**, **Name A–Z** or **Most recent**, and open a name to see
  its own lookups. A name asked as both `A` and `AAAA` is one name, and capitals or a trailing dot make
  no difference. **Newest first** is still the list you start with; the choice and the sort are kept
  by the browser. **Download CSV** gives a device's lookups for a spreadsheet or a script (time in UTC,
  device, MAC address, IP address, domain, query type, blocked by, more lists), and **Download all
  devices as CSV** under the card's device list gives every device's. They are the same lookups the
  list holds, never ones that more than one device could have asked for, and nothing more is saved.
- **What no device could be given.** The router's own row on the card keeps a blocked count: what is
  left after the devices were given theirs. When some of it is left over, that count opens the lookups
  themselves: when, the name, its type, what blocked it, and why it wasn't given to a device. The
  reasons are **Several devices asked** (more than one asked for that name at that moment; the ones
  that could have asked are named, by the name the dashboard shows or else by MAC and IP address),
  **Not in the router's log** (the log has no question for it around then: it may have come from the
  router itself, or from a moment the log is missing, and BAMF can't tell which) and **Older than the
  log** (asked before the log's first line). The tabs filter by reason. **Download CSV** gives the same
  list with the reason and the candidates. This doesn't change who a lookup is given to: the same
  lookups go to the same places and the counts add up as before. BAMF keeps the newest 500, in memory
  only, and says when there were more.
- **Without older files** BAMF follows the live file as it is written and starts again when the
  router rotates it: after a restart, or on the first day, blocks from before the log's first line
  show as older than the log.
- **Nothing is saved.** The last day's lookups (at most 200,000, the oldest dropped first) are kept in
  memory and are read again from the file after a restart. Only the totals per device go into the card;
  the lookups listed for a device are in memory too, made again at each read, and are never stored.
  BAMF asks NextDNS for up to ten pages (10,000) of the day's blocked lookups each time, and the card
  says when there were more than that.
- If the file is missing, can't be read or isn't a Zeek JSON log, the card says so and carries on as
  it did before. Switching it off puts it back exactly as it was.
- **Tried so far** against Firewalla samples and stand-ins, not yet on a router running it for days.

The API is `GET /api/dns-filter`, `POST /api/settings/dns-filter`,
`POST /api/dns-filter/run` and `GET /api/dns-filter/blocks?mac=…&ip=…` (below).

### Same phone, new address?

A phone that makes up a new MAC address now and then (the "randomised" or "private"
Wi-Fi address) turns up as a new device each time, with the name it always had, and
the old record sits there. When two or more records with a made-up MAC share a name
and none of them are online together, the **Same phone, new address?** card on
Activity offers them as one:

- **Combine into one** is the ordinary combining above: the older records become
  network cards of the one seen most recently, so the device list shows one device
  with its traffic added up, and **Separate** undoes it.
- **Not the same** stops offering that group. If another record with the name turns
  up later, the bigger group is offered afresh.
- **It only suggests.** Nothing is combined until you say so. Names every phone has
  by default (`iPhone`, `Android`, `Pixel`…) are never matched, a group of more
  than eight is taken for a generic name, two records online at once are two
  devices, and a record with a real MAC address is left alone (a machine with a
  card on each network is the job of Network cards, above).
- The name is the one you gave the device, else its own, else what it announced,
  compared without capitals and without `.local`.

It can be switched off with **Same phone, new address?** under Settings → Scanning, beside the randomised-MAC switch
(on by default), or `POST /api/settings/same-device-hints`.

## Limitations to be aware of

- ARP only sees the L2 segment the server sits on, so scanning a VLAN needs an
  interface on it, listed in `Subnets`. A network the server isn't on can be read
  from the gateway instead, which lists the devices it holds there: see
  [Network gear](#network-gear-the-map-wi-fi-quality-and-health-from-the-gear-itself),
  *Devices on other networks*. The dashboard's network switcher shows each
  configured network separately.
- Hostnames come from reverse DNS first, then a NetBIOS query (UDP 137) as a
  fallback - this names many Windows PCs, NAS boxes, and printers that have no
  DNS record. Devices that answer neither may still name themselves over mDNS
  (below). Anything left still shows "-"; name those by hand, and the name
  sticks to the MAC.
- **mDNS listening** (on by default; switch it in the Settings tab or with
  `Bamf:MdnsListen`) joins the multicast group on each local network and reads
  the announcements devices make about themselves - Apple TVs, Chromecasts,
  Sonos speakers, printers, HomeKit and Matter gear. BAMF never sends an mDNS
  query: the only packet this causes is the kernel's own multicast membership
  report, which any listener has to make. A name learned this way is shown only
  when the device has no DNS or NetBIOS name, and the announced services refine
  the device guess. Because BAMF only listens, coverage grows with time - a
  device is named when it next announces itself or answers someone else's
  query, not on the first scan. Port 5353 is shared with the operating system's
  own responder; if it can't be shared, the Settings tab says so and everything
  else carries on.
- Phones with MAC randomization appear as new "(randomized MAC)" hosts each
  time they rejoin. With auto-ignore enabled (default; toggle under
  **Settings → Scanning** or via `AutoIgnoreRandomizedMacs`), these are auto-filed
  under the Ignored tab and never alert. You can also manually
  Ignore/Unignore any host from the dashboard.
- In ping-sweep mode, hosts that neither answer ping nor talk on the network
  during a cycle may briefly show offline even if powered on. Enable
  `ActiveArpScan` + install Npcap to catch these.
