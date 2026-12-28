/** A schedule of five fields as a form holds it. */
export interface Schedule {
  every: 'day' | 'weekday' | 'week' | 'month' | 'custom';
  /** HH:mm */
  time: string;
  /** 0 is Sunday. */
  weekday: string;
  /** Of the month. */
  day: string;
  /** What "custom" says. */
  cron: string;
}

export const weekdays = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

const usual: Schedule = { every: 'day', time: '08:00', weekday: '1', day: '1', cron: '' };

/** The choices that say a cron, or else the cron itself as "custom". */
export function scheduleOf(cron: string): Schedule {
  const [minute = '', hour = '', date = '', month = '', weekday = '', ...more] = cron.trim().split(/\s+/);
  const within = (field: string, most: number) => /^\d{1,2}$/.test(field) && Number(field) <= most;
  const custom: Schedule = { ...usual, every: 'custom', cron };
  if (more.length > 0 || month !== '*' || !within(minute, 59) || !within(hour, 23)) {
    return custom;
  }

  const at = { ...usual, time: `${hour.padStart(2, '0')}:${minute.padStart(2, '0')}` };
  if (date === '*') {
    if (weekday === '*') {
      return at;
    }

    if (weekday === '1-5') {
      return { ...at, every: 'weekday' };
    }

    return within(weekday, 7) ? { ...at, every: 'week', weekday: String(Number(weekday) % 7) } : custom;
  }

  return weekday === '*' && within(date, 31) && Number(date) > 0 ? { ...at, every: 'month', day: String(Number(date)) } : custom;
}

export function cronOf({ every, time, weekday, day, cron }: Schedule): string {
  if (every === 'custom') {
    return cron.trim();
  }

  const [hour = 0, minute = 0] = time.split(':').map(Number);
  return `${minute} ${hour} ${every === 'month' ? day : '*'} * ${every === 'week' ? weekday : every === 'weekday' ? '1-5' : '*'}`;
}

export function scheduleWords(cron: string): string {
  const { every, time, weekday, day } = scheduleOf(cron);
  switch (every) {
    case 'day':
      return `every day at ${time}`;
    case 'weekday':
      return `every weekday at ${time}`;
    case 'week':
      return `every ${weekdays[Number(weekday)]} at ${time}`;
    case 'month':
      return `on day ${day} of each month at ${time}`;
    default:
      return `cron ${cron}`;
  }
}
