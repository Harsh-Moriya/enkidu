-- Whether each task is held, released or done. A task with no row is held, so a new task file needs nothing here.
-- Tasks are files, so neither table has a foreign key to one: a row for a task whose file was removed does no harm.
CREATE TABLE task_states (
  task_id TEXT PRIMARY KEY, -- permanent id kept in the task's file
  status TEXT NOT NULL CHECK (status IN ('held', 'released', 'done')),
  changed_at TEXT NOT NULL
) WITHOUT ROWID;

-- One row for each time a task was started or was due and not started.
CREATE TABLE task_runs (
  id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL,
  conversation_id TEXT NULL REFERENCES conversations(id) ON DELETE SET NULL, -- the run's chat; the history outlives it
  due_at TEXT NULL, -- the time a timed task was due; NULL for a run the user asked for
  status TEXT NOT NULL CHECK (status IN ('queued', 'running', 'completed', 'failed', 'skipped', 'stopped')),
  reason TEXT NULL, -- why a run failed, was skipped or was stopped
  created_at TEXT NOT NULL,
  started_at TEXT NULL,
  ended_at TEXT NULL
);

CREATE INDEX ix_task_runs_task ON task_runs(task_id, created_at);
CREATE INDEX ix_task_runs_due ON task_runs(task_id, due_at);
