import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { follow, Refusal, said, writeDocument } from './api';
import { confirmed, saidOfPasskey } from './passkey';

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

describe('what a failure is said to be', () => {
  it('speaks of the passkey only where one was being used', () => {
    const failure = new DOMException('The source image could not be decoded.', 'InvalidStateError');

    expect(said(failure)).toBe('The source image could not be decoded.');
    expect(saidOfPasskey(failure)).toBe('This device is already added. Sign in instead.');
    expect(saidOfPasskey(new TypeError('offline'))).toMatch(/cannot be reached/);
  });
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

describe('a document path', () => {
  it('is not sent where the browser would read it as another address', async () => {
    const asked = vi.fn();
    vi.stubGlobal('fetch', asked);

    for (const path of ['../spaces', 'career/..', './cv', 'career//cv', '']) {
      await expect(writeDocument('POST', path, null)).rejects.toThrow(/A path is folders/);
    }

    expect(asked).not.toHaveBeenCalled();
  });
});

describe('what takes the passkey again', () => {
  it('asks for it and makes the request once more, and only then', async () => {
    const asked: string[] = [];
    vi.stubGlobal('PublicKeyCredential', { parseRequestOptionsFromJSON: (options: unknown) => options });
    vi.stubGlobal('navigator', { credentials: { get: async () => ({ toJSON: () => ({}) }) } });
    vi.stubGlobal('fetch', async (path: string) => {
      asked.push(path);
      return path === '/auth/confirm' ? new Response('{"ceremony":"c","options":{}}') : new Response(null, { status: 204 });
    });
    const refusal = (code: string) => new Refusal('No.', code);
    const request = vi.fn().mockRejectedValueOnce(refusal('passkey_needed')).mockResolvedValue('done');

    await expect(confirmed(request)).resolves.toBe('done');
    await expect(confirmed(() => Promise.reject(refusal('not_found')))).rejects.toThrow('No.');

    expect(request).toHaveBeenCalledTimes(2);
    expect(asked).toEqual(['/auth/confirm', '/auth/confirm/finish']);
  });
});
