import { describe, expect, it, vi } from 'vitest';
import code from '../public/sw.js?raw';

// The worker as a browser would run it, with what it reaches for stood in for.
function start(windows: { visibilityState: string; postMessage: () => void; focus: () => void }[] = [], response?: number) {
  const handlers: Record<string, (event: unknown) => void> = {};
  const self = {
    addEventListener: (type: string, handler: (event: unknown) => void) => (handlers[type] = handler),
    clients: { matchAll: async () => windows, openWindow: vi.fn() },
    registration: { showNotification: vi.fn() },
  };
  const fetch = vi.fn(async () => {
    if (response === undefined) {
      throw new TypeError('offline');
    }

    return { ok: response < 300, status: response };
  });
  new Function('self', 'fetch', code)(self, fetch);

  async function run(type: string, event: object) {
    let done: Promise<unknown> = Promise.resolve();
    handlers[type]!({ ...event, waitUntil: (work: Promise<unknown>) => (done = work) });
    await done;
  }

  return { self, fetch, run };
}

const pushed = (notice: object) => ({ data: { json: () => notice } });

const pressed = (action: string, data: object = { conversationId: 'chat', approvalId: 'call' }) => ({
  action,
  notification: { title: 'Approve · a chat', tag: 'call', data, close: vi.fn() },
});

describe('the service worker', () => {
  it('shows a call with Yes and No, and anything else without', async () => {
    const worker = start();

    await worker.run('push', pushed({ title: 'Approve', body: 'echo', tag: 'a', conversationId: 'chat', approvalId: 'call' }));
    await worker.run('push', pushed({ title: 'Done', body: '', tag: 'b', conversationId: null, approvalId: null }));

    const shown = worker.self.registration.showNotification.mock.calls.map(([title, options]) => [title, options.actions.length, options.tag]);
    expect(shown).toEqual([
      ['Approve', 2, 'a'],
      ['Done', 0, 'b'],
    ]);
  });

  it('shows nothing while the app is on screen, and does while it is only in the background', async () => {
    const app = { visibilityState: 'visible', postMessage: vi.fn(), focus: vi.fn() };
    const seen = start([app]);
    const hidden = start([{ ...app, visibilityState: 'hidden' }]);

    await seen.run('push', pushed({ title: 'Done', body: '', tag: 'b' }));
    await hidden.run('push', pushed({ title: 'Done', body: '', tag: 'b' }));

    expect(seen.self.registration.showNotification).not.toHaveBeenCalled();
    expect(hidden.self.registration.showNotification).toHaveBeenCalledOnce();
  });

  it('answers the call that was pressed and says nothing more when it was taken', async () => {
    const worker = start([], 204);

    await worker.run('notificationclick', pressed('no'));

    expect(worker.fetch).toHaveBeenCalledWith('/v1/conversations/chat/approvals/call', expect.objectContaining({ method: 'POST', body: '{"answer":"no"}' }));
    expect(worker.self.registration.showNotification).not.toHaveBeenCalled();
  });

  it.each([
    [409, 'answered already'],
    [404, 'answered already'],
    [401, 'Sign in again'],
    [403, 'fingerprint or screen lock'],
    [500, 'could not be answered'],
    [undefined, 'could not be sent'],
  ])('says why an answer was not taken: %s', async (status, said) => {
    const worker = start([], status);

    await worker.run('notificationclick', pressed('yes'));

    const [, options] = worker.self.registration.showNotification.mock.calls[0]!;
    expect(options.body).toContain(said);
    expect(options.actions).toBeUndefined();
    expect(options.data).toEqual({ conversationId: 'chat' });
  });

  it('opens the chat that was pressed, in the app that is open or in a new one', async () => {
    const app = { visibilityState: 'hidden', postMessage: vi.fn(), focus: vi.fn() };
    const open = start([app]);
    const shut = start();

    await open.run('notificationclick', pressed(''));
    await shut.run('notificationclick', pressed(''));
    await shut.run('notificationclick', pressed('', {}));

    expect(app.postMessage).toHaveBeenCalledWith({ hash: '#/chat/chat' });
    expect(app.focus).toHaveBeenCalled();
    expect(shut.self.clients.openWindow.mock.calls).toEqual([['/#/chat/chat'], ['/#/']]);
  });
});
