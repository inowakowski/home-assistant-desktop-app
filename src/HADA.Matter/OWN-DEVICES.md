# Devices of their own (design, with a prototype in the bridge)

The computer is a Matter bridge: one node, an Aggregator, and every shared entity a device on it. Apps that take
bridges (Google Home, Apple Home, Alexa, SmartThings, Home Assistant) see each entity. Smart Life and the other Tuya
apps take no bridges (matter.js, `docs/KNOWN_ISSUES.md`: *Tuya: Bridges are not supported!*): they add the computer,
show catalogue names and get no state. And with a bridge, every app gets every shared entity; someone who wants one
plug in their partner's Apple Home, or a single switch in an app, cannot have just that.

A **device of its own** is an entity on a Matter node of its own, with nothing else on it: a root endpoint and
endpoint 1, the device. That is what an ordinary plug is, so any app takes it, including those that take no bridges.
The entity stays on the bridge as well; the two are the same entity, and a command from either is one `command`.

## What the prototype does (this PR)

- `bridge.mjs` runs one more `ServerNode` for every entity whose `entity` message has `own`: its own port, passcode,
  discriminator, serial number, unique id and storage (PROTOCOL.md, "Devices of their own"). Pairing, the apps it is
  in and their removal are per node (`openPairing`/`closePairing`/`removeFabric` with an `id`).
- Its status is in `status.own[id]`: codes, pairing window, apps, and `failed` when its port is taken. A device that
  cannot start leaves the bridge as it is.
- `storage.mjs` keeps what each node remembers apart, by the namespace matter.js opens it with (the node's id).
- `devices.mjs` makes each kind without the bridged-device cluster; the bridge adds it to its own devices.
- The engine (C#) does not give `own` yet. It only takes care that a `storage` with an `id` is not taken for the
  computer's.
- `test/own-device.test.mjs`, with matter.js' controller: pairing of the device alone while the computer stays closed,
  a single On/Off Plug-in Unit (0x010A) on endpoint 1 and no bridge, commands and states both ways, `reachable`, a
  restart that keeps its app, a second app and the removal of one, a port that is taken, taking it away for good.
- `tools/try-own-device.mjs` tries one with a real app before HADA can share one (see the end).

## What each app does with it

| App | Device of its own | Notes |
|---|---|---|
| Smart Life / Tuya | Expected for plugs and lights | matter.js lists On/Off Plug-in Unit, On/Off, Dimmable and Color Temperature Light as working; sensors unknown; Speaker, bridges and composed devices not. Smart Life added the bridge (vendor 0xFFF1) in the user's test, so it takes uncertified devices. Not tried. |
| Google Home | Expected | Same vendor and product as the computer (0xFFF1/0x8000), so the Developer Console project made for the computer covers it. Not tried. |
| Apple Home | Expected | Asks to confirm an uncertified accessory; ignores names when pairing (matter.js known issue). Not tried. |
| SmartThings | Expected | Not tried. |
| Home Assistant | Expected | Not tried. |
| Alexa | **No**, unless on port 5540 | Alexa finds Matter devices on port 5540 only, so one device per computer. It takes bridges, so the bridge, which has 5540, is the way to Alexa. |

Several nodes on one computer, each on its own port, is what Matterbridge's "childbridge" and "server" modes do with
these apps; only Alexa is known not to take it.

## The rest of HADA (not in this PR)

- **Settings** (`MatterOptions`, `MatterSettings` over IPC): a list of entity ids that are also devices of their own.
  They must be shared at all; the kinds the window offers for it are those an app can show alone (all but `press`
  makes sense; for Smart Life, plugs: `outlet`, `button`, maybe `dimmer`).
- **State** (`MatterState`): per device of its own the port, passcode, discriminator, serial number, unique id and
  storage, plus when its entity was last seen, as for known devices: an entity that is late keeps its device, one not
  seen for 30 days and one taken off the list goes. Taken off the list = `entity` without `own`: it leaves its apps.
- **Ports**: the computer's port + 1, + 2, …, given once and kept, so that a device does not move when another goes.
  A port that is taken shows as an issue of that device, not of Matter.
- **Engine** (`MatterEngine`): `Describe` adds `own`; `storage` with an `id` goes into that device's state;
  `status.own` into `MatterEngineStatus` (codes, pairing, apps, failure per device); `OpenPairingAsync`,
  `ClosePairingAsync`, `RemoveAppAsync` take an entity id.
- **IPC** (`ControlContracts`): `MatterStatus` gets the devices of their own, their codes only for administrators as
  the computer's are; `RunMatterActionAsync` an entity id.
- **Window** (Matter page): a list "Devices of their own" with an entity picker, and per device its own "Add to an
  app" with its QR code and manual code, its apps and their removal. One code per device to scan: that is the price.
- **Docs** (`matter.md`, `matter.pl.md`): Smart Life through devices of their own; Alexa through the bridge only.
- **Installer**: nothing. The firewall rule in `Package.wxs` is for `HADA.Matter.exe`, UDP, every port, private and
  domain networks, local subnet: it covers 5541 and on. The portable copy gets Windows' prompt once per program, as
  now. Linux and macOS have no rule of HADA's.
- **Local Service**: nothing. The nodes are in the same process; ports above 1024 need no privilege; the job that lets
  the bridge start nothing is unchanged.

## Trade-offs

- **A code to scan for every device**, and a pairing window for each. Fine for a few, tiresome for many: a limit (say
  10) keeps mDNS traffic and the window short.
- **The same entity twice** in an app that has the bridge and the device of its own. The window should say so.
- **Alexa**: not through devices of their own, since only 5540 counts. Giving 5540 to a device of its own would take
  the bridge off it.
- **Names**: an app that shows catalogue names for bridged devices may show the node's name for a device of its own
  (`nodeLabel` is the entity's name); Apple ignores both.
- **Before shipping**: matter.js resets a node that is in no app any more (`CommissioningServer` → `ServerNode.erase`).
  The bridge's listeners on its devices do not survive that, so after the last app is removed (by HADA or by the app),
  the next app it is added to gets no commands through until the bridge starts again. This is in the released bridge
  too; a device of its own, in one app as a rule, would meet it more often. To be fixed first, separately.

## Decisions for the user

1. Whether to build it at all, after the try with Smart Life below.
2. The entity stays on the bridge as well (this prototype), or leaves it when it is a device of its own.
3. Which kinds can be devices of their own; whether `dimmer` is a Dimmable Light (which Tuya is known to take) rather
   than a Dimmable Plug-in Unit (unknown) when it is one of its own.
4. A limit on how many, and whether the window warns that an app with the bridge shows the entity twice.
5. Whether to offer 5540 to a single device of its own, for Alexa, with the bridge off.

## Trying it with a real app

On a computer with Node.js, in `src/HADA.Matter`:

```
npm ci
npm run build
node tools/try-own-device.mjs
```

It shows an 11-digit code for 15 minutes (`p` opens it again); add a Matter device in the app with it. Enter switches
the plug from the computer, and what the app switches is printed. `--kind dimmer`, `--kind contact` and the other
kinds try those; `--forget` starts anew once the device was removed from the app. It runs the built bridge with
Node.js itself, not `HADA.Matter.exe`, so the firewall asks about (or already allows) `node.exe`, on the network
profile it is on; a network marked public is closed unless that was allowed for public networks.

What to look for in Smart Life: that it is added at all, under what name, whether switching in the app prints
`The app asks for …`, whether Enter changes it in the app, and whether it is still there after the tool is restarted.
