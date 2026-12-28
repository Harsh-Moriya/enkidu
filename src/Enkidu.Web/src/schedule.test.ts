import { describe, expect, it } from 'vitest';
import { cronOf, scheduleOf, scheduleWords } from './schedule';

describe('a schedule', () => {
  it.each([
    ['0 8 * * *', { every: 'day', time: '08:00' }, 'every day at 08:00'],
    ['30 17 * * 1-5', { every: 'weekday', time: '17:30' }, 'every weekday at 17:30'],
    ['0 9 * * 1', { every: 'week', time: '09:00', weekday: '1' }, 'every Monday at 09:00'],
    ['0 9 * * 7', { every: 'week', time: '09:00', weekday: '0' }, 'every Sunday at 09:00'],
    ['5 0 15 * *', { every: 'month', time: '00:05', day: '15' }, 'on day 15 of each month at 00:05'],
  ])('reads %s', (cron, parts, words) => {
    expect(scheduleOf(cron)).toMatchObject(parts);
    expect(scheduleWords(cron)).toBe(words);
  });

  it.each(['*/5 * * * *', '0 8 * 1 *', '0 8 1 * 1', '0 8,20 * * *', '0 8 * * mon', 'not a cron'])('keeps %s as it was written', cron => {
    expect(scheduleOf(cron)).toMatchObject({ every: 'custom', cron });
    expect(scheduleWords(cron)).toBe(`cron ${cron}`);
  });

  it('writes what was chosen as cron', () => {
    const chosen = { time: '07:05', weekday: '5', day: '2', cron: ' */5 * * * * ' };
    expect((['day', 'weekday', 'week', 'month', 'custom'] as const).map(every => cronOf({ ...chosen, every }))).toEqual([
      '5 7 * * *',
      '5 7 * * 1-5',
      '5 7 * * 5',
      '5 7 2 * *',
      '*/5 * * * *',
    ]);
  });
});
