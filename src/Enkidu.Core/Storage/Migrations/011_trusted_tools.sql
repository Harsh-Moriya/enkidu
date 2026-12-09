-- The custom tools the user has trusted, and the fingerprint of the folder each had when they did.
CREATE TABLE trusted_tools (
  space TEXT NOT NULL, -- name of the space the tool belongs to; '' for one that works everywhere
  name TEXT NOT NULL,
  hash TEXT NOT NULL, -- SHA-256 of the tool's folder, in lowercase hex
  trusted_at TEXT NOT NULL,
  PRIMARY KEY (space, name)
) WITHOUT ROWID;
