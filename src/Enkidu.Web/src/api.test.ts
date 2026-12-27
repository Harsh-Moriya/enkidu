import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { follow } from './api';

// An event stream as far as the app reaches for one, which the test opens and breaks.
class Stream {
  static readonly CLOSED = 2;
  static made: Stream[] = [];
  readyState = 0;
  closed = false;
  onopen?: () => void;
  onerror?: () => void;
  constructor(readonly url: string) {
    Stream.made.push(this);
  }
  addEventListener() {}
  close() {
    this.closed = true;
  }
  fail(readyState: number) {
    this.readyState = readyState;
    this.onerror!();
  }
}

beforeEach(() => {
  Stream.made = [];
  vi.useFakeTimers();
  vi.stubGlobal('EventSource', Stream);
  vi.stubGlobal('window', { dispatchEvent: vi.fn() });
  // As what serves HTTPS answers while the service restarts.
  vi.stubGlobal('fetch', async () => new Response('', { status: 502 }));
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe('a followed stream', () => {
  it('is opened again, from where it got to, after the server refused it', async () => {
    let seen = 3;
    const offline: boolean[] = [];
    follow(() => `/events?after=${seen}`, [], () => {}, now => offline.push(now));
    seen = 8;

    Stream.made[0]!.fail(Stream.CLOSED);
    await vi.advanceTimersByTimeAsync(5000);
    Stream.made[1]!.onopen!();

    expect(Stream.made.map(stream => stream.url)).toEqual(['/events?after=3', '/events?after=8']);
    expect(offline).toEqual([true, false]);
  });

  it('is left to the browser while only the connection is broken, and not opened once it is let go', async () => {
    const stop = follow(() => '/events', [], () => {});

    Stream.made[0]!.fail(0);
    await vi.advanceTimersByTimeAsync(10_000);
    Stream.made[0]!.fail(Stream.CLOSED);
    stop();
    await vi.advanceTimersByTimeAsync(10_000);

    expect(Stream.made).toHaveLength(1);
    expect(Stream.made[0]!.closed).toBe(true);
  });
});
