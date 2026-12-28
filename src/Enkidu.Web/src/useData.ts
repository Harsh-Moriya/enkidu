import { useCallback, useEffect, useState } from 'react';
import {
  agents,
  conversations,
  follow,
  pending,
  runsEndedAfter,
  spaces,
  suggestions,
  tasks,
  type Conversation,
  type Named,
  type Pending,
  type Run,
  type Space,
  type Suggestion,
  type Tasks,
} from './api';

const notices = ['ready', 'approval.requested', 'approval.resolved', 'run.ended', 'chat.unwatched'];

export interface Finished {
  task: string;
  run: Run;
}

/** What every screen draws on: the chats, what waits for the user, the tasks, suggestions, and the names of agents and spaces. */
export function useData(visible: boolean) {
  const [chats, setChats] = useState<Conversation[] | null>(null);
  const [waiting, setWaiting] = useState<Pending[]>([]);
  const [planned, setPlanned] = useState<Tasks | null>(null);
  const [finished, setFinished] = useState<Finished[]>([]);
  const [suggested, setSuggested] = useState<Suggestion[] | null>(null);
  const [names, setNames] = useState<{ agents: Named[]; spaces: Space[] }>({ agents: [], spaces: [] });

  // Waited for after a change to a task, so that the screen that follows shows it.
  const reloadTasks = useCallback(async () => setPlanned(await tasks()), []);
  const reloadSuggestions = useCallback(async () => setSuggested(await suggestions()), []);
  const reloadNames = useCallback(async () => {
    const [allAgents, allSpaces] = await Promise.all([agents(null), spaces()]);
    setNames({ agents: allAgents, spaces: allSpaces });
    return { agents: allAgents, spaces: allSpaces };
  }, []);

  const refresh = useCallback(() => {
    const midnight = new Date();
    midnight.setHours(0, 0, 0, 0);
    // What could not be read keeps what was there; the next look tries again.
    conversations().then(setChats, () => {});
    pending().then(setWaiting, () => {});
    tasks().then(setPlanned, () => {});
    runsEndedAfter(midnight).then(setFinished, () => {});
    suggestions().then(setSuggested, () => {});
    reloadNames().catch(() => {});
  }, [reloadNames]);

  useEffect(() => {
    if (!visible) {
      return;
    }

    refresh();
    return follow(() => '/v1/notices', notices, refresh);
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

  return { chats, waiting, planned, finished, suggested, ...names, refresh, reloadTasks, reloadSuggestions, reloadNames };
}
