-- Where a file, task or tool that was moved aside came from, so that it can be put back. What the change history records says
-- the same for agents, spaces, skills and documents, which are not here.
CREATE TABLE removed_items (
  path TEXT PRIMARY KEY, -- where it is now, relative to the home folder, with forward slashes
  kind TEXT NOT NULL CHECK (kind IN ('file', 'task', 'tool')),
  origin TEXT NOT NULL, -- where it was
  removed_at TEXT NOT NULL
) WITHOUT ROWID;
