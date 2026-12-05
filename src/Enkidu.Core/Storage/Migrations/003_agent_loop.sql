ALTER TABLE conversations ADD COLUMN working_dir TEXT NULL; -- full path tools work in; NULL when the client gave none

-- SQLite cannot change a CHECK constraint in place, so messages is rebuilt.
CREATE TABLE messages_rebuilt (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  turn_id TEXT NOT NULL REFERENCES turns(id) ON DELETE CASCADE,
  role TEXT NOT NULL CHECK (role IN ('user', 'assistant', 'tool')),
  content TEXT NOT NULL,
  data TEXT NULL, -- JSON: the tool calls of an assistant message, or the call a tool message answers
  created_at TEXT NOT NULL
);

-- Row ids are kept, as they give the order of messages within a turn.
INSERT INTO messages_rebuilt (rowid, id, conversation_id, turn_id, role, content, created_at)
SELECT rowid, id, conversation_id, turn_id, role, content, created_at FROM messages;

DROP TABLE messages;

ALTER TABLE messages_rebuilt RENAME TO messages;

CREATE INDEX ix_messages_conversation ON messages(conversation_id, created_at);
