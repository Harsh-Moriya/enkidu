-- One row per model call: a reply step, a title, a summary or a web search. The rows carry no foreign keys, so that
-- what was spent stays counted when its conversation is deleted.
CREATE TABLE usage (
  id TEXT PRIMARY KEY,
  conversation_id TEXT NOT NULL,
  turn_id TEXT NULL,
  agent_id TEXT NULL, -- permanent id of the conversation's agent (D-050); NULL is the lead agent
  purpose TEXT NOT NULL CHECK (purpose IN ('reply', 'title', 'summary', 'search')),
  model TEXT NOT NULL, -- provider:model
  input_tokens INTEGER NOT NULL,
  output_tokens INTEGER NOT NULL,
  cached_tokens INTEGER NULL, -- NULL when the provider reports none
  cost_usd REAL NULL, -- NULL when the provider reports no price
  created_at TEXT NOT NULL
);

CREATE INDEX ix_usage_created ON usage(created_at);
CREATE INDEX ix_usage_conversation ON usage(conversation_id);
