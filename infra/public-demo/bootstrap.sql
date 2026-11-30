\set ON_ERROR_STOP on
\getenv public_password PULSEBOARD_PUBLIC_DB_PASSWORD

SELECT format('CREATE ROLE pulseboard_public LOGIN PASSWORD %L', :'public_password')
WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = 'pulseboard_public') \gexec

SELECT 'CREATE DATABASE pulseboard_public OWNER pulseboard_public'
WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_database WHERE datname = 'pulseboard_public') \gexec

REVOKE ALL ON DATABASE pulseboard_public FROM PUBLIC;
