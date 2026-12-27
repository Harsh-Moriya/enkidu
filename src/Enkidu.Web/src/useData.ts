import { useCallback, useEffect, useState } from 'react';
import {
  agents,
  conversations,
  pending,
  runsEndedAfter,
  spaces,
  status,
  tasks,
  type Conversation,
  type Named,
  type Pending,
  type Run,
  type Tasks,
} from './api';

const notices = ['ready', 'approval.requested', 'approval.resolved', 'run.ended', 'chat.unwatched'];

export interface Finished {
  task: string;
  run: Run;
}

/** What every screen draws on: the chats, what waits for the user, the tasks, and the names of agents and spaces. */
export function useData(visible: boolean) {
  const [chats, setChats] = useState<Conversation[] | null>(null);
  const [waiting, setWaiting] = useState<Pending[]>([]);
  const [planned, setPlanned] = useState<Tasks | null>(null);
  const [finished, setFinished] = useState<Finished[]>([]);
  const [names, setNames] = useState<{ agents: Named[]; spaces: Named[] }>({ agents: [], spaces: [] });

  const refresh = useCallback(() => {
    const midnight = new Date();
    midnight.setHours(0, 0, 0, 0);
    // What could not be read keeps what was there; the next look tries again.
    conversations().then(setChats, () => {});
    pending().then(setWaiting, () => {});
    tasks().then(setPlanned, () => {});
    runsEndedAfter(midnight).then(setFinished, () => {});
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

  // A task that starts or is released, and a reply that ends in a chat that is open, send no notice, so the app looks again.
  const running = chats?.some(chat => chat.running) ?? false;
  useEffect(() => {
    if (!visible) {
      return;
    }

    const timer = setInterval(refresh, running ? 4000 : 30_000);
    return () => clearInterval(timer);
  }, [visible, running, refresh]);

  return { chats, waiting, planned, finished, ...names, refresh };
}
