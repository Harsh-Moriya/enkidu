import { useCallback, useEffect, useState } from 'react';
import { agents, conversations, pending, spaces, status, type Conversation, type Named, type Pending } from './api';

const notices = ['ready', 'approval.requested', 'approval.resolved', 'run.ended', 'chat.unwatched'];

/** What every screen draws on: the chats, what waits for the user, and the names of agents and spaces. */
export function useData(visible: boolean) {
  const [chats, setChats] = useState<Conversation[] | null>(null);
  const [waiting, setWaiting] = useState<Pending[]>([]);
  const [names, setNames] = useState<{ agents: Named[]; spaces: Named[] }>({ agents: [], spaces: [] });

  const refresh = useCallback(() => {
    // What could not be read keeps what was there; the next look tries again.
    conversations().then(setChats, () => {});
    pending().then(setWaiting, () => {});
  }, []);

  useEffect(() => {
    if (!visible) {
      return;
    }

    refresh();
    Promise.all([agents(null), spaces()]).then(
      ([allAgents, allSpaces]) => setNames({ agents: allAgents, spaces: allSpaces }),
      () => {},
    );
    const source = new EventSource('/v1/notices');
    for (const type of notices) {
      source.addEventListener(type, refresh);
    }

    source.onerror = () => {
      if (source.readyState === EventSource.CLOSED) {
        void status().catch(() => {});
      }
    };
    return () => source.close();
  }, [visible, refresh]);

  // Nothing announces the end of a reply in a chat that is open somewhere, so the list looks while one is being written.
  const running = chats?.some(chat => chat.running) ?? false;
  useEffect(() => {
    if (!visible || !running) {
      return;
    }

    const timer = setInterval(refresh, 4000);
    return () => clearInterval(timer);
  }, [visible, running, refresh]);

  return { chats, waiting, ...names, refresh };
}
