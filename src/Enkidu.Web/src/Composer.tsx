import { useState, type KeyboardEvent } from 'react';
import { Icon } from './Icon';
import { said } from './passkey';

/** Where a message is written. While a reply is being written and nothing is typed, its button stops the reply. */
export function Composer({ onSend, onStop }: { onSend: (text: string) => Promise<unknown>; onStop?: () => void }) {
  const [text, setText] = useState('');
  const [sending, setSending] = useState(false);
  const [problem, setProblem] = useState('');
  const stops = onStop && !text.trim();
  // With a keyboard of its own, Enter sends. On a phone it starts a line, and the button sends.
  const keyboard = matchMedia('(pointer: fine)').matches;

  async function submit() {
    if (!text.trim() || sending) {
      return;
    }

    setSending(true);
    setProblem('');
    try {
      await onSend(text);
      setText('');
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
      <div className="field">
        <textarea rows={1} aria-label="Message" placeholder="Message Enkidu" value={text} onChange={event => setText(event.target.value)} onKeyDown={key} />
        <button
          type="button"
          className="send"
          aria-label={stops ? 'Stop' : 'Send'}
          disabled={!stops && (sending || !text.trim())}
          onClick={() => (stops ? onStop() : void submit())}
        >
          <Icon name={stops ? 'stop' : 'send'} />
        </button>
      </div>
      {keyboard && <p className="hint">Enter sends, Shift+Enter starts a line</p>}
    </div>
  );
}
