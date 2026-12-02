import { MemoryStorageDriver, fromJson, toJson } from "@matter/general";

/**
 * What Matter has to remember (the controllers paired with, their keys, the numbers of the endpoints). It lives in
 * memory here and is handed to the service after every change, as one text, for the service to encrypt and keep: this
 * process may not write files.
 *
 * Each node has its own, by the namespace matter.js opens it with, which is the node's id: the computer's, and that of
 * every device of its own.
 */
export class HandedOutStorage extends MemoryStorageDriver {
    static id = "hada";

    /** Namespace → { text, report }. */
    static #nodes = new Map();

    #namespace;
    #pending;

    /**
     * Called before a node is created: what was kept last time, and whom to tell about changes. What this process has
     * from earlier in its run is newer than what it is given, which may not have taken in its last change yet.
     */
    static prepare(namespace, text, report) {
        const known = this.#nodes.get(namespace);
        this.#nodes.set(namespace, { text: known?.text ?? text ?? "", report });
    }

    /** A node that is taken away for good: what it remembered goes, and no change of it is told any more. */
    static forget(namespace) {
        this.#nodes.delete(namespace);
    }

    static create(namespace) {
        const name = typeof namespace === "string" ? namespace : namespace.namespace;
        const text = this.#nodes.get(name)?.text;
        const storage = new HandedOutStorage(text ? fromJson(text) : {});
        storage.#namespace = name;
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
        clearTimeout(this.#pending);
        this.#pending = undefined;
        const node = HandedOutStorage.#nodes.get(this.#namespace);
        const text = toJson(this.store);
        if (node && text !== node.text) {
            node.text = text;
            node.report(text);
        }
    }

    async close() {
        this.flush();
        await super.close();
    }

    // Changes come in bursts; one report for a burst is enough.
    #changed() {
        this.#pending ??= setTimeout(() => this.flush(), 200);
    }
}
