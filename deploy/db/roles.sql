-- The running application reads and writes rows. Only the migration job may change the schema.
\getenv app_password APP_PASSWORD
SELECT format('CREATE ROLE logicmaple_app LOGIN') WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'logicmaple_app') \gexec
ALTER ROLE logicmaple_app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'app_password';
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
SELECT format('GRANT USAGE ON SCHEMA %1$I TO logicmaple_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %1$I TO logicmaple_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA %1$I TO logicmaple_app;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %1$I TO logicmaple_app', nspname)
FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname <> 'information_schema' \gexec
