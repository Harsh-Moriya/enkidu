import { Refusal } from './api';
import { saidOfPasskey } from './passkey';

/** Does the same to each of them, one after another, and says which it could not be done to. */
export async function toEach<T>(things: T[], nameOf: (thing: T) => string, action: (thing: T) => Promise<unknown>) {
  const done: T[] = [];
  const left: string[] = [];
  let reason = '';
  for (const [index, thing] of things.entries()) {
    try {
      await action(thing);
      done.push(thing);
    } catch (failure) {
      left.push(nameOf(thing));
      reason ||= saidOfPasskey(failure);
      // The service refused this one, and may take the next. Anything else, such as a passkey prompt that was closed,
      // would only fail or ask again for each of the rest.
      if (!(failure instanceof Refusal) || failure.code === 'not_confirmed') {
        left.push(...things.slice(index + 1).map(nameOf));
        break;
      }
    }
  }

  return { done, problem: left.length === 0 ? '' : `Left as they were: ${left.join(', ')}. ${reason}` };
}

/** So many of a thing, as it is said: "1 file", "3 files". */
export const counted = (count: number, word: string) => `${count} ${word}${count === 1 ? '' : 's'}`;

/** What is picked after "All": everything, or nothing when everything already was. */
export const allOrNone = (keys: string[], picked: ReadonlySet<string>) =>
  new Set(keys.every(key => picked.has(key)) ? [] : keys);
