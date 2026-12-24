#!/usr/bin/env bash
# Makes the folder that goes to the PC (out/to-pc): the program in parts, their fingerprint, and the files to double-click.
set -euo pipefail
cd "$(dirname "$0")/.."
in=out/pc-remote; to=out/to-pc
rm -rf out && mkdir -p "$in/app" "$in/setup" "$to/package"
[ -d web/node_modules ] || (cd web && npm ci --no-fund --no-audit)
(cd web && npm run build --silent >/dev/null)
common=(-c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:DebugType=none -v q --nologo)
dotnet publish src/Gateway/Gateway.csproj "${common[@]}" -o "$in/app/gateway"
dotnet publish src/Eyes/Eyes.csproj "${common[@]}" -p:PublishTrimmed=true -o "$in/app/eyes"
find "$in/app" \( -name '*.xml' -o -name '*.pdb' -o -name '*.h' -o -name '*.metal' \) -delete
# The speech engine comes for every kind of machine; this one needs only its own.
find "$in/app/gateway/runtimes" -mindepth 1 -maxdepth 1 ! -name win-x64 -exec rm -r {} + ; rm -rf "$in/app/gateway/kernels"
[ -f "$in/app/gateway/runtimes/win-x64/whisper.dll" ]
cp setup/LICENSE-speech-and-mail.txt "$in/app/gateway/"
py() { if command -v python3 >/dev/null; then python3 "$@"; else python "$@"; fi; }
take() { py - "$@" <<'P'
import sys, zipfile, fnmatch, os
zip, to, want = sys.argv[1], sys.argv[2], sys.argv[3:]
with zipfile.ZipFile(zip) as z:
    for w in want:
        got = [n for n in z.namelist() if fnmatch.fnmatch(n, w)]
        if not got: sys.exit(f'{w} is not in {zip}')
        for n in got: open(os.path.join(to, os.path.basename(n)), 'wb').write(z.read(n))
P
}
# llama.cpp, exactly these two files from its own release page (MIT licence). Only what the server needs goes along.
release=b13598; store=${LLAMA_STORE:-$HOME/.cache/pc-remote}; mkdir -p "$store" "$in/app/llama-cpu" "$in/app/llama-card"
fetch() { local f="llama-$release-bin-win-$1-x64.zip"; [ -f "$store/$f" ] || curl -sSfL --retry 5 -o "$store/$f" "https://github.com/ggml-org/llama.cpp/releases/download/$release/$f"; echo "$2  $store/$f" | sha256sum -c --quiet -; echo "$store/$f"; }
cpu=$(fetch cpu 570a05048497678f732a779620721096a44110b7f1ee064cb8388e02fa875577); card=$(fetch vulkan affdf5a87f6bf6cc6ace883b0c848b80b85fc5303aa399fe3834906fee840fa6)
take "$cpu" "$in/app/llama-cpu" llama-server.exe llama-server-impl.dll llama-common.dll llama.dll mtmd.dll ggml.dll ggml-base.dll 'ggml-cpu-*.dll' libomp.dll LICENSE-LLVM-OpenMP
take "$card" "$in/app/llama-card" ggml-vulkan.dll
cp setup/LICENSE-llama.cpp.txt "$in/app/llama-cpu/"
# What wakes DeepSeek: Node for Windows (the file of nodejs.org, signed by the OpenJS Foundation, taken from the npm registry) and our small program with the open engine code of Atomic Chat (MIT).
node=24.24.0; [ -f "$store/node-$node.exe" ] || (cd "$store" && npm pack --silent "node-win-x64@$node" >/dev/null && tar xzf "node-win-x64-$node.tgz" -O package/bin/node.exe > "node-$node.exe" && rm "node-win-x64-$node.tgz")
echo "48d1892809ac34d21aed7b21b3fbf6d6a4273b34a6637215e02f2d8fcefcb38e  $store/node-$node.exe" | sha256sum -c --quiet -
scripts/think.sh
mkdir -p "$in/app/gateway/think" && cp "$store/node-$node.exe" "$in/app/gateway/think/node.exe" && cp src/Think/dist/think.mjs src/Think/dist/LICENSES.txt "$in/app/gateway/think/"
windows() { sed 's/\r$//; s/$/\r/' "$1" > "$2"; }
for f in common install uninstall at-the-pc; do windows "setup/$f.ps1" "$in/setup/$f.ps1"; done
windows setup/settings.json "$in/setup/settings.json"
(cd "$in" && find . -type f ! -name SHA256SUMS.txt | sed 's#^\./##' | LC_ALL=C sort | while IFS= read -r f; do sha256sum "$f" | sed 's/ \*/  /'; done > SHA256SUMS.txt)
py - "$in" "$to/package/whole.zip" <<'P'
import sys, zipfile, pathlib
root = pathlib.Path(sys.argv[1])
with zipfile.ZipFile(sys.argv[2], 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for f in sorted(p for p in root.rglob('*') if p.is_file()):
        info = zipfile.ZipInfo(f.relative_to(root).as_posix(), (2026, 12, 22, 12, 0, 0)); info.compress_type = zipfile.ZIP_DEFLATED
        z.writestr(info, f.read_bytes())
P
(cd "$to/package" && sha256sum whole.zip | cut -c1-64 > fingerprint.txt && split -b 20000000 -d -a 1 --additional-suffix=.bin whole.zip part- && rm whole.zip)
windows setup/start.ps1 "$to/start.ps1"
windows setup/README.txt "$to/README.txt"
button() { printf '@"%%SystemRoot%%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%%~dp0start.ps1" -Run %s %%*\r\n' "$2" > "$to/$1.cmd"; }
button Install install.ps1; button Uninstall uninstall.ps1
button "New code" "at-the-pc.ps1 -Do new-code"; button "Remove phone" "at-the-pc.ps1 -Do forget-phone"; button "Allow admin" "at-the-pc.ps1 -Do allow-admin"; button "Deny admin" "at-the-pc.ps1 -Do deny-admin"; button "Open door" "at-the-pc.ps1 -Do open-door"
button "New log" "at-the-pc.ps1 -Do new-log"; button Check "at-the-pc.ps1 -Do check"
(cd "$to" && find . -type f | LC_ALL=C sort | while IFS= read -r f; do sha256sum "$f" | sed 's/ \*/  /'; done) > out/to-pc.sha256
du -sh "$to"; cat out/to-pc.sha256
