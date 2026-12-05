CREATE TABLE approvals (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  turn_id TEXT NOT NULL REFERENCES turns(id) ON DELETE CASCADE,
  call_id TEXT NOT NULL, -- the model's id for the call
  tool TEXT NOT NULL,
  summary TEXT NOT NULL, -- what the user is asked to allow
  status TEXT NOT NULL CHECK (status IN ('pending', 'approved', 'denied', 'expired')),
  created_at TEXT NOT NULL,
  decided_at TEXT NULL
);

CREATE INDEX ix_approvals_turn ON approvals(conversation_id, turn_id);

CREATE TABLE conversation_grants (
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  tool TEXT NOT NULL,
  created_at TEXT NOT NULL,
  PRIMARY KEY (conversation_id, tool)
) WITHOUT ROWID;
