// Shows what the service sends, and answers it from the notification. Nothing is kept: the app is always the server's.

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));
self.addEventListener('push', event => event.waitUntil(show(event.data.json())));
self.addEventListener('notificationclick', event => {
  const { notification, action } = event;
  notification.close();
  event.waitUntil(action ? answer(notification, action) : open(notification.data.conversationId));
});

const pictures = { icon: '/icon-192.png', badge: '/badge.png' };
const windows = () => self.clients.matchAll({ type: 'window', includeUncontrolled: true });

async function show({ title, body, tag, conversationId, approvalId }) {
  // The app on screen shows it already.
  if ((await windows()).some(window => window.visibilityState === 'visible')) {
    return;
  }

  await self.registration.showNotification(title, {
    ...pictures,
    body,
    tag,
    renotify: true,
    data: { conversationId, approvalId },
    actions: approvalId
      ? [
          { action: 'yes', title: 'Yes' },
          { action: 'no', title: 'No' },
        ]
      : [],
  });
}

async function answer({ title, tag, data }, choice) {
  let problem;
  try {
    const response = await fetch(`/v1/conversations/${data.conversationId}/approvals/${data.approvalId}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ answer: choice }),
    });
    if (response.ok) {
      return;
    }

    problem =
      response.status === 401
        ? 'Sign in again to answer. Tap to open.'
        : response.status === 403
          ? 'That takes your fingerprint or screen lock. Tap to answer in the app.'
        : response.status === 404 || response.status === 409
          ? 'That was answered already, or is over.'
          : 'It could not be answered. Tap to open.';
  } catch {
    problem = 'It could not be sent. Tap to answer in the app.';
  }

  await self.registration.showNotification(title, { ...pictures, body: problem, tag, data: { conversationId: data.conversationId } });
}

// An open app is brought forward and told where to go, so that it does not load again.
async function open(conversationId) {
  const hash = conversationId ? `#/chat/${conversationId}` : '#/';
  const [app] = await windows();
  if (app) {
    app.postMessage({ hash });
    await app.focus();
  } else {
    await self.clients.openWindow(`/${hash}`);
  }
}
