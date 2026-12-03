import { AggregatorEndpoint } from "@matter/main/endpoints/aggregator";
import { BridgedDeviceBasicInformationServer } from "@matter/main/behaviors/bridged-device-basic-information";
import { LevelControlServer } from "@matter/main/behaviors/level-control";
import { OccupancySensingServer } from "@matter/main/behaviors/occupancy-sensing";
import { OnOffServer } from "@matter/main/behaviors/on-off";
import { SwitchServer } from "@matter/main/behaviors/switch";
import { ContactSensorDevice } from "@matter/main/devices/contact-sensor";
import { DimmablePlugInUnitDevice, DimmablePlugInUnitRequirements } from "@matter/main/devices/dimmable-plug-in-unit";
import { GenericSwitchDevice } from "@matter/main/devices/generic-switch";
import { HumiditySensorDevice } from "@matter/main/devices/humidity-sensor";
import { LightSensorDevice } from "@matter/main/devices/light-sensor";
import { OccupancySensorDevice } from "@matter/main/devices/occupancy-sensor";
import { OnOffPlugInUnitDevice } from "@matter/main/devices/on-off-plug-in-unit";
import { PressureSensorDevice } from "@matter/main/devices/pressure-sensor";
import { SpeakerDevice } from "@matter/main/devices/speaker";
import { TemperatureSensorDevice } from "@matter/main/devices/temperature-sensor";
import { Endpoint } from "@matter/main";

export { AggregatorEndpoint };

/** How long a button stays on after it was pressed. Long enough for an app to show that something happened. */
const BUTTON_ON_MILLISECONDS = 800;

const MAX_LEVEL = 254;

const levelOf = (value, lowest) => Math.max(lowest, Math.min(MAX_LEVEL, Math.round(value * MAX_LEVEL)));
const valueOf = level => Math.max(0, Math.min(1, level / MAX_LEVEL));
const within = (value, lowest, highest) => Math.max(lowest, Math.min(highest, Math.round(value)));

// A controller's own change, as opposed to one made here to reflect what the computer reports.
const isRemote = context => context?.fabric !== undefined;

/** Whom what controllers ask for is told to: the entity's id, and `on` or `level`. */
let report = () => {};

export function reportCommandsTo(receiver) {
    report = receiver;
}

// What controllers ask for is heard by behaviours of the devices' own, and not by listeners attached to their events
// from outside. When the last app leaves, matter.js resets the node as a new device and makes every behaviour anew:
// a listener from outside would hear nothing from then on, while these are made anew with the rest.

/** On and off, told as they are switched. */
const reportingSwitch = Base => class extends Base {
    initialize() {
        super.initialize();
        this.reactTo(this.events.onOff$Changed, this.#switched);
    }

    #switched(on, _before, context) {
        if (isRemote(context)) {
            report(this.endpoint.id, { on });
        }
    }
};

/** Only ever on for a moment: switching it on is the press, and it goes off by itself. */
const pressedSwitch = Base => class extends Base {
    initialize() {
        super.initialize();
        this.reactTo(this.events.onOff$Changed, this.#switched);
    }

    #switched(on, _before, context) {
        if (!on || !isRemote(context)) {
            return;
        }

        report(this.endpoint.id, { on: true });
        const { endpoint } = this;
        setTimeout(() => endpoint.set({ onOff: { onOff: false } }).catch(() => {}), BUTTON_ON_MILLISECONDS);
    }
};

/** A level, told as it is set. */
const reportingLevel = Base => class extends Base {
    initialize() {
        super.initialize();
        this.reactTo(this.events.currentLevel$Changed, this.#leveled);
    }

    #leveled(level, _before, context) {
        if (level !== null && isRemote(context)) {
            report(this.endpoint.id, { level: valueOf(level) });
        }
    }
};

// Made once, for every device of a kind to share.
const OutletOnOffServer = reportingSwitch(OnOffServer.with("Lighting"));
const ButtonOnOffServer = pressedSwitch(OnOffServer.with("Lighting"));
const DimmerOnOffServer = reportingSwitch(DimmablePlugInUnitRequirements.OnOffServer);
const DimmerLevelControlServer = reportingLevel(DimmablePlugInUnitRequirements.LevelControlServer);
const SpeakerOnOffServer = reportingSwitch(OnOffServer);
const SpeakerLevelControlServer = reportingLevel(LevelControlServer.with("OnOff"));

/**
 * What each kind of device is in Matter. `type` is its device type with the clusters it needs, `state` turns the
 * values the service sends into cluster states.
 */
const KINDS = {
    outlet: {
        type: () => OnOffPlugInUnitDevice.with(BridgedDeviceBasicInformationServer, OutletOnOffServer),
        state: ({ on }) => ({ onOff: { onOff: on === true } }),
    },

    button: {
        type: () => OnOffPlugInUnitDevice.with(BridgedDeviceBasicInformationServer, ButtonOnOffServer),
        state: () => ({ onOff: { onOff: false } }),
    },

    dimmer: {
        type: () => DimmablePlugInUnitDevice.with(
            BridgedDeviceBasicInformationServer, DimmerOnOffServer, DimmerLevelControlServer),
        state: ({ on, level }) => ({
            onOff: { onOff: on ?? (level ?? 0) > 0 },
            levelControl: { currentLevel: levelOf(level ?? 0, 1), minLevel: 1, maxLevel: MAX_LEVEL },
        }),
    },

    speaker: {
        type: () => SpeakerDevice.with(BridgedDeviceBasicInformationServer, SpeakerOnOffServer, SpeakerLevelControlServer),
        state: ({ on, level }) => ({
            onOff: { onOff: on ?? true },
            levelControl: { currentLevel: levelOf(level ?? 0, 0), minLevel: 0, maxLevel: MAX_LEVEL },
        }),
    },

    contact: {
        type: () => ContactSensorDevice.with(BridgedDeviceBasicInformationServer),
        // In Matter, true is "in contact", that is closed; a sensor that is on is an open one.
        state: ({ on }) => ({ booleanState: { stateValue: on !== true } }),
    },

    occupancy: {
        type: () => OccupancySensorDevice.with(
            BridgedDeviceBasicInformationServer, OccupancySensingServer.with("PassiveInfrared")),
        state: ({ on }) => ({ occupancySensing: { occupancy: { occupied: on === true } } }),
    },

    temperature: {
        type: () => TemperatureSensorDevice.with(BridgedDeviceBasicInformationServer),
        state: ({ value }) => ({
            temperatureMeasurement: { measuredValue: value == null ? null : within(value * 100, -27315, 32767) },
        }),
    },

    humidity: {
        type: () => HumiditySensorDevice.with(BridgedDeviceBasicInformationServer),
        state: ({ value }) => ({
            relativeHumidityMeasurement: { measuredValue: value == null ? null : within(value * 100, 0, 10000) },
        }),
    },

    illuminance: {
        type: () => LightSensorDevice.with(BridgedDeviceBasicInformationServer),
        state: ({ value }) => ({
            illuminanceMeasurement: {
                measuredValue: value == null ? null : value < 1 ? 0 : within(10000 * Math.log10(value) + 1, 1, 65534),
            },
        }),
    },

    pressure: {
        // In hectopascals.
        type: () => PressureSensorDevice.with(BridgedDeviceBasicInformationServer),
        state: ({ value }) => ({
            pressureMeasurement: { measuredValue: value == null ? null : within(value, -32767, 32767) },
        }),
    },

    // Something pressed on the computer, for automations to start from.
    press: {
        type: () => GenericSwitchDevice.with(
            BridgedDeviceBasicInformationServer, SwitchServer.with("MomentarySwitch", "MomentarySwitchRelease")),
        state: () => ({ switch: { numberOfPositions: 2, currentPosition: 0 } }),
    },
};

export function isKnownKind(kind) {
    return Object.hasOwn(KINDS, kind);
}

/** Makes the endpoint of `entity`, to be added to the aggregator. */
export function createEndpoint(entity, product) {
    const kind = KINDS[entity.kind];
    const endpoint = new Endpoint(kind.type(), {
        id: entity.id,
        ...kind.state(entity.state ?? {}),
        bridgedDeviceBasicInformation: {
            nodeLabel: entity.name,
            productName: entity.name,
            vendorName: product.vendorName,
            serialNumber: `${product.serialNumber}-${entity.id}`.slice(-32),
            uniqueId: entity.uniqueId,
            reachable: entity.reachable !== false,
        },
    });
    return endpoint;
}

/** Brings an endpoint in line with what the service says of its entity. */
export async function applyState(endpoint, entity, { state, reachable, name }) {
    const changes = state === undefined ? {} : KINDS[entity.kind].state(state);
    for (const fixed of ["minLevel", "maxLevel"]) {
        delete changes.levelControl?.[fixed];
    }

    delete changes.switch;
    const description = {};
    if (reachable !== undefined) {
        description.reachable = reachable;
    }

    if (name !== undefined) {
        description.nodeLabel = name;
    }

    await endpoint.set({ ...changes, bridgedDeviceBasicInformation: description });
}

export async function press(endpoint) {
    await endpoint.set({ switch: { currentPosition: 1 } });
    await new Promise(resolve => setTimeout(resolve, 150));
    await endpoint.set({ switch: { currentPosition: 0 } });
}
