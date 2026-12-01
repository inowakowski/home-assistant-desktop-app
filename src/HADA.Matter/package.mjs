// Puts together the folder the service runs the bridge from, for one system:
//
//     node package.mjs win-arm64 ../../artifacts/publish/win-arm64/matter
//
// It holds the bundled bridge, Node.js to run it under the name HADA.Matter, and the licenses of both. Node.js is
// downloaded from nodejs.org in the version runtime.json pins, checked against the checksum it pins, and kept in
// artifacts/node for the next time.
//
// To try something out without downloading, HADA_NODE_RUNTIME can name a Node.js that is already there. What is
// released is never built like that.

import { execFileSync } from "node:child_process";
import { createHash } from "node:crypto";
import { chmodSync, copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const [rid, target] = process.argv.slice(2);
const { version, archives } = JSON.parse(readFileSync(join(here, "runtime.json"), "utf8"));
if (!target || !archives[rid]) {
    console.error(`Usage: node package.mjs <${Object.keys(archives).join("|")}> <folder>`);
    process.exit(1);
}

const isWindows = rid.startsWith("win-");
const folder = resolve(target);
rmSync(folder, { recursive: true, force: true });
mkdirSync(folder, { recursive: true });

const bundle = join(here, "dist", "bridge.mjs");
if (!existsSync(bundle)) {
    console.error("The bridge is not built yet: run 'npm ci' and 'npm run build' in src/HADA.Matter first.");
    process.exit(1);
}

copyFileSync(bundle, join(folder, "bridge.mjs"));
const executable = join(folder, isWindows ? "HADA.Matter.exe" : "HADA.Matter");
if (process.env.HADA_NODE_RUNTIME) {
    console.warn(`Packing ${process.env.HADA_NODE_RUNTIME} as it is, unchecked: not for release.`);
    copyFileSync(process.env.HADA_NODE_RUNTIME, executable);
} else {
    const runtime = await nodeRuntime();
    copyFileSync(join(runtime, isWindows ? "node.exe" : join("bin", "node")), executable);
    copyFileSync(join(runtime, "LICENSE"), join(folder, "LICENSE-Node.js.txt"));
}

chmodSync(executable, 0o755);
writeFileSync(join(folder, "LICENSE-matter.js.txt"), licenses());

/** The folder Node.js was unpacked into, downloaded if it was not before. */
async function nodeRuntime() {
    const { name, sha256 } = archives[rid];
    const cache = resolve(here, "../../artifacts/node");
    const base = `node-v${version}-${name}`.replace(/\.(zip|tar\.xz)$/, "");
    const unpacked = join(cache, base);
    if (existsSync(join(unpacked, "LICENSE"))) {
        return unpacked;
    }

    const url = `https://nodejs.org/dist/v${version}/node-v${version}-${name}`;
    console.log(`Downloading ${url}`);
    const response = await fetch(url);
    if (!response.ok) {
        throw new Error(`${url} answered ${response.status}.`);
    }

    const archive = Buffer.from(await response.arrayBuffer());
    const actual = createHash("sha256").update(archive).digest("hex");
    if (actual !== sha256) {
        throw new Error(`${url} has the checksum ${actual}, and not ${sha256} as runtime.json says.`);
    }

    const work = join(cache, `${base}.unpacking`);
    rmSync(work, { recursive: true, force: true });
    mkdirSync(work, { recursive: true });
    writeFileSync(join(work, name), archive);

    // Windows' own tar unpacks zip archives as well.
    const tar = process.platform === "win32" ? join(process.env.SystemRoot, "System32", "tar.exe") : "tar";
    const wanted = isWindows ? "node.exe" : "bin/node";
    execFileSync(tar, ["-xf", name, `${base}/${wanted}`, `${base}/LICENSE`], { cwd: work, stdio: "inherit" });
    rmSync(unpacked, { recursive: true, force: true });
    renameSync(join(work, base), unpacked);
    rmSync(work, { recursive: true, force: true });
    return unpacked;
}

/** The licenses of everything in the bundle. */
function licenses() {
    const modules = join(here, "node_modules");
    const packages = ["@matter", "@noble"].flatMap(scope =>
        existsSync(join(modules, scope)) ? readdirSync(join(modules, scope)).map(name => `${scope}/${name}`) : []);
    const texts = new Map();
    for (const name of packages) {
        const file = join(modules, name, "LICENSE");
        if (!existsSync(file)) {
            throw new Error(`${name} came without its license.`);
        }

        const text = readFileSync(file, "utf8").trim();
        texts.set(text, [...(texts.get(text) ?? []), name]);
    }

    return [...texts].map(([text, names]) => `${names.join(", ")}\n\n${text}\n`).join(`\n${"-".repeat(80)}\n\n`);
}
