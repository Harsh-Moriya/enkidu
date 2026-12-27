import type { Named } from './api';

/** An agent as the screens call it: the one that leads is the product itself. */
export const agentName = (agent: Named) => (agent.orchestrator ? 'Enkidu' : agent.name);

/** Who a chat is with and where, in one line. */
export function about(chat: { agentId: string | null; spaceId: string | null }, agents: Named[], spaces: Named[]): string {
  const agent = agents.find(one => one.id === chat.agentId);
  const space = spaces.find(one => one.id === chat.spaceId);
  return [agent ? agentName(agent) : 'Enkidu', space?.name].filter(Boolean).join(' · ');
}

/** When something happened, as short as it can be said. */
export function when(time: string, now = new Date()): string {
  const then = new Date(time);
  const day = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();
  const days = Math.round((day(now) - day(then)) / 86_400_000);
  if (days <= 0) {
    return then.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  }

  if (days === 1) {
    return 'yesterday';
  }

  return then.toLocaleDateString([], days < 7 ? { weekday: 'long' } : { day: 'numeric', month: 'short' });
}
