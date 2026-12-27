import { useEffect, useRef, useState } from 'react';
import { conversations, type Conversation, type Named, type Pending } from './api';
import { Icon } from './Icon';
import { about, when } from './names';
import { Question } from './Question';

interface Props {
  chats: Conversation[] | null;
  waiting: Pending[];
  agents: Named[];
  spaces: Named[];
  open: string | null;
  wide: boolean;
  onNew: () => void;
  onAnswered: () => void;
}

export function ChatList({ chats, waiting, agents, spaces, open, wide, onNew, onAnswered }: Props) {
  const [query, setQuery] = useState('');
  const [found, setFound] = useState<{ query: string; chats: Conversation[] } | null>(null);
  const search = useRef<HTMLInputElement>(null);
  // The service looks for words, and takes a query without one for a mistake.
  const words = /[\p{L}\p{N}]/u.test(query) ? query.trim() : '';

  useEffect(() => {
    if (!words) {
      return;
    }

    let current = true;
    const timer = setTimeout(() => {
      conversations(words).then(
        items => current && setFound({ query: words, chats: items }),
        () => {},
      );
    }, 250);
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [words]);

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

  const listed = words ? (found?.query === words ? found.chats : null) : chats;
  // The one that is open shows its own questions.
  const cards = waiting.filter(one => !wide || one.conversationId !== open);
  const title = (chat: Conversation) => chat.title ?? chat.preview ?? 'New chat';

  return (
    <>
      {wide ? (
        <div className="top">
          <button type="button" className="btn go" onClick={onNew}>
            New chat
          </button>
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
        <input
          ref={search}
          type="search"
          className="input"
          aria-label="Search"
          placeholder={wide ? 'Search what was said (Ctrl K)' : 'Search what was said'}
          value={query}
          onChange={event => setQuery(event.target.value)}
        />
        {cards.length > 0 && <h2 className="group">Waiting for you</h2>}
        {cards.map(one => {
          const chat = chats?.find(item => item.id === one.conversationId);
          return (
            <Question
              key={one.approvalId}
              conversationId={one.conversationId}
              request={one}
              from={one.task ?? (chat && title(chat))}
              onAnswered={onAnswered}
              more={
                <a className="btn" href={`#/chat/${one.conversationId}`}>
                  Open
                </a>
              }
            />
          );
        })}
        {listed && listed.length > 0 && (
          <nav className="list" aria-label="Chats">
            {listed.map(chat => (
              <a key={chat.id} className="row" href={`#/chat/${chat.id}`} aria-current={chat.id === open ? 'page' : undefined}>
                <span className={dot(chat, waiting)} />
                <span>
                  <span className="t">{title(chat)}</span>
                  <span className="small">
                    {words && chat.snippet ? chat.snippet : [about(chat, agents, spaces), when(chat.updatedAt)].join(' · ')}
                  </span>
                </span>
              </a>
            ))}
          </nav>
        )}
        {listed?.length === 0 && <p className="note">{words ? 'No chat says that.' : 'No chats yet.'}</p>}
      </div>
    </>
  );
}

function dot(chat: Conversation, waiting: Pending[]) {
  if (waiting.some(one => one.conversationId === chat.id)) {
    return 'dot warn';
  }

  return chat.running ? 'dot live' : 'dot';
}
