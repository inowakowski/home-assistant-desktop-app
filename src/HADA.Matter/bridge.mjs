// HADA's Matter bridge: the process the Matter engine of the HADA service runs to be reached by Matter controllers,
// such as Google Home. It knows nothing of HADA's entities. The service tells it, over its standard input, which
// devices there are and what state they are in; it tells the service, over its standard output, what controllers ask
// for. One JSON object per line, both ways. PROTOCOL.md says which.
//
// It runs under Node's permission model, which lets it read its own folder and nothing else: what Matter has to
// remember goes to the service, to be kept encrypted. It ends when its standard input does, so it never outlives it.
//
// The computer is a bridge, with every shared entity on it. An entity can also be a device of its own (`own`): a node
// with nothing but that device, on a port of its own and with codes of its own, for apps that take no bridges, such as
// Smart Life, or for whoever wants just that one entity in an app.

import "./platform.mjs";
import { Environment, Logger, LogLevel, ServerNode, StorageService } from "@matter/main";
import { FabricManager, DeviceCommissioner } from "@matter/main/protocol";
import { createSocket } from "node:dgram";
import { createInterface } from "node:readline";
import {
    AggregatorEndpoint, applyState, createEndpoint, createOwnEndpoint, deviceTypeOf, isKnownKind, listenTo, press,
} from "./devices.mjs";
import { HandedOutStorage } from "./storage.mjs";
import { Endpoint } from "@matter/main";

/** The test vendor of the Matter specification: HADA is not a certified product. */
const VENDOR_ID = 0xfff1;

/** The same for devices of their own: what Google's Developer Console was told of the computer covers them too. */
const PRODUCT_ID = 0x8000;
const VENDOR_NAME = "HADA";
const PRODUCT_NAME = "HADA";

/** How long the computer can be added to another app after the user asked for it. */
const PAIRING_MINUTES = 15;

/** What the computer's node and storage are known by. */
const COMPUTER_ID = "hada";

let node;
let computer;
let aggregator;
let product;
let settings;

/** Entity id → { entity, endpoint, own }; `own` is its device of its own, if it has one (see OwnDevice). */
const devices = new Map();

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
        queue = queue.then(() => handle(line)).catch(error => send({ type: "log", severity: "error", text: problem(error) }));
    }
});
input.on("close", () => {
    queue = queue.then(stop);
});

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
        // Of the computer, or with an `id` of that entity's device of its own.
        case "openPairing":
            await pairableOf(message.id)?.openPairing();
            sendStatus();
            break;
        case "closePairing":
            await pairableOf(message.id)?.closePairing();
            sendStatus();
            break;
        case "removeFabric":
            await pairableOf(message.id)?.removeFabric(message.index);
            sendStatus();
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

    let ownDevices = [];
    try {
        HandedOutStorage.prepare(COMPUTER_ID, message.storage, data => send({ type: "storage", data }));
        const storage = Environment.default.get(StorageService);
        storage.registerDriver(HandedOutStorage);
        storage.configuredDriver = HandedOutStorage.id;
        if (message.networkInterface) {
            Environment.default.vars.set("mdns.networkInterface", message.networkInterface);
        }

        settings = message;
        product = { vendorName: VENDOR_NAME, serialNumber: message.serialNumber };
        node = await ServerNode.create({
            id: COMPUTER_ID,
            network: { port: message.port, ble: false },
            // Nobody can add the computer to an app until its user asks for it (see openPairing).
            commissioning: { enabled: false, passcode: message.passcode, discriminator: message.discriminator },
            productDescription: { name: message.name, deviceType: AggregatorEndpoint.deviceType },
            basicInformation: basicInformation(message.name, message),
        });

        aggregator = new Endpoint(AggregatorEndpoint, { id: "entities" });
        await node.add(aggregator);
        computer = new Pairable(node);
        for (const entity of message.entities ?? []) {
            // Their devices of their own once the computer is up: a port of theirs that is taken is not the computer's.
            await setEntity(entity, { withoutOwn: true });
        }

        ownDevices = (message.entities ?? []).filter(entity => entity.own);
        await node.start();
    } catch (error) {
        send({ type: "failed", code: failureCode(error), text: problem(error) });
        process.exitCode = 1;
        await stop();
        return;
    }

    const { qrPairingCode, manualPairingCode } = node.state.commissioning.pairingCodes;
    send({ type: "ready", qrCode: qrPairingCode, manualCode: manualPairingCode });
    for (const entity of ownDevices) {
        await startOwn(devices.get(entity.id), entity);
    }

    sendStatus();
}

/** What a node says of itself: the computer, or a device of its own, each with a serial number of its own. */
function basicInformation(name, { serialNumber, uniqueId, softwareVersion, softwareVersionString }) {
    return {
        vendorName: VENDOR_NAME,
        vendorId: VENDOR_ID,
        productName: PRODUCT_NAME,
        productId: PRODUCT_ID,
        nodeLabel: name,
        serialNumber,
        uniqueId,
        hardwareVersion: 1,
        softwareVersion: softwareVersion ?? 1,
        softwareVersionString: softwareVersionString ?? "1",
    };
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

async function setEntity(entity, { withoutOwn = false } = {}) {
    if (!isKnownKind(entity.kind)) {
        throw new Error(`The entity '${entity.id}' is of the unknown kind '${entity.kind}'.`);
    }

    const existing = devices.get(entity.id);
    if (existing && existing.entity.kind === entity.kind) {
        existing.entity = entity;
        await applyState(existing.endpoint, entity, entity);
        if (existing.own?.node) {
            await applyState(existing.own.endpoint, entity, entity, existing.own.node);
        }

        // Given, taken away, moved, or tried again after it could not start.
        if (!isSameOwn(existing.own?.settings, entity.own) || existing.own?.failed) {
            await stopOwn(existing, { forget: !entity.own });
            if (entity.own) {
                await startOwn(existing, entity);
            }
        }

        return;
    }

    if (existing) {
        await removeEntity(entity.id);
    }

    const endpoint = createEndpoint(entity, product);
    await aggregator.add(endpoint);
    const device = { entity, endpoint, own: undefined };
    devices.set(entity.id, device);

    // A device that was there before starts as it was then, whatever it is made with: some of its state is remembered.
    await applyState(endpoint, entity, entity);
    listenTo(endpoint, entity, reportFor(entity.id));
    if (entity.own && !withoutOwn) {
        await startOwn(device, entity);
    }
}

const reportFor = id => values => send({ type: "command", id, ...values });

/** Whether a device of its own would be the same with these settings. What it remembers is not compared. */
function isSameOwn(before, after) {
    const keys = ["port", "passcode", "discriminator", "serialNumber", "uniqueId"];
    return before === after || (before !== undefined && after !== undefined && keys.every(key => before[key] === after[key]));
}

/**
 * Starts an entity's device of its own: a node of its own with nothing but that device on it. One that cannot start
 * says so in the status; the entity stays on the bridge in any case.
 */
async function startOwn(device, entity) {
    const own = { settings: entity.own };
    device.own = own;
    const id = ownNodeId(entity.id);
    let ownNode;
    try {
        // Looked at first: a node that cannot listen does not end cleanly, which would be logged as an error.
        const taken = await portProblem(own.settings.port);
        if (taken) {
            own.failed = taken;
            send({ type: "log", severity: "warning", text: `The device of its own of '${entity.id}' cannot listen on port ${own.settings.port}: ${taken}.` });
            return;
        }

        HandedOutStorage.prepare(id, own.settings.storage, data => send({ type: "storage", id: entity.id, data }));
        ownNode = await ServerNode.create({
            id,
            network: { port: own.settings.port, ble: false },
            // As the computer: nobody can add it to an app until its user asks for it.
            commissioning: { enabled: false, passcode: own.settings.passcode, discriminator: own.settings.discriminator },
            productDescription: { name: entity.name, deviceType: deviceTypeOf(entity.kind) },
            basicInformation: {
                ...basicInformation(entity.name, { ...settings, ...own.settings }),
                reachable: entity.reachable !== false,
            },
        });
        const endpoint = createOwnEndpoint(entity);
        await ownNode.add(endpoint);
        await applyState(endpoint, entity, entity, ownNode);
        listenTo(endpoint, entity, reportFor(entity.id));
        own.pairable = new Pairable(ownNode);
        await ownNode.start();
        own.node = ownNode;
        own.endpoint = endpoint;
    } catch (error) {
        own.pairable = undefined;
        own.failed = failureCode(error);
        send({ type: "log", severity: "error", text: `The device of its own of '${entity.id}' did not start: ${problem(error)}` });
        try {
            await ownNode?.close();
        } catch {
            // It did not start; there is nothing to end.
        }
    }
}

/**
 * Why a port cannot be listened on, as failureCode says it, or undefined when it can be as far as can be told here.
 * Bound as matter.js binds it: IPv6 alone, and IPv4.
 */
async function portProblem(port) {
    for (const options of [{ type: "udp6", ipv6Only: true }, { type: "udp4" }]) {
        const socket = createSocket(options);
        try {
            await new Promise((resolve, reject) => {
                socket.once("error", reject);
                socket.bind(port, resolve);
            });
        } catch (error) {
            // Anything else, such as a computer without IPv6, is for matter.js to find out.
            if (error.code === "EADDRINUSE" || error.code === "EACCES") {
                return failureCode(error);
            }
        } finally {
            try {
                socket.close();
            } catch {
                // It never got to listen.
            }
        }
    }

    return undefined;
}

/**
 * Ends an entity's device of its own. `forget` when it is taken away for good: it leaves the apps it is in, which are
 * told so, and what it remembered goes. Otherwise it is only away, as its entity is, and comes back as it was.
 */
async function stopOwn(device, { forget = false } = {}) {
    const own = device.own;
    device.own = undefined;
    if (!own?.pairable) {
        return;
    }

    if (forget) {
        await own.pairable.leaveAll();
        HandedOutStorage.forget(ownNodeId(device.entity.id));
    }

    try {
        await own.pairable.close();
    } catch (error) {
        send({ type: "log", severity: "warning", text: problem(error) });
    }
}

/** The computer's node is "hada"; a device's of its own can never be called that. */
const ownNodeId = id => `own-${id}`;

/** Takes a device away, with its device of its own, which only goes away for as long as the entity does. */
async function removeEntity(id) {
    const device = devices.get(id);
    if (device) {
        devices.delete(id);
        await stopOwn(device);
        await device.endpoint.delete();
    }
}

async function setState({ id, state, reachable }) {
    const device = devices.get(id);
    if (device) {
        await applyState(device.endpoint, device.entity, { state, reachable });
        if (device.own?.node) {
            await applyState(device.own.endpoint, device.entity, { state, reachable }, device.own.node);
        }
    }
}

async function pressed(id) {
    const device = devices.get(id);
    if (device?.entity.kind === "press") {
        await Promise.all([press(device.endpoint), device.own?.node ? press(device.own.endpoint) : undefined]);
    }
}

/** The computer, or the device of its own of the entity with that id. */
function pairableOf(id) {
    return id === undefined || id === null ? computer : devices.get(id)?.own?.pairable;
}

/**
 * A node that can be added to apps: the computer, or a device of its own. Each has its codes, its pairing window and
 * the apps it is in.
 */
class Pairable {
    #endsAt;
    #timer;

    constructor(pairableNode) {
        this.node = pairableNode;
        pairableNode.events.commissioning.fabricsChanged.on(() => {
            // The pairing that made the change has closed the window by itself.
            if (!this.isPairingOpen) {
                this.#forgetPairing();
            }

            sendStatus();
        });
    }

    get isPairingOpen() {
        return this.node.env.has(DeviceCommissioner) && this.node.env.get(DeviceCommissioner).windowStatus !== 0;
    }

    async openPairing() {
        // Opened anew, also when an app it is in has opened it to add it to another: the codes are the user's here.
        if (this.isPairingOpen) {
            await this.node.env.get(DeviceCommissioner).endCommissioning();
        }

        await this.node.act(agent => agent.commissioning.enterCommissionableMode());
        clearInterval(this.#timer);
        const ends = Date.now() + PAIRING_MINUTES * 60_000;
        this.#endsAt = new Date(ends).toISOString();

        // Closed here, and not only by Matter, which leaves a device that is in no app yet open for 48 hours. Matter
        // closes it earlier by itself when someone keeps trying wrong codes, which is told as well.
        this.#timer = setInterval(() => {
            if (Date.now() >= ends || !this.isPairingOpen) {
                this.closePairing()
                    .then(sendStatus)
                    .catch(error => send({ type: "log", severity: "error", text: problem(error) }));
            }
        }, 1000);
    }

    async closePairing() {
        if (this.isPairingOpen) {
            await this.node.env.get(DeviceCommissioner).endCommissioning();
        }

        this.#forgetPairing();
    }

    async removeFabric(index) {
        await this.node.env.get(FabricManager).maybeFor(index)?.leave();
    }

    async leaveAll() {
        for (const fabric of [...this.node.env.get(FabricManager).fabrics]) {
            await fabric.leave();
        }
    }

    get pairingOpenUntil() {
        return this.isPairingOpen ? this.#endsAt ?? null : null;
    }

    get fabrics() {
        return Object.values(this.node.state.commissioning.fabrics).map(fabric => ({
            index: fabric.fabricIndex,
            vendorId: fabric.rootVendorId,
            label: fabric.label ?? "",
        }));
    }

    async close() {
        this.#forgetPairing();
        await this.node.close();
    }

    #forgetPairing() {
        clearInterval(this.#timer);
        this.#timer = undefined;
        this.#endsAt = undefined;
    }
}

/** Forgets every app the computer and its devices of their own were added to. The devices stay, for the next one. */
async function reset() {
    for (const pairable of [computer, ...[...devices.values()].map(device => device.own?.pairable)]) {
        await pairable?.leaveAll();
    }

    sendStatus();
}

function sendStatus() {
    if (!computer) {
        return;
    }

    send({
        type: "status",
        pairingOpenUntil: computer.pairingOpenUntil,
        fabrics: computer.fabrics,
        devices: devices.size,
        own: Object.fromEntries([...devices].filter(([, device]) => device.own).map(([id, { own }]) => [id, ownStatus(own)])),
    });
}

/** A device of its own: its codes, its pairing window and its apps; or why it did not start. */
function ownStatus({ pairable, failed }) {
    if (!pairable) {
        return { failed: failed ?? "failed", qrCode: null, manualCode: null, pairingOpenUntil: null, fabrics: [] };
    }

    const { qrPairingCode, manualPairingCode } = pairable.node.state.commissioning.pairingCodes;
    return {
        failed: null,
        qrCode: qrPairingCode,
        manualCode: manualPairingCode,
        pairingOpenUntil: pairable.pairingOpenUntil,
        fabrics: pairable.fabrics,
    };
}

async function stop() {
    for (const device of devices.values()) {
        await stopOwn(device);
    }

    try {
        await (computer?.close() ?? node?.close());
    } catch (error) {
        send({ type: "log", severity: "warning", text: problem(error) });
    }

    process.stdout.write("", () => process.exit());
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
