// npm run dev: the C# server on http://localhost:4000 and the pages on http://localhost:5173.
// Open the second; it passes /api and /uploads on to the first. Ctrl+C stops both.
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const vite = fileURLToPath(new URL('../node_modules/vite/bin/vite.js', import.meta.url));
/** @type {import('node:child_process').ChildProcess[]} */
const children = [];
let stopping = false;

/**
 * @param {string} command
 * @param {string[]} args
 * @param {Record<string, string>} env
 */
function start(command, args, env) {
  const child = spawn(command, args, { cwd: root, stdio: 'inherit', env: { ...process.env, ...env } });
  child.on('exit', (code) => {
    if (!stopping) {
      stopping = true;
      for (const other of children) if (other !== child) other.kill();
      process.exitCode = code ?? 0;
    }
  });
  children.push(child);
}

start('dotnet', ['run', '--project', 'server', '--no-launch-profile'], { ASPNETCORE_ENVIRONMENT: 'Development' });
start(process.execPath, [vite], {});

for (const signal of /** @type {const} */ (['SIGINT', 'SIGTERM'])) {
  process.on(signal, () => {
    stopping = true;
    for (const child of children) child.kill(signal);
  });
}
