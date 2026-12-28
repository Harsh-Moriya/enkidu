import type { Named } from './api';

/** An agent as the screens call it: the one that leads is the product itself. */
export const agentName = (agent: Named) => (agent.orchestrator ? 'Enkidu' : agent.name);

/** Who a chat is with and where, in one line. */
export function about(chat: { agentId: string | null; spaceId: string | null }, agents: Named[], spaces: Named[]): string {
  const agent = agents.find(one => one.id === chat.agentId);
  const space = spaces.find(one => one.id === chat.spaceId);
  return [agent ? agentName(agent) : 'Enkidu', space?.name].filter(Boolean).join(' · ');
}

const clock = (time: Date) => time.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });

/** How many days apart the two are on the calendar; positive when the second is later. */
function daysBetween(from: Date, to: Date): number {
  const day = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();
  return Math.round((day(to) - day(from)) / 86_400_000);
}

/** When something is going to happen, such as "tomorrow 07:00". */
export function due(time: string, now = new Date()): string {
  const then = new Date(time);
  const days = daysBetween(now, then);
  const day =
    days <= 0
      ? then.getHours() >= 18
        ? 'tonight'
        : 'today'
      : days === 1
        ? 'tomorrow'
        : then.toLocaleDateString('en-GB', days < 7 ? { weekday: 'long' } : { day: 'numeric', month: 'short' });
  return `${day} ${clock(then)}`;
}

/** How often a schedule of five fields comes round, in words where there are plain ones. */
export function repeats(cron: string): string {
  const [minute, hour, date, month, weekday] = cron.trim().split(/\s+/);
  const once = (field: string | undefined) => /^\w+$/.test(field ?? '');
  if (month !== '*' || !once(minute) || !once(hour)) {
    return 'repeats';
  }

  if (date === '*') {
    if (weekday === '*') {
      return 'every day';
    }

    if (/^(1-5|mon-fri)$/i.test(weekday ?? '')) {
      return 'every weekday';
    }

    return once(weekday) ? 'every week' : 'repeats';
  }

  return weekday === '*' && once(date) ? 'every month' : 'repeats';
}

export const cost = (usd: number | null) => (usd === null ? '' : usd > 0 && usd < 0.005 ? '<$0.01' : `$${usd.toFixed(2)}`);

/** Such as "Sunday evening". */
export function momentOf(now = new Date()): string {
  const hour = now.getHours();
  const part = hour < 5 ? 'night' : hour < 12 ? 'morning' : hour < 18 ? 'afternoon' : 'evening';
  return `${now.toLocaleDateString('en-GB', { weekday: 'long' })} ${part}`;
}

/** A day written as yyyy-MM-dd, as a person says it; empty for none. */
export function dayOf(date: string, now = new Date()): string {
  if (!date) {
    return '';
  }

  const then = new Date(`${date}T00:00:00`);
  const days = daysBetween(then, now);
  return days <= 0 ? 'today' : days === 1 ? 'yesterday' : then.toLocaleDateString('en-GB', { day: 'numeric', month: 'short' });
}

/** When something happened, as short as it can be said. */
export function when(time: string, now = new Date()): string {
  const then = new Date(time);
  const days = daysBetween(then, now);
  if (days <= 0) {
    return clock(then);
  }

  if (days === 1) {
    return 'yesterday';
  }

  return then.toLocaleDateString('en-GB', days < 7 ? { weekday: 'long' } : { day: 'numeric', month: 'short' });
}
