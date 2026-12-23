#!/usr/bin/env bash
# Puts the small program that wakes DeepSeek into one file, with the licences of all that is in it.
set -euo pipefail
cd "$(dirname "$0")/../src/Think"
[ -d node_modules ] || npm ci --no-fund --no-audit --silent
npm run build --silent
node -e '
const fs = require("fs"), path = require("path"), found = new Set();
for (const f of Object.keys(JSON.parse(fs.readFileSync("dist/meta.json", "utf8")).inputs)) { const m = /^(.*node_modules\/(?:@[^/]+\/)?[^/]+)\//.exec(f); if (m) found.add(m[1]); }
let all = "think.mjs is a part of PC Remote. It holds code of these open projects:\n";
for (const d of [...found].sort()) { const p = JSON.parse(fs.readFileSync(path.join(d, "package.json"), "utf8")), l = fs.readdirSync(d).find((n) => /^licen[sc]e/i.test(n)); all += `\n\n===== ${p.name} ${p.version} (${p.license}) =====\n${l ? fs.readFileSync(path.join(d, l), "utf8").trim() : "Its package names this licence and holds no text of it."}\n`; }
all += "\n\n===== Node.js 24.24.0 (MIT, and the licences of the parts in it) =====\nCopyright Node.js contributors. The whole text: https://github.com/nodejs/node/blob/v24.24.0/LICENSE\n";
fs.writeFileSync("dist/LICENSES.txt", all); fs.rmSync("dist/meta.json");'
