import { MemoryStorageDriver, fromJson, toJson } from "@matter/general";

/**
 * What Matter has to remember (the controllers paired with, their keys, the numbers of the endpoints). It lives in
 * memory here and is handed to the service after every change, as one text, for the service to encrypt and keep: this
 * process may not write files.
 */
export class HandedOutStorage extends MemoryStorageDriver {
    static id = "hada";
    static #text = "";
    static #report = () => {};
    static #pending;

    /** Called before the node is created: what was kept last time, and whom to tell about changes. */
    static prepare(text, report) {
        this.#text = text ?? "";
        this.#report = report;
    }

    static create() {
        const storage = new HandedOutStorage(this.#text ? fromJson(this.#text) : {});
        storage.initialize();
        return storage;
    }

    set(...args) {
        super.set(...args);
        this.#changed();
    }

    delete(...args) {
        super.delete(...args);
        this.#changed();
    }

    clearAll(...args) {
        super.clearAll(...args);
        this.#changed();
    }

    /** Reports a change that is still waiting to be. */
    flush() {
        clearTimeout(HandedOutStorage.#pending);
        HandedOutStorage.#pending = undefined;
        const text = toJson(this.store);
        if (text !== HandedOutStorage.#text) {
            HandedOutStorage.#text = text;
            HandedOutStorage.#report(text);
        }
    }

    async close() {
        this.flush();
        await super.close();
    }

    // Changes come in bursts; one report for a burst is enough.
    #changed() {
        HandedOutStorage.#pending ??= setTimeout(() => this.flush(), 200);
    }
}
