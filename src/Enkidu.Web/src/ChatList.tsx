import { useEffect, useRef, useState } from 'react';
import { change, conversations, exportUrl, said, type Conversation, type Named, type Pending } from './api';
import { ChatMenu } from './ChatMenu';
import { Icon } from './Icon';
import { Menu } from './Menu';
import { about, when } from './names';
import { Older } from './Older';
import { edited, extended, refreshed, type Listed } from './pages';
import type { Point } from './place';
import { goInstead } from './route';
import { shown } from './skills';

interface Props {
  chats: Conversation[] | null;
  /** Where the list is read on from; null when all of it is read. */
  next: string | null;
  older: () => Promise<void>;
  onEdit: (id: string, chat: Conversation | null) => void;
  onUnarchived: () => void;
  waiting: Pending[];
  agents: Named[];
  spaces: Named[];
  open: string | null;
  wide: boolean;
  onNew: () => void;
  onChanged: () => void;
}

export function ChatList({ chats, next, older, onEdit, onUnarchived, waiting, agents, spaces, open, wide, onNew, onChanged }: Props) {
  const [query, setQuery] = useState('');
  const [archived, setArchived] = useState(false);
  const [found, setFound] = useState<{ asked: string; list: Listed } | null>(null);
  const search = useRef<HTMLInputElement>(null);
  const [held, setHeld] = useState<{ chat: Conversation; at: Point; box: DOMRect } | null>(null);
  // A chat whose new name is asked for, or whether it is to be deleted.
  const [asking, setAsking] = useState<{ chat: Conversation; first: 'rename' | 'delete' } | null>(null);
  const [problem, setProblem] = useState('');
  // The service looks for words, and takes a query without one for a mistake.
  const words = /[\p{L}\p{N}]/u.test(query) ? query.trim() : '';

  // The chats of the list are read already; a search and the archived ones are asked for.
  const asked = words || archived ? `${archived} ${words}` : '';

  useEffect(() => {
    if (!asked) {
      return;
    }

    let current = true;
    // Words are waited for while they are being typed.
    const timer = setTimeout(
      () => {
        conversations(words, archived).then(
          first => current && setFound(now => ({ asked, list: refreshed(now?.asked === asked ? now.list : null, first) })),
          () => {},
        );
      },
      words ? 250 : 0,
    );
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [asked, words, archived, chats]);

  useEffect(() => {
    const key = (event: KeyboardEvent) => {
      if (event.key === 'k' && (event.ctrlKey || event.metaKey)) {
        event.preventDefault();
        search.current?.focus();
      }
    };
    addEventListener('keydown', key);
    return () => removeEventListener('keydown', key);
  }, []);

  const searched = found?.asked === asked ? found.list : null;
  const listed = asked ? (searched?.items ?? null) : chats;
  const after = asked ? (searched?.next ?? null) : next;

  async function readOn() {
    if (!asked) {
      await older();
    } else if (after) {
      const page = await conversations(words, archived, after);
      setFound(now => (now?.asked === asked ? { asked, list: extended(now.list, page) } : now));
    }
  }

  // Shown at once in whichever of the two lists is on the screen.
  function show(id: string, chat: Conversation | null) {
    onEdit(id, chat);
    setFound(now => now && { ...now, list: edited(now.list, id, chat) });
  }
  const title = (chat: Conversation) => chat.title ?? shown(chat.preview ?? 'New chat');
  const inside = (chat: Conversation) => (
    <>
      <span className={dot(chat, waiting)} />
      <span>
        <span className="t">{title(chat)}</span>
        <span className="small">
          {words && chat.snippet ? chat.snippet : [about(chat, agents, spaces), when(chat.updatedAt)].join(' · ')}
        </span>
      </span>
    </>
  );

  // The open chat's screen is left when it goes out of the list.
  function gone(chat: Conversation) {
    show(chat.id, null);
    onChanged();
    if (chat.id === open) {
      goInstead('/chats');
    }
  }

  function ask(first: 'rename' | 'delete') {
    setAsking({ chat: held!.chat, first });
    setHeld(null);
  }

  async function shelve(chat: Conversation) {
    setHeld(null);
    setProblem('');
    try {
      await change(chat.id, { archived: !chat.archivedAt });
      if (chat.archivedAt) {
        show(chat.id, null);
        onUnarchived();
        onChanged();
      } else {
        gone(chat);
      }
    } catch (failure) {
      setProblem(said(failure));
    }
  }
  const box = (
    <input
      ref={search}
      type="search"
      className="input"
      aria-label="Search"
      placeholder={wide ? 'Search what was said (Ctrl K)' : 'Search what was said'}
      value={query}
      onChange={event => setQuery(event.target.value)}
    />
  );
  const which = (
    <div className="seg">
      {[false, true].map(value => (
        <button key={String(value)} type="button" aria-pressed={archived === value} onClick={() => setArchived(value)}>
          {value ? 'Archived' : 'Active'}
        </button>
      ))}
    </div>
  );

  return (
    <>
      {/* On a computer the search stays put as well, with the chats scrolling under it. */}
      {wide ? (
        <div className="top">
          <button type="button" className="btn go" onClick={onNew}>
            New chat
          </button>
          {box}
          {which}
        </div>
      ) : (
        <header className="bar">
          <h1>Chats</h1>
          <button type="button" className="icon" aria-label="New chat" onClick={onNew}>
            <Icon name="plus" />
          </button>
        </header>
      )}
      <div className="scroll">
        {!wide && box}
        {!wide && which}
        {problem && (
          <p className="note problem" role="alert">
            {problem}
          </p>
        )}
        {listed && listed.length > 0 && (
          <nav className="list" aria-label="Chats">
            {listed.map(chat => (
              <a
                key={chat.id}
                className="row holdable"
                href={`#/chat/${chat.id}`}
                aria-current={chat.id === open ? 'page' : undefined}
                onContextMenu={event => {
                  event.preventDefault();
                  const box = event.currentTarget.getBoundingClientRect();
                  setHeld({ chat, at: { x: event.clientX, y: event.clientY }, box });
                }}
              >
                {inside(chat)}
              </a>
            ))}
          </nav>
        )}
        {after && (
          <Older after={after} read={readOn}>
            Loading older chats…
          </Older>
        )}
        {listed?.length === 0 && <p className="note">{words ? 'No chat says that.' : archived ? 'Nothing is archived.' : 'No chats yet.'}</p>}
      </div>
      {held && (
        <Menu
          label="Chat"
          at={held.at}
          lifted={{ box: held.box, row: <div className="row">{inside(held.chat)}</div> }}
          onClose={() => setHeld(null)}
        >
          <button type="button" onClick={() => ask('rename')}>
            <Icon name="pen" />
            Rename
          </button>
          <button type="button" onClick={() => void shelve(held.chat)}>
            <Icon name="box" />
            {held.chat.archivedAt ? 'Unarchive' : 'Archive'}
          </button>
          {/* Shut a moment later: a link taken away while it is pressed saves nothing. */}
          <a href={exportUrl(held.chat.id)} download={`${held.chat.title ?? 'chat'}.md`} onClick={() => setTimeout(() => setHeld(null))}>
            <Icon name="save" />
            Export
          </a>
          <hr />
          <button type="button" className="bad" onClick={() => ask('delete')}>
            <Icon name="bin" />
            Delete
          </button>
        </Menu>
      )}
      {asking && (
        <ChatMenu
          chat={asking.chat}
          first={asking.first}
          onClose={() => setAsking(null)}
          onChange={changed => {
            show(changed.id, changed);
            onChanged();
          }}
          onGone={() => gone(asking.chat)}
        />
      )}
    </>
  );
}

function dot(chat: Conversation, waiting: Pending[]) {
  if (waiting.some(one => one.conversationId === chat.id)) {
    return 'dot warn';
  }

  return chat.running ? 'dot live' : 'dot';
}
