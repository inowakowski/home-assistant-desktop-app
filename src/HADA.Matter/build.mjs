// Bundles the bridge into one file that needs no node_modules: dist/bridge.mjs.
import { build } from "esbuild";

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
    plugins: [withoutBun],
    // Some of matter.js' dependencies are CommonJS and expect "require" to be there.
    banner: { js: "import{createRequire as __createRequire}from'node:module';const require=__createRequire(import.meta.url);" },
});
