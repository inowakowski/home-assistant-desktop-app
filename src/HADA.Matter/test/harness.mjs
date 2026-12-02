// What the tests share: the bundled bridge, run as the service runs it, and a Matter controller, the one matter.js
// has, to pair with it and use it. They talk over this computer's own network, as a hub would.
//
// matter.js is configured before it is loaded, and loaded only here: a test imports what it needs from this module.
import { config } from "@matter/nodejs/config";

config.loadProcessArgv = false;
config.loadConfigFile = false;
config.initializeStorage = false;
config.trapProcessSignals = false;

export const { Crypto, Environment, Logger, LogLevel, MemoryStorageDriver, ServerNode, StorageService } = await import("@matter/main");
export const { ControllerBehavior } = await import("@matter/main/node");
export const { PaseClient } = await import("@matter/main/protocol");
export const { BasicInformationClient } = await import("@matter/main/behaviors/basic-information");
export const { BridgedDeviceBasicInformationClient } = await import("@matter/main/behaviors/bridged-device-basic-information");
export const { BooleanStateClient } = await import("@matter/main/behaviors/boolean-state");
export const { DescriptorClient } = await import("@matter/main/behaviors/descriptor");
export const { IlluminanceMeasurementClient } = await import("@matter/main/behaviors/illuminance-measurement");
export const { LevelControlClient } = await import("@matter/main/behaviors/level-control");
export const { OccupancySensingClient } = await import("@matter/main/behaviors/occupancy-sensing");
export const { OnOffClient } = await import("@matter/main/behaviors/on-off");
export const { PressureMeasurementClient } = await import("@matter/main/behaviors/pressure-measurement");
export const { RelativeHumidityMeasurementClient } = await import("@matter/main/behaviors/relative-humidity-measurement");
export const { AdministratorCommissioningClient } = await import("@matter/main/behaviors/administrator-commissioning");
export const { SwitchClient } = await import("@matter/main/behaviors/switch");
export const { TemperatureMeasurementClient } = await import("@matter/main/behaviors/temperature-measurement");

import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { createSocket } from "node:dgram";
import { once } from "node:events";
import { networkInterfaces } from "node:os";
import { resolve } from "node:path";
import { createInterface } from "node:readline";

Logger.level = LogLevel.ERROR;

const dist = resolve(import.meta.dirname, "../dist");
export const wait = milliseconds => new Promise(done => setTimeout(done, milliseconds));

/** Waits until `check` gives something other than undefined and false. */
export async function until(check, what, seconds = 20) {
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
export async function networkInterface() {
    const socket = createSocket("udp4");
    socket.connect(9, "192.0.2.1");
    await once(socket, "connect");
    const { address } = socket.address();
    socket.close();
    return Object.entries(networkInterfaces()).find(([, addresses]) => addresses.some(one => one.address === address))[0];
}

export async function freePort() {
    const socket = createSocket("udp6");
    socket.bind(0);
    await once(socket, "listening");
    const { port } = socket.address();
    socket.close();
    return port;
}

/** The bridge, run as the service runs it. */
export class Bridge {
    messages = [];

    /** What the computer's node has to remember, as its last `storage` message said. */
    storage = undefined;

    /** The same of each device of its own, by entity id. */
    ownStorage = {};

    constructor() {
        this.process = spawn(process.execPath, ["--permission", `--allow-fs-read=${dist}/*`, `${dist}/bridge.mjs`], {
            stdio: ["pipe", "pipe", "pipe"],
        });
        this.errors = "";
        this.process.stderr.on("data", data => (this.errors += data));
        createInterface({ input: this.process.stdout }).on("line", line => {
            const message = JSON.parse(line);
            if (message.type === "storage" && message.id === undefined) {
                this.storage = message.data;
            } else if (message.type === "storage") {
                this.ownStorage[message.id] = message.data;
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

/** Makes the test process able to be a controller: matter.js' own storage, in memory, and the bridge's network. */
export function prepareController(networkInterfaceName) {
    const storage = Environment.default.get(StorageService);
    storage.registerDriver(MemoryStorageDriver);
    storage.configuredDriver = MemoryStorageDriver.id;
    Environment.default.vars.set("mdns.networkInterface", networkInterfaceName);
}

/** A controller, an app as far as the bridge can tell, which calls itself `label`. */
export async function startController(label, id = "controller") {
    const controller = await ServerNode.create(ServerNode.RootEndpoint.with(ControllerBehavior), {
        id,
        network: { port: await freePort(), ble: false },
        controller: { adminFabricLabel: label, ble: false },
    });
    await controller.start();
    return controller;
}
