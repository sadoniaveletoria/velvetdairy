// Bundles main.js with the Discord SDK and writes it into the worker as a module that exports the script's text.
import { build } from "esbuild";
import { writeFileSync } from "node:fs";
const out = await build({ entryPoints: [new URL("./main.js", import.meta.url).pathname], bundle: true, minify: true, format: "iife", target: "es2020", write: false });
const code = out.outputFiles[0].text;
writeFileSync(new URL("../src/activity-app.gen.js", import.meta.url), `// Built by server/activity/build.mjs. Don't edit.\nexport default ${JSON.stringify(code)};\n`);
console.log(`Milkers Stats script: ${code.length} bytes`);
