-- A device signs in with a passkey or, for a computer without one, with a passphrase beside a key its browser keeps. Only
-- hashes of the two are here. What hangs from a device is made again with it, as dropping the old table would take its rows.
CREATE TABLE web_devices_new (
  id TEXT PRIMARY KEY,
  name TEXT NOT NULL UNIQUE COLLATE NOCASE,
  credential_id BLOB NULL UNIQUE,
  public_key BLOB NULL,
  sign_count INTEGER NULL,
  transports TEXT NULL, -- a JSON array, as the browser named them
  user_verified INTEGER NULL,
  backup_eligible INTEGER NULL,
  backed_up INTEGER NULL,
  attestation_object BLOB NULL,
  client_data_json BLOB NULL,
  passphrase_hash TEXT NULL,
  device_key_hash BLOB NULL UNIQUE,
  added_at TEXT NOT NULL,
  last_used_at TEXT NOT NULL,
  CHECK ((credential_id IS NULL) = (passphrase_hash IS NOT NULL)),
  CHECK ((passphrase_hash IS NULL) = (device_key_hash IS NULL))
);

INSERT INTO web_devices_new (id, name, credential_id, public_key, sign_count, transports, user_verified, backup_eligible,
  backed_up, attestation_object, client_data_json, added_at, last_used_at)
SELECT id, name, credential_id, public_key, sign_count, transports, user_verified, backup_eligible,
  backed_up, attestation_object, client_data_json, added_at, last_used_at
FROM web_passkeys;

CREATE TABLE kept_sessions AS SELECT token_hash, passkey_id, created_at, last_used_at FROM web_sessions;
CREATE TABLE kept_subscriptions AS SELECT passkey_id, endpoint, p256dh, auth, details, added_at FROM push_subscriptions;
DROP TABLE push_subscriptions;
DROP TABLE web_sessions;
DROP TABLE web_passkeys;
ALTER TABLE web_devices_new RENAME TO web_passkeys;

-- A device that is signed in. The cookie holds a random value and only its hash is here.
CREATE TABLE web_sessions (
  token_hash BLOB PRIMARY KEY,
  passkey_id TEXT NOT NULL REFERENCES web_passkeys(id) ON DELETE CASCADE,
  created_at TEXT NOT NULL,
  last_used_at TEXT NOT NULL
) WITHOUT ROWID;

-- Where a device's notifications are sent, as its browser gave it. It goes with the device.
CREATE TABLE push_subscriptions (
  passkey_id TEXT PRIMARY KEY REFERENCES web_passkeys(id) ON DELETE CASCADE,
  endpoint TEXT NOT NULL,
  p256dh TEXT NOT NULL, -- the two keys its messages are encrypted with
  auth TEXT NOT NULL,
  details INTEGER NOT NULL, -- whether a notification says what is asked, or only that something is
  added_at TEXT NOT NULL
) WITHOUT ROWID;

INSERT INTO web_sessions (token_hash, passkey_id, created_at, last_used_at) SELECT * FROM kept_sessions;
INSERT INTO push_subscriptions (passkey_id, endpoint, p256dh, auth, details, added_at) SELECT * FROM kept_subscriptions;
DROP TABLE kept_sessions;
DROP TABLE kept_subscriptions;
