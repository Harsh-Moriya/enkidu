-- A row may now be for a picture or for speech, and speech can come before there is a chat. SQLite cannot change the
-- rule of a column where it stands, so the table is made again, with every row kept.
CREATE TABLE usage_new (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NULL,
  turn_id TEXT NULL,
  agent_id TEXT NULL, -- permanent id of the conversation's agent; NULL is the lead agent
  purpose TEXT NOT NULL CHECK (purpose IN ('reply', 'title', 'summary', 'search', 'image', 'speech')),
  model TEXT NOT NULL, -- provider:model
  input_tokens INTEGER NOT NULL,
  output_tokens INTEGER NOT NULL,
  cached_tokens INTEGER NULL, -- NULL when the provider reports none
  cost_usd REAL NULL, -- NULL when the provider reports no price
  created_at TEXT NOT NULL,
  run_id TEXT NULL,
  list_cost_usd REAL NULL
);

INSERT INTO usage_new (id, conversation_id, turn_id, agent_id, purpose, model, input_tokens, output_tokens, cached_tokens, cost_usd, created_at, run_id, list_cost_usd)
  SELECT id, conversation_id, turn_id, agent_id, purpose, model, input_tokens, output_tokens, cached_tokens, cost_usd, created_at, run_id, list_cost_usd FROM usage;

DROP TABLE usage;

ALTER TABLE usage_new RENAME TO usage;

CREATE INDEX ix_usage_created ON usage(created_at);
CREATE INDEX ix_usage_conversation ON usage(conversation_id);
CREATE INDEX ix_usage_run ON usage(run_id) WHERE run_id IS NOT NULL;
