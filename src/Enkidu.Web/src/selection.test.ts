import { describe, expect, it } from 'vitest';
import { Refusal } from './api';
import { allOrNone, counted, toEach } from './selection';

const names = ['a', 'b', 'c'];

describe('doing the same to several', () => {
  it('goes on past one the service refuses, and names what was left', async () => {
    const { done, problem } = await toEach(names, name => name, async name => {
      if (name === 'b') {
        throw new Refusal('It is in use.', 'conflict');
      }
    });

    expect(done).toEqual(['a', 'c']);
    expect(problem).toBe('Left as they were: b. It is in use.');
    expect((await toEach(names, name => name, async () => {})).problem).toBe('');
  });

  it.each([
    ['a closed passkey prompt', new DOMException('no', 'NotAllowedError')],
    ['a passphrase that was not given', new Refusal('Not confirmed.', 'not_confirmed')],
  ])('stops at %s, so that it is not asked again for each', async (_, failure) => {
    const tried: string[] = [];
    const { done, problem } = await toEach(names, name => name, async name => {
      tried.push(name);
      if (name === 'b') {
        throw failure;
      }
    });

    expect([tried, done]).toEqual([['a', 'b'], ['a']]);
    expect(problem).toContain('Left as they were: b, c.');
  });

  it('says how many', () => {
    expect([counted(1, 'file'), counted(3, 'file')]).toEqual(['1 file', '3 files']);
  });

  it('takes all, and then none', () => {
    expect([...allOrNone(names, new Set(['a']))]).toEqual(names);
    expect([...allOrNone(names, new Set(names))]).toEqual([]);
  });
});
