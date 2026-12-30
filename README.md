# BAMF — Basic ARP Monitoring Framework

**Know every device on your network, and know the moment a new one appears.**

https://github.com/user-attachments/assets/53f13791-953f-4041-a6c9-354da0ea6603

BAMF watches your LAN at layer 2. It discovers every device via ARP — including
the ones that ignore ping — remembers each MAC it has ever seen, and tells you
when something new turns up or something you care about drops off. It runs as a
Windows Service, a systemd unit or a launchd job on a Mac, keeps everything in a single SQLite file, and
serves a dashboard on port 8840.

[![Latest release](https://img.shields.io/github/v/release/rhc52980/BAMF_Network_Monitor)](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/rhc52980/BAMF_Network_Monitor/total)](https://github.com/rhc52980/BAMF_Network_Monitor/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![Platforms](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-lightgrey)

Every release's notes are in one searchable file: [CHANGELOG.md](CHANGELOG.md).

![The BAMF dashboard: every device on two networks, with vendor, device guess, 24-hour history and latency, a row of device-type filters, a v6 chip on devices with IPv6 addresses, and a New tab counting recent arrivals. In the header, a Scan button beside the countdown to the next scan, a Tools tab beside Activity, and Pause alerts, Views, More and Settings buttons, with Select beside the filters](docs/dashboard.png)

<sub>Sample data — a demo database, not a real network.</sub>

## Quick start

**Windows:** download `BAMF-*-win-x64.zip` from the
[latest release](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest),
extract it and run `BAMF.exe`. The file isn't code-signed, so Windows may warn
about an unknown publisher: choose **More info, then Run anyway**.

**Linux (x86-64):** download `BAMF-*-linux-x64.tar.gz` from the same page, then
`tar xzf BAMF-*-linux-x64.tar.gz && cd BAMF-*-linux-x64 && ./BAMF`.

**Raspberry Pi and other 64-bit ARM boards:** download `BAMF-*-linux-arm64.tar.gz` and run it the same
way. It needs a 64-bit operating system (a 32-bit Raspberry Pi OS won't run it) and `libpcap0.8` for the
traffic monitor. The Docker image below and the installer (`linux/install.sh`, which builds for the machine
it is on) work too.

**Alpine, and OpenWrt on a 64-bit ARM router:** download `BAMF-*-linux-musl-arm64.tar.gz`. These systems use
the musl C library, which the other Linux downloads don't. It needs a few packages (on OpenWrt:
`apk add libstdcpp6 libopenssl3 libpcap1 ca-bundle`) and a place with about 150 MB free to keep it and its
data, which an OpenWrt router's own flash often isn't: use a USB drive, an SD card or an extra partition.
The package has an installer for OpenWrt: `sh install.sh` from the extracted folder sets it all up, as a service
that starts at boot (see the full documentation, *Install on OpenWrt*). So far this one has been run on an
OpenWrt 25.12 virtual machine, not yet on a router.

**macOS (Apple Silicon: M1 and newer):** download `BAMF-*-osx-arm64.tar.gz`, unpack it and run `sudo sh install.sh` from the
extracted folder. It signs the program for your Mac, installs it to `/usr/local/bamf` and runs it as a system service that
starts at boot (see the full documentation, *Install on macOS*). It runs as a service on purpose: macOS hides the other
devices on the network from a program a normal user starts. `sudo sh install.sh --keep-awake` stops the Mac sleeping
while BAMF runs. An Intel Mac isn't covered. So far this one has been tried on one Mac mini.

**Docker** (amd64 and arm64), on the host's network because ARP can't cross
Docker's own:

```bash
docker run -d --name bamf --restart unless-stopped \
  --network host --cap-add NET_RAW --cap-add NET_ADMIN \
  -v bamf-data:/data \
  -e Bamf__Subnets__0=192.168.1.0/24 \
  ghcr.io/rhc52980/bamf:latest
```

Then open `http://localhost:8840`. On first start BAMF asks which of your
networks to watch and for a password. More ways to install, including the
Home Assistant add-on, are under [Install](#install).

---

## Why it exists

Most tools in this space are Docker- and Linux-first. BAMF runs **natively on
Windows** as a proper service — no container, no VM, no Linux box — while
working just as well in a Debian LXC on Proxmox. Same codebase, same database
format, same dashboard on both.

It also stays out of your business: **no cloud, no account, no telemetry**. The
dashboard has no external dependencies at all — fonts are served locally, there
are no CDN scripts and no analytics. The only connections BAMF makes are
scanning your own subnets, an optional one-time vendor-list download, an
optional daily update check you have to switch on, your own webhook, and
whatever else you switch on yourself, each listed in the full documentation:
a Firewalla firewall, for one, is read through Firewalla's own cloud service.

## What it does

**Discovery**
- ARP-based scanning that finds devices whose firewalls drop ICMP
- Optional raw ARP mode (Npcap/libpcap) with automatic fallback to a sweep
- Multiple subnets at once, scanning each from the right interface
- Hostnames via reverse DNS, then NetBIOS — which names most Windows PCs, NAS
  boxes and printers that have no DNS record
- mDNS listening for the rest — Apple TVs, Chromecasts, Sonos, HomeKit gear and
  printers announce their own names and services, and BAMF reads what they
  volunteer without ever sending a query
- Vendor names from the full IEEE OUI registry

**Knowing what things are**
- Automatic device guesses from vendor and hostname — "Google/Nest device",
  "Printer", "iPhone" — costing nothing and sending nothing
- On-demand **Identify**: one ICMP echo for the TTL plus a probe of eleven
  telling ports, producing guesses that name their own evidence, like
  `Windows (TTL 128, SMB)`
- Custom names and free-text notes, bound to the MAC so they survive IP changes

**Traffic**
- Real bytes per device from a managed switch's port counters (SNMP) or a UniFi
  controller, using the switch ports you've already recorded. No mirror port
  needed
- Top talkers, a week of traffic per device, and the busiest devices in the
  scheduled report

**Alerting**
- Discord webhooks with rich embeds — amber for a new unknown device, red when
  a watched device goes offline, green when it returns with how long it was down
- Self-hosted push too: ntfy and Gotify, each in the format it expects, plus
  Slack, Telegram, email and a generic JSON body for anything else
- Set it up by pasting a URL into the dashboard; no config file, no restart
- Star only the devices you actually care about
- More than one destination: your phone and Discord both, or security alerts
  to one place and comings and goings to another
- Snooze one device's alerts for a while when you're rebooting it; if it hasn't
  come back when the snooze ends, you're told
- Auto-ignore phones using MAC randomisation, so they don't cry wolf

**Investigating**
- Per-host and network-wide port scanning, always on demand, never automatic
- Wildcard targets: `*.245` checks that address on every network,
  `192.168.2.*` walks a subnet
- Per-device links, so a device's IP opens its actual admin UI —
  `8006` for Proxmox, `https://{ip}:8443`, whatever it happens to be
- Session history per device, a 24-hour sparkline, and a network-wide activity feed
- Address history per device — every IP it has held and when it moved, for
  chasing DHCP squabbles and pool exhaustion
- Devices on several addresses at once, like a router on every network, keep
  them all: a **+N** chip beside the IP lists them, and the device shows on each
  network it's on
- A map of each network, with the gateway and BAMF's own machine marked, and
  honest about its limits: it shows who is present, and draws cabling only where
  you've recorded your switches and which port each device is on
- A **whole network** view that draws every network as one diagram, by the
  cabling you recorded, with each device tagged by its network's colour
- A **floor plan** per floor, with each device pinned where it actually sits,
  coloured by whether it's online

**Watching for trouble**
- An ARP watch for IP conflicts and anything claiming to be your gateway
- A hygiene card for risky open ports, plain-HTTP settings pages, UPnP and expiring HTTPS certificates
- An optional daily check, off by default, of whether your home's public address
  has been seen scanning the internet
- What changed this week, when each device is usually home, and IPv6 addresses beside the IPv4 ones

**Operating it**
- Version and build date in the header, the log and the API, so "which build is
  this?" is always answerable
- Runs as a Windows service, a systemd service, a launchd job on a Mac, a Docker container or a Home Assistant add-on
- One script installs *and* updates, preserving your config and database
- Scheduled nightly backups keeping 30 snapshots, safe to sync to cloud storage
- A short setup on first start: which networks to watch, and a password
- A sign-in page and a password set in Settings, with a second view-only password
  for a wall display or the rest of the house, a lockout for guessing, and
  optional HTTPS
- 44 themes (and a couple more, if you know how to ask, or drop your own in), grouped into colours, animated and holidays, a mobile card layout, and a
  comic-book splat when you switch them

**For scripts and AI agents**
- `GET /api/hosts.txt` returns the whole device table as plain text — no JSON,
  no markup, sorted so two fetches diff cleanly
- Every route that changes anything is a POST or DELETE, so a consumer limited
  to that one GET is inherently read-only

### See how it's laid out

![The Map's whole-network view: two networks in one diagram, each device tagged with its network's colour. The home router is at the top with a device on its own port. A 16-port switch on the router's port 1 has its devices in port order with each port's location, including BAMF itself on port 3 and a Proxmox host whose virtual switch holds a VM from the other network. The Hallway access point broadcasts a Home and a Guest SSID, each with its devices joined by lightning bolts. An office switch is chained further along, and the second network's gateway sits beside the first network's box of devices](docs/map.png)

The **Map** draws each network as a diagram: your router at the top with its own
ports, your switches and access points under it, each one's devices in port
order with where the cable goes (`6 · Living Room`), and an icon for each kind
of device. **Whole network** puts every network in one diagram, drawn by the
cabling, with each device tagged in its network's colour. Cabling isn't
something ARP can see, so BAMF doesn't guess it. Record your switches under
**Settings → Your network**, or just drag a device onto a switch on the map, and
the map draws it as a cable, or as a lightning bolt for a device on a
wireless SSID. Anything you haven't recorded, like the two devices in the box
above, waits in an "On this network" box. Drag anything to arrange it
the way your house is laid out; it's saved, so it looks the same on every
screen. It works with any switch, including unmanaged ones.

### See where things are

![The Floor plan tab: a drawing of a home with Living room, Kitchen, Office, Hall, Garage and Server closet, and a pin on each device where it sits. Green pins for devices that are online, red for the garage camera and the workshop Pi that are off, each labelled with its name. Above the plan, a tab for the floor with a count of what's off, a button to add another floor, a filter for which devices to show, and a button to place devices](docs/floor-plan.png)

The **Floor plan** tab puts each device on a picture of your home, so an
offline camera is a grey pin by the back door rather than an address you have
to place. Upload a plan per floor — a photo of a sketch does — then pick a
device and click where it goes. Pins follow whether each device is online, and
clicking one opens it.

![The drawing board: a plan of a home on a grid, its walls drawn to scale with their lengths beside them, doors shown with the arc they swing through, windows as blue lines in the wall, and Kitchen, Living room and Office named. Along the top are the Wall, Room, Door, Window, Label, Erase and Undo tools, the scale set to one square per foot, and Cancel and Save plan. A box under the last wall holds its length, ready to be typed over](docs/plan-draw.png)

No plan of your home? **✎ Draw a plan** gives you walls that straighten
themselves and snap together, measured against a scale you set, with doors,
windows and room names. Type an exact length for a wall and it takes it.

![The Internet card on Activity: a green dot and “The internet is up” with the round trip to 8.8.8.8, a bar for every few minutes of the last day with two red marks where it dropped and shorter amber ones where it was slow, and the log underneath — each outage and slow spell with the time it started, the time it ended and how many minutes it lasted, one noting the router was down too and the slow one its worst reading, 240 ms. Under it, the Speed section with a Run now button: 346 Mbps down, 33.1 up and 10 ms from this morning's test, what's usual, and a month of tests as a bar per day, one of them a slow morning and one a red mark where a test failed](docs/internet.png)

Switch on **Watch the internet connection** and BAMF pings your router and one
address out on the internet every minute, so it can tell you when the line
dropped, for how long, and whether the fault was inside the house or out. It
also says when the line is **up but slow**: when the ping takes several times
longer than usual for five readings running, and again when it's back to
normal. It's off until you ask for it, because that outside ping is the one
thing BAMF sends on a timer.

The same card has a **speed test**: download, upload and ping, timed from the
machine BAMF runs on against Cloudflare's speed test, so it measures the line
rather than your Wi-Fi. Press **Run now**, or have it test every morning or
every six hours and chart the last month; a test well under your usual is an
alert. Each test is capped at about 125 MB, and it's off until you ask for it.

![Three cards from the Activity tab. Network score: 59, needs attention, with the reasons listed and the points each takes off, such as four unknown devices online, two internet outages this week and a watched device down. Unusual: watching 18 devices for what isn't normal for them, one still learning, and workshop-pi has been off for 9 hours 14 minutes; it's almost always on, and in the last 28 days it was never off for more than 4 minutes, with a Show in 3D link after it and a That's normal button beside it. What changed, for this week: one device arrived, sonos-kitchen, two days ago, and three left nine hours ago, an unnamed device, garage-cam and workshop-pi](docs/activity.png)

The rest of **Activity** keeps count. The **Network score** is one number for
the network, 0 to 100, with the reasons it isn't 100 listed under it, biggest
first. **Unusual** says when a device does
something that isn't normal for it, learned from its own history: off far
longer than it ever is, on at an hour it never is, or much slower than usual.
**Service watch** checks the things on your devices, not just the devices: a
web page or a port you pick, such as Home Assistant, Plex or a NAS sign-in,
every minute, with the last 24 hours drawn as a strip, an uptime and how fast
it answers. BAMF suggests the ones it already knows are listening, an alert
goes out when one fails twice running and when it's back, and it can call a
service slow above a limit you set. **Watchlists** tell you when a device looks up a
name you picked, or finish a secure connection to it, from your router's logs (a lookup
is not a connection, and each says which it was), off by default. **Firewall events** can take your OPNsense or pfSense filter log over syslog and keep what it blocked for each device, from the senders you list only, off by default. **What changed** lists the devices that arrived and the ones that left, today,
this week or this month. **Settings changes** lists every change made in
Settings, with which password and from where; only the name of each setting is
kept, never what it was set to. Beside them are the alerts BAMF raised, the
busiest devices (with the traffic monitor on) and network hygiene (open ports,
UPnP, certificates about to run out).

![The Service watch card from the Activity tab: four of five services up. Home Assistant on homeassistant (http, port 8123) at 100 percent and 17 ms, Pi-hole admin on pihole (http, port 80, path /admin) at 99.7 percent and 12 ms with a note that it was down 4 minutes earlier, NAS sign-in on nas (https, port 5001) at 100 percent and 84 ms, Proxmox on proxmox (https, port 8006) at 100 percent and 20 ms, and Printer queue on brother-mfc (port 9100) at 97.4 percent with a red no answer, a line saying it has been down 25 minutes and that nothing is listening on port 9100. Under each name is a strip of 48 half-hour bars for the last 24 hours, green for up, red where checks failed, and amber for the NAS's slow spell, with Alert after 2 failed checks in a row and an Add a service button below](docs/service-watch.png)

![The Network services card from the Activity tab. Internet address: 203.0.113.42, learned from the speed test three hours ago, the same for 12 days, with a Copy button. Gateway: each network's gateway and how fast it answers. DHCP: the gateway, with 214 offers, and the guest network's access point, each with a Forget button, and under each the offer BAMF's own DHCP check got from it, such as the address it would lease and the gateway, DNS servers, domain, mask and lease it tells a client to use, with a line saying when BAMF last asked and an Ask again button. DNS: the Pi-hole with 14 devices and 48,213 queries and the gateway, each with a Forget button, and the guest network's two public resolvers marked as handed out by DHCP and not heard answering yet. IPv6 routers: the gateway and the guest network's access point, each with its MAC, how many router advertisements it has sent and when, and a Forget button. UPnP: the gateway answers it. mDNS: seven devices announce themselves. On your devices: each service found and the devices that offer it, such as web pages, SSH, AirPlay, file sharing and HomeKit. Below, a line and BAMF's own connections in three groups, each with a green dot: the traffic monitor, mDNS listener and IPv6 watch it reads from; the scheduled report and nightly backup it sends; and the internet watch, speed test and GreyNoise check it calls out to. What isn't set up is a line of links under each group.](docs/services.png)

**Network services** is where to look for what is providing a service on your
network. It shows your public address (learned from the speed test or the daily
GreyNoise check, with where it came from and when it last changed), each
network's gateway, the DHCP and DNS servers the traffic monitor has heard, a
router that answers UPnP, how many devices announce themselves over mDNS, and
which devices offer which service, found from open ports and mDNS: web pages,
SSH, file sharing, printing, AirPlay and more. Under that, **BAMF's own
connections** says what BAMF reads from, sends to and calls out to, and whether
each is working: a router import, MQTT, the nightly backup, the speed test and
the rest. Anything not set up is a line of links to its Settings.

![The Tools tab with a trace route to 8.8.8.8 run: a target box and a Why is it slow? button, quick targets for the router, DNS server and internet, buttons for Ping, Trace route, Path ping, DNS lookup, HTTP check and Port check, and a table of seven hops, each with its name, address and a time bar. Hop 4's bar is amber at 38 ms against 9 ms before it, and a line under the table says the time jumps there, the first step past your own network: your provider or the line to them. Copy and Run again below, and the last run listed under Recent](docs/tools.png)

The **Tools** tab is for when something is flaky and the question is "can BAMF
reach it, and by what path?". Pick a device or type an address, then press a
tool: **Ping** runs live with a line of the last minute, the average, loss and
jitter; **Trace route** and **Path ping** are hop tables that say where the
time jumps and whether loss is real; **DNS lookup** asks your own resolver and,
for a name you type, Cloudflare and Google, and compares; **HTTP check** times
each step of a web request and reads the certificate; **Port check** shows
which ports answer. Everything runs from the machine BAMF is on.

![The Tools tab after pressing Why is it slow?: four checks in order, your router at 1 ms, your DNS server answering in 11 ms, the internet at 212 ms marked slow and a web name resolving in 14 ms, and an amber line saying the internet takes 212 ms while your router answers fast, so the delay is beyond the router: the line, the modem or your provider](docs/tools-why.png)

**Why is it slow?** needs no target. It checks your router, your DNS server,
the internet and a web name in turn and says in a sentence where it breaks.

### See it in 3D

The **3D** tab draws the same network as a place you can look around: one glowing platform per network, your gateway at the middle of each, and every
device standing on it as a model of what it is, forty-six in all, from routers, switches, NASes and Raspberry Pis to streaming boxes, soundbars,
doorbells, thermostats, robot vacuums, fridges, game consoles, VR headsets and cars. BAMF picks one from what the device says about itself (its name,
vendor and type), not just its icon on the Map, so a Roku is a streamer and a Nest Hub is a display. Green ones are online, amber haven't been
approved yet, grey are off, and a device doing something unusual gets a purple beacon you can see from across the room. Lines carry little pulses of
traffic, busier for the devices using the most. Drag to turn it, scroll to zoom, W A S D or the arrow keys to glide, tick **Move freely** to slide across it instead of turning it about its middle, and click a device for its details, with a
**History** button that takes you to its row on the Devices tab. **Stacked** puts the networks on top of each other as floors, and **Full screen**
gives it the whole display.

![The 3D tab: a night sky over a neon floor grid with a glowing globe for the internet at the top, ringed by small glowing satellites, one of them magenta and marked as new, each joined by faint beams to the devices that talk to it. Two circular platforms below are joined to the globe by curved lines of light with small pulses of traffic, the larger for the main network and the smaller for a guest network. Each device stands on its platform as a model of what it is, with its name floating beside it. One is purple with a beam of light above it and a label marked unusual, and the printer's name says its service is down. At the top left is a search box with chips for Offline, Not approved, Unusual, Service down, Watched and Slow, and under it a Needs attention list that says garage-cam is down, that a printer's service is down, that workshop-pi has been off for 9 hours, and that three devices are online and not approved. A panel in the top right holds Side by side, Stacked, Your house, Move freely, Slow turn, Names, Traffic, More to see, Replay, Today's briefing, Walk around, Reset view and Full screen. Under the key at the bottom left a line says the sky is overcast with the network score, and faint rain falls](docs/3d.webp)

![One device picked in the 3D tab: the camera has flown in over the main network's platform to a purple Raspberry Pi with a beam above it, and a card at the right gives its address, network, vendor, kind, status Unusual, whether it is approved, a purple note that it has been off for 9 hours when it is almost always on, a History button, and a row of action buttons: Open page, Ping, Trace, Mark unknown, Watch, Snooze, Wake and Copy IP. The search box and the Needs attention list stay at the left](docs/3d-device.webp)

It costs nothing until you use it: the 3D library and models are only fetched the first time you open the tab, and they come from BAMF itself, so it
works offline. It stops drawing when you leave the tab, turns off the slow spin and the pulses if your system asks for reduced motion, drops to a
lighter look above 150 devices, and says so in plain words if your browser has no WebGL (the Map and Devices tabs show the same network without it).
![Your house in the 3D tab: a drawn floor plan stood up as glowing walls with four rooms, Living room, Kitchen, Study and Bedroom, labelled Ground floor, seen from above and in front. Thirteen devices stand in the rooms where they were placed, each with its name: the TV and a laptop in the living room, a speaker, a thermostat and a Home Assistant box in the kitchen, a NAS, a desktop, a printer and a Proxmox server in the study, and a purple Raspberry Pi marked unusual with a large ripple in the bedroom. The printer's name says its service is down](docs/house.webp)

![The printer picked in the house: the camera has flown in over the study, close to the printer and its neighbours, with a card at the right giving its address, network, vendor, kind, status Online and answer time, and a red line saying its Printer queue service is down, with 97.4 percent uptime, above a History button and the action buttons Open page, Ping, Trace, Mark unknown, Watch, Snooze and Copy IP. A red service tower stands beside the printer, and the search box and Needs attention list are at the left](docs/house-device.webp)

The box at the top left finds a device by words and narrows to offline, unapproved, unusual or service-down ones. Under it a **Needs attention** list
says what is wrong now, one click away, and a device's card has the actions the Devices tab has: ping, trace, mark known, watch, snooze, wake, open its
page and copy its address. Where you have recorded which switch or access point a device is on, its line goes there, and a switch says how many devices
are behind it. **Place devices** in the house puts a device on a plan by clicking the floor, and `#3d/12` in the address flies straight to a device.

More can be switched on under **More to see**: **Your house** stands the floor plans you drew up as glowing walls with each device in the room you
placed it in; a tower beside a device for each service the service watch checks on it; devices that are slow to answer riding higher and flickering;
every outside network devices talk to as a satellite round the internet, magenta when it's new; red rays from a device that is scanning; **Replay**, which
plays the last day, 3, 7 or 30 days back, with marks along its slider for outages and arrivals; **Walk around** at ground level; a headset mode where the
browser offers one; and an optional quiet hum and soft blips. Each has its own switch.

Five newer things are there as well. A **usage skyline** stands a tower beside each device for what it has moved in about 2 hours, 24 hours or 7 days, cyan
for what it took in and magenta for what it sent out:

![The usage skyline in the 3D tab: beside each device on the main platform stands a glowing tower, cyan for data taken in and magenta for data sent out, with the total above the biggest ones: 49 GB for the NAS, 25 GB for the gateway, 22 GB for the living room TV and 10 GB for the study desktop. A Usage skyline panel at the bottom right has a menu set to 24 hours, lists those five devices with their totals and says 127 GB in all](docs/3d-usage.webp)

The **exposure** layer rings the devices with something worth a look and says what in a badge: Telnet, FTP, VNC or Remote Desktop open, a certificate that has
expired or is about to, or a router that answers UPnP. It marks the gateway and the DHCP and DNS servers by their jobs, and dims everything with nothing to flag:

![The exposure layer in the 3D tab with the camera flown in over the main platform to a garage camera, ringed in red with a Telnet open badge under it. Other devices carry badges too: a red Remote Desktop open on the study desktop, a red UPnP and DHCP and DNS badges on the gateway, an amber certificate soon and a red certificate expired. Devices with nothing to flag are dimmed. The sky is stormy, as the line under the key says. A card at the right gives the camera's address, network, vendor and status, and the line Exposure: Telnet is open, port 23, with a What if it dies button](docs/3d-exposure.webp)

**What if it dies?**, on any device's card, shows what would stop if it did, and changes nothing. A switch takes down what is plugged into it, and the gateway
leaves its whole network without the internet:

![What if it dies in the 3D tab: a banner at the top says that if switch-poe-8 died, 4 devices would lose the network, 4 watched services would go down, such as NAS sign-in on nas, and 2 watched devices would show offline and alert. On the main platform the switch glows bright red and the devices that depend on it are dark red while the rest stay green, and the guest network's platform is untouched. The banner has an End simulation button](docs/3d-outage.webp)

**Today's briefing** flies the camera through what has happened in the last day, worst first, with a caption at each stop. **Weather** lets the sky follow the
network score, from clear to a storm with lightning and a flash when an alert arrives, and unticking it gives the plain night sky.

The same scene, with the camera on its own, is [the grid screen saver](#the-grid-for-the-wall).


### Tune it without touching the server

![The Settings tab: a Find a setting box and a list of sections down the side (Scanning, Internet, Security, Alerts, Your network, Appearance and System) with Scanning open: the default scan interval, probe concurrency, offline after missed scans and mDNS listening, a DHCP check card with how often to ask each network for DHCP offers (every day) and an Ask now button, each network with an on/off switch and its own interval, Reset to file defaults and Save, then the switches that apply at once: active ARP, randomised MACs, latency and an alert when a watched device is slow to answer, IPv6 neighbours, the traffic monitor and the daily port watch](docs/settings.png)

Scan cadence, probe concurrency and history retention are editable from the
dashboard and applied on the next scan — no restart, no editing a file over SSH.
Each network can run on **its own interval**, so a busy server VLAN and a mostly
idle guest network no longer have to share one. A device is only judged offline
by a scan that actually covered its network, so differing intervals don't
produce false down-alerts. The header counts down to whichever network is due
next and names it; each network tab shows its own figure, and the Settings
table reads `every 90s · next in 62s` per network.

Every setting lives on this one tab — the instant toggles for active ARP,
randomised-MAC filtering and update checks, and the notification webhook, all
sit below the scan settings rather than scattered across the header and a menu.

Which networks BAMF may touch stays in `appsettings.json`, shown read-only here
on purpose: it is the boundary the wildcard port-scan guard relies on.

### Dress it up

Forty-four themes, from plain colour schemes to whole scenes behind the page.
The animated ones aren't just wallpaper: they answer the network, so a scan,
a new device or one dropping off shows up in the scene. A few of them:

<table>
<tr>
<td width="50%" valign="top"><img src="docs/theme-rgb.png" alt="The RGB theme: the device list on near-black, a rainbow frame round the whole window, rainbow borders round the four stats cards with the numbers in rainbow, rainbow edges along the top of the hosts strip and the table, and a lit floor grid glowing through behind the rows"><br><b>RGB</b>: every light on. A scan runs the rig flat out, and the frame breathes red while a watched device is down.</td>
<td width="50%" valign="top"><img src="docs/theme-powerplant.png" alt="The Power Plant theme: two hyperbolic cooling towers, a stack and lattice pylons seen through the window band under the header, the frequency meter in the header reading 59.78 Hz, and along the bottom the control desk with a load gauge, an output gauge, a breaker for every device and the annunciator tiles"><br><b>Power Plant</b>: a breaker for every device on the busbar, and the grid frequency sags as devices drop off.</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="docs/theme-aquarium.png" alt="The Aquarium theme: the device list under water, with light rays, fish and bubbles, and along the bottom the seabed: an anchor on its chain, a treasure chest open with gold showing, coral and anemones, a crab, a sea star, a sunken pirate ship with its flag and a clam"><br><b>Aquarium</b>: a scan opens the treasure chest, and a device dropping off brings the eel out of the wreck.</td>
<td width="50%" valign="top"><img src="docs/theme-woodlands.png" alt="The Woodlands theme: the device list in a forest at dusk, tall trunks behind the page, songbirds on the vines along the top, an eagles' nest and a great horned owl beside a plastic laundry hamper full of owlets, and ferns and mushrooms along the floor"><br><b>Woodlands</b>: the more of the network is online, the more birds on the vines; a scan sends the flock up.</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="docs/theme-laser.png" alt="The Laser Show theme: the device list in a dark club, cyan and magenta laser fans from the top corners, a green beam sweeping across the page, and droids dug in behind barricades along the floor"><br><b>Laser Show</b>: a scan starts a firefight between the droids along the floor.</td>
<td width="50%" valign="top"><img src="docs/theme-departures.png" alt="The Departures theme: the device list as an airport board at sunset, a split-flap clock in the header, a flight number beside each device, and each status on flap tiles reading ON TIME, BOARDING or CANCELLED"><br><b>Departures</b>: every device is a flight; offline ones are CANCELLED on the flaps.</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="docs/theme-harbour.png" alt="The Harbour theme: the device list over a harbour at dusk, the sun setting behind hills and a lit town under the header with a lighthouse on the breakwater, and along the bottom a quay of stacked shipping containers with lamps, a gantry crane lifting a container off a moored ship, and a marina of sailboats and fishing boats under pier lamps"><br><b>Harbour</b>: every device is a container on the quay, and a new one is lifted ashore by the crane.</td>
<td width="50%" valign="top"><img src="docs/theme-antfarm.png" alt="The Ant Farm theme: the device list in the earth of a glass ant farm with a green frame, grass, a barn, a silo and a windmill on the surface under the header, and along the bottom the nest in pale sand: the queen's chamber, a chamber for each device with eggs or honey, tunnels full of ants, and a store of seeds"><br><b>Ant Farm</b>: every device has a chamber in the nest, and a scan sends the colony running.</td>
</tr>
</table>

In every animated and holiday theme a new device you haven't marked known is an
intruder: a ship with no lights, a beetle, a wolf, a shark, a pirate airship, an
Agent, a bear, a yeti, a fox after the hens, a leak, a seagull after the hot
dogs, a werewolf, a present thief on the naughty list. The scene raises the alarm,
then holds it, tagged, until you say it's known.

Reduced motion holds every scene still, nothing runs in a background tab, and
sound is off unless you ask for it.

### The grid, for the wall

The screen saver can be **the grid**: your network in 3D, as a place at night. Each network is a glowing platform with its gateway at the centre, every
device a hologram of what it is, traffic running along the links and up to the internet, and a camera that drifts over it all, sweeps low among the
devices and flies across them, so nothing sits still long enough to burn in. A scan is a ring of light rolling across each platform. It comes in neon
or terminal green.

![The grid saver in neon: two glowing circular platforms on a neon floor grid under a night sky, the larger with the devices of the main network as green and amber holograms and the gateway at its centre, the smaller with a guest network's, and a curved line of light from each gateway up to a glowing globe for the internet. Corner brackets frame the screen, device names float beside the nearest holograms, and a card in the corner says 16 of 19 online, 4 unknown, and that a watched device is offline](docs/grid.webp)

A new device you haven't marked known is the alarm: the night goes red, the camera swings round to it and circles it, and a reticle locks on, with its
address, vendor and MAC in a callout and **Mark known** and **Dismiss** under it, held until you deal with it.

![The grid saver with a new device: the screen tinted red, the camera close over a platform with a red reticle on one device, a red callout headed TEST, NEW DEVICE giving its address, vendor and MAC and that it is not on the known list, and a Dismiss button under it](docs/grid-alert.webp)

It needs a browser that can draw 3D and falls back to the theme's scenery where it can't; its library and models load only when the saver starts.

Every theme but Dark, Light and High Contrast is a folder you can add or
remove, so the menu offers only the ones you want. See them all in the
[theme gallery](themes/README.md), and pick under **Settings → Appearance →
Themes**. A theme someone shares is a `.zip`: add it there, or drop it into the
themes folder.

## Install

Download a release — **no .NET SDK needed, the runtime is bundled**:

| | |
|---|---|
| **Windows** | [`BAMF-*-win-x64.zip`](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest) |
| **Linux** | [`BAMF-*-linux-x64.tar.gz`](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest) |
| **Raspberry Pi, 64-bit ARM** | [`BAMF-*-linux-arm64.tar.gz`](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest) |
| **Alpine, OpenWrt (64-bit ARM)** | [`BAMF-*-linux-musl-arm64.tar.gz`](https://github.com/rhc52980/BAMF_Network_Monitor/releases/latest) |

Extract, run the binary and open `http://localhost:8840`. On first start the
dashboard asks which networks to watch and for a password; both can be changed
later in Settings. Windows may warn about an unknown publisher, because the
file isn't code-signed: choose **More info, then Run anyway**.

**Docker:** an image for amd64 and arm64 is published to GHCR with every
release. It needs the host's network and two capabilities, so use the command
under [Quick start](#quick-start) or the repo's `docker-compose.yml`. Details are
in the [Docker section](BAMF/README.md#docker) of the full documentation.

**Home Assistant:** add this repository to the Add-on Store and install the
BAMF add-on ([steps](BAMF/README.md#home-assistant-add-on)).

Prefer the installer to manage the service, updates and backups for you? Build
from source instead — `windows\Install-BAMF.bat` or `linux/install.sh`, both of
which install *and* update. That route needs the .NET 10 SDK on the machine
(Linux fetches it for you).

**Full documentation:** [`BAMF/README.md`](BAMF/README.md) ·
**Proxmox / LXC guide:** [`BAMF/linux/README-PROXMOX.md`](BAMF/linux/README-PROXMOX.md)

## What it can't do

ARP is layer 2, so BAMF only sees segments it has an interface on. Devices on
another VLAN are invisible unless the machine has a leg on that network too —
one NIC per subnet you want watched.

It's also a monitor, not a security product. Device identification is a
heuristic, not nmap: no stack fingerprinting, no version detection. It reports
what the evidence suggests and names the evidence, so you can judge it.

## Requirements

- **Windows** Server 2022, or Windows 10/11 · **Linux** Debian 12 / Ubuntu 22.04+, x86-64 for the
  download, and x86-64 or 64-bit ARM (a Raspberry Pi 4 or 5 on a 64-bit OS) for the installer and the Docker image
- Optional, for raw ARP scanning: [Npcap](https://npcap.com) on Windows,
  `libpcap` on Linux — without it BAMF falls back to a sweep
- A network interface on each subnet you want to watch

## Credits

The Halloween theme's headings are set in [Creepster](https://fonts.google.com/specimen/Creepster)
by Font Diner, used unmodified under the
[SIL Open Font License 1.1](https://openfontlicense.org).

The 3D tab and the grid screen saver are drawn with [three.js](https://threejs.org) (MIT). Their 46 device models were all made for BAMF.

## Licence

MIT — see [LICENSE](LICENSE).
