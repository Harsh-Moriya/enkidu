-- Whether the report of a run reached the phone: when it did, or why it has not yet or never will. Both are empty for a
-- run no report was tried for.
ALTER TABLE task_runs ADD COLUMN reported_at TEXT NULL;
ALTER TABLE task_runs ADD COLUMN report_problem TEXT NULL;
