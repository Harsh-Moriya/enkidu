import { describe, expect, it } from 'vitest';
import { cost, due, repeats } from './names';

describe('a time to come', () => {
  // Built from parts, so that the calendar is the one of wherever this runs.
  const now = new Date(2026, 11, 27, 16, 0);
  const at = (day: number, hour: number) => new Date(2026, 11, day, hour, 0).toISOString();

  it.each([
    [at(27, 17), /^today /],
    [at(27, 23), /^tonight /],
    [at(28, 0), /^tomorrow /],
    [at(31, 9), /^Thursday /],
  ])('%s is said by its day', (time, said) => expect(due(time, now)).toMatch(said));
});

describe('a schedule', () => {
  it.each([
    ['0 2 * * *', 'every day'],
    ['30 7 * * 1-5', 'every weekday'],
    ['0 18 * * 5', 'every week'],
    ['0 9 1 * *', 'every month'],
    ['*/10 * * * *', 'repeats'],
    ['0 9 * 1 *', 'repeats'],
    ['0 9 * * 1,3', 'repeats'],
  ])('%s is %s', (cron, said) => expect(repeats(cron)).toBe(said));
});

it('says a small cost as less than a cent', () => expect([cost(null), cost(0), cost(0.001), cost(0.0123)]).toEqual(['', '$0.00', '<$0.01', '$0.01']));
