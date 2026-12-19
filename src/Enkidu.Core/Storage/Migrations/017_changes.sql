-- A change made through Enkidu to memory, knowledge, skills, agents or spaces. The files are the truth; a row says what a
-- change did to them, so that it can be taken back.
CREATE TABLE changes (
  id TEXT PRIMARY KEY,
  kind TEXT NOT NULL CHECK (kind IN ('memory', 'knowledge', 'skill', 'agent', 'space')),
  space_id TEXT NULL, -- the space whose files changed; NULL for what works everywhere. Spaces are files, so no key.
  summary TEXT NOT NULL, -- one line, such as "Changed the skill commit-messages"
  detail TEXT NOT NULL, -- JSON: what the change moved and wrote, with paths relative to the home folder
  conversation_id TEXT NULL REFERENCES conversations(id) ON DELETE SET NULL, -- NULL when the user made it with a command
  agent_id TEXT NULL, -- the chat's agent; NULL for the lead agent, or for nobody when conversation_id is NULL
  undoes_id TEXT NULL REFERENCES changes(id), -- the change this one took back
  undone_at TEXT NULL,
  created_at TEXT NOT NULL
);

CREATE INDEX ix_changes_created ON changes(created_at);
CREATE INDEX ix_changes_conversation ON changes(conversation_id) WHERE conversation_id IS NOT NULL;
