import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { change, imageUrl, madeIn, stop, type Change, type Conversation, type Made, type Named } from './api';
import { sendWith } from './attach';
import { ChatMenu } from './ChatMenu';
import { Composer } from './Composer';
import { FileCard } from './FileCard';
import { received } from './files';
import { Icon } from './Icon';
import { Markdown } from './Markdown';
import { heldMessage, MessageMenu, type HeldMessage } from './MessageMenu';
import { ModelChoice } from './ModelChoice';
import { ModelSheet } from './ModelSheet';
import { percent } from './models';
import { about } from './names';
import { Older } from './Older';
import { Question } from './Question';
import { back, goInstead } from './route';
import { shown } from './skills';
import { ToolLine } from './ToolLine';
import type { Item } from './transcript';
import { useChat } from './useChat';
import { Viewer } from './Viewer';

// How many of a chat's files are listed until the rest are asked for.
const newest = 10;

export function Chat({
  id,
  title,
  agents,
  spaces,
  visible,
  onChanged,
  onEdit,
  onUnarchived,
  notice,
}: {
  id: string;
  title: string | null;
  agents: Named[];
  spaces: Named[];
  visible: boolean;
  onChanged: () => void;
  /** The list is told what became of the chat, however far down it stands. */
  onEdit: (id: string, chat: Conversation | null) => void;
  onUnarchived: () => void;
  notice: ReactNode;
}) {
  const { chat, problem, offline, changed, reread, older } = useChat(id, visible, onChanged);
  // Which panel is over the chat.
  const [over, setOver] = useState<'menu' | 'model' | null>(null);
  const [held, setHeld] = useState<HeldMessage | null>(null);
  const thread = useRef<HTMLDivElement>(null);
  // What the agent made here, read again when a reply ends.
  const [made, setMade] = useState<Made[]>([]);
  const [all, setAll] = useState(false);
  // New words are followed down, unless the reader has gone back up.
  const atEnd = useRef(true);
  const items = chat?.transcript.items;

  const toEnd = () => {
    if (atEnd.current && thread.current) {
      thread.current.scrollTop = thread.current.scrollHeight;
    }
  };
  // Where the reader is, counted from the end, while earlier messages are put above.
  const fromEnd = useRef<number | null>(null);
  useLayoutEffect(() => {
    const box = thread.current;
    if (fromEnd.current !== null && box) {
      box.scrollTop = box.scrollHeight - fromEnd.current;
      fromEnd.current = null;
    } else {
      toEnd();
    }
  }, [items, made]);
  const keepPlace = () => {
    const box = thread.current;
    fromEnd.current = box && box.scrollHeight - box.scrollTop;
  };

  const current = chat?.transcript.turns[0];
  const last = items?.at(-1);
  // Something says that a reply is coming when nothing else does.
  const thinking = current && last?.kind !== 'approval' && !(last?.kind === 'tool' && last.state === 'running') && last?.kind !== 'reply';

  useEffect(() => {
    let wanted = true;
    madeIn(id).then(
      files => wanted && setMade(files.filter(file => file.state === 'present')),
      () => {},
    );
    return () => {
      wanted = false;
    };
  }, [id, current]);

  const summary = chat?.detail.summary;
  const full = percent(chat?.detail.context);
  const usual = agents.find(agent => agent.id === summary?.agentId)?.model ?? null;

  async function choose(asked: Change) {
    changed(await change(id, asked));
    // Another model has another amount of room.
    reread();
    onChanged();
  }

  async function post(text: string, files: File[]) {
    atEnd.current = true;
    await sendWith(id, text, files);
    onChanged();
  }

  return (
    <>
      <header className="bar chat">
        <button type="button" className="icon back" aria-label="Back" onClick={() => back()}>
          <Icon name="back" />
        </button>
        <h1>
          <span className="title">{title ?? summary?.title ?? shown(summary?.preview ?? 'New chat')}</span>
          <span className="sub">{summary && [about(summary, agents, spaces), full ? `context ${full}%` : ''].filter(Boolean).join(' · ')}</span>
        </h1>
        {chat && (
          <button
            type="button"
            className="icon"
            aria-label="Chat menu"
            onClick={() => {
              reread();
              setOver('menu');
            }}
          >
            <Icon name="dots" />
          </button>
        )}
      </header>
      {over === 'menu' && summary && (
        <ChatMenu
          chat={summary}
          context={chat?.detail.context ?? null}
          onClose={() => setOver(now => (now === 'menu' ? null : now))}
          onModel={() => setOver('model')}
          onCompacted={reread}
          onChange={changedTo => {
            changed(changedTo);
            if (summary.archivedAt && !changedTo.archivedAt) {
              onUnarchived();
            } else {
              onEdit(id, changedTo);
            }

            onChanged();
          }}
          onGone={() => {
            onEdit(id, null);
            onChanged();
            goInstead('/chats');
          }}
        />
      )}
      {offline && <p className="banner">No connection. Trying again…</p>}
      {notice}
      <div
        className="scroll"
        ref={thread}
        // A picture takes its room only once it has arrived.
        onLoadCapture={toEnd}
        onScroll={event => {
          const box = event.currentTarget;
          atEnd.current = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
        }}
      >
        <div className="thread">
          {chat?.before && (
            <Older after={chat.before} read={() => older(keepPlace)}>
              Loading older messages…
            </Older>
          )}
          {items?.map(item => (
            <Line key={item.key} item={item} conversationId={id} onHold={setHeld} />
          ))}
          {/* Out of the way while a reply is written, so that it stays at the end. */}
          {!current && made.length > 0 && (
            <section className="made" aria-label="Files made in this chat">
              <h2 className="group">Made in this chat</h2>
              {(all ? made : made.slice(0, newest)).map(file => (
                <FileCard key={file.id} url={`/v1/files/${file.id}/content`} name={file.name} size={file.sizeBytes} />
              ))}
              {!all && made.length > newest && (
                <button type="button" className="link" onClick={() => setAll(true)}>
                  Show all {made.length}
                </button>
              )}
            </section>
          )}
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
      {held && <MessageMenu held={held} onClose={() => setHeld(null)} />}
      {over === 'model' && summary && (
        <ModelSheet model={summary.model} reasoning={summary.reasoning} fallback={usual} onChoose={choose} onClose={() => setOver(null)} />
      )}
      <Composer
        spaceId={summary?.spaceId ?? null}
        onSend={post}
        onStop={current ? () => void stop(id, current).catch(() => {}) : undefined}
        below={summary && <ModelChoice model={summary.model ?? usual} reasoning={summary.reasoning} onClick={() => setOver('model')} />}
      />
    </>
  );
}

/** A picture that went with a message, opened over the screen when pressed. */
function SentPicture({ url, type }: { url: string; type: string }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className="shot" aria-label="Open picture" onClick={() => setOpen(true)}>
        <img src={url} alt="Sent with the message" />
      </button>
      {open && <Viewer url={url} name={`picture.${type.split('/')[1]}`} onClose={() => setOpen(false)} />}
    </>
  );
}

function Line({ item, conversationId, onHold }: { item: Item; conversationId: string; onHold: (held: HeldMessage | null) => void }) {
  switch (item.kind) {
    case 'user': {
      const { text, files } = received(item.text, item.images.length);
      return (
        <div className="me holdable" onContextMenu={event => onHold(heldMessage(event, shown(text), false))}>
          {item.images.map(image => (
            <SentPicture key={image.id} url={imageUrl(conversationId, image.id)} type={image.mediaType} />
          ))}
          {files.map((name, index) => (
            <span key={index} className="with">
              <Icon name="file" />
              {name}
            </span>
          ))}
          {shown(text)}
        </div>
      );
    }
    case 'reply':
      return (
        <div className="it holdable" onContextMenu={event => onHold(heldMessage(event, item.text, true))}>
          <Markdown text={item.text} />
        </div>
      );
    case 'tool':
      return (
        <>
          <ToolLine call={item} />
          {item.files?.map(file => (
            <FileCard
              key={file.id}
              url={`/v1/sent/${file.id}`}
              name={file.name}
              size={file.size}
              caption={item.name === 'send_file' ? captionOf(item.args) : undefined}
            />
          ))}
        </>
      );
    case 'approval':
      return <Question conversationId={conversationId} request={item.request} />;
    case 'note':
      return <p className={item.bad ? 'note problem' : 'note'}>{item.text}</p>;
  }
}

// The call's arguments are the model's own text, so they may not be what the tool asked for.
function captionOf(args: string): string | undefined {
  try {
    const { caption } = JSON.parse(args) as { caption?: unknown };
    return typeof caption === 'string' ? caption : undefined;
  } catch {
    return undefined;
  }
}
