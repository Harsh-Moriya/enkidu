ALTER TABLE conversations ADD COLUMN reasoning TEXT NULL; -- NULL leaves it to model.reasoning, then to the model's own default
