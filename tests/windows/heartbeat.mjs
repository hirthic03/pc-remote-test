// Plays the Night worker with its own writeJson (night-core-v0, src/worker.mjs, lines 350 to 370), as fast as Node can, while our helper follows it.
// The bar: not one heartbeat is lost, whatever the reader does. A program that reads without sharing is the control: it must be seen to do harm.
import { spawn } from 'node:child_process';
import { writeFileSync, renameSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const dll = 'tests/Stage/bin/Release/net10.0/PcRemote.Stage.dll', seconds = Number(process.argv[2] ?? 15), windows = process.platform === 'win32';
let bad = false;
for (const how of ['nobody', 'helper', 'plain', 'rude']) {
  const dir = mkdtempSync(join(tmpdir(), 'beat-')), file = join(dir, 'HEARTBEAT.json');
  let swaps = 0, plainly = 0, lost = 0, longest = 0;
  const writeJson = (data) => {
    const text = JSON.stringify(data, null, 2), temp = `${file}.tmp`;
    try { writeFileSync(temp, text); renameSync(temp, file); swaps++; }
    catch { try { writeFileSync(file, text); plainly++; } catch { lost++; } }
  };
  const beat = (i) => writeJson({ time: new Date().toISOString(), kit_version: '0.4.5', current: { id: 'exam-x', model: 'qwen3.5:9b', done: i, total: 600 }, note: 'working', gpu_temp_c: 61 });
  beat(0);
  let said = '', open = true;
  if (how === 'nobody') setTimeout(() => { open = false; }, seconds * 1000);
  else {
    const reader = how === 'rude' && windows
      ? spawn('powershell.exe', ['-NoProfile', '-Command', `$e=(Get-Date).AddSeconds(${seconds}); $n=0; while((Get-Date) -lt $e){ try { $s=[IO.File]::Open('${file}','Open','Read','None'); $n++; Start-Sleep -Milliseconds 5; $s.Dispose() } catch {} }; $n`])
      : spawn('dotnet', [dll, dir, 'watch', how, file, String(seconds)]);
    reader.stdout.on('data', (d) => { said += d; }); reader.stderr.pipe(process.stderr); reader.on('exit', () => { open = false; });
  }
  let n = 0;
  while (open) {
    for (let k = 0; k < 50; k++) { const t = performance.now(); beat(++n); longest = Math.max(longest, performance.now() - t); }
    await new Promise((r) => setImmediate(r));
  }
  console.log(`${how.padEnd(7)} | heartbeats ${String(n).padStart(6)} | swapped in ${String(swaps).padStart(6)} | written plainly ${String(plainly).padStart(5)} | LOST ${String(lost).padStart(4)} | longest ${longest.toFixed(1).padStart(6)} ms | ${said.trim()}`);
  if ((how === 'helper' || how === 'plain') && lost > 0) bad = true;
  if (how === 'helper' && JSON.parse(said).whole < 5) bad = true;
  if (how === 'rude' && windows && lost === 0) { console.log('The control did no harm, so this test proves nothing.'); bad = true; }
  rmSync(dir, { recursive: true, force: true, maxRetries: 10 });
}
process.exit(bad ? 1 : 0);
