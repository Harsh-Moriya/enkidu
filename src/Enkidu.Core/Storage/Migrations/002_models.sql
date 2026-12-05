ALTER TABLE conversations ADD COLUMN model TEXT NULL; -- provider:model; NULL is the configured default
ALTER TABLE turns ADD COLUMN model TEXT NULL; -- provider:model asked to answer; NULL until started
ALTER TABLE turns ADD COLUMN input_tokens INTEGER NULL;
ALTER TABLE turns ADD COLUMN output_tokens INTEGER NULL;
ALTER TABLE turns ADD COLUMN cost_usd REAL NULL; -- NULL when the provider reports none
