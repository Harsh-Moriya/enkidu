ALTER TABLE conversations ADD COLUMN title TEXT NULL; -- NULL until the cheap model or the user names it
ALTER TABLE conversations ADD COLUMN archived_at TEXT NULL; -- NULL while the chat is not archived

-- Only what the user and the model said is searched. Tool output is large and rarely what is looked for.
CREATE VIRTUAL TABLE messages_fts USING fts5(
  content,
  content = 'messages',
  content_rowid = 'rowid',
  tokenize = 'unicode61 remove_diacritics 2'
);

INSERT INTO messages_fts (rowid, content)
SELECT rowid, content FROM messages WHERE role IN ('user', 'assistant');

CREATE TRIGGER messages_fts_insert AFTER INSERT ON messages
WHEN new.role IN ('user', 'assistant') BEGIN
  INSERT INTO messages_fts (rowid, content) VALUES (new.rowid, new.content);
END;

CREATE TRIGGER messages_fts_delete AFTER DELETE ON messages
WHEN old.role IN ('user', 'assistant') BEGIN
  INSERT INTO messages_fts (messages_fts, rowid, content) VALUES ('delete', old.rowid, old.content);
END;

-- Messages are never updated, so there is no update trigger. The index relies on the row ids of messages,
-- which a VACUUM can renumber, so a VACUUM must be followed by:
--   INSERT INTO messages_fts (messages_fts) VALUES ('rebuild');
