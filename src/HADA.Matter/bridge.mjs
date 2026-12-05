// HADA's Matter bridge: the process the Matter engine of the HADA service runs to be reached by Matter controllers,
// such as Google Home. It knows nothing of HADA's entities. The service tells it, over its standard input, which
// devices there are and what state they are in; it tells the service, over its standard output, what controllers ask
// for. One JSON object per line, both ways. PROTOCOL.md says which.
//
// It runs under Node's permission model, which lets it read its own folder and nothing else: what Matter has to
// remember goes to the service, to be kept encrypted. It ends when its standard input does, so it never outlives it.

import "./platform.mjs";
import { Environment, Logger, LogLevel, ServerNode, StorageService } from "@matter/main";
import { FabricManager, DeviceCommissioner } from "@matter/main/protocol";
import { createInterface } from "node:readline";
import { AggregatorEndpoint, applyState, cleanup, createEndpoint, isKnownKind, press, reportCommandsTo, shortenUtf8 } from "./devices.mjs";
import { HandedOutStorage } from "./storage.mjs";
import { patchWindowsNetwork } from "./windows-network.mjs";
import { Endpoint } from "@matter/main";

patchWindowsNetwork();

/** The test vendor of the Matter specification: HADA is not a certified product. */
const VENDOR_ID = 0xfff1;
const PRODUCT_ID = 0x8000;
const VENDOR_NAME = "HADA";
const PRODUCT_NAME = "HADA";

/** How long the computer can be added to another app after the user asked for it. */
const PAIRING_MINUTES = 15;

let node;
let aggregator;
let product;
let pairingEndsAt;
let pairingTimer;
let pairingGeneration = 0;

/** Entity id → { entity, endpoint }. The entity as the service last told of it, its state and name included. */
const devices = new Map();

/** Whether matter.js has reset the node to what it was made with, and it is not yet as the service says. */
let wasReset = false;

/** The time and level a line of matter.js' log starts with. The service's log has its own. */
const LOG_PREFIX = /^[\d-]+ [\d:.]+ [A-Z]+ +/;

const send = message => process.stdout.write(JSON.stringify(message) + "\n");
const problem = error => (error instanceof Error ? error.message : String(error));

configureLog();

/** The messages of the service, handled one after another: each may wait for what the one before it started. */
let queue = Promise.resolve();
const input = createInterface({ input: process.stdin, crlfDelay: Infinity });
input.on("line", line => {
    if (line.trim()) {
        enqueue(() => handle(line));
    }
});
input.on("close", () => {
    queue = queue.then(stop);
});

function enqueue(work) {
    queue = queue.then(work).catch(error => send({ type: "log", severity: "error", text: problem(error) }));
}

async function handle(line) {
    const message = JSON.parse(line);
    switch (message.type) {
        case "start":
            await start(message);
            break;
        case "entity":
            await setEntity(message.entity);
            sendStatus();
            break;
        case "remove":
            await removeEntity(message.id);
            sendStatus();
            break;
        case "state":
            await setState(message);
            break;
        case "press":
            await pressed(message.id);
            break;
        case "openPairing":
            await openPairing();
            break;
        case "closePairing":
            await closePairing();
            break;
        case "removeFabric":
            await removeFabric(message.index);
            break;
        case "reset":
            await reset();
            break;
        default:
            throw new Error(`Unknown message '${message.type}'.`);
    }
}

async function start(message) {
    if (node) {
        throw new Error("The bridge was started before.");
    }

    try {
        HandedOutStorage.prepare(message.storage, data => send({ type: "storage", data }));
        const storage = Environment.default.get(StorageService);
        storage.registerDriver(HandedOutStorage);
        storage.configuredDriver = HandedOutStorage.id;
        if (message.networkInterface) {
            Environment.default.vars.set("mdns.networkInterface", message.networkInterface);
        }

        product = { vendorName: VENDOR_NAME, serialNumber: message.serialNumber };
        const name = shortenUtf8(message.name);
        node = await ServerNode.create({
            id: "hada",
            network: { port: message.port, ble: false },
            // Nobody can add the computer to an app until its user asks for it (see openPairing).
            commissioning: { enabled: false, passcode: message.passcode, discriminator: message.discriminator },
            productDescription: { name, deviceType: AggregatorEndpoint.deviceType },
            basicInformation: {
                vendorName: VENDOR_NAME,
                vendorId: VENDOR_ID,
                productName: PRODUCT_NAME,
                productLabel: "Desktop Bridge",
                productId: PRODUCT_ID,
                nodeLabel: name,
                serialNumber: message.serialNumber,
                uniqueId: message.uniqueId,
                hardwareVersion: 1,
                softwareVersion: message.softwareVersion ?? 1,
                softwareVersionString: message.softwareVersionString ?? "1",
            },
        });

        reportCommandsTo((id, values) => send({ type: "command", id, ...values }));
        aggregator = new Endpoint(AggregatorEndpoint, { id: "entities" });
        await node.add(aggregator);
        for (const entity of message.entities ?? []) {
            await setEntity(entity);
        }

        node.events.commissioning.fabricsChanged.on(() => {
            // The pairing that made the change has closed the window by itself.
            if (!isPairingOpen()) {
                forgetPairing();
            }

            sendStatus();
        });

        node.events.sessions.opened.on(session => {
            send({ type: "log", severity: "info", text: `Session opened (${describeSession(session)}).` });
        });
        node.events.sessions.closed.on(session => {
            send({ type: "log", severity: "info", text: `Session closed (${describeSession(session)}).` });
        });
        node.events.sessions.subscriptionsChanged.on(session => {
            send({
                type: "log",
                severity: "info",
                text: `Active subscriptions: ${session.numberOfActiveSubscriptions} (${describeSession(session)}).`,
            });
        });

        // When the last app leaves, matter.js resets the node to what it was made with, as a new device would be: the
        // devices go back to the states and names they were made with, and their behaviours are made anew.
        node.lifecycle.reset.on(() => {
            wasReset = true;
        });
        node.lifecycle.online.on(() => {
            if (wasReset) {
                wasReset = false;
                enqueue(restore);
            }
        });
        await node.start();
    } catch (error) {
        send({ type: "failed", code: failureCode(error), text: problem(error) });
        process.exitCode = 1;
        await stop();
        return;
    }

    const { qrPairingCode, manualPairingCode } = node.state.commissioning.pairingCodes;
    send({ type: "ready", qrCode: qrPairingCode, manualCode: manualPairingCode });
    sendStatus();
}

function failureCode(error) {
    for (let cause = error; cause; cause = cause.cause) {
        if (cause.code === "EADDRINUSE" || /EADDRINUSE|in use/i.test(String(cause.message))) {
            return "port_in_use";
        }

        if (cause.code === "EACCES" || /EACCES/.test(String(cause.message))) {
            return "port_denied";
        }
    }

    return "failed";
}

/** Makes the devices, after matter.js reset the node, what the service says they are, for the next app to find so. */
async function restore() {
    for (const { entity, endpoint } of devices.values()) {
        await applyState(endpoint, entity, entity);
    }
}

async function setEntity(entity) {
    if (!isKnownKind(entity.kind)) {
        throw new Error(`The entity '${entity.id}' is of the unknown kind '${entity.kind}'.`);
    }

    const existing = devices.get(entity.id);
    if (existing && existing.entity.kind === entity.kind) {
        existing.entity = entity;
        await applyState(existing.endpoint, entity, entity);
        return;
    }

    if (existing) {
        await removeEntity(entity.id);
    }

    const endpoint = createEndpoint(entity, product);
    await aggregator.add(endpoint);
    devices.set(entity.id, { entity, endpoint });

    // A device that was there before starts as it was then, whatever it is made with: some of its state is remembered.
    await applyState(endpoint, entity, entity);
}

async function removeEntity(id) {
    const device = devices.get(id);
    if (device) {
        devices.delete(id);
        cleanup(device.endpoint);
        await device.endpoint.delete();
    }
}

async function setState({ id, state, reachable }) {
    const device = devices.get(id);
    if (device) {
        device.entity = {
            ...device.entity,
            ...(state === undefined ? {} : { state }),
            ...(reachable === undefined ? {} : { reachable }),
        };
        await applyState(device.endpoint, device.entity, { state, reachable });
    }
}

async function pressed(id) {
    const device = devices.get(id);
    if (device?.entity.kind === "press") {
        await press(device.endpoint);
    }
}

async function openPairing() {
    if (!node) {
        return;
    }

    const generation = ++pairingGeneration;
    clearInterval(pairingTimer);
    pairingTimer = undefined;

    // Opened anew, also when an app the computer is in has opened it to add it to another: the codes are the user's here.
    if (isPairingOpen()) {
        await node.env.get(DeviceCommissioner).endCommissioning();
    }

    await node.act(agent => agent.commissioning.enterCommissionableMode());
    const ends = Date.now() + PAIRING_MINUTES * 60_000;
    pairingEndsAt = new Date(ends).toISOString();

    // Closed here, and not only by Matter, which leaves a device that is in no app yet open for 48 hours. Matter closes
    // it earlier by itself when someone keeps trying wrong codes, which is told as well.
    pairingTimer = setInterval(() => {
        if (Date.now() >= ends || !isPairingOpen()) {
            clearInterval(pairingTimer);
            pairingTimer = undefined;
            enqueue(() => closePairing(generation));
        }
    }, 1000);
    sendStatus();
}

async function closePairing(generation) {
    if (generation !== undefined && generation !== pairingGeneration) {
        return;
    }

    if (isPairingOpen()) {
        await node.env.get(DeviceCommissioner).endCommissioning();
    }

    forgetPairing();
    sendStatus();
}

function isPairingOpen() {
    return node?.env.has(DeviceCommissioner) === true && node.env.get(DeviceCommissioner).windowStatus !== 0;
}

function forgetPairing() {
    pairingGeneration++;
    clearInterval(pairingTimer);
    pairingTimer = undefined;
    pairingEndsAt = undefined;
}

async function removeFabric(index) {
    const fabric = node?.env.get(FabricManager).maybeFor(index);
    if (fabric) {
        await fabric.leave();
    }

    sendStatus();
}

/** Forgets every app the computer was added to. The devices stay as they are, for the next one. */
async function reset() {
    for (const fabric of [...(node?.env.get(FabricManager).fabrics ?? [])]) {
        await fabric.leave();
    }

    sendStatus();
}

function describeSession(session) {
    const fabric = session.fabric;
    const app = fabric ? `app ${fabric.fabricIndex}, vendor 0x${fabric.rootVendorId.toString(16).toUpperCase().padStart(4, "0")}` : "unknown app";
    return session.name ? `${app}, via ${session.name}` : app;
}

function sendStatus() {
    if (!node) {
        return;
    }

    const fabrics = Object.values(node.state.commissioning.fabrics).map(fabric => ({
        index: fabric.fabricIndex,
        vendorId: fabric.rootVendorId,
        label: fabric.label ?? "",
    }));
    send({ type: "status", pairingOpenUntil: isPairingOpen() ? pairingEndsAt ?? null : null, fabrics, devices: devices.size });
}

async function stop() {
    forgetPairing();
    for (const { endpoint } of devices.values()) {
        cleanup(endpoint);
    }

    try {
        await node?.close();
    } catch (error) {
        send({ type: "log", severity: "warning", text: problem(error) });
    }

    process.stdout.end(() => process.exit());
}

function configureLog() {
    Logger.logPayloads = false;
    const levels = { [LogLevel.WARN]: "warning", [LogLevel.ERROR]: "error", [LogLevel.FATAL]: "error" };
    Logger.format = "plain";
    Logger.level = LogLevel.WARN;
    for (const destination of Object.values(Logger.destinations)) {
        // Standard output carries messages to the service, so the log goes there as one of them.
        destination.write = (text, message) =>
            send({ type: "log", severity: levels[message.level] ?? "info", text: text.replace(LOG_PREFIX, "") });
    }
}
