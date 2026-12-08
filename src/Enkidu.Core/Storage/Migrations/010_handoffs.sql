ALTER TABLE conversations ADD COLUMN kind TEXT NOT NULL DEFAULT 'chat' CHECK (kind IN ('chat', 'handoff', 'subagent'));
ALTER TABLE conversations ADD COLUMN parent_id TEXT NULL REFERENCES conversations(id) ON DELETE CASCADE; -- the chat that handed the work over
ALTER TABLE conversations ADD COLUMN parent_turn_id TEXT NULL;
ALTER TABLE conversations ADD COLUMN parent_call_id TEXT NULL; -- the model's id for the call, unique only within its turn
CREATE INDEX ix_conversations_parent ON conversations(parent_id);
