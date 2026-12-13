import { build } from "vite";
import { readFile, writeFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../web-explorer/", import.meta.url));
const page = new URL("../../web-explorer/index.html", import.meta.url);
const original = (await readFile(page, "utf8")).replaceAll("\r\n", "\n");
const start = '  <script type="module" id="explorer">\n';
const end = '  </script>';
const first = original.indexOf(start);
const last = original.indexOf(end, first);
if (first < 0 || last < 0) throw new Error("Missing explorer script block");
const [bundle] = await build({
  root,
  configFile: false,
  publicDir: false,
  build: {
    write: false, target: "es2022", minify: false,
    lib: { entry: "main.ts", formats: ["es"] },
  },
});
const [entry] = bundle.output;
if (bundle.output.length !== 1 || entry.type !== "chunk" || entry.imports.length || entry.dynamicImports.length)
  throw new Error("Explorer must be a self-contained JavaScript module");
const code = entry.code.replaceAll("\r\n", "\n").replace(/<\/script/gi, "<\\/script").trimEnd();
const result = original.slice(0, first + start.length) + code + "\n" + original.slice(last);
if (process.argv.includes("--check")) {
  if (result !== original) throw new Error("Explorer is out of date. Run npm run explorer:sync in sdk/typescript.");
} else if (result !== original) {
  await writeFile(page, result);
}
