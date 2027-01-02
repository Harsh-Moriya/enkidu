import type { Runner, Task, TaskChange } from './api';
import { cronOf, scheduleOf, type Schedule } from './schedule';

/** What the form of a task holds, as its fields hold it. */
export interface TaskFields extends Schedule {
  name: string;
  /** The name of the space a new task is made in; empty for none. */
  space: string;
  title: string;
  prompt: string;
  when: 'none' | 'once' | 'repeats';
  /** yyyy-MM-ddTHH:mm */
  at: string;
  /** Empty for the server's own. */
  timeZone: string;
  agent: string;
  cap: string;
  hold: string;
  catchUp: 'once' | 'skip';
  /** The name of the runner that does it; empty for Enkidu's own agents. */
  runner: string;
  folder: string;
  release: boolean;
}

/** The form of a task, or of a new one. A time that is new takes the given zone, the phone's, since the server's may be another. */
export function formOf(task: Task | null, zone: string): TaskFields {
  const timed = task !== null && (task.cron !== null || task.at !== null);
  return {
    ...scheduleOf(task?.cron ?? '0 8 * * *'),
    name: task?.name ?? '',
    space: task?.space ?? '',
    title: task?.title ?? '',
    prompt: task?.prompt ?? '',
    when: task?.cron ? 'repeats' : task?.at ? 'once' : 'none',
    at: task?.at?.slice(0, 16) ?? '',
    timeZone: timed ? (task.timeZone ?? '') : zone,
    agent: task?.agent ?? '',
    cap: task?.capUsd?.toString() ?? '',
    hold: task?.holdHours?.toString() ?? '',
    catchUp: task?.catchUp ?? 'once',
    runner: task?.runner ?? '',
    folder: task?.folder ?? '',
    release: false,
  };
}

/** Who can do a task, as values and what they are called; empty when there is no runner and the task names none. */
export function runnerChoices(runners: Runner[], chosen: string): [string, string][] {
  const choices = runners.map(runner => [runner.name, runner.title] as [string, string]);
  // One that a task names and nothing provides is kept as it is until another is chosen.
  if (chosen && !runners.some(runner => runner.name === chosen)) {
    choices.push([chosen, `${chosen} (not installed)`]);
  }

  return choices.length > 0 ? [['', 'Enkidu'], ...choices] : [];
}

// The settings a form says, by the names the service takes them by; null for one that is to be absent.
function settings(form: TaskFields) {
  const runner = form.runner || null;
  const number = (written: string) => (written.trim() ? Number(written) : null);
  return {
    agent: runner ? null : form.agent || null,
    cron: form.when === 'repeats' ? cronOf(form) : null,
    at: form.when === 'once' ? form.at : null,
    timeZone: form.when === 'none' ? null : form.timeZone.trim() || null,
    catchUp: form.when === 'repeats' && form.catchUp === 'skip' ? ('skip' as const) : null,
    holdHours: number(form.hold),
    capUsd: number(form.cap),
    runner,
    folder: runner ? form.folder.trim() || null : null,
  };
}

// As the file names them, which is how one is taken out.
const inFile: Partial<Record<keyof ReturnType<typeof settings>, string>> = {
  timeZone: 'timezone',
  catchUp: 'catch_up',
  holdHours: 'hold_hours',
  capUsd: 'cap_usd',
};

/** What to ask of the service for the form: a new task, or what differs from the task as it was. Null when nothing does. */
export function changeOf(form: TaskFields, task: Task | null): TaskChange | null {
  const before = task && formOf(task, '');
  const was = before && settings(before);
  const set: Record<string, string | number> = {};
  const unset: string[] = [];
  for (const [key, value] of Object.entries(settings(form)) as [keyof ReturnType<typeof settings>, string | number | null][]) {
    if (value !== (was?.[key] ?? null)) {
      if (value === null) {
        unset.push(inFile[key] ?? key);
      } else {
        set[key] = value;
      }
    }
  }

  // Its file may say "once" outright, which only a task that repeats may say.
  if (before?.when === 'repeats' && form.when !== 'repeats' && !unset.includes('catch_up')) {
    unset.push('catch_up');
  }

  const title = form.title.trim();
  const prompt = form.prompt.trim();
  if (!task) {
    const name = form.space ? `${form.space}:${form.name.trim()}` : form.name.trim();
    return { name, title, prompt, released: form.release, ...set };
  }

  const change: TaskChange = {
    ...(title === task.title ? {} : { title }),
    ...(prompt === task.prompt.trim() ? {} : { prompt }),
    ...set,
    ...(unset.length > 0 ? { unset } : {}),
  };
  return Object.keys(change).length > 0 ? change : null;
}
