import { useEffect, useRef, useState } from 'react';
import { conversation, eventsUrl, follow, type Detail } from './api';
import { said } from './passkey';
import { apply, eventTypes, fromDetail, type ChatEvent, type Transcript } from './transcript';

/** A chat and what happens in it, followed while the app is on the screen. */
export function useChat(id: string, visible: boolean, onTurnEnd: () => void) {
  const [chat, setChat] = useState<{ detail: Detail; transcript: Transcript } | null>(null);
  const [problem, setProblem] = useState('');
  const [offline, setOffline] = useState(false);
  const seen = useRef(0);
  const ended = useRef(onTurnEnd);
  ended.current = onTurnEnd;

  const loaded = chat !== null;
  // Tried again each time the app is looked at, until it has been read.
  useEffect(() => {
    if (loaded || !visible) {
      return;
    }

    conversation(id).then(
      detail => {
        const transcript = fromDetail(detail);
        seen.current = transcript.seq;
        setChat({ detail, transcript });
        setProblem('');
      },
      failure => setProblem(said(failure)),
    );
  }, [id, loaded, visible]);

  useEffect(() => {
    if (!loaded || !visible) {
      return;
    }

    const take = (message: MessageEvent<string>) => {
      const event = JSON.parse(message.data) as ChatEvent;
      seen.current = Math.max(seen.current, event.seq);
      setChat(now => now && { ...now, transcript: apply(now.transcript, event) });
      if (event.type === 'turn.completed') {
        ended.current();
      }
    };
    return follow(() => eventsUrl(id, seen.current), eventTypes, take, setOffline);
  }, [id, loaded, visible]);

  return { chat, problem, offline };
}
