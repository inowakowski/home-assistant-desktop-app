# Configuration

Settings saved in the window are stored in `%ProgramData%\HADA\settings.json`:

- The folder is accessible only to SYSTEM, administrators and the account running the service.
- Passwords and tokens in the file are additionally encrypted with Windows DPAPI.
- Each section saved from the window (the MQTT servers, Home Assistant, entities, custom sensors and buttons, updates) replaces the same section of `appsettings.json`.
- Your personal settings (start with Windows, language, dashboard address, activity threshold) are not in that file but under `HKCU\Software\HADA`, one set per user.

You can also configure the service without the window, through `appsettings.json` next to `HADA.Service.exe`:

```json
{
  "Mqtt": {
    "Host": "homeassistant.local",
    "Port": 1883,
    "UseTls": false,
    "Username": "hada",
    "DeviceId": "",
    "DeviceName": "",
    "DiscoveryPrefix": "homeassistant",
    "BaseTopic": "hada"
  },
  "HomeAssistant": {
    "BaseUrl": "http://homeassistant.local:8123",
    "DeviceId": "",
    "DeviceName": "",
    "CommandEventType": "hada_command"
  },
  "Entities": {
    "Disabled": [ "active_window" ],
    "Enabled": [ "shutdown" ]
  },
  "CustomSensors": {
    "Items": [
      { "Name": "Game running", "Type": "ProcessRunning", "Value": "game", "IntervalSeconds": 5 }
    ]
  }
}
```

| Setting | Default | Description |
|---|---|---|
| `Mqtt:Host` | *(empty = MQTT engine off)* | Broker host name or IP. The window also accepts pasted addresses such as `mqtt://broker:1883` and splits them into host, port and TLS |
| `Mqtt:Port` | `1883` | Usually `8883` with TLS |
| `Mqtt:UseTls` | `false` | Use TLS for the broker connection |
| `Mqtt:AllowUnencrypted` | `false` | *New in 1.15.1.* Lets the connection be made without TLS to a broker at a public address, where the password can be read on the way; see [Security](security.md#the-connection-to-the-mqtt-broker) |
| `Mqtt:Username` / `Mqtt:Password` | – | Broker credentials. See [Secrets](#secrets) |
| `Mqtt:DiscoveryPrefix` | `homeassistant` | Must match the MQTT integration's discovery prefix |
| `Mqtt:BaseTopic` | `hada` | Root of HADA's state, attributes, command and availability topics |
| `HomeAssistant:BaseUrl` | *(empty = WebSocket engine off)* | Home Assistant URL, `http` or `https`. An `http` address out on the internet is refused unless `AllowUnencrypted` is on; see [Security](security.md#the-connection-to-home-assistant) |
| `HomeAssistant:AccessToken` | – | Long-lived access token. Sensors as states and `hada_command` events need an administrator's; notifications, entities of the device and the HADA integration work with any user's. After signing in through Home Assistant it holds the refresh token instead, together with `ClientId`. See [Secrets](#secrets) |
| `HomeAssistant:SensorMode` | `States` | How sensors reach this Home Assistant: `Off`, `States`, `Entities` (entities of the device) or `Integration` (the HADA integration). See [What the connection is used for](../home-assistant/websocket.md#what-the-connection-is-used-for). A server added in the window starts with `Entities`, or `Off` if an MQTT server is set up |
| `HomeAssistant:Notifications` | `false` | Registers the computer with the `mobile_app` integration, which adds `notify.mobile_app_…` |
| `HomeAssistant:LocalUrl`, `HomeAssistant:LocalNetworks` | *(empty)* | [Another address on the home network](../home-assistant/websocket.md#another-address-on-your-home-network), and the networks, one name per line, on which it is used |
| `HomeAssistant:AllowUnencrypted` | `false` | Lets the connection be made to an `http` address on the internet, where the token can be read on the way |
| `HomeAssistant:ClientId` | *(empty)* | Set by signing in through Home Assistant; leave it to the window |
| `HomeAssistant:CommandEventType` | `hada_command` | Event type the WebSocket engine listens to for commands |
| `HomeAssistant:DeviceEventType` | `hada_event` | Event type the WebSocket engine fires for quick actions and notification buttons |
| `*:DeviceId` | machine name | Used in topics and entity IDs. Lowercased, and anything other than letters and digits becomes `_` (`DESKTOP-01` → `desktop_01`) |
| `*:DeviceName` | machine name | Device and friendly-name prefix shown in Home Assistant |
| `Matter:Enabled` | `false` | *Not released yet.* Shares the computer through [Matter](../home-assistant/matter.md) |
| `Matter:DeviceName` | machine name | What the computer is called in the apps; at most 32 characters |
| `Matter:Port` | `5540` | The UDP port listened on |
| `Matter:NetworkInterface` | *(empty = chosen by HADA)* | The network interface to announce the computer on, by the system's name for it, e.g. `Wi-Fi` or `eth0` |
| `Matter:ShareControls`, `Matter:ShareSensors`, `Matter:ShareButtons`, `Matter:ShareQuickActions` | `true` | What is shared, by kind |
| `Matter:SharePowerButtons` | `false` | Shares sleep, hibernate, shut down, restart and sign out as well |
| `Matter:Volume` | `Speaker` | `Dimmer` to share the volume as a dimmable plug, for apps that show no speaker |
| `Entities:Disabled` | *(none)* | Entity IDs not shared with Home Assistant |
| `Entities:Enabled` | *(none)* | IDs of the entities that are off unless listed here: `sleep`, `hibernate`, `shutdown`, `restart` |
| `Updates:CheckAutomatically` | `true` | Whether the service asks GitHub for a newer version once a day |
| `Updates:IncludePrereleases` | `false` | Whether versions marked as pre-release count as newer versions |
| `CustomSensors:Items` | *(none)* | [Custom sensors and buttons](../features/custom-entities.md): `Name`, `Type` (`Text`, `ProcessRunning`, `PowerShell`, `DeviceConnected`, `CommandButton`, `LaunchButton`, `KeysButton` or `QuickAction`), `Value`, and optionally `Id`, `Unit` and `IntervalSeconds` |

> For each Home Assistant, configure **one** engine. With both connected to the same Home Assistant, every sensor appears there twice.

### Several MQTT servers

`Mqtt` describes one server. For [several Home Assistants at once](../home-assistant/mqtt.md#several-home-assistants-at-once), list them under `MqttServers:Items` instead; each takes the settings of `Mqtt`, plus a `Name`, and an `Id` that never changes (lowercase letters and digits; without one, a server is named after its place in the list):

```json
{
  "MqttServers": {
    "Items": [
      { "Id": "home", "Name": "Home", "Host": "192.168.1.20", "Username": "hada" },
      { "Id": "office", "Name": "Office", "Host": "office.example.com", "Port": 8883, "UseTls": true, "Username": "laptop" }
    ]
  }
}
```

Passwords go in `MqttServers:Items:0:Password` and so on, kept out of `appsettings.json` as described under [Secrets](#secrets). Once servers are saved from the window, the saved list replaces both `MqttServers` and `Mqtt` of `appsettings.json`, down to there being none. Settings saved by a version before 1.2 hold one server; it becomes the first of the list.

### Several Home Assistants connected to directly

`HomeAssistant` describes one Home Assistant. For [several at once](../home-assistant/websocket.md#several-home-assistants-at-once), list them under `HomeAssistantServers:Items` instead; each takes the settings of `HomeAssistant`, plus a `Name` and an `Id` that never changes (lowercase letters and digits; without one, a server is named after its place in the list):

```json
{
  "HomeAssistantServers": {
    "Items": [
      { "Id": "home", "Name": "Home", "BaseUrl": "http://192.168.1.20:8123", "SensorMode": "Entities", "Notifications": true },
      { "Id": "office", "Name": "Office", "BaseUrl": "https://office.example.com", "SensorMode": "Off", "Notifications": true }
    ]
  }
}
```

Access tokens go in `HomeAssistantServers:Items:0:AccessToken` and so on, kept out of `appsettings.json` as described under [Secrets](#secrets). As with MQTT servers, the list saved from the window replaces both `HomeAssistantServers` and `HomeAssistant` of `appsettings.json`.

## Secrets

The settings window is the simplest way to set `Mqtt:Password` and `HomeAssistant:AccessToken`; they are then stored encrypted. When configuring through files, keep them out of `appsettings.json`.

**Development** (`dotnet run` uses the `Development` environment, which loads user secrets):

```powershell
dotnet user-secrets set "Mqtt:Password" "<password>" --project src/HADA.Service
dotnet user-secrets set "HomeAssistant:AccessToken" "<token>" --project src/HADA.Service
```

**Installed service without the window:** put the secrets in `appsettings.Production.json` next to `HADA.Service.exe`, then restrict that file to SYSTEM and Administrators:

```json
{
  "Mqtt": { "Password": "<password>" },
  "HomeAssistant": { "AccessToken": "<token>" }
}
```

```powershell
icacls "C:\Program Files\HADA\service\appsettings.Production.json" /inheritance:r /grant:r "*S-1-5-18:R" "*S-1-5-32-544:F"
```

Avoid service-level environment variables in the registry, because local users can read them.
