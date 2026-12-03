// Bundles the bridge into one file that needs no node_modules: dist/bridge.mjs.
import { build } from "esbuild";
import { readFile } from "node:fs/promises";

// matter.js can keep its storage in SQLite, under Bun too. The bridge has a storage of its own (storage.mjs), and the
// import of Bun's SQLite, which Node cannot resolve, must not be there.
const withoutBun = {
    name: "without-bun",
    setup(build) {
        build.onResolve({ filter: /^bun:/ }, args => ({ path: args.path, namespace: "bun" }));
        build.onLoad({ filter: /.*/, namespace: "bun" }, () => ({
            contents: "export const constants = {}; export const Database = undefined;",
        }));
    },
};

// When the bridge starts again, matter.js reaches each app it was in to take up the app's subscription, so that the app
// goes on seeing what changes. It gives itself 2 seconds for that, and finding an app on the network took up to 3 here:
// missed, the app sees no change until its subscription runs out and it subscribes again, a minute and more later.
// The 2 seconds are a constant of matter.js, given more time here; the build fails if matter.js no longer has it. The
// node is announced on the network only after that, and so up to this much later while an app cannot be reached.
const REESTABLISHMENT = {
    file: /[\\/]behavior[\\/]system[\\/]subscriptions[\\/]SubscriptionsServer\.js$/,
    from: "const REESTABLISH_SUBSCRIPTIONS_TIMEOUT = Seconds(2);",
    to: "const REESTABLISH_SUBSCRIPTIONS_TIMEOUT = Seconds(10);",
};
let reestablishmentGiven = false;
const longerReestablishment = {
    name: "longer-reestablishment",
    setup(build) {
        build.onLoad({ filter: REESTABLISHMENT.file }, async args => {
            const text = await readFile(args.path, "utf8");
            if (!text.includes(REESTABLISHMENT.from)) {
                throw new Error(`matter.js no longer has '${REESTABLISHMENT.from}' in ${args.path}.`);
            }

            reestablishmentGiven = true;
            return { contents: text.replace(REESTABLISHMENT.from, REESTABLISHMENT.to), loader: "js" };
        });
    },
};

await build({
    entryPoints: ["bridge.mjs"],
    outfile: "dist/bridge.mjs",
    bundle: true,
    platform: "node",
    target: "node24",
    format: "esm",
    minifySyntax: true,
    minifyWhitespace: true,
    // matter.js looks some things up by the names of functions and classes.
    keepNames: true,
    legalComments: "none",
    plugins: [withoutBun, longerReestablishment],
    // Some of matter.js' dependencies are CommonJS and expect "require" to be there.
    banner: { js: "import{createRequire as __createRequire}from'node:module';const require=__createRequire(import.meta.url);" },
});

if (!reestablishmentGiven) {
    throw new Error("matter.js' SubscriptionsServer was not in the bundle: the time to take up subscriptions is not given.");
}
