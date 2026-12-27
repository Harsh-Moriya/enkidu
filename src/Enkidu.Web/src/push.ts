import { useCallback, useEffect, useState } from 'react';
import { pushState, Refusal, removePush, said, savePush, type PushState } from './api';

export const supported = 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;

const blockedNow = () => supported && Notification.permission === 'denied';

// Whether a subscription was made with this key; one made with another is of no use.
function madeWith(subscription: PushSubscription, publicKey: string): boolean {
  const key = subscription.options.applicationServerKey;
  return (
    key !== null &&
    btoa(String.fromCharCode(...new Uint8Array(key)))
      .replace(/=+$/, '')
      .replaceAll('+', '-')
      .replaceAll('/', '_') === publicKey
  );
}

async function subscribe(publicKey: string, details: boolean): Promise<void> {
  const registration = await navigator.serviceWorker.ready;
  let subscription = await registration.pushManager.getSubscription();
  if (subscription && !madeWith(subscription, publicKey)) {
    await subscription.unsubscribe();
    subscription = null;
  }

  subscription ??= await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: publicKey });
  await savePush(subscription.toJSON(), details);
}

// One change at a time, so that giving the subscription again cannot undo turning it off.
let last: Promise<unknown> = Promise.resolve();
function inTurn(change: () => Promise<void>): Promise<void> {
  const next = last.then(change, change);
  last = next;
  return next;
}

/** Gives the service the subscription the browser has now, which a browser may have changed on its own. */
export async function keep(): Promise<void> {
  if (!supported || Notification.permission !== 'granted') {
    return;
  }

  await inTurn(async () => {
    const state = await pushState();
    if (state.on) {
      await subscribe(state.publicKey, state.details);
    }
  });
}

/** Whether this device is sent notifications, and turning that on and off. */
export function usePush() {
  const [state, setState] = useState<PushState | null>(null);
  const [blocked, setBlocked] = useState(blockedNow);
  const [problem, setProblem] = useState('');
  const load = useCallback(
    () =>
      supported
        ? pushState().then(setState, failure => setProblem(said(failure)))
        : Promise.resolve(),
    [],
  );
  useEffect(() => void load(), [load]);

  async function change(change: () => Promise<void>) {
    setProblem('');
    try {
      await change();
    } catch (failure) {
      setProblem(said(failure));
    }

    setBlocked(blockedNow());
    await load();
  }

  return {
    state,
    blocked,
    problem,
    turnOn: (details = true) =>
      change(async () => {
        // Asked for in the press itself, as a browser only asks then.
        if ((await Notification.requestPermission()) !== 'granted') {
          throw new Refusal('The browser does not allow notifications from this app.');
        }

        await inTurn(() => subscribe(state!.publicKey, details));
      }),
    turnOff: () =>
      change(() =>
        inTurn(async () => {
          await removePush();
          const registration = await navigator.serviceWorker.ready;
          await (await registration.pushManager.getSubscription())?.unsubscribe();
        }),
      ),
  };
}
