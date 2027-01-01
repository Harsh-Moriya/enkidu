import { useEffect, useState } from 'react';
import { conversations, type Conversation, type Space } from './api';
import { Icon } from './Icon';
import { when } from './names';
import { Older } from './Older';
import { PageBar } from './PageBar';
import { shown } from './skills';
import { useChatMenu } from './useChatMenu';
import { PickHead, SelectButton, useSelection } from './useSelection';
import { usePages } from './usePages';

/** Every chat of a space, and those that say what is searched for. */
export function SpaceChats({
  id,
  space,
  chats,
  onEdit,
  onUnarchived,
  onChanged,
}: {
  id: string;
  space: Space | undefined;
  /** Every chat, which says when to read these again. */
  chats: Conversation[] | null;
  onEdit: (id: string, chat: Conversation | null) => void;
  onUnarchived: () => void;
  onChanged: () => void;
}) {
  const [typed, setTyped] = useState('');
  const [words, setWords] = useState('');
  // Words are waited for while they are being typed.
  useEffect(() => {
    const timer = setTimeout(() => setWords(typed.trim()), 250);
    return () => clearTimeout(timer);
  }, [typed]);
  const { items, next, more, change, problem } = usePages(words, before => conversations(words, false, before, id), chats);
  const selection = useSelection<Conversation>(items ?? [], chat => chat.id);
  const menu = useChatMenu({
    selection,
    open: null,
    onEdit: (edited, chat) => {
      onEdit(edited, chat);
      change(items => items.flatMap(one => (one.id !== edited ? [one] : chat ? [{ ...chat, snippet: one.snippet }] : [])));
    },
    onUnarchived,
    onChanged,
  });

  return (
    <>
      {selection.on ? (
        <PickHead count={selection.chosen.length} onAll={selection.all} onStop={selection.stop} />
      ) : (
        <PageBar
          title="Chats"
          sub={space && `in ${space.name}`}
          backTo={`/space/${id}`}
          action={items && items.length > 0 && <SelectButton onStart={() => selection.start()} />}
        />
      )}
      <div className="scroll">
        <div className="narrow">
          {!selection.on && (
            <input
              type="search"
              className="input"
              aria-label="Search these chats"
              placeholder="Search these chats"
              value={typed}
              onChange={event => setTyped(event.target.value)}
            />
          )}
          {menu.problem}
          {items && items.length > 0 && (
            <div className="list">
              {items.map(chat => {
                const inside = (
                  <>
                    <span>
                      <span className="t">{chat.title ?? shown(chat.preview ?? 'New chat')}</span>
                      <span className="small">{words && chat.snippet ? chat.snippet : when(chat.updatedAt)}</span>
                    </span>
                    <Icon name="next" />
                  </>
                );
                return selection.on ? (
                  selection.row(chat, inside)
                ) : (
                  <a key={chat.id} className="row holdable" href={`#/chat/${chat.id}`} onContextMenu={menu.hold(chat)}>
                    {inside}
                  </a>
                );
              })}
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
      {menu.picking}
      {menu.menu}
    </>
  );
}
