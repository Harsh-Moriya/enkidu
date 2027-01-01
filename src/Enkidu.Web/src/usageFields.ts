import type { UsageGroup } from './api';
import { dayOf } from './names';
import { modelName, room } from './models';

/** The first day of so many that end today, as yyyy-MM-dd. */
export function daysAgo(days: number, now = new Date()): string {
  const day = new Date(now.getFullYear(), now.getMonth(), now.getDate() - (days - 1));
  const two = (n: number) => String(n).padStart(2, '0');
  return `${day.getFullYear()}-${two(day.getMonth() + 1)}-${two(day.getDate())}`;
}

const tokens = (count: number) => (count < 1000 ? `${count}` : room(count));

/** The calls behind a sum, in one line. */
export function behind(total: UsageGroup): string {
  const cached = total.inputTokens ? Math.round((total.cachedTokens / total.inputTokens) * 100) : 0;
  return `${total.calls} ${total.calls === 1 ? 'call' : 'calls'} · ${tokens(total.inputTokens)} tokens in, ${tokens(total.outputTokens)} out · ${cached}% cached`;
}

/** What one group is called: a day, an agent, a model, a chat or a purpose. */
export function groupName(group: UsageGroup, by: string): string {
  if (by === 'day') {
    return dayOf(group.key);
  }

  if (by === 'model') {
    return modelName(group.key);
  }

  // What was said before there was a chat belongs to none, and to no agent.
  if (!group.key) {
    return 'outside a chat';
  }

  return group.label ?? (by === 'purpose' ? group.key : by === 'agent' ? 'a removed agent' : 'a deleted chat');
}

/** Each group's part of the whole, from 0 to 100: by what it cost, or by its tokens where nothing says a price. */
export function shares(groups: UsageGroup[]): number[] {
  const priced = groups.some(group => group.costUsd);
  const sizes = groups.map(group => (priced ? (group.costUsd ?? 0) : group.inputTokens + group.outputTokens));
  const all = sizes.reduce((sum, size) => sum + size, 0);
  return sizes.map(size => (all ? Math.round((size / all) * 100) : 0));
}
