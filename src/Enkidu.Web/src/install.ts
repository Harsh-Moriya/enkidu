import { useSyncExternalStore } from 'react';

// Chrome's offer to install the app, which it makes once and soon after the page loads.
interface Offer extends Event {
  prompt(): Promise<unknown>;
}

let offer: Offer | null = null;
const listeners = new Set<() => void>();

function keepOffer(next: Offer | null) {
  offer = next;
  for (const listener of listeners) {
    listener();
  }
}

addEventListener('beforeinstallprompt', event => {
  event.preventDefault();
  keepOffer(event as Offer);
});
addEventListener('appinstalled', () => keepOffer(null));

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** Installs the app when the browser offers to; null when it does not, such as once it is installed. */
export function useInstall(): (() => void) | null {
  const current = useSyncExternalStore(subscribe, () => offer);
  return current && (() => void current.prompt().then(() => keepOffer(null)));
}
