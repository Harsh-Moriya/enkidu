import { useEffect, useState } from 'react';

/** The screen being shown, kept in the address so that the phone's back button goes back a screen. */
export type Route =
  | { view: 'today' }
  | { view: 'list' }
  | { view: 'tasks' }
  | { view: 'task'; id: string }
  | { view: 'taskRuns'; id: string }
  | { view: 'taskForm'; id: string | null }
  | { view: 'chat'; id: string }
  | { view: 'chatFiles'; id: string }
  | { view: 'new'; agentId: string | null; spaceId: string | null }
  | { view: 'more' }
  | { view: 'phone' }
  | { view: 'suggestions'; spaceId: string | null }
  | { view: 'suggestion'; id: string }
  | { view: 'changes'; spaceId: string | null }
  | { view: 'change'; id: string }
  | { view: 'spaces' }
  | { view: 'space'; id: string }
  | { view: 'spaceChats'; id: string }
  | { view: 'spaceTasks'; id: string }
  | { view: 'spaceForm'; id: string | null }
  | { view: 'skills'; spaceId: string | null; chatId: string | null }
  | { view: 'connection'; name: string | null; space: string | null }
  | { view: 'tool'; name: string | null; space: string | null }
  | { view: 'toolDraft'; folder: string }
  | { view: 'knowledge'; spaceId: string | null }
  | { view: 'doc'; path: string; spaceId: string | null }
  | { view: 'docForm'; path: string | null; spaceId: string | null }
  | { view: 'files'; state: string; where: string }
  | { view: 'file'; id: string }
  | { view: 'models' }
  | { view: 'provider'; name: string }
  | { view: 'accounts' }
  | { view: 'google' }
  | { view: 'microsoft' }
  | { view: 'vault' }
  | { view: 'vaultEntry'; name: string }
  | { view: 'vaultForm'; name: string | null }
  | { view: 'telegram' }
  | { view: 'notify' }
  | { view: 'usage'; since: string; by: string }
  | { view: 'server' }
  | { view: 'settings' }
  | { view: 'memory' }
  | { view: 'removed' }
  | { view: 'permissions'; place: string }
  | { view: 'memoryFile'; target: string; space: string | null; agent: string | null }
  | { view: 'agents' }
  | { view: 'agentForm'; id: string | null; space: string | null };

export function parseRoute(hash: string): Route {
  const [path, query] = hash.replace(/^#\/?/, '').split('?');
  const [view, id, more] = (path ?? '').split('/');
  if (view === 'chat' && id) {
    return { view: more === 'files' ? 'chatFiles' : view, id };
  }

  if (view === 'tasks' && id === 'new') {
    return { view: 'taskForm', id: null };
  }

  if (view === 'task' && id) {
    return { view: more === 'edit' ? 'taskForm' : more === 'runs' ? 'taskRuns' : view, id };
  }

  if ((view === 'suggestion' || view === 'change') && id) {
    return { view, id };
  }

  if (view === 'spaces' && id === 'new') {
    return { view: 'spaceForm', id: null };
  }

  if (view === 'space' && id) {
    return { view: more === 'edit' ? 'spaceForm' : more === 'chats' ? 'spaceChats' : more === 'tasks' ? 'spaceTasks' : view, id };
  }

  if (view === 'agents' && id === 'new') {
    return { view: 'agentForm', id: null, space: new URLSearchParams(query).get('space') };
  }

  if (view === 'agent' && id) {
    return { view: 'agentForm', id, space: null };
  }

  // An MCP server or a custom tool, or a new one; the query names the space of one that is a space's.
  if ((view === 'connection' && id) || (view === 'connections' && id === 'new')) {
    return { view: 'connection', name: view === 'connection' ? id! : null, space: new URLSearchParams(query).get('space') };
  }

  if ((view === 'tool' && id) || (view === 'tools' && id === 'new')) {
    return { view: 'tool', name: view === 'tool' ? id! : null, space: new URLSearchParams(query).get('space') };
  }

  const folder = view === 'tooldraft' ? new URLSearchParams(query).get('folder') : null;
  if (folder) {
    return { view: 'toolDraft', folder };
  }

  if (view === 'skills') {
    const asked = new URLSearchParams(query);
    return { view, spaceId: asked.get('space'), chatId: asked.get('chat') };
  }

  if (view === 'suggestions' || view === 'changes' || view === 'knowledge') {
    return { view, spaceId: new URLSearchParams(query).get('space') };
  }

  if (view === 'files') {
    const asked = new URLSearchParams(query);
    return { view, state: asked.get('state') ?? 'present', where: asked.get('where') ?? '' };
  }

  if (view === 'file' && id) {
    return { view, id };
  }

  if (view === 'usage') {
    const asked = new URLSearchParams(query);
    return { view, since: asked.get('since') ?? '30', by: asked.get('by') ?? 'model' };
  }

  if (view === 'accounts' && id === 'google') {
    return { view: 'google' };
  }

  if (view === 'accounts' && id === 'microsoft') {
    return { view: 'microsoft' };
  }

  if (view === 'accounts' || view === 'models' || view === 'vault' || view === 'telegram' || view === 'notify' || view === 'server' || view === 'settings' || view === 'removed') {
    return { view };
  }

  if (view === 'memory') {
    const asked = new URLSearchParams(query);
    const target = asked.get('target');
    return id === 'edit' && target
      ? { view: 'memoryFile', target, space: asked.get('space'), agent: asked.get('agent') }
      : { view };
  }

  // The query names the space or agent whose rules are shown, and is passed to the service as it is.
  if (view === 'permissions') {
    return { view, place: query ?? '' };
  }

  if (view === 'vaultform') {
    return { view: 'vaultForm', name: id ?? null };
  }

  if (view === 'vaultentry' && id) {
    return { view: 'vaultEntry', name: id };
  }

  if (view === 'provider' && id) {
    return { view, name: id };
  }

  // A document's path has slashes of its own, so it goes in what follows the question mark.
  if (view === 'doc' || view === 'docform') {
    const asked = new URLSearchParams(query);
    const at = asked.get('path');
    const spaceId = asked.get('space');
    if (view === 'docform') {
      return { view: 'docForm', path: at, spaceId };
    }

    return at ? { view, path: at, spaceId } : { view: 'knowledge', spaceId };
  }

  if (view === 'new') {
    const chosen = new URLSearchParams(query);
    return { view, agentId: chosen.get('agent'), spaceId: chosen.get('space') };
  }

  if (view === 'chats') {
    return { view: 'list' };
  }

  return view === 'tasks' || view === 'more' || view === 'phone' || view === 'spaces' || view === 'agents' ? { view } : { view: 'today' };
}

export function useRoute(): Route {
  const [hash, setHash] = useState(location.hash);
  useEffect(() => {
    const changed = () => {
      mark();
      setHash(location.hash);
    };
    mark();
    addEventListener('hashchange', changed);
    return () => removeEventListener('hashchange', changed);
  }, []);
  return parseRoute(hash);
}

// Each entry of the history remembers how far into the app it is, so that the back arrow never leaves it.
let depth = -1;

function mark() {
  const state = history.state as { depth?: number } | null;
  if (state?.depth === undefined) {
    depth += 1;
    history.replaceState({ depth }, '');
  } else {
    depth = state.depth;
  }
}

export const go = (to: string) => {
  location.hash = to;
};

/** What the screen before this one had to say, if it went here to say it. */
export const told = () => (history.state as { told?: string } | null)?.told ?? '';

/** Goes to another screen in place of this one, which back then does not return to; `message` is for that screen to show. */
export function goInstead(to: string, message = '') {
  history.replaceState({ ...(history.state as object | null), told: message }, '', `#${to}`);
  dispatchEvent(new HashChangeEvent('hashchange'));
}

export function back(otherwise = '/chats') {
  if (depth > 0) {
    history.back();
  } else {
    goInstead(otherwise);
  }
}

export function useMedia(query: string): boolean {
  const [matches, setMatches] = useState(() => matchMedia(query).matches);
  useEffect(() => {
    const list = matchMedia(query);
    const changed = () => setMatches(list.matches);
    list.addEventListener('change', changed);
    return () => list.removeEventListener('change', changed);
  }, [query]);
  return matches;
}

/** Whether the app is on the screen. Its streams are closed while it is not, so that the service knows nobody is looking. */
export function useVisible(): boolean {
  const [visible, setVisible] = useState(document.visibilityState === 'visible');
  useEffect(() => {
    const changed = () => setVisible(document.visibilityState === 'visible');
    document.addEventListener('visibilitychange', changed);
    return () => document.removeEventListener('visibilitychange', changed);
  }, []);
  return visible;
}
