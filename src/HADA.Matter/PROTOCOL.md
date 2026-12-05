# The bridge's protocol

The Matter engine (`src/HADA.Engine.Matter`) runs the bridge (`bridge.mjs`) as a process of its own and talks to it
over its standard input and output, in both directions one JSON object per line, UTF-8. What each message is, its
`type` says. The bridge handles the messages one after another and ends when its standard input does.

The bridge knows nothing of HADA's entities. It is told devices: an id, a kind, a name and a state.

## To the bridge

| `type` | With | What it does |
|---|---|---|
| `start` | `name`, `serialNumber`, `uniqueId`, `port`, `networkInterface`, `passcode`, `discriminator`, `softwareVersion`, `softwareVersionString`, `storage`, `entities` | The first message, sent once. `storage` is what the last `storage` message said, if there was one. |
| `entity` | `entity`: `id`, `kind`, `name`, `uniqueId`, `state`, `reachable` | Adds a device, or changes the one with that id. |
| `remove` | `id` | Takes a device away. |
| `state` | `id`, `state`, `reachable` | Either may be left out, which leaves it as it is. |
| `press` | `id` | A device of the kind `press` was pressed. |
| `openPairing`, `closePairing` | | Lets the computer be added to an app for 15 minutes, or ends that. It never does by itself. |
| `removeFabric` | `index` | Takes the computer out of an app. |
| `reset` | | Takes it out of all of them. |

A `state` has the values that mean something for the kind:

| `kind` | In Matter | `state` |
|---|---|---|
| `outlet` | On/Off Plug-in Unit | `on` |
| `button` | On/Off Plug-in Unit that goes off by itself | |
| `dimmer` | Dimmable Plug-in Unit | `on`, `level` from 0 to 1 |
| `light` | Dimmable Light | `on`, `level` from 0 to 1 |
| `speaker` | Speaker | `on` (not muted), `level` from 0 to 1 |
| `contact` | Contact Sensor | `on` (open) |
| `occupancy` | Occupancy Sensor | `on` (occupied) |
| `temperature` | Temperature Sensor | `value` in °C |
| `humidity` | Humidity Sensor | `value` in % |
| `illuminance` | Light Sensor | `value` in lx |
| `pressure` | Pressure Sensor | `value` in hPa |
| `battery` | Power Source | `value` in %, `charging` |
| `press` | Generic Switch | |

## From the bridge

| `type` | With | What it says |
|---|---|---|
| `ready` | `qrCode`, `manualCode` | It is up. The codes work only while pairing is open. |
| `status` | `fabrics`: `index`, `vendorId`, `label`; `pairingOpenUntil`; `devices` | Sent whenever one of them changed. |
| `command` | `id`, and `on` or `level` | A controller asked for this. |
| `storage` | `data` | What has to be remembered changed. It contains keys: it is to be kept encrypted. |
| `failed` | `code` (`port_in_use`, `port_denied`, `failed`), `text` | It could not start, and ends. |
| `log` | `severity`, `text` | A line for the log. |

## Security

- The bridge listens on the network; the service does not. The installed service, which is SYSTEM, runs it as Local
  Service without privileges and in a job that lets it start nothing (`LocalServiceProcess`).
- Node's permission model lets it read its own folder, and nothing else. It writes no files.
- It can ask the engine for what is in the table above and nothing more. The engine checks every command against what
  is shared at that moment, as it does with commands from anywhere else.
