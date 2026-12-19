-- A change Enkidu thought of itself. It is the request, not the result: the diff is worked out from the files as they are.
CREATE TABLE suggestions (
  id TEXT PRIMARY KEY,
  kind TEXT NOT NULL CHECK (kind IN ('memory', 'knowledge', 'skill', 'agent', 'space')),
  space_id TEXT NULL, -- the space it belongs to; NULL for what works everywhere
  subject TEXT NOT NULL, -- one line, at most 200 characters
  request TEXT NOT NULL, -- JSON, a SuggestedChange
  reason TEXT NOT NULL,
  conversation_id TEXT NULL REFERENCES conversations(id) ON DELETE SET NULL, -- the chat it came from, which for a review is the chat reviewed
  agent_id TEXT NULL, -- who suggested it; NULL for the lead agent
  status TEXT NOT NULL CHECK (status IN ('waiting', 'applied', 'rejected')),
  note TEXT NULL, -- why it was rejected, in the user's words
  change_id TEXT NULL REFERENCES changes(id),
  created_at TEXT NOT NULL,
  decided_at TEXT NULL
);

CREATE INDEX ix_suggestions_status ON suggestions(status, created_at);
