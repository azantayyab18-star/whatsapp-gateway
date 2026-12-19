import { build } from "esbuild";
import { cp, mkdir } from "node:fs/promises";

await mkdir("dist", { recursive: true });
await cp("public", "dist", { recursive: true });
await build({
  entryPoints: ["main.jsx"],
  bundle: true,
  minify: true,
  outfile: "dist/dashboard.js",
});
