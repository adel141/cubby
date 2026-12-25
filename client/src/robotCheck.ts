import type { Challenge } from '../../core/types';

// Solves the shop's own robot check. For each puzzle i the page finds a number n where SHA-256("token:i:n") starts
// with `bits` zero bits, and Captcha.cs on the server checks the same sum. This makes a bot work for every try. It
// does not prove that someone is human.

export type Puzzles = Extract<Challenge, { kind: 'box' }>;

/** Round constants and the starting hash: from the cube and square roots of the first primes. */
const K = new Uint32Array(64);
const START = new Uint32Array(8);
{
  let found = 0;
  for (let n = 2; found < 64; n++) {
    let prime = true;
    for (let d = 2; d * d <= n; d++) if (n % d === 0) prime = false;
    if (!prime) continue;
    if (found < 8) START[found] = (Math.sqrt(n) % 1) * 2 ** 32;
    K[found++] = (Math.cbrt(n) % 1) * 2 ** 32;
  }
}
const W = new Uint32Array(64);
const turn = (x: number, by: number) => (x >>> by) | (x << (32 - by));

/** The first 32 bits of SHA-256 of a text in ASCII, which is all the puzzle needs. */
export function firstWord(text: string): number {
  const hash = START.slice();
  const blocks = ((text.length + 8) >> 6) + 1;
  for (let block = 0; block < blocks; block++) {
    W.fill(0, 0, 16);
    for (let i = 0; i < 64; i++) {
      const at = block * 64 + i;
      if (at < text.length) W[i >> 2] |= text.charCodeAt(at) << (24 - (i & 3) * 8);
      else if (at === text.length) W[i >> 2] |= 0x80 << (24 - (i & 3) * 8);
    }
    if (block === blocks - 1) W[15] = text.length * 8;
    for (let i = 16; i < 64; i++) {
      const x = W[i - 15];
      const y = W[i - 2];
      W[i] = W[i - 16] + W[i - 7] + (turn(x, 7) ^ turn(x, 18) ^ (x >>> 3)) + (turn(y, 17) ^ turn(y, 19) ^ (y >>> 10));
    }
    let [a, b, c, d, e, f, g, h] = hash;
    for (let i = 0; i < 64; i++) {
      const one = (h + (turn(e, 6) ^ turn(e, 11) ^ turn(e, 25)) + ((e & f) ^ (~e & g)) + K[i] + W[i]) | 0;
      const two = ((turn(a, 2) ^ turn(a, 13) ^ turn(a, 22)) + ((a & b) ^ (a & c) ^ (b & c))) | 0;
      h = g;
      g = f;
      f = e;
      e = (d + one) | 0;
      d = c;
      c = b;
      b = a;
      a = (one + two) | 0;
    }
    hash[0] += a;
    hash[1] += b;
    hash[2] += c;
    hash[3] += d;
    hash[4] += e;
    hash[5] += f;
    hash[6] += g;
    hash[7] += h;
  }
  return hash[0];
}

const giveWay = () => new Promise<void>((resolve) => setTimeout(resolve, 0));

/** Solves every puzzle, giving way to the page every 12 ms. The answer is "token~n0,n1,…". */
export async function solve({ token, puzzles, bits }: Puzzles, onProgress: (part: number) => void) {
  const numbers: number[] = [];
  let until = performance.now() + 12;
  for (let puzzle = 0; puzzle < puzzles; puzzle++) {
    for (let n = 0; ; n++) {
      if (Math.clz32(firstWord(`${token}:${puzzle}:${n}`)) >= bits) {
        numbers.push(n);
        break;
      }
      if (n % 64 === 0 && performance.now() > until) {
        await giveWay();
        until = performance.now() + 12;
      }
    }
    onProgress((puzzle + 1) / puzzles);
  }
  return `${token}~${numbers.join(',')}`;
}
