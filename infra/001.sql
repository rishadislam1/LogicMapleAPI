BEGIN;
CREATE SCHEMA IF NOT EXISTS local_ops;
CREATE TABLE IF NOT EXISTS local_ops.probe (
    id integer PRIMARY KEY CHECK (id = 1),
    label text NOT NULL CHECK (label = 'synthetic')
);
COMMIT;
