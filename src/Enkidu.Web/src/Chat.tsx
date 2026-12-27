import { useLayoutEffect, useRef } from 'react';
import { activity } from './activity';
import { imageUrl, send, stop } from './api';
import { Composer } from './Composer';
import { Icon } from './Icon';
import { Markdown } from './Markdown';
import { Question } from './Question';
import { back } from './route';
import type { Item } from './transcript';
import { useChat } from './useChat';

export function Chat({
  id,
  title,
  about,
  visible,
  onChanged,
}: {
  id: string;
  title: string | null;
  about: string;
  visible: boolean;
  onChanged: () => void;
}) {
  const { chat, problem, offline } = useChat(id, visible, onChanged);
  const thread = useRef<HTMLDivElement>(null);
  // New words are followed down, unless the reader has gone back up.
  const atEnd = useRef(true);
  const items = chat?.transcript.items;

  useLayoutEffect(() => {
    if (atEnd.current && thread.current) {
      thread.current.scrollTop = thread.current.scrollHeight;
    }
  }, [items]);

  const current = chat?.transcript.turns[0];
  const last = items?.at(-1);
  // Something says that a reply is coming when nothing else does.
  const thinking = current && last?.kind !== 'approval' && !(last?.kind === 'tool' && last.state === 'running') && last?.kind !== 'reply';

  async function post(text: string) {
    atEnd.current = true;
    await send(id, text);
    onChanged();
  }

  return (
    <>
      <header className="bar chat">
        <button type="button" className="icon back" aria-label="Back" onClick={back}>
          <Icon name="back" />
        </button>
        <h1>
          <span className="title">{title ?? chat?.detail.summary.title ?? chat?.detail.summary.preview ?? 'New chat'}</span>
          <span className="sub">{about}</span>
        </h1>
      </header>
      {offline && <p className="banner">No connection. Trying again…</p>}
      <div
        className="scroll"
        ref={thread}
        onScroll={event => {
          const box = event.currentTarget;
          atEnd.current = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
        }}
      >
        <div className="thread">
          {items?.map(item => <Line key={item.key} item={item} conversationId={id} />)}
          {thinking && (
            <p className="tool">
              <span className="dot live" />
              Thinking
            </p>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
      <Composer onSend={post} onStop={current ? () => void stop(id, current).catch(() => {}) : undefined} />
    </>
  );
}

function Line({ item, conversationId }: { item: Item; conversationId: string }) {
  switch (item.kind) {
    case 'user':
      return (
        <div className="me">
          {item.images.map(image => (
            <img key={image.id} src={imageUrl(conversationId, image.id)} alt="Sent with the message" />
          ))}
          {item.text}
        </div>
      );
    case 'reply':
      return (
        <div className="it">
          <Markdown text={item.text} />
        </div>
      );
    case 'tool': {
      const words = activity(item.name, item.args);
      return (
        <p className={`tool ${item.state}`}>
          {item.state === 'running' ? <span className="dot live" /> : <Icon name={item.state === 'failed' ? 'cross' : 'check'} />}
          <span>{item.state === 'running' ? words.active : item.state === 'failed' ? `${words.active} failed: ${item.why}` : words.done}</span>
        </p>
      );
    }
    case 'approval':
      return <Question conversationId={conversationId} request={item.request} />;
    case 'note':
      return <p className={item.bad ? 'note problem' : 'note'}>{item.text}</p>;
  }
}
