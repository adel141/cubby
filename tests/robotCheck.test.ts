import { createHash } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { firstWord, solve } from '../client/src/robotCheck';

const sha256First = (text: string) => createHash('sha256').update(text, 'utf8').digest().readUInt32BE(0);

describe('robot check', () => {
  it('works out the first word of SHA-256 as Node does, at every block edge', () => {
    for (const length of [0, 1, 3, 55, 56, 57, 63, 64, 65, 119, 120, 200]) {
      const text = 'abc:7:'.repeat(40).slice(0, length);
      expect(firstWord(text), `${length} characters`).toBe(sha256First(text));
    }
    expect(firstWord('abc')).toBe(0xba7816bf);
  });

  it('finds numbers the server accepts, and reports its progress', async () => {
    const parts: number[] = [];
    const answer = await solve({ kind: 'box', token: 'Zm9vYmFy-token_42', puzzles: 4, bits: 8 }, (part) =>
      parts.push(part),
    );

    const [token, list] = answer.split('~');
    expect(token).toBe('Zm9vYmFy-token_42');
    const numbers = list.split(',');
    expect(numbers).toHaveLength(4);
    numbers.forEach((number, puzzle) => {
      expect(number).toMatch(/^\d{1,12}$/);
      expect(Math.clz32(sha256First(`${token}:${puzzle}:${number}`))).toBeGreaterThanOrEqual(8);
    });
    expect(parts).toEqual([0.25, 0.5, 0.75, 1]);
  });
});
