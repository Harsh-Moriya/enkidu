-- One row per compaction. The newest row of a conversation is the one in use, and the earlier rows stay as history.
CREATE TABLE summaries (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  through_turn_id TEXT NOT NULL REFERENCES turns(id) ON DELETE CASCADE, -- the last turn the summary covers, in turn order
  content TEXT NOT NULL,
  created_at TEXT NOT NULL
);

CREATE INDEX ix_summaries_conversation ON summaries(conversation_id, created_at);
