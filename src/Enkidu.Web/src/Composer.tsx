import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { imageModels, said, skillsOf, type NamedModels } from './api';
import { canRecord, clock, useDictation } from './dictate';
import { largest } from './files';
import { Icon, Lead } from './Icon';
import { modelName } from './models';
import { Sheet } from './Sheet';
import { request, typing, type Skill } from './skills';

/**
 * Where a message is written. While a reply is being written and nothing is typed, its button stops the reply. Where sending
 * leads to another screen, `holds` keeps words from being written there while it goes, as they would be lost.
 */
export function Composer({
  onSend,
  onStop,
  holds,
  model,
  spaceId,
  chat,
  hint = 'Message Enkidu',
}: {
  onSend: (text: string, files: File[], imageModel?: string) => Promise<unknown>;
  onStop?: () => void;
  holds?: boolean;
  /** What answers, which is chosen in the box. */
  model?: ReactNode;
  /** The chat's space, whose skills "/" offers. */
  spaceId: string | null;
  /** The chat, which what is said aloud is counted under; none before there is one. */
  chat?: string;
  /** What stands in the empty box. */
  hint?: string;
}) {
  const [text, setText] = useState('');
  const [files, setFiles] = useState<File[]>([]);
  const choose = useRef<HTMLInputElement>(null);
  const [sending, setSending] = useState(false);
  const [problem, setProblem] = useState('');
  const empty = !text.trim() && files.length === 0;
  const held = holds && sending;
  const stops = onStop && empty;
  const [adding, setAdding] = useState(false);
  // What can make a picture is asked for as the sheet opens, since a key may have been stored since.
  const [drawers, setDrawers] = useState<NamedModels | null>(null);
  const [choosingDrawer, setChoosingDrawer] = useState(false);
  // The model the next message makes a picture with.
  const [drawer, setDrawer] = useState<string | null>(null);
  useEffect(() => {
    if (adding) {
      imageModels().then(setDrawers, () => setDrawers(null));
    }
  }, [adding]);
  // With a keyboard of its own, Enter sends. On a phone it starts a line, and the button sends.
  const keyboard = matchMedia('(pointer: fine)').matches;

  // The skills are read when a slash is first written, so that one added since is offered.
  const [skills, setSkills] = useState<Skill[]>([]);
  const command = text.startsWith('/');
  const part = typing(text);
  const offered = part === null ? [] : skills.filter(skill => skill.name.startsWith(part));
  const box = useRef<HTMLTextAreaElement>(null);
  // What is said goes after what is written, to be read over before it is sent.
  const voice = useDictation(chat, words => setText(now => (now.trim() ? `${now.trimEnd()} ${words}` : words)), setProblem);
  useEffect(() => {
    if (command) {
      skillsOf(spaceId).then(setSkills, () => {});
    }
  }, [command, spaceId]);

  function add(more: Iterable<File>) {
    const chosen = [...more];
    const tooLarge = chosen.find(file => file.size > largest);
    setProblem(tooLarge ? `${tooLarge.name} is over 20 MB.` : '');
    setFiles(before => [...before, ...chosen.filter(file => file.size <= largest)]);
  }

  // A file dropped anywhere on the chat is attached, rather than opened by the browser in place of the app.
  useEffect(() => {
    const over = (event: DragEvent) => event.dataTransfer?.types.includes('Files') && event.preventDefault();
    const drop = (event: DragEvent) => {
      if (event.dataTransfer?.files.length) {
        event.preventDefault();
        add(event.dataTransfer.files);
      }
    };
    addEventListener('dragover', over);
    addEventListener('drop', drop);
    return () => {
      removeEventListener('dragover', over);
      removeEventListener('drop', drop);
    };
  }, []);

  async function submit() {
    if (empty || sending || voice.listening || voice.writing) {
      return;
    }

    setSending(true);
    setProblem('');
    try {
      await onSend(command ? request(text, await skillsOf(spaceId)) : text, files, drawer ?? undefined);
      setDrawer(null);
      // What was typed or attached while it was going is for the next message.
      setText(now => (now.startsWith(text) ? now.slice(text.length).trimStart() : now));
      setFiles(now => now.filter(file => !files.includes(file)));
    } catch (failure) {
      // The words stay where they are, to be sent again.
      setProblem(said(failure));
    }

    setSending(false);
  }

  function key(event: KeyboardEvent) {
    if (keyboard && event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault();
      void submit();
    }
  }

  return (
    <div className="box">
      <p className="problem" role="alert">
        {problem}
        {voice.again && (
          <button type="button" className="link" onClick={voice.again}>
            Try again
          </button>
        )}
      </p>
      {files.length > 0 && (
        <ul className="attached" aria-label="Attached">
          {files.map((file, index) => (
            <li key={index}>
              <span>{file.name}</span>
              <button type="button" aria-label={`Remove ${file.name}`} onClick={() => setFiles(files.filter(other => other !== file))}>
                <Icon name="cross" />
              </button>
            </li>
          ))}
        </ul>
      )}
      {offered.length > 0 && (
        <div className="list offered" aria-label="Skills">
          {offered.map(skill => (
            <button
              key={skill.name}
              type="button"
              className="row"
              onClick={() => {
                setText(`/${skill.name} `);
                box.current!.focus();
              }}
            >
              <span>
                <span className="t">/{skill.name}</span>
                <span className="small">{skill.description}</span>
              </span>
            </button>
          ))}
        </div>
      )}
      <div className="field">
        <input
          ref={choose}
          type="file"
          multiple
          hidden
          onChange={event => {
            add(event.target.files!);
            event.target.value = '';
          }}
        />
        {voice.listening && (
          <div className="wave" aria-hidden="true">
            {Array.from({ length: 32 }, (_, bar) => (
              <i key={bar} style={{ animationDelay: `${((bar * 7) % 11) * -90}ms` }} />
            ))}
          </div>
        )}
        <textarea
          hidden={voice.listening}
          ref={box}
          rows={1}
          aria-label="Message"
          placeholder={voice.writing ? 'Writing it out…' : hint}
          value={text}
          readOnly={held}
          onChange={event => setText(event.target.value)}
          onKeyDown={key}
        />
        {voice.listening ? (
          <div className="tools">
            <button type="button" className="round" aria-label="Cancel recording" onClick={voice.cancel}>
              <Icon name="cross" />
            </button>
            <span className="timer" role="timer">
              {clock(voice.seconds)}
            </span>
            <button type="button" className="round send" aria-label="Finish recording" onClick={voice.finish}>
              <Icon name="check" />
            </button>
          </div>
        ) : (
          <div className="tools">
            <button type="button" className="round" aria-label="Add a file or a skill" disabled={held} onClick={() => setAdding(true)}>
              <Icon name="plus" />
            </button>
            {drawer ? (
              <button type="button" className="model on" aria-label={`Do not create an image with ${modelName(drawer)}`} onClick={() => setDrawer(null)}>
                <Icon name="image" />
                <span>{modelName(drawer)}</span>
                <Icon name="cross" />
              </button>
            ) : (
              model
            )}
            {canRecord() && (
              <button
                type="button"
                className="round mic"
                aria-label="Speak"
                disabled={held || voice.writing}
                onClick={() => void voice.start()}
              >
                <Icon name="mic" />
              </button>
            )}
            <button
              type="button"
              className="round send"
              aria-label={stops ? 'Stop' : 'Send'}
              disabled={!stops && (sending || empty || voice.writing)}
              onClick={() => (stops ? onStop() : void submit())}
            >
              <Icon name={stops ? 'stop' : 'send'} />
            </button>
          </div>
        )}
        {voice.writing && text && (
          <p className="hint" role="status">
            Writing it out…
          </p>
        )}
      </div>
      {keyboard && <p className="hint">Enter sends, Shift+Enter starts a line</p>}
      {adding && (
        <Sheet label="Add a file or a skill" onClose={() => setAdding(false)}>
          <div className="list">
            <button
              type="button"
              className="row"
              onClick={() => {
                setAdding(false);
                choose.current!.click();
              }}
            >
              <Lead icon="attach" />
              <span>
                <span className="t">Photo or file</span>
                <span className="small">up to 20 MB</span>
              </span>
            </button>
            {drawers && drawers.items.length > 0 && (
              <button
                type="button"
                className="row"
                onClick={() => {
                  setAdding(false);
                  setChoosingDrawer(true);
                }}
              >
                <Lead icon="image" />
                <span>
                  <span className="t">Create an image</span>
                  <span className="small">choose the image model</span>
                </span>
              </button>
            )}
            {!text && (
              <button
                type="button"
                className="row"
                onClick={() => {
                  setAdding(false);
                  setText('/');
                  // Once the sheet has gone, as the page behind it cannot be written in.
                  setTimeout(() => box.current!.focus());
                }}
              >
                <Lead icon="bulb" />
                <span>
                  <span className="t">Skills</span>
                  <span className="small">the same as typing /</span>
                </span>
              </button>
            )}
          </div>
        </Sheet>
      )}
      {choosingDrawer && drawers && (
        <Sheet label="Choose the image model" onClose={() => setChoosingDrawer(false)}>
          <div className="list">
            {[...drawers.items]
              .sort((a, b) => Number(b.id === drawers.default) - Number(a.id === drawers.default))
              .map(one => (
                <button
                  key={one.id}
                  type="button"
                  className="row"
                  onClick={() => {
                    setChoosingDrawer(false);
                    setDrawer(one.id);
                  }}
                >
                  <Lead icon="image" />
                  <span>
                    <span className="t">{one.name}</span>
                    <span className="small">
                      {[one.id === drawers.default && 'the usual one', one.price ?? 'price not given'].filter(Boolean).join(' · ')}
                    </span>
                  </span>
                </button>
              ))}
          </div>
        </Sheet>
      )}
    </div>
  );
}
