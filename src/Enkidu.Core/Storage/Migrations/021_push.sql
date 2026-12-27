-- Where a device's notifications are sent, as its browser gave it. It goes with the device.
CREATE TABLE push_subscriptions (
  passkey_id TEXT PRIMARY KEY REFERENCES web_passkeys(id) ON DELETE CASCADE,
  endpoint TEXT NOT NULL,
  p256dh TEXT NOT NULL, -- the two keys its messages are encrypted with
  auth TEXT NOT NULL,
  details INTEGER NOT NULL, -- whether a notification says what is asked, or only that something is
  added_at TEXT NOT NULL
) WITHOUT ROWID;
