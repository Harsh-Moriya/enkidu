-- What the Telegram bot remembers between runs: the update it has handled up to, the one chat it answers and the chat a plain
-- message goes to, as text under a name.
CREATE TABLE telegram_state (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
) WITHOUT ROWID;

-- Each message the bot sent or took in, and the chat it belongs to, so that a reply or a button still finds its chat after
-- a restart and a chat that was driven from Telegram can be told.
CREATE TABLE telegram_messages (
  chat_id INTEGER NOT NULL,
  message_id INTEGER NOT NULL,
  conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  approval_id TEXT NULL, -- the question the message asked, when it asked one
  kind TEXT NOT NULL CHECK (kind IN ('sent', 'reply', 'approval', 'report')), -- from the user, the answer to one, or one the bot raised
  sent_at TEXT NOT NULL,
  PRIMARY KEY (chat_id, message_id)
) WITHOUT ROWID;

CREATE INDEX ix_telegram_messages_conversation ON telegram_messages(conversation_id);
