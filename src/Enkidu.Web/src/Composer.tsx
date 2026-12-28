import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { said, skillsOf } from './api';
import { largest } from './files';
import { Icon } from './Icon';
import { request, typing, type Skill } from './skills';

/**
 * Where a message is written. While a reply is being written and nothing is typed, its button stops the reply. Where sending
 * leads to another screen, `holds` keeps words from being written there while it goes, as they would be lost.
 */
export function Composer({
  onSend,
  onStop,
  holds,
  below,
  spaceId,
}: {
  onSend: (text: string, files: File[]) => Promise<unknown>;
  onStop?: () => void;
  holds?: boolean;
  /** What stands under the box, before the word on the keyboard. */
  below?: ReactNode;
  /** The chat's space, whose skills "/" offers. */
  spaceId: string | null;
}) {
  const [text, setText] = useState('');
  const [files, setFiles] = useState<File[]>([]);
  const choose = useRef<HTMLInputElement>(null);
  const [sending, setSending] = useState(false);
  const [problem, setProblem] = useState('');
  const empty = !text.trim() && files.length === 0;
  const held = holds && sending;
  const stops = onStop && empty;
  // With a keyboard of its own, Enter sends. On a phone it starts a line, and the button sends.
  const keyboard = matchMedia('(pointer: fine)').matches;

  // The skills are read when a slash is first written, so that one added since is offered.
  const [skills, setSkills] = useState<Skill[]>([]);
  const command = text.startsWith('/');
  const part = typing(text);
  const offered = part === null ? [] : skills.filter(skill => skill.name.startsWith(part));
  const box = useRef<HTMLTextAreaElement>(null);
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
    if (empty || sending) {
      return;
    }

    setSending(true);
    setProblem('');
    try {
      await onSend(command ? request(text, await skillsOf(spaceId)) : text, files);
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
        <button type="button" className="attach" aria-label="Attach a file" disabled={held} onClick={() => choose.current!.click()}>
          <Icon name="attach" />
        </button>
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
        <textarea
          ref={box}
          rows={1}
          aria-label="Message"
          placeholder="Message Enkidu"
          value={text}
          readOnly={held}
          onChange={event => setText(event.target.value)}
          onKeyDown={key}
        />
        <button
          type="button"
          className="send"
          aria-label={stops ? 'Stop' : 'Send'}
          disabled={!stops && (sending || empty)}
          onClick={() => (stops ? onStop() : void submit())}
        >
          <Icon name={stops ? 'stop' : 'send'} />
        </button>
      </div>
      <div className="hint">
        {below}
        {keyboard && <span>Enter sends, Shift+Enter starts a line</span>}
      </div>
    </div>
  );
}
