// Tries one device of its own with a real app (Smart Life, Google Home, Apple Home, SmartThings, Alexa, Home
// Assistant) before HADA itself can share one. It runs the built bridge as the service would, with a single entity
// that is also a device of its own, and stands in for the service: it opens that device's pairing, shows its code,
// prints what the app asks for and takes it in, and switches the device from here when Enter is pressed.
//
//     npm ci && npm run build
//     node tools/try-own-device.mjs [--kind outlet] [--port 5541] [--bridge-port 5550] [--name "HADA test"] [--forget]
//
// What the device remembers (the apps it is in, their keys) is kept in a file in the system's temporary folder, so
// that it stays in its app through a restart of this tool; --forget starts anew (take it out of the app first).
// Nothing of HADA is used or changed: it is not the service, and HADA may run meanwhile on other ports.

import { spawn } from "node:child_process";
import { randomBytes, randomInt } from "node:crypto";
import { existsSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createSocket } from "node:dgram";
import { once } from "node:events";
import { networkInterfaces, tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { parseArgs } from "node:util";

const { values: options } = parseArgs({
    options: {
        kind: { type: "string", default: "outlet" },
        name: { type: "string", default: "HADA test" },
        port: { type: "string", default: "5541" },
        "bridge-port": { type: "string", default: "5550" },
        state: { type: "string", default: join(tmpdir(), "hada-try-own-device.json") },
        forget: { type: "boolean", default: false },
    },
});

const KINDS = ["outlet", "button", "dimmer", "contact", "occupancy", "temperature", "humidity", "illuminance", "pressure"];
if (!KINDS.includes(options.kind)) {
    console.error(`--kind is one of: ${KINDS.join(", ")}.`);
    process.exit(1);
}

const dist = resolve(import.meta.dirname, "../dist");
if (!existsSync(join(dist, "bridge.mjs"))) {
    console.error("The bridge is not built yet: run 'npm ci' and 'npm run build' in src/HADA.Matter first.");
    process.exit(1);
}

if (options.forget) {
    rmSync(options.state, { force: true });
}

/** Codes and ids made once, and what the bridge wants remembered, as the engine keeps them in MatterState. */
const passcode = () => {
    for (;;) {
        const code = randomInt(1, 99999999);
        if (code !== 12345678 && code !== 87654321 && code % 11111111 !== 0) {
            return code;
        }
    }
};
const saved = existsSync(options.state) ? JSON.parse(readFileSync(options.state, "utf8")) : {};
const kept = {
    computer: saved.computer ?? {
        passcode: passcode(),
        discriminator: randomInt(0, 0x1000),
        serialNumber: randomBytes(8).toString("hex"),
        uniqueId: randomBytes(16).toString("hex"),
    },
    own: saved.own ?? {
        passcode: passcode(),
        discriminator: randomInt(0, 0x1000),
        serialNumber: randomBytes(8).toString("hex"),
        uniqueId: randomBytes(16).toString("hex"),
    },
};
const save = () => writeFileSync(options.state, JSON.stringify(kept));
save();

let state = { on: true, level: 0.5, value: 21 };
const entity = () => ({
    id: "try",
    kind: options.kind,
    name: options.name,
    uniqueId: kept.own.uniqueId,
    state,
    reachable: true,
    own: { ...kept.own, port: Number(options.port), storage: kept.own.storage },
});

const bridge = spawn(process.execPath, ["--permission", `--allow-fs-read=${dist}/*`, join(dist, "bridge.mjs")], {
    stdio: ["pipe", "pipe", "inherit"],
});
const send = message => bridge.stdin.write(JSON.stringify(message) + "\n");
bridge.on("exit", code => {
    console.log(`The bridge ended (${code}).`);
    process.exit(code ?? 0);
});

let shown;
createInterface({ input: bridge.stdout }).on("line", line => {
    const message = JSON.parse(line);
    switch (message.type) {
        case "storage":
            kept[message.id === undefined ? "computer" : "own"].storage = message.data;
            save();
            break;
        case "status":
            show(message.own?.try);
            break;
        case "command":
            // As the engine does: carried out, and the state there is now told back.
            state = { ...state, ...("on" in message ? { on: message.on } : {}), ...("level" in message ? { level: message.level } : {}) };
            console.log(`The app asks for ${JSON.stringify({ on: message.on, level: message.level })}.`);
            send({ type: "state", id: "try", state });
            break;
        case "failed":
            console.error(`The bridge could not start: ${message.text}`);
            break;
        case "log":
            if (message.severity !== "info") {
                console.log(`[${message.severity}] ${message.text}`);
            }

            break;
    }
});

function show(own) {
    if (!own) {
        return;
    }

    if (own.failed) {
        console.log(`The device could not start (${own.failed}); try another --port.`);
        return;
    }

    const now = JSON.stringify({ open: own.pairingOpenUntil, apps: own.fabrics });
    if (now === shown) {
        return;
    }

    shown = now;
    const apps = own.fabrics.map(fabric => `${fabric.label || "(no name)"} (vendor 0x${fabric.vendorId.toString(16)}, ${fabric.index})`);
    console.log(`\nIn apps: ${apps.length ? apps.join(", ") : "none yet"}.`);
    if (own.pairingOpenUntil) {
        console.log(`It can be added until ${new Date(own.pairingOpenUntil).toLocaleTimeString()} with the code ${own.manualCode}`);
        console.log(`(or the QR code with the text ${own.qrCode}).`);
    }

    console.log("Enter: switch it here.  p: open pairing again.  q: quit.");
}

/** The network interface this computer reaches others through, as HADA chooses it: not a VPN's or a virtual one. */
async function networkInterface() {
    const socket = createSocket("udp4");
    socket.connect(9, "192.0.2.1");
    await once(socket, "connect");
    const { address } = socket.address();
    socket.close();
    return Object.entries(networkInterfaces()).find(([, addresses]) => addresses.some(one => one.address === address))?.[0];
}

send({
    type: "start",
    name: "HADA try",
    ...kept.computer,
    port: Number(options["bridge-port"]),
    networkInterface: await networkInterface(),
    softwareVersion: 1,
    softwareVersionString: "try",
    storage: kept.computer.storage,
    entities: [entity()],
});
send({ type: "openPairing", id: "try" });
console.log(`"${options.name}" (${options.kind}) on port ${options.port}. What it remembers is in ${options.state}.`);

createInterface({ input: process.stdin }).on("line", line => {
    switch (line.trim()) {
        case "q":
            bridge.stdin.end();
            break;
        case "p":
            shown = undefined;
            send({ type: "openPairing", id: "try" });
            break;
        default:
            state = { on: !state.on, level: state.on ? 0 : 0.5, value: Math.round((15 + Math.random() * 10) * 10) / 10 };
            console.log(`Switched here: ${JSON.stringify(state)}.`);
            send({ type: "state", id: "try", state });
    }
});
