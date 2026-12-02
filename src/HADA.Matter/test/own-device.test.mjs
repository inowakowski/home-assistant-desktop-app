// An entity as a device of its own: a node with nothing but that device on it, as apps that take no bridges (Smart
// Life) want it, and as anyone may want who needs just that one entity in an app. Paired with and used by a Matter
// controller while the bridge, which has the entity too, stays out of it.
import {
    BasicInformationClient, Bridge, BridgedDeviceBasicInformationClient, DescriptorClient, OnOffClient, freePort,
    networkInterface, prepareController, startController, until, wait,
} from "./harness.mjs";

import assert from "node:assert/strict";
import { after, before, test } from "node:test";

const ON_OFF_PLUG_IN_UNIT = 0x10a;
const ROOT_NODE = 0x16;

const own = {
    passcode: 23456781,
    discriminator: 3456,
    serialNumber: "0123456789abcdef-desk",
    uniqueId: "00112233445566778899aabbccddeeff",
};
const plug = { id: "desk_lamp", kind: "outlet", name: "Desk lamp", uniqueId: "unique-desk", state: { on: true } };
const room = { id: "room", kind: "temperature", name: "Room", uniqueId: "unique-room", state: { value: 20 } };

const settings = {
    type: "start",
    name: "Test computer",
    serialNumber: "0123456789abcdef",
    uniqueId: "fedcba9876543210",
    passcode: 34567891,
    discriminator: 2346,
    softwareVersion: 11600,
    softwareVersionString: "1.16.0",
};

let bridge;
let controller;
let other;
let peer;
let codes;
let computerCodes;

const status = () => bridge.messages.findLast(message => message.type === "status");
const ownStatus = id => status()?.own?.[id];
const lamp = () => [...peer.endpoints].find(endpoint => endpoint.number === 1);
const commands = () => bridge.messages.filter(message => message.type === "command");
const clearCommands = () => (bridge.messages = bridge.messages.filter(message => message.type !== "command"));

before(async () => {
    settings.port = await freePort();
    own.port = await freePort();
    settings.networkInterface = await networkInterface();
    prepareController(settings.networkInterface);
    bridge = new Bridge();
    bridge.send({ ...settings, entities: [{ ...plug, own }, room] });
    computerCodes = await bridge.take(message => message.type === "ready", "the bridge to start");
    codes = await until(() => (ownStatus(plug.id)?.manualCode ? ownStatus(plug.id) : undefined), "the codes of the device of its own");
    controller = await startController("Test app");
});

after(async () => {
    await other?.close();
    await controller?.close();
    await bridge?.stop();
    setTimeout(() => process.exit(), 500).unref();
});

test("has codes of its own, and cannot be paired with until it is asked for", async () => {
    assert.match(codes.qrCode, /^MT:[0-9A-Z.-]{19}$/);
    assert.match(codes.manualCode, /^\d{11}$/);
    assert.notEqual(codes.manualCode, computerCodes.manualCode);
    assert.equal(codes.failed, null);
    assert.equal(codes.pairingOpenUntil, null);
    assert.deepEqual(codes.fabrics, []);
    assert.deepEqual(Object.keys(status().own), [plug.id]);
    assert.equal(status().devices, 2);

    await assert.rejects(controller.peers.commission({ pairingCode: codes.manualCode, timeout: 5000 }));
});

test("is paired with by itself, while the computer stays closed", async () => {
    bridge.send({ type: "openPairing", id: plug.id });
    const open = await until(() => (ownStatus(plug.id)?.pairingOpenUntil ? status() : undefined), "its pairing to open");
    const minutes = (new Date(open.own[plug.id].pairingOpenUntil) - Date.now()) / 60_000;
    assert.ok(minutes > 14 && minutes <= 15, `Open for ${minutes} minutes`);
    assert.equal(open.pairingOpenUntil, null);

    peer = await controller.peers.commission({ pairingCode: codes.manualCode, timeout: 60_000 });
    const paired = await until(
        () => (ownStatus(plug.id)?.fabrics[0]?.label === "Test app" && !ownStatus(plug.id).pairingOpenUntil ? status() : undefined),
        "the new app");
    assert.deepEqual(paired.fabrics, [], "the computer is in no app");
});

test("is a single plug, not a bridge", async () => {
    const info = peer.stateOf(BasicInformationClient);
    assert.equal(info.vendorId, 0xfff1);
    assert.equal(info.productId, 0x8000);
    assert.equal(info.nodeLabel, plug.name);
    assert.equal(info.serialNumber, own.serialNumber);
    assert.equal(info.uniqueId, own.uniqueId);
    assert.equal(info.softwareVersionString, "1.16.0");

    await until(() => lamp(), "the plug");
    assert.deepEqual([...peer.endpoints].map(endpoint => endpoint.number).sort(), [0, 1]);
    assert.deepEqual(peer.stateOf(DescriptorClient).deviceTypeList.map(type => type.deviceType), [ROOT_NODE]);
    assert.deepEqual([...peer.stateOf(DescriptorClient).partsList], [1]);
    assert.deepEqual(lamp().stateOf(DescriptorClient).deviceTypeList.map(type => type.deviceType), [ON_OFF_PLUG_IN_UNIT]);
    assert.equal(lamp().maybeStateOf(BridgedDeviceBasicInformationClient), undefined);
    assert.equal(lamp().stateOf(OnOffClient).onOff, true);
});

test("reports what the app asks for", async () => {
    clearCommands();
    await lamp().commandsOf(OnOffClient).off();
    const command = await bridge.take(message => message.type === "command" && message.id === plug.id, "the command");
    assert.equal(command.on, false);
});

test("passes the computer's states on to the app, and does not report them back", async () => {
    clearCommands();
    bridge.send({ type: "state", id: plug.id, state: { on: true } });
    await until(() => lamp().stateOf(OnOffClient).onOff === true, "on");
    bridge.send({ type: "state", id: plug.id, reachable: false });
    await until(() => peer.stateOf(BasicInformationClient).reachable === false, "unreachable");
    bridge.send({ type: "state", id: plug.id, reachable: true });
    await until(() => peer.stateOf(BasicInformationClient).reachable === true, "reachable");
    await wait(300);
    assert.deepEqual(commands(), []);
});

test("remembers its app through a restart, apart from the computer", async () => {
    assert.equal(await bridge.stop(), 0);
    const { storage, ownStorage } = bridge;
    assert.ok(ownStorage[plug.id], "what the device of its own remembers");
    assert.notEqual(ownStorage[plug.id], storage);

    bridge = new Bridge();
    bridge.send({ ...settings, storage, entities: [{ ...plug, state: { on: false }, own: { ...own, storage: ownStorage[plug.id] } }, room] });
    await bridge.take(message => message.type === "ready", "the bridge to start again");
    const again = await until(() => (ownStatus(plug.id)?.manualCode ? status() : undefined), "the device of its own to start again");
    assert.equal(again.own[plug.id].fabrics.length, 1);
    assert.equal(again.own[plug.id].pairingOpenUntil, null);
    assert.deepEqual(again.fabrics, []);

    await until(() => lamp().stateOf(OnOffClient).onOff === false, "the app to be back", 120);
    clearCommands();
    await lamp().commandsOf(OnOffClient).on();
    const command = await bridge.take(message => message.type === "command" && message.id === plug.id, "the command");
    assert.equal(command.on, true);
});

test("a port that is taken leaves that device out, and nothing else", async () => {
    const fan = { id: "fan", kind: "outlet", name: "Fan", uniqueId: "unique-fan", state: { on: false } };
    bridge.send({
        type: "entity",
        entity: { ...fan, own: { ...own, port: settings.port, discriminator: 3457, serialNumber: "fan", uniqueId: "fan" } },
    });
    const failed = await until(() => (ownStatus(fan.id)?.failed ? status() : undefined), "the failure");
    assert.equal(failed.own[fan.id].failed, "port_in_use");
    assert.equal(failed.devices, 3);
    assert.equal(failed.own[plug.id].fabrics.length, 1);
    assert.equal(bridge.process.exitCode, null);
    bridge.send({ type: "remove", id: fan.id });
    await until(() => status().devices === 2 && !(fan.id in status().own), "the device to go");
});

test("can be in another app too, and is taken out of one on its own", async () => {
    bridge.send({ type: "openPairing", id: plug.id });
    await until(() => Boolean(ownStatus(plug.id)?.pairingOpenUntil), "its pairing to open again");
    other = await startController("Other app", "other");
    const otherPeer = await other.peers.commission({ pairingCode: codes.manualCode, timeout: 60_000 });
    await until(() => ownStatus(plug.id)?.fabrics.length === 2, "the other app");

    // Not the last one: a node that is in no app any more is reset by matter.js, which is not this test's.
    const first = ownStatus(plug.id).fabrics.find(fabric => fabric.label === "Test app");
    bridge.send({ type: "removeFabric", id: plug.id, index: first.index });
    await until(() => ownStatus(plug.id)?.fabrics.map(fabric => fabric.label).join() === "Other app", "the first app to go");
    assert.deepEqual(status().fabrics, [], "the computer is in no app");

    peer = otherPeer;
    await until(() => lamp()?.maybeStateOf(OnOffClient) !== undefined, "the plug in the other app");
    clearCommands();
    await lamp().commandsOf(OnOffClient).toggle();
    const command = await bridge.take(message => message.type === "command" && message.id === plug.id, "the command");
    assert.equal(typeof command.on, "boolean");
});

test("taken away for good, it leaves its app and forgets it, and the entity stays on the bridge", async () => {
    bridge.send({ type: "entity", entity: plug });
    await until(() => status().own[plug.id] === undefined, "the device of its own to go");
    assert.equal(status().devices, 2);

    // Given again, as the service would after the user chose it anew: a new device, in no app.
    bridge.send({ type: "entity", entity: { ...plug, own } });
    const back = await until(() => (ownStatus(plug.id)?.manualCode ? ownStatus(plug.id) : undefined), "the device of its own anew");
    assert.deepEqual(back.fabrics, []);
    assert.equal(back.pairingOpenUntil, null);
    assert.deepEqual(bridge.messages.filter(message => message.type === "log" && message.severity === "error"), []);
});
