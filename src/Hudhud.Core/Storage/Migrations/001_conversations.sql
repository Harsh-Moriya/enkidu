CREATE TABLE conversations (
  id TEXT PRIMARY KEY,
  space_id TEXT NULL, -- permanent id of the space; NULL is the global layer
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE TABLE turns (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  status TEXT NOT NULL CHECK (status IN ('queued', 'running', 'completed', 'failed', 'interrupted')),
  created_at TEXT NOT NULL,
  started_at TEXT NULL,
  ended_at TEXT NULL
);

CREATE INDEX ix_turns_conversation ON turns(conversation_id, created_at);

CREATE TABLE messages (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  turn_id TEXT NOT NULL REFERENCES turns(id) ON DELETE CASCADE,
  role TEXT NOT NULL CHECK (role IN ('user', 'assistant')),
  content TEXT NOT NULL,
  created_at TEXT NOT NULL
);

CREATE INDEX ix_messages_conversation ON messages(conversation_id, created_at);

CREATE TABLE events (
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  seq INTEGER NOT NULL, -- increases per conversation; pruned rows leave gaps
  type TEXT NOT NULL,
  data TEXT NOT NULL, -- JSON payload
  created_at TEXT NOT NULL,
  PRIMARY KEY (conversation_id, seq)
) WITHOUT ROWID;
