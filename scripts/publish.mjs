// npm run publish: everything a real server needs, in out/. Run it there with `dotnet out/Cubby.dll`,
// from a folder that holds the .env file; the database goes in data/ beside it.
import { execFileSync } from 'node:child_process';
import { cpSync, rmSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const vite = fileURLToPath(new URL('../node_modules/vite/bin/vite.js', import.meta.url));
/** @param {string} command @param {string[]} args */
const run = (command, args) => execFileSync(command, args, { cwd: root, stdio: 'inherit' });

rmSync(new URL('../out', import.meta.url), { recursive: true, force: true });
run(process.execPath, [vite, 'build']);
run('dotnet', ['publish', 'server', '-c', 'Release', '-o', 'out']);
cpSync(new URL('../client/dist', import.meta.url), new URL('../out/client', import.meta.url), { recursive: true });
cpSync(new URL('../core/seed.json', import.meta.url), new URL('../out/seed.json', import.meta.url));
console.log('\nReady in out/. On the server, run: dotnet out/Cubby.dll');
