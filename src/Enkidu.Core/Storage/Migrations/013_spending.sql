-- The task run that a model call was made for, so that what a run cost is known after its chat is deleted. Set for every
-- call under a run's chat, including work handed on from it. NULL for a call in a chat a person started.
ALTER TABLE usage ADD COLUMN run_id TEXT NULL;

-- What a call would cost at the provider's list price, for a call whose provider reports no price (a Claude sign-in).
-- An estimate, not a charge.
ALTER TABLE usage ADD COLUMN list_cost_usd REAL NULL;

CREATE INDEX ix_usage_run ON usage(run_id) WHERE run_id IS NOT NULL;
