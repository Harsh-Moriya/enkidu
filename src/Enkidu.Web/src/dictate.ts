import { useEffect, useRef, useState } from 'react';
import { Refusal, said, writeOut } from './api';

// A recording ends by itself after five minutes, in seconds.
export const longest = 5 * 60;

export const canRecord = () => !!navigator.mediaDevices?.getUserMedia && typeof MediaRecorder !== 'undefined';

/** The time of a recording as a clock says it. */
export const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;

async function record() {
  let stream: MediaStream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  } catch {
    throw new Refusal('The microphone cannot be used. Allow it for this site in the browser.');
  }

  const recorder = new MediaRecorder(stream);
  const parts: Blob[] = [];
  recorder.ondataavailable = event => parts.push(event.data);
  const stopped = new Promise<void>(done => (recorder.onstop = () => done()));
  recorder.start();
  // Letting the microphone go takes away the browser's sign that it is listening.
  const end = () => {
    if (recorder.state !== 'inactive') {
      recorder.stop();
    }

    stream.getTracks().forEach(track => track.stop());
  };
  return {
    end,
    async finish() {
      end();
      await stopped;
      return new Blob(parts, { type: recorder.mimeType });
    },
  };
}

/** What is said into the microphone, given to `onWords` as text. A recording that could not be written out is held to try again. */
export function useDictation(chat: string | undefined, onWords: (words: string) => void, onProblem: (problem: string) => void) {
  const [recording, setRecording] = useState<Awaited<ReturnType<typeof record>> | null>(null);
  const [seconds, setSeconds] = useState(0);
  const [writing, setWriting] = useState(false);
  const [unwritten, setUnwritten] = useState<Blob | null>(null);
  const live = useRef<typeof recording>(null);
  const asking = useRef(false);
  const gone = useRef(false);

  useEffect(() => {
    gone.current = false;
    return () => {
      gone.current = true;
      live.current?.end();
    };
  }, []);

  async function write(sound: Blob) {
    setWriting(true);
    setUnwritten(null);
    onProblem('');
    try {
      const words = await writeOut(sound, chat);
      if (words) {
        onWords(words);
      } else {
        onProblem('Nothing was heard.');
      }
    } catch (failure) {
      setUnwritten(sound);
      onProblem(said(failure));
    }

    setWriting(false);
  }

  function take() {
    const taken = live.current;
    live.current = null;
    setRecording(null);
    return taken;
  }

  function finish() {
    const taken = take();
    if (taken) {
      void taken.finish().then(write);
    }
  }

  useEffect(() => {
    if (!recording) {
      return;
    }

    const began = Date.now();
    const tick = setInterval(() => {
      const passed = Math.floor((Date.now() - began) / 1000);
      setSeconds(passed);
      if (passed >= longest) {
        finish();
      }
    }, 250);
    return () => clearInterval(tick);
  }, [recording]);

  return {
    listening: !!recording,
    seconds,
    writing,
    again: unwritten && (() => void write(unwritten)),
    finish,
    cancel: () => take()?.end(),
    async start() {
      // A second press while the browser asks for the microphone would leave one recording nobody can end.
      if (asking.current || live.current) {
        return;
      }

      asking.current = true;
      onProblem('');
      setUnwritten(null);
      try {
        const started = await record();
        if (gone.current) {
          started.end();
        } else {
          live.current = started;
          setSeconds(0);
          setRecording(started);
        }
      } catch (failure) {
        onProblem(said(failure));
      }

      asking.current = false;
    },
  };
}
