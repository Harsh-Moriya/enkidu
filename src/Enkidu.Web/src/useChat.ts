import { useCallback, useEffect, useRef, useState } from 'react';
import { conversation, eventsUrl, follow, said, type Conversation, type Detail } from './api';
import { apply, eventTypes, fromDetail, type ChatEvent, type Transcript } from './transcript';

// How many turns are read at a time.
const page = 20;

// Where to read the earlier turns from, if any were left out.
const earlierThan = (detail: Detail) => (detail.earlier ? (detail.messages[0]?.turnId ?? null) : null);

/** A chat and what happens in it, followed while the app is on the screen. */
export function useChat(id: string, visible: boolean, onTurnEnd: () => void) {
  const [chat, setChat] = useState<{ detail: Detail; transcript: Transcript; before: string | null } | null>(null);
  const [problem, setProblem] = useState('');
  const [offline, setOffline] = useState(false);
  const seen = useRef(0);
  const ended = useRef(onTurnEnd);
  ended.current = onTurnEnd;

  const loaded = chat !== null;
  // The title and how full the context is are read again; what is shown of the talk is kept from its events.
  const reread = useCallback(
    () =>
      void conversation(id, 1).then(
        detail => setChat(now => now && { ...now, detail }),
        () => {},
      ),
    [id],
  );
  // Tried again each time the app is looked at, until it has been read.
  useEffect(() => {
    if (loaded || !visible) {
      return;
    }

    conversation(id, page).then(
      detail => {
        const transcript = fromDetail(detail);
        seen.current = transcript.seq;
        setChat({ detail, transcript, before: earlierThan(detail) });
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
        reread();
      }
    };
    return follow(() => eventsUrl(id, seen.current), eventTypes, take, setOffline);
  }, [id, loaded, visible, reread]);

  // What a change to the chat answered with, shown at once.
  const changed = (summary: Conversation) => setChat(now => now && { ...now, detail: { ...now.detail, summary } });

  // Puts the turns before those shown above them. `keep` notes where the reader is, just ahead of that.
  const before = chat?.before ?? null;
  const older = useCallback(
    async (keep: () => void) => {
      if (!before) {
        return;
      }

      const detail = await conversation(id, page, before);
      keep();
      setChat(
        now =>
          now && {
            ...now,
            before: earlierThan(detail),
            transcript: { ...now.transcript, items: [...fromDetail(detail).items, ...now.transcript.items] },
          },
      );
    },
    [id, before],
  );

  return { chat, problem, offline, changed, reread, older };
}
