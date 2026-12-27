import { useEffect, useRef, useState } from 'react';
import { conversation, events, status, type Detail } from './api';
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

    const source = events(id, seen.current);
    const take = (message: MessageEvent<string>) => {
      const event = JSON.parse(message.data) as ChatEvent;
      seen.current = Math.max(seen.current, event.seq);
      setChat(now => now && { ...now, transcript: apply(now.transcript, event) });
      if (event.type === 'turn.completed') {
        ended.current();
      }
    };
    for (const type of eventTypes) {
      source.addEventListener(type, take);
    }

    source.onopen = () => setOffline(false);
    source.onerror = () => {
      setOffline(true);
      // A stream that was refused is not tried again; asking says whether it is the sign-in that ended.
      if (source.readyState === EventSource.CLOSED) {
        void status();
      }
    };
    return () => source.close();
  }, [id, loaded, visible]);

  return { chat, problem, offline };
}
