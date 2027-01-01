import { useEffect, useState } from 'react';
import { conversations, type Conversation, type Space } from './api';
import { Icon } from './Icon';
import { when } from './names';
import { Older } from './Older';
import { PageBar } from './PageBar';
import { shown } from './skills';
import { usePages } from './usePages';

/** Every chat of a space, and those that say what is searched for. */
export function SpaceChats({ id, space, chats }: { id: string; space: Space | undefined; /** Every chat, which says when to read these again. */ chats: Conversation[] | null }) {
  const [typed, setTyped] = useState('');
  const [words, setWords] = useState('');
  // Words are waited for while they are being typed.
  useEffect(() => {
    const timer = setTimeout(() => setWords(typed.trim()), 250);
    return () => clearTimeout(timer);
  }, [typed]);
  const { items, next, more, problem } = usePages(words, before => conversations(words, false, before, id), chats);

  return (
    <>
      <PageBar title="Chats" sub={space && `in ${space.name}`} backTo={`/space/${id}`} />
      <div className="scroll">
        <div className="narrow">
          <input
            type="search"
            className="input"
            aria-label="Search these chats"
            placeholder="Search these chats"
            value={typed}
            onChange={event => setTyped(event.target.value)}
          />
          {items && items.length > 0 && (
            <div className="list">
              {items.map(chat => (
                <a key={chat.id} className="row" href={`#/chat/${chat.id}`}>
                  <span>
                    <span className="t">{chat.title ?? shown(chat.preview ?? 'New chat')}</span>
                    <span className="small">{words && chat.snippet ? chat.snippet : when(chat.updatedAt)}</span>
                  </span>
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {next && (
            <Older after={next} read={more}>
              Loading older chats…
            </Older>
          )}
          {items?.length === 0 && <p className="note">{words ? 'No chat here says that.' : 'No chat here yet.'}</p>}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
