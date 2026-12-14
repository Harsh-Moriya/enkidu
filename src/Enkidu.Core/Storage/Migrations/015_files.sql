-- A row for each file under a files folder: what agents and tasks made, and what was put there by hand. The files are
-- the truth; a row says where one is, what it holds and who made it, and is kept in step by the catalog.
CREATE TABLE files (
  id TEXT PRIMARY KEY,
  space_id TEXT NULL, -- the space whose files folder it is in; NULL for the folder that works everywhere. Spaces are files, so no key.
  path TEXT NOT NULL, -- relative to the home folder, with forward slashes
  name TEXT NOT NULL,
  description TEXT NULL,
  media_type TEXT NOT NULL,
  size_bytes INTEGER NOT NULL,
  sha256 TEXT NOT NULL, -- of the latest content only
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  conversation_id TEXT NULL REFERENCES conversations(id) ON DELETE SET NULL, -- the chat that made or last changed it
  run_id TEXT NULL, -- the task run behind that chat; runs and tasks are never deleted, and tasks are files
  task_id TEXT NULL,
  agent_id TEXT NULL, -- NULL for the lead agent
  state TEXT NOT NULL CHECK (state IN ('present', 'missing', 'removed'))
);

-- A path holds one file at a time; a removed file is moved aside, so its row is not counted.
CREATE UNIQUE INDEX ux_files_path ON files(path) WHERE state <> 'removed';
CREATE INDEX ix_files_space ON files(space_id, updated_at);
CREATE INDEX ix_files_run ON files(run_id) WHERE run_id IS NOT NULL;
CREATE INDEX ix_files_conversation ON files(conversation_id) WHERE conversation_id IS NOT NULL;
