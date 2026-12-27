-- A device that signs in to the web app, which is one passkey. Only the public half of the key is here.
CREATE TABLE web_passkeys (
  id TEXT PRIMARY KEY,
  name TEXT NOT NULL UNIQUE COLLATE NOCASE,
  credential_id BLOB NOT NULL UNIQUE,
  public_key BLOB NOT NULL,
  sign_count INTEGER NOT NULL,
  transports TEXT NULL, -- a JSON array, as the browser named them
  user_verified INTEGER NOT NULL,
  backup_eligible INTEGER NOT NULL,
  backed_up INTEGER NOT NULL,
  attestation_object BLOB NOT NULL,
  client_data_json BLOB NOT NULL,
  added_at TEXT NOT NULL,
  last_used_at TEXT NOT NULL
);

-- A device that is signed in. The cookie holds a random value and only its hash is here.
CREATE TABLE web_sessions (
  token_hash BLOB PRIMARY KEY,
  passkey_id TEXT NOT NULL REFERENCES web_passkeys(id) ON DELETE CASCADE,
  created_at TEXT NOT NULL,
  last_used_at TEXT NOT NULL
) WITHOUT ROWID;
