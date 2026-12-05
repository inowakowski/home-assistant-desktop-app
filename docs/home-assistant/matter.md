# Matter: Google Home, Apple Home, Alexa, SmartThings

*New in 1.15.2, as a test version: it was tried with a Matter controller in software, and not yet with a hub of Google, Apple, Amazon or Samsung.*

Matter is a common standard for smart homes. With it, HADA shares the computer **directly** with apps that support it, such as Google Home. Home Assistant is not needed, and connections to Home Assistant stay as they are; both can be used side by side.

It is off until you switch it on, on the **Connections** page, under **Without Home Assistant**. Matter is available in the new HADA window; if you switched back to the legacy Windows window, switch to the new one to configure it.

## What you need

- **A hub of the app, at home.** Google Home needs a Nest display, speaker or the like, Alexa an Echo, SmartThings its hub. Apple Home can do without one while the phone is at home.
- **The same network.** The hub and the computer have to be on one network. A VPN, a guest network or a separate network for smart devices is another network.
- **IPv6** on that network, at least between the devices in it, which is what it usually has.
- **Windows: a private network.** The installer lets apps in only on networks marked as private (or a domain's). Windows marks new networks as *public*, so check **Settings → Network & internet → Wi-Fi** or **Ethernet**, open the network, and choose **Private network** if it is yours. HADA says so when that is missing. For a [portable copy](../getting-started/portable.md), which has no installer, Windows asks the first time.
- **Linux: an open port**, if a firewall runs: UDP 5540, and mDNS (UDP 5353).

## HADA is not certified

A product that carries the Matter name is certified by the Connectivity Standards Alliance, which only its paying members can have done. HADA is not certified, and announces itself with a number set aside for tests: vendor `0xFFF1`, product `0x8000`. What the apps make of that:

- **Apple Home** says that the accessory is not certified, and lets you add it anyway.
- **Google Home**, and any app that adds Matter devices on an **Android** phone, does it only for a Google account that has a project with this number. Making one is free; see below.
- **Alexa** and **SmartThings** do not say what they do. It has to be tried.

### A project for Google Home

Once, in a browser, with the Google account that Google Home on your phone uses:

1. Open the [Google Home Developer Console](https://console.home.google.com/projects), choose **Create a project** and give it a name.
2. In the project, choose **Add Matter integration**, and click through to the **Setup** page.
3. Type a product name, for example *HADA*, and choose a device type: a bridge, if the list has one.
4. As **Vendor ID** choose the test number `0xFFF1`, and as **Product ID** enter `0x8000`. Save.

Nothing has to be published or sent in for review. For someone else in your home to add the computer with their own account, add them to the project as a member. Google describes these steps under [Create a Matter integration](https://developers.home.google.com/matter/integration/create).

## Adding the computer to an app

1. In HADA: **Connections → Matter**, switch on **Share this computer through Matter** and save. On Windows that needs **Unlock editing**.
2. Choose **Show the code**. For 15 minutes the computer can be added; at any other time the code does not work.
3. In the app, add a Matter device and scan the code, or type in the number below it.

The computer appears as a bridge with one device for each entity, named after the computer and the entity, such as *desk Mute*. Rename them in the app as you like: it keeps its names. To add the computer to a second app, show the code again. An app it is in can let another one in as well (in Apple Home: **Turn On Pairing Mode**), which Matter requires of every device. Every app it is in is listed on the Matter page.

## What will be missing in which app

Matter knows things found in a home, such as plugs, lamps and sensors. What a computer has and a home does not, such as the CPU load or the active window, **has no counterpart in Matter, so no app shows it**, whatever its settings. The rest becomes whatever is closest:

| In HADA | In Matter | Google Home | Alexa | Apple Home | SmartThings | Home Assistant |
|---|---|---|---|---|---|---|
| Switches (mute, keep awake, dark mode, …) | Plug | Yes | Yes | Yes | Yes | Yes |
| Buttons (lock, media, …) | Plug that switches off by itself | Yes | Yes | Yes | Yes | Yes |
| Volume | Speaker | Yes | **No** | Not certain | Yes | Yes |
| Volume, shared *as a dimmable plug* | Dimmable plug | Yes | Yes | Not certain | Yes | Yes |
| Screen brightness | Dimmable light | Yes | Yes | Yes | Yes | Yes |
| On/off sensors (lid, camera in use, …) | Contact sensor, open while it is on | Yes | Yes | Yes | Yes | Yes |
| User active | Occupancy sensor | Yes | Yes | Yes | Yes | Yes |
| Battery level | Battery (PowerSource) | Not certain | **No** | Not certain | Not certain | Yes |
| Custom sensors in °C or °F | Temperature sensor | Yes | Yes | Yes | Yes | Yes |
| Custom sensors in lx | Light sensor | Yes | Not certain | Yes | Yes | Yes |
| Quick actions | Button, for automations | **No** | Yes | Not certain | Yes | Yes |
| CPU, memory, GPU, disks, network | – | **No** | **No** | **No** | **No** | **No** |
| Active window, signed-in user, what is playing, other texts | – | **No** | **No** | **No** | **No** | **No** |
| Notifications, the media player as one entity | – | **No** | **No** | **No** | **No** | **No** |

The page **Connections → Matter** says the same for the entities **you** have switched on: a line per app with what it will not show, and a table entity by entity. The **Entities** page reminds of what no app shows.

The table follows what the makers of the apps list, as of December 2026: [Google](https://developers.home.google.com/matter/supported-devices), [Amazon](https://developer.amazon.com/en-US/docs/alexa/smarthome/supported-matter-device-categories.html), [SmartThings](https://partners.smartthings.com/matter), [Apple](https://support.apple.com/en-us/102135) and the code of Home Assistant. *Not certain* means that the maker does not say. They add kinds of devices now and then.

### Smart Life and other Tuya apps

**Smart Life, and the other apps made by Tuya, do not support Matter bridges**, and HADA is one. Smart Life adds the computer all the same, but names each device after a product of its own catalogue, such as *WD-6ES*, and **neither shows its state nor passes on what you switch there**. A bridge cannot change that; the makers of matter.js, which HADA's bridge is built with, [list it among the known issues](https://github.com/matter-js/matter.js/blob/main/docs/KNOWN_ISSUES.md#tuya). Remove the computer from Smart Life, and add it to another app. The Matter page marks Smart Life as such in **Apps this computer is in**.

1.15.3 showed the number of each device in Matter, in the hope that Smart Life names the devices by it. It does not, and the number is gone again.

## What is shared

Only what is switched on under **Entities** can be shared. Of that, **What is shared** on the Matter page picks by kind: switches and sliders, sensors, buttons, quick actions. To leave a single entity out while its group stays on, uncheck it in the **Entity by entity** table below.

**Sleep, hibernate, shut down, restart and sign out** have a switch of their own there, off until you turn it on, even if they are switched on for Home Assistant: everyone who uses the app in your home can press what is shared, by voice too.

**Volume as a dimmable plug** is for Alexa, which does not show speakers of this kind. A speaker that is off is muted, and keeps its volume; a dimmable plug that is off has the lowest value, and goes back to the one before when it is switched on.

## Good to know

- **A laptop that sleeps or is away is offline** in the app. Nothing is queued for it.
- **The computer is announced on one network only**, the one it reaches the internet through, and on a VPN only if you choose it. Under **Advanced** another one can be chosen.
- **Entities that are away**, such as those of the tray app before anyone signed in, stay in the app as offline, so that it does not forget their names and rooms.
- **Removing the computer** from an app: in the app, or in HADA under **Apps this computer is in**. The app then loses it with everything set up with it.
- **Starting over:** **Reset Matter** under **Apps this computer is in** removes every app, clears the stored Matter state and makes new pairing codes.
- **Don't add it to Home Assistant this way** if it is connected there already: everything would be there twice, and less of it. MQTT or the HADA integration carry everything; see [Which connection to choose](choosing.md).
- **It takes room:** the program that speaks Matter is about 85 MB on disk and takes about 90 MB of memory, and runs only while Matter is switched on.

## When it does not work

| What you see | What to do |
|---|---|
| *Windows has this network marked as public* | Mark your home network as private, as described above |
| *Another program uses the port of Matter* | Choose another port under **Advanced**. Alexa may not work with one other than 5540 |
| The app does not find the computer | Check that the phone, the hub and the computer are on the same network, that the code is still shown, and that the router does not keep wireless devices apart (*client isolation*) or block multicast (mDNS) |
| Google Home: *Can't connect*, or that the device is not certified | Check the project in the Developer Console: the vendor and product number, and that it belongs to the account the app uses |
| The devices are offline in the app | Check that Matter runs on the Connections page. After a change of the network it can take a few minutes |

What happened is on the **Logs** page. How Matter is kept from doing more than it should is under [Security](../reference/security.md#matter).
