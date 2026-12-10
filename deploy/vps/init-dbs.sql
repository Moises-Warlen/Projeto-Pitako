SELECT 'CREATE DATABASE evolution'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'evolution')\gexec

-- Role dedicada de aplicacao SEM SUPERUSER e SEM BYPASSRLS para que FORCE ROW LEVEL SECURITY atue em producao.
-- Em VPS existente, execute manualmente com senha forte e aponte ConnectionStrings__PitakoPostgres para este usuario.
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'pitako_app') THEN
        CREATE ROLE pitako_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD 'alterar_em_producao_pitako_app';
    END IF;
END
$$;
