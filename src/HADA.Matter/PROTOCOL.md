# The bridge's protocol

The Matter engine (`src/HADA.Engine.Matter`) runs the bridge (`bridge.mjs`) as a process of its own and talks to it
over its standard input and output, in both directions one JSON object per line, UTF-8. What each message is, its
`type` says. The bridge handles the messages one after another and ends when its standard input does.

The bridge knows nothing of HADA's entities. It is told devices: an id, a kind, a name and a state.

## To the bridge

| `type` | With | What it does |
|---|---|---|
| `start` | `name`, `serialNumber`, `uniqueId`, `port`, `networkInterface`, `passcode`, `discriminator`, `softwareVersion`, `softwareVersionString`, `storage`, `entities` | The first message, sent once. `storage` is what the last `storage` message said, if there was one. |
| `entity` | `entity`: `id`, `kind`, `name`, `uniqueId`, `state`, `reachable`, `own` | Adds a device, or changes the one with that id. |
| `remove` | `id` | Takes a device away. Its device of its own only goes until it is given again, as it was. |
| `state` | `id`, `state`, `reachable` | Either may be left out, which leaves it as it is. |
| `press` | `id` | A device of the kind `press` was pressed. |
| `openPairing`, `closePairing` | `id` | Lets the computer be added to an app for 15 minutes, or ends that. It never does by itself. With an `id`, that entity's device of its own instead. |
| `removeFabric` | `index`, `id` | Takes the computer, or with an `id` that device of its own, out of an app. |
| `reset` | | Takes the computer and its devices of their own out of all of them. |

### Devices of their own (prototype)

Every entity is a device on the computer, which is a bridge. With `own`, it is also a device of its own: a Matter node
with nothing but that device on it, for apps that take no bridges (Smart Life and the other Tuya apps) or for whoever
wants only that one entity in an app. It has its own port, codes, pairing window, apps and storage; a command from it
and from the bridge is the same `command`, and a `state` goes to both. The engine does not give `own` yet.

`own` is `port`, `passcode`, `discriminator`, `serialNumber`, `uniqueId`, which stay the same for as long as the device
is to be known again, and `storage`, what its last `storage` message said. An `entity` without `own` for one that had it
takes the device of its own away for good: it leaves its apps, which are told so, and forgets what it remembered.

A `state` has the values that mean something for the kind:

| `kind` | In Matter | `state` |
|---|---|---|
| `outlet` | On/Off Plug-in Unit | `on` |
| `button` | On/Off Plug-in Unit that goes off by itself | |
| `dimmer` | Dimmable Plug-in Unit | `on`, `level` from 0 to 1 |
| `speaker` | Speaker | `on` (not muted), `level` from 0 to 1 |
| `contact` | Contact Sensor | `on` (open) |
| `occupancy` | Occupancy Sensor | `on` (occupied) |
| `temperature` | Temperature Sensor | `value` in °C |
| `humidity` | Humidity Sensor | `value` in % |
| `illuminance` | Light Sensor | `value` in lx |
| `pressure` | Pressure Sensor | `value` in hPa |
| `press` | Generic Switch | |

## From the bridge

| `type` | With | What it says |
|---|---|---|
| `ready` | `qrCode`, `manualCode` | It is up. The codes work only while pairing is open. |
| `status` | `fabrics`: `index`, `vendorId`, `label`; `pairingOpenUntil`; `devices`; `own`: each device of its own by id, with `qrCode`, `manualCode`, `pairingOpenUntil`, `fabrics`, and `failed` (`port_in_use`, `port_denied`, `failed`, or null) | Sent whenever one of them changed. A device of its own that failed has no codes, and the bridge goes on without it. |
| `command` | `id`, and `on` or `level` | A controller asked for this, through the bridge or the device of its own. |
| `storage` | `data`, `id` | What has to be remembered changed: the computer's, or with an `id` that device's of its own. It contains keys: it is to be kept encrypted. |
| `failed` | `code` (`port_in_use`, `port_denied`, `failed`), `text` | It could not start, and ends. |
| `log` | `severity`, `text` | A line for the log. |

## Security

- The bridge listens on the network; the service does not. The installed service, which is SYSTEM, runs it as Local
  Service without privileges and in a job that lets it start nothing (`LocalServiceProcess`).
- Node's permission model lets it read its own folder, and nothing else. It writes no files.
- It can ask the engine for what is in the table above and nothing more. The engine checks every command against what
  is shared at that moment, as it does with commands from anywhere else.
