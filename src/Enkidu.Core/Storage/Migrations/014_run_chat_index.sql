-- A model call, an approval and a spending check each look up the run that a chat belongs to by its chat, which scanned
-- every run ever made.
CREATE INDEX ix_task_runs_conversation ON task_runs(conversation_id) WHERE conversation_id IS NOT NULL;
