import { describe, expect, it } from 'vitest';
import type { Task } from './api';
import { changeOf, formOf, runnerChoices, type TaskFields } from './taskFields';

const task = (more: Partial<Task> = {}): Task => ({
  id: '1',
  name: 'nightly',
  title: 'Nightly',
  prompt: 'tidy up',
  status: 'held',
  agent: null,
  space: null,
  cron: null,
  at: null,
  timeZone: null,
  catchUp: null,
  holdHours: null,
  capUsd: null,
  runner: null,
  folder: null,
  nextDue: null,
  lastRun: null,
  waitingApprovals: 0,
  missed: false,
  ...more,
});

const zone = 'Asia/Kolkata';

const changed = (before: Task, to: Partial<TaskFields>) => changeOf({ ...formOf(before, zone), ...to }, before);

describe('a task form', () => {
  it('makes a task from what was filled in, in the phone\u2019s time zone', () => {
    const form = { ...formOf(null, zone), name: 'brief', space: 'work', title: ' Brief ', prompt: 'write it', when: 'repeats' as const, release: true };
    expect(changeOf(form, null)).toEqual({
      name: 'work:brief',
      title: 'Brief',
      prompt: 'write it',
      released: true,
      cron: '0 8 * * *',
      timeZone: zone,
    });
  });

  it('leaves out what a task with no time does not have', () => {
    const form = { ...formOf(null, zone), name: 'brief', title: 'Brief', prompt: 'write it', cap: '0.5', hold: '2' };
    expect(changeOf(form, null)).toEqual({ name: 'brief', title: 'Brief', prompt: 'write it', released: false, capUsd: 0.5, holdHours: 2 });
  });

  it('changes nothing that was left alone, however its file wrote it', () => {
    const written = task({ cron: '00 08 * * *', catchUp: 'once', capUsd: 1 });
    expect(formOf(written, zone)).toMatchObject({ when: 'repeats', every: 'day', time: '08:00', timeZone: '' });
    expect(changed(written, {})).toBeNull();
    expect(changed(written, { title: 'Every night' })).toEqual({ title: 'Every night' });
  });

  it('takes out what was emptied', () => {
    const full = task({ agent: 'researcher', capUsd: 1, holdHours: 3 });
    expect(changed(full, { agent: '', cap: '', hold: '' })).toEqual({ unset: ['agent', 'hold_hours', 'cap_usd'] });
  });

  it('moves from repeating to once, and to no time', () => {
    const repeats = task({ cron: '0 8 * * *', timeZone: zone, catchUp: 'skip' });
    expect(changed(repeats, { when: 'once', at: '2027-01-02T09:00' })).toEqual({ at: '2027-01-02T09:00', unset: ['cron', 'catch_up'] });
    expect(changed(repeats, { when: 'none' })).toEqual({ unset: ['cron', 'timezone', 'catch_up'] });
    // A file may say "once" outright, which a task that no longer repeats may not.
    expect(changed({ ...repeats, catchUp: 'once' }, { when: 'none' })).toEqual({ unset: ['cron', 'timezone', 'catch_up'] });
  });

  it('gives a task that had no time the phone\u2019s time zone', () => {
    expect(changed(task(), { when: 'once', at: '2027-01-02T09:00' })).toEqual({ at: '2027-01-02T09:00', timeZone: zone });
  });

  it('reads the time of a task that runs once', () => {
    expect(formOf(task({ at: '2027-01-02T09:00:00' }), zone)).toMatchObject({ when: 'once', at: '2027-01-02T09:00', timeZone: '' });
  });

  it('gives a job for a runner a folder and no agent', () => {
    const led = task({ agent: 'researcher' });
    expect(changed(led, { runner: 'day-shift', folder: '/srv/site' })).toEqual({
      runner: 'day-shift',
      folder: '/srv/site',
      unset: ['agent'],
    });
    expect(changed(task({ runner: 'day-shift', folder: '/srv/site' }), { runner: '' })).toEqual({ unset: ['runner', 'folder'] });
  });

  it('keeps a runner the form does not know', () => {
    const night = task({ runner: 'night-shift', folder: '/srv/site' });
    expect(formOf(night, zone).runner).toBe('night-shift');
    expect(changed(night, {})).toBeNull();
    expect(changed(night, { title: 'Every night' })).toEqual({ title: 'Every night' });
    expect(runnerChoices([], 'night-shift')).toEqual([['', 'Enkidu'], ['night-shift', 'night-shift (not installed)']]);
  });

  it('offers no runner when there is none', () => {
    expect(runnerChoices([], '')).toEqual([]);
    expect(runnerChoices([{ name: 'night-shift', title: 'Night shift' }], '')).toEqual([['', 'Enkidu'], ['night-shift', 'Night shift']]);
  });
});
