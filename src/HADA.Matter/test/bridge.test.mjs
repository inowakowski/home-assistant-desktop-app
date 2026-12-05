// The bundled bridge, paired with and used by a Matter controller: the one matter.js has. They talk over this
// computer's own network, as a hub would.
import { config } from "@matter/nodejs/config";

config.loadProcessArgv = false;
config.loadConfigFile = false;
config.initializeStorage = false;
config.trapProcessSignals = false;

const { Crypto, DnsCodec, Environment, Logger, LogLevel, MemoryStorageDriver, ServerNode, StorageService } = await import("@matter/main");
const { resolveWindowsInterface } = await import("../windows-network.mjs");
const { ControllerBehavior } = await import("@matter/main/node");
const { PaseClient } = await import("@matter/main/protocol");
const { BasicInformationClient } = await import("@matter/main/behaviors/basic-information");
const { BridgedDeviceBasicInformationClient } = await import("@matter/main/behaviors/bridged-device-basic-information");
const { BooleanStateClient } = await import("@matter/main/behaviors/boolean-state");
const { DescriptorClient } = await import("@matter/main/behaviors/descriptor");
const { IlluminanceMeasurementClient } = await import("@matter/main/behaviors/illuminance-measurement");
const { LevelControlClient } = await import("@matter/main/behaviors/level-control");
const { OccupancySensingClient } = await import("@matter/main/behaviors/occupancy-sensing");
const { OnOffClient } = await import("@matter/main/behaviors/on-off");
const { OperationalCredentialsClient } = await import("@matter/main/behaviors/operational-credentials");
const { PowerSourceClient } = await import("@matter/main/behaviors/power-source");
const { PowerSource } = await import("@matter/main/clusters/power-source");
const { PressureMeasurementClient } = await import("@matter/main/behaviors/pressure-measurement");
const { RelativeHumidityMeasurementClient } = await import("@matter/main/behaviors/relative-humidity-measurement");
const { AdministratorCommissioningClient } = await import("@matter/main/behaviors/administrator-commissioning");
const { SwitchClient } = await import("@matter/main/behaviors/switch");
const { TemperatureMeasurementClient } = await import("@matter/main/behaviors/temperature-measurement");

import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { createSocket } from "node:dgram";
import { once } from "node:events";
import { networkInterfaces } from "node:os";
import { resolve } from "node:path";
import { createInterface } from "node:readline";
import { after, before, test } from "node:test";

Logger.level = LogLevel.ERROR;

const dist = resolve(import.meta.dirname, "../dist");
const wait = milliseconds => new Promise(done => setTimeout(done, milliseconds));

/** Waits until `check` gives something other than undefined and false. */
async function until(check, what, seconds = 20) {
    for (let round = 0; round < seconds * 20; round++) {
        const result = await check();
        if (result !== undefined && result !== false) {
            return result;
        }

        await wait(50);
    }

    assert.fail(`It took too long: ${what}`);
}

/** The network interface this computer reaches others through: a hub would be there, and not on a VPN's or a virtual one. */
async function networkInterface() {
    const socket = createSocket("udp4");
    socket.connect(9, "192.0.2.1");
    await once(socket, "connect");
    const { address } = socket.address();
    socket.close();
    return Object.entries(networkInterfaces()).find(([, addresses]) => addresses.some(one => one.address === address))[0];
}

async function freePort() {
    const socket = createSocket("udp6");
    socket.bind(0);
    await once(socket, "listening");
    const { port } = socket.address();
    socket.close();
    return port;
}

/** The bridge, run as the service runs it. */
class Bridge {
    messages = [];
    storage = undefined;

    constructor() {
        this.process = spawn(process.execPath, ["--permission", `--allow-fs-read=${dist}/*`, `${dist}/bridge.mjs`], {
            stdio: ["pipe", "pipe", "pipe"],
        });
        this.errors = "";
        this.process.stderr.on("data", data => (this.errors += data));
        createInterface({ input: this.process.stdout }).on("line", line => {
            const message = JSON.parse(line);
            if (message.type === "storage") {
                this.storage = message.data;
            }

            this.messages.push(message);
        });
    }

    send(message) {
        this.process.stdin.write(JSON.stringify(message) + "\n");
    }

    /** The next message that fits, looked for among those that have not been taken. */
    async take(fits, what) {
        return await until(() => {
            const index = this.messages.findIndex(fits);
            if (index >= 0) {
                return this.messages.splice(index, 1)[0];
            }

            assert.equal(this.process.exitCode, null, `The bridge ended. ${this.errors}`);
        }, what);
    }

    async stop() {
        if (this.process.exitCode === null) {
            const exited = once(this.process, "exit");
            this.process.stdin.end();
            await exited;
        }

        return this.process.exitCode;
    }
}

const entities = [
    { id: "audio_mute", kind: "outlet", name: "Mute", state: { on: true } },
    { id: "volume_level", kind: "speaker", name: "Volume", state: { on: true, level: 0.4 } },
    { id: "desk_dimmer", kind: "dimmer", name: "Dimmer", state: { level: 0.25 } },
    { id: "screen_brightness", kind: "light", name: "Brightness", state: { level: 0.5 } },
    { id: "lid_open", kind: "contact", name: "Lid", state: { on: true } },
    { id: "user_active", kind: "occupancy", name: "User active", state: { on: true } },
    { id: "room", kind: "temperature", name: "Room", state: { value: 21.5 } },
    { id: "damp", kind: "humidity", name: "Humidity", state: { value: 41.5 } },
    { id: "light", kind: "illuminance", name: "Light", state: { value: 100 } },
    { id: "air", kind: "pressure", name: "Air", state: { value: 1013.2 } },
    { id: "battery", kind: "battery", name: "Battery", state: { value: 75, charging: true } },
    { id: "quick_action_1", kind: "press", name: "Quick action" },
    { id: "lock_screen", kind: "button", name: "Lock" },
    { id: "unknown_yet", kind: "temperature", name: "Not known yet", reachable: false },
].map((entity, index) => ({ uniqueId: `unique-${index}`, ...entity }));

const settings = {
    type: "start",
    name: "Test computer",
    serialNumber: "0123456789abcdef",
    uniqueId: "fedcba9876543210",
    passcode: 34567890,
    discriminator: 2345,
    softwareVersion: 11501,
    softwareVersionString: "1.15.1",
    entities,
};

let bridge;
let controller;
let peer;
let qrCode;
let manualCode;

const numberOf = id =>
    [...peer.endpoints].find(endpoint => endpoint.maybeStateOf(BridgedDeviceBasicInformationClient)?.uniqueId === entities.find(e => e.id === id).uniqueId);

before(async () => {
    const storage = Environment.default.get(StorageService);
    storage.registerDriver(MemoryStorageDriver);
    storage.configuredDriver = MemoryStorageDriver.id;
    settings.port = await freePort();
    settings.networkInterface = await networkInterface();
    Environment.default.vars.set("mdns.networkInterface", settings.networkInterface);
    bridge = new Bridge();
    bridge.send(settings);
    ({ qrCode, manualCode } = await bridge.take(message => message.type === "ready", "the bridge to start"));
    controller = await ServerNode.create(ServerNode.RootEndpoint.with(ControllerBehavior), {
        id: "controller",
        network: { port: await freePort(), ble: false },
        controller: { adminFabricLabel: "Test app", ble: false },
    });
    await controller.start();
});

after(async () => {
    await controller?.close();
    await bridge?.stop();
    setTimeout(() => process.exit(), 500).unref();
});

test("gives out codes to pair with", () => {
    assert.match(qrCode, /^MT:[0-9A-Z.-]{19}$/);
    assert.match(manualCode, /^\d{11}$/);
});

test("cannot be paired with until it is asked for", async () => {
    await assert.rejects(controller.peers.commission({ pairingCode: manualCode, timeout: 5000 }));
    const status = bridge.messages.findLast(message => message.type === "status");
    assert.equal(status.pairingOpenUntil, null);
    assert.deepEqual(status.fabrics, []);
});

test("pairs with a controller, which then finds every entity", async () => {
    bridge.send({ type: "openPairing" });
    const open = await bridge.take(message => message.type === "status" && message.pairingOpenUntil, "pairing to open");
    const minutes = (new Date(open.pairingOpenUntil) - Date.now()) / 60_000;
    assert.ok(minutes > 14 && minutes <= 15, `Open for ${minutes} minutes`);

    peer = await controller.peers.commission({ pairingCode: manualCode, timeout: 60_000 });
    await bridge.take(
        message => message.type === "status" && !message.pairingOpenUntil && message.fabrics[0]?.label === "Test app",
        "the new app");

    const info = peer.stateOf(BasicInformationClient);
    assert.equal(info.vendorId, 0xfff1);
    assert.equal(info.productId, 0x8000);
    assert.equal(info.nodeLabel, "Test computer");
    assert.equal(info.softwareVersionString, "1.15.1");
    for (const entity of entities) {
        const endpoint = await until(() => numberOf(entity.id), entity.id);
        const state = endpoint.stateOf(BridgedDeviceBasicInformationClient);
        assert.equal(state.nodeLabel, entity.name);
        assert.equal(state.reachable, entity.reachable !== false);
    }
});

test("shows each entity as the kind of device it is, in its state", () => {
    const types = Object.fromEntries(
        entities.map(({ id }) => [id, numberOf(id).stateOf(DescriptorClient).deviceTypeList.map(type => type.deviceType)]));
    const bridged = 0x13;
    const expected = {
        audio_mute: 0x10a, volume_level: 0x22, desk_dimmer: 0x10b, screen_brightness: 0x101, lid_open: 0x15,
        user_active: 0x107, room: 0x302, damp: 0x307, light: 0x106, air: 0x305, battery: 0x11,
        quick_action_1: 0xf, lock_screen: 0x10a, unknown_yet: 0x302,
    };
    for (const [id, type] of Object.entries(expected)) {
        assert.deepEqual([...types[id]].sort((a, b) => a - b), [type, bridged].sort((a, b) => a - b), id);
    }

    assert.equal(numberOf("audio_mute").stateOf(OnOffClient).onOff, true);
    assert.equal(numberOf("lock_screen").stateOf(OnOffClient).onOff, false);
    assert.equal(numberOf("volume_level").stateOf(LevelControlClient).currentLevel, 102);
    assert.equal(numberOf("desk_dimmer").stateOf(LevelControlClient).currentLevel, 64);
    assert.equal(numberOf("screen_brightness").stateOf(LevelControlClient).currentLevel, 127);
    assert.equal(numberOf("lid_open").stateOf(BooleanStateClient).stateValue, false);
    assert.equal(numberOf("user_active").stateOf(OccupancySensingClient).occupancy.occupied, true);
    assert.equal(numberOf("room").stateOf(TemperatureMeasurementClient).measuredValue, 2150);
    assert.equal(numberOf("damp").stateOf(RelativeHumidityMeasurementClient).measuredValue, 4150);
    assert.equal(numberOf("light").stateOf(IlluminanceMeasurementClient).measuredValue, 20001);
    assert.equal(numberOf("air").stateOf(PressureMeasurementClient).measuredValue, 1013);
    const power = numberOf("battery").stateOf(PowerSourceClient);
    assert.equal(power.status, PowerSource.PowerSourceStatus.Active);
    assert.equal(power.batPercentRemaining, 150);
    assert.equal(power.batChargeLevel, PowerSource.BatChargeLevel.Ok);
    assert.equal(power.batChargeState, PowerSource.BatChargeState.IsCharging);
    assert.equal(power.batReplaceability, PowerSource.BatReplaceability.NotReplaceable);
    assert.equal(power.batReplacementNeeded, false);
    assert.equal(numberOf("unknown_yet").stateOf(TemperatureMeasurementClient).measuredValue, null);
});

test("resolves Windows IPv6 scope IDs back to interface names", () => {
    const sample = {
        "Wi-Fi": [
            { address: "fe80::1", family: "IPv6", scopeid: 25 },
            { address: "192.168.1.10", family: "IPv4" },
        ],
        Ethernet: [
            { address: "fe80::2", family: "IPv6", scopeid: 12 },
        ],
    };
    assert.equal(resolveWindowsInterface("Wi-Fi", sample), "Wi-Fi");
    assert.equal(resolveWindowsInterface("25", sample), "Wi-Fi");
    assert.equal(resolveWindowsInterface("12", sample), "Ethernet");
    assert.equal(resolveWindowsInterface("99", sample), "99");
    assert.equal(resolveWindowsInterface(undefined, sample), undefined);
});

test("answers operational mDNS queries on the configured network interface", async () => {
    // Past the 1-second RFC 6762 multicast rate limit so the bridge answers our query directly.
    await wait(1200);
    const addresses = networkInterfaces()[settings.networkInterface] ?? [];
    const ipv4 = addresses.find(entry => entry.family === "IPv4")?.address;
    assert.ok(ipv4, `IPv4 address on ${settings.networkInterface}`);

    const socket = createSocket({ type: "udp4", reuseAddr: true });
    let answered = false;
    try {
        socket.on("message", buffer => {
            const parsed = DnsCodec.decode(new Uint8Array(buffer));
            const records = [...(parsed?.answers ?? []), ...(parsed?.additionalRecords ?? [])];
            if (records.some(record => record.recordType === 33 && record.value?.port === settings.port)) {
                answered = true;
            }
        });
        socket.bind(5353);
        await once(socket, "listening");
        socket.addMembership("224.0.0.251", ipv4);
        socket.setMulticastInterface(ipv4);
        socket.setMulticastLoopback(true);

        const query = Buffer.from(DnsCodec.encode({
            messageType: 0,
            queries: [{ name: "_matter._tcp.local", recordType: 12, recordClass: 1 }],
        }));
        for (let attempt = 0; attempt < 5 && !answered; attempt++) {
            socket.send(query, 5353, "224.0.0.251");
            await wait(400);
        }

        assert.equal(answered, true, `expected an mDNS SRV answer for port ${settings.port}`);
    } finally {
        socket.close();
    }
});

const command = (id, key) => bridge.take(message => message.type === "command" && message.id === id && key in message, `${key} of ${id}`);
const clearCommands = () => (bridge.messages = bridge.messages.filter(message => message.type !== "command"));

test("reports what the controller asks for", async () => {
    clearCommands();
    await numberOf("audio_mute").commandsOf(OnOffClient).off();
    assert.equal((await command("audio_mute", "on")).on, false);

    await numberOf("volume_level").commandsOf(LevelControlClient).moveToLevel(
        { level: 254, transitionTime: 0, optionsMask: {}, optionsOverride: {} });
    assert.equal((await command("volume_level", "level")).level, 1);
    await numberOf("volume_level").commandsOf(OnOffClient).off();
    assert.equal((await command("volume_level", "on")).on, false);

    await numberOf("desk_dimmer").commandsOf(LevelControlClient).moveToLevelWithOnOff(
        { level: 127, transitionTime: 0, optionsMask: {}, optionsOverride: {} });
    assert.ok(Math.abs((await command("desk_dimmer", "level")).level - 0.5) < 0.01);

    await numberOf("screen_brightness").commandsOf(LevelControlClient).moveToLevelWithOnOff(
        { level: 51, transitionTime: 0, optionsMask: {}, optionsOverride: {} });
    assert.ok(Math.abs((await command("screen_brightness", "level")).level - 0.2) < 0.01);
    await numberOf("screen_brightness").commandsOf(OnOffClient).off();
    assert.equal((await command("screen_brightness", "on")).on, false);
});

test("a press of a button is reported once, and the button goes off by itself", async () => {
    clearCommands();
    const button = numberOf("lock_screen");
    const shown = [];
    button.eventsOf(OnOffClient).onOff$Changed.on(on => void shown.push(on));
    await button.commandsOf(OnOffClient).off();
    await wait(200);
    assert.deepEqual(bridge.messages.filter(message => message.type === "command"), []);

    await button.commandsOf(OnOffClient).on();
    assert.equal((await command("lock_screen", "on")).on, true);
    await until(() => shown.at(-1) === false, "the button to go off");
    await wait(300);
    assert.deepEqual(bridge.messages.filter(message => message.type === "command"), []);
});

test("rapid button presses within the on window are each reported, then the button goes off", async () => {
    clearCommands();
    const button = numberOf("lock_screen");
    await button.commandsOf(OnOffClient).on();
    assert.equal((await command("lock_screen", "on")).on, true);
    await wait(150);
    await button.commandsOf(OnOffClient).on();
    assert.equal((await command("lock_screen", "on")).on, true);
    await until(() => button.stateOf(OnOffClient).onOff === false, "the button to go off after rapid presses");
    await wait(300);
    assert.deepEqual(bridge.messages.filter(message => message.type === "command"), []);
});

test("passes the computer's states on to the controller, and does not report them back", async () => {
    clearCommands();
    bridge.send({ type: "state", id: "audio_mute", state: { on: true } });
    bridge.send({ type: "state", id: "volume_level", state: { on: true, level: 0.1 } });
    bridge.send({ type: "state", id: "lid_open", state: { on: false } });
    bridge.send({ type: "state", id: "user_active", state: { on: false } });
    bridge.send({ type: "state", id: "unknown_yet", state: { value: -3.25 }, reachable: true });
    bridge.send({ type: "state", id: "room", reachable: false });
    await until(() => numberOf("audio_mute").stateOf(OnOffClient).onOff === true, "mute");
    await until(() => numberOf("volume_level").stateOf(LevelControlClient).currentLevel === 25, "volume");
    await until(() => numberOf("volume_level").stateOf(OnOffClient).onOff === true, "unmuting");
    await until(() => numberOf("lid_open").stateOf(BooleanStateClient).stateValue === true, "lid");
    await until(() => numberOf("user_active").stateOf(OccupancySensingClient).occupancy.occupied === false, "user");
    await until(() => numberOf("unknown_yet").stateOf(TemperatureMeasurementClient).measuredValue === -325, "temperature");
    await until(() => numberOf("unknown_yet").stateOf(BridgedDeviceBasicInformationClient).reachable === true, "reachable");
    await until(() => numberOf("room").stateOf(BridgedDeviceBasicInformationClient).reachable === false, "unreachable");
    assert.deepEqual(bridge.messages.filter(message => message.type === "command"), []);
});

test("updates battery level, charge level, and charge state", async () => {
    const power = () => numberOf("battery").stateOf(PowerSourceClient);

    bridge.send({ type: "state", id: "battery", state: { value: 15, charging: false } });
    await until(() =>
        power().batChargeLevel === PowerSource.BatChargeLevel.Warning &&
        power().batChargeState === PowerSource.BatChargeState.IsNotCharging &&
        power().batPercentRemaining === 30, "battery warning");

    bridge.send({ type: "state", id: "battery", state: { value: 8, charging: false } });
    await until(() =>
        power().batChargeLevel === PowerSource.BatChargeLevel.Critical &&
        power().batChargeState === PowerSource.BatChargeState.IsNotCharging &&
        power().batPercentRemaining === 16, "battery critical");

    bridge.send({ type: "state", id: "battery", state: { value: 100, charging: false } });
    await until(() =>
        power().batChargeLevel === PowerSource.BatChargeLevel.Ok &&
        power().batChargeState === PowerSource.BatChargeState.IsAtFullCharge &&
        power().batPercentRemaining === 200, "battery full");

    bridge.send({ type: "state", id: "battery", state: { value: null, charging: null } });
    await until(() =>
        power().batChargeLevel === PowerSource.BatChargeLevel.Ok &&
        power().batChargeState === PowerSource.BatChargeState.Unknown &&
        power().batPercentRemaining === null, "battery unknown");

    bridge.send({ type: "state", id: "battery", state: { value: 75, charging: true } });
    await until(() =>
        power().batChargeState === PowerSource.BatChargeState.IsCharging &&
        power().batPercentRemaining === 150, "battery restored");
});

test("shortens multi-byte UTF-8 names to 32 bytes without splitting characters", async () => {
    const utf8 = new TextEncoder();
    const polish = "Głośność dźwięku w żółtej łodzi";
    assert.ok(polish.length <= 32 && utf8.encode(polish).length > 32);

    entities.push({ id: "polish_name", kind: "outlet", name: polish, uniqueId: "unique-polish", state: { on: false } });
    bridge.send({ type: "entity", entity: entities.at(-1) });
    const endpoint = await until(() => numberOf("polish_name"), "the entity with a multi-byte name");
    const label = endpoint.stateOf(BridgedDeviceBasicInformationClient).nodeLabel;
    assert.ok(utf8.encode(label).length <= 32, `nodeLabel '${label}' exceeds 32 UTF-8 bytes`);
    assert.ok(polish.startsWith(label) && label.length > 0, `unexpected shortened label '${label}'`);

    const withEmoji = "💻 Komputer główny w żółtym pokoju";
    bridge.send({ type: "entity", entity: { ...entities.at(-1), name: withEmoji } });
    await until(() => {
        const updated = endpoint.stateOf(BridgedDeviceBasicInformationClient).nodeLabel;
        return updated !== label && utf8.encode(updated).length <= 32 && withEmoji.startsWith(updated);
    }, "updated multi-byte name");

    bridge.send({ type: "remove", id: "polish_name" });
    await until(() => numberOf("polish_name") === undefined, "the polish entity to go");
    entities.pop();
});

test("a quick action is an event for automations to start from", async () => {
    const events = numberOf("quick_action_1").eventsOf(SwitchClient);
    const seen = [];
    events.initialPress.on(({ newPosition }) => void seen.push(newPosition));
    bridge.send({ type: "press", id: "quick_action_1" });
    await until(() => seen.length > 0, "the press");
    assert.deepEqual(seen, [1]);
});

test("entities come and go while it runs", async () => {
    entities.push({ id: "later", kind: "outlet", name: "Later", uniqueId: "unique-later", state: { on: true } });
    bridge.send({ type: "entity", entity: entities.at(-1) });
    await until(() => numberOf("later")?.maybeStateOf(OnOffClient)?.onOff === true, "the new entity");
    bridge.send({ type: "remove", id: "later" });
    await until(() => numberOf("later") === undefined, "the entity to go");
    entities.pop();
});

test("remembers who it is paired with, and which device is which, through a restart", async () => {
    const numbers = entities.map(({ id }) => numberOf(id).number);
    assert.equal(await bridge.stop(), 0);
    const { storage } = bridge;
    bridge = new Bridge();

    // In another order, as entities are registered in whatever order their sources start; and one that is not as it
    // was when the bridge ended, which is remembered.
    const later = entities.map(entity => (entity.id === "volume_level" ? { ...entity, state: { on: false, level: 0.6 } } : entity));
    bridge.send({ ...settings, storage, entities: later.toReversed() });
    await bridge.take(message => message.type === "ready", "the bridge to start again");
    const status = await bridge.take(message => message.type === "status", "the status");
    assert.equal(status.fabrics.length, 1);
    assert.equal(status.pairingOpenUntil, null);

    bridge.send({ type: "state", id: "audio_mute", state: { on: false } });
    await until(() => numberOf("audio_mute").stateOf(OnOffClient).onOff === false, "the controller to be back", 60);
    assert.deepEqual(entities.map(({ id }) => numberOf(id).number), numbers);
    await until(() => numberOf("volume_level").stateOf(LevelControlClient).currentLevel === 152, "the volume there is now");
    await until(() => numberOf("volume_level").stateOf(OnOffClient).onOff === false, "that it is muted now");
    clearCommands();
    await numberOf("audio_mute").commandsOf(OnOffClient).on();
    assert.equal((await command("audio_mute", "on")).on, true);
});

test("can be added to another app while it is in one", async () => {
    bridge.send({ type: "openPairing" });
    await bridge.take(message => message.type === "status" && message.pairingOpenUntil, "pairing to open");
    bridge.send({ type: "closePairing" });
    await bridge.take(message => message.type === "status" && !message.pairingOpenUntil, "pairing to close");
});

test("is opened by its user also when an app has opened it", async () => {
    const pbkdf = { iterations: 1000, salt: randomBytes(32) };
    await peer.commandsOf(AdministratorCommissioningClient).openCommissioningWindow({
        commissioningTimeout: 180,
        pakePasscodeVerifier: await PaseClient.generatePakePasscodeVerifier(Environment.default.get(Crypto), 23456789, pbkdf),
        discriminator: 1234,
        ...pbkdf,
    });

    // The app has a code of its own for that; HADA's are not to be shown, as they do not work with it.
    bridge.send({ type: "state", id: "audio_mute", state: { on: true } });
    await wait(300);
    assert.ok(!bridge.messages.some(message => message.type === "status" && message.pairingOpenUntil));
    bridge.messages = [];
    bridge.send({ type: "openPairing" });
    await bridge.take(message => message.type === "status" && message.pairingOpenUntil, "pairing to open");
    assert.deepEqual(bridge.messages.filter(message => message.type === "log"), []);
    bridge.send({ type: "closePairing" });
    await bridge.take(message => message.type === "status" && !message.pairingOpenUntil, "pairing to close");
});

test("says so when the pairing is ended by something else", async () => {
    bridge.send({ type: "openPairing" });
    await bridge.take(message => message.type === "status" && message.pairingOpenUntil, "pairing to open");
    bridge.messages = [];
    await peer.commandsOf(AdministratorCommissioningClient).revokeCommissioning();
    await bridge.take(message => message.type === "status" && !message.pairingOpenUntil, "the end to be told");
});

// When the last app leaves, matter.js resets the node to what it was made with, as a new device would be.
test("forgets the last app, and works as before with the next one", async () => {
    // What the computer says now, which is not what the devices were made with.
    bridge.send({ type: "state", id: "audio_mute", state: { on: false } });
    bridge.send({ type: "state", id: "room", state: { value: 18 } });
    bridge.send({ type: "entity", entity: { ...entities.find(e => e.id === "damp"), name: "Damp" } });
    await until(() => numberOf("audio_mute").stateOf(OnOffClient).onOff === false, "mute");
    await until(() => numberOf("room").stateOf(TemperatureMeasurementClient).measuredValue === 1800, "temperature");
    await until(() => numberOf("damp").stateOf(BridgedDeviceBasicInformationClient).nodeLabel === "Damp", "name");
    const numbers = entities.map(({ id }) => numberOf(id).number);

    const { fabrics } = bridge.messages.findLast(message => message.type === "status") ?? { fabrics: [{ index: 1 }] };
    bridge.send({ type: "removeFabric", index: fabrics[0]?.index ?? 1 });
    await bridge.take(message => message.type === "status" && message.fabrics.length === 0, "the app to be forgotten");
    await wait(2000);
    bridge.messages = [];
    bridge.send({ type: "openPairing" });
    await bridge.take(message => message.type === "status" && message.pairingOpenUntil, "pairing to open again");
    peer = await controller.peers.commission({ pairingCode: manualCode, timeout: 60_000 });
    const status = await bridge.take(message => message.type === "status" && message.fabrics.length === 1, "the new app");
    assert.equal(status.devices, entities.length);
    await until(() => numberOf("audio_mute"), "the entities");
    assert.deepEqual(entities.map(({ id }) => numberOf(id).number), numbers);
    assert.equal(numberOf("audio_mute").stateOf(OnOffClient).onOff, false);
    assert.equal(numberOf("room").stateOf(TemperatureMeasurementClient).measuredValue, 1800);
    assert.equal(numberOf("damp").stateOf(BridgedDeviceBasicInformationClient).nodeLabel, "Damp");

    clearCommands();
    await numberOf("audio_mute").commandsOf(OnOffClient).on();
    assert.equal((await command("audio_mute", "on")).on, true);
    await numberOf("screen_brightness").commandsOf(LevelControlClient).moveToLevelWithOnOff(
        { level: 254, transitionTime: 0, optionsMask: {}, optionsOverride: {} });
    assert.equal((await command("screen_brightness", "level")).level, 1);
    await numberOf("lock_screen").commandsOf(OnOffClient).on();
    assert.equal((await command("lock_screen", "on")).on, true);
    await until(() => numberOf("lock_screen").stateOf(OnOffClient).onOff === false, "the button to go off");

    // What the app does is told as well.
    await peer.commandsOf(OperationalCredentialsClient).updateFabricLabel({ label: "Next app" });
    await bridge.take(message => message.type === "status" && message.fabrics[0]?.label === "Next app", "the app's new name");
});

test("still is in the next app after a restart, which goes on seeing what changes", async () => {
    const numbers = entities.map(({ id }) => numberOf(id).number);
    assert.equal(await bridge.stop(), 0);
    const { storage } = bridge;
    bridge = new Bridge();
    bridge.send({ ...settings, storage });
    await bridge.take(message => message.type === "ready", "the bridge to start again");
    const status = await bridge.take(message => message.type === "status", "the status");
    assert.deepEqual(status.fabrics.map(fabric => fabric.label), ["Next app"]);

    bridge.send({ type: "state", id: "audio_mute", state: { on: false } });

    // The bridge takes up the controller's subscription again by itself. With the 2 seconds matter.js gives itself for
    // that (see build.mjs), it missed it here every time, and the change came only after the controller subscribed
    // again on its own, more than a minute and a half later.
    await until(() => numberOf("audio_mute").stateOf(OnOffClient).onOff === false, "the controller to be back", 20);
    assert.deepEqual(entities.map(({ id }) => numberOf(id).number), numbers);
    clearCommands();
    await numberOf("audio_mute").commandsOf(OnOffClient).on();
    assert.equal((await command("audio_mute", "on")).on, true);
});

test("resets all paired apps cleanly", async () => {
    bridge.messages = [];
    bridge.send({ type: "reset" });
    const status = await bridge.take(message => message.type === "status" && message.fabrics.length === 0, "all fabrics to be removed");
    assert.deepEqual(status.fabrics, []);
    assert.deepEqual(bridge.messages.filter(message => message.type === "log" && message.severity === "error"), []);
});

test("says so when its port is taken", async () => {
    const other = new Bridge();
    other.send({ ...settings, entities: [] });
    const failed = await other.take(message => message.type === "failed", "the failure");
    assert.equal(failed.code, "port_in_use");
    await until(() => other.process.exitCode !== null, "the bridge to end");
    assert.equal(other.process.exitCode, 1);
});
