-- supabase_shim.sql
-- Minimal Supabase Auth compatibility shim for local test harness
-- Load THIS FIRST in both Central and Salon databases before 01/02 SQL

-- Create schemas (extensions must exist BEFORE 01/02 create pgcrypto in it)
CREATE SCHEMA IF NOT EXISTS auth;
CREATE SCHEMA IF NOT EXISTS extensions;

-- Roles (Supabase default roles)
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'anon') THEN
    CREATE ROLE anon NOINHERIT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') THEN
    CREATE ROLE authenticated NOINHERIT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'service_role') THEN
    CREATE ROLE service_role NOINHERIT BYPASSRLS;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticator') THEN
    CREATE ROLE authenticator NOINHERIT LOGIN;
    GRANT anon, authenticated, service_role TO authenticator;
  END IF;
END $$;

-- auth.users table (minimal)
CREATE TABLE IF NOT EXISTS auth.users (
  id uuid PRIMARY KEY,
  email text,
  encrypted_password text,
  email_confirmed_at timestamptz,
  raw_app_meta_data jsonb DEFAULT '{}',
  raw_user_meta_data jsonb DEFAULT '{}',
  created_at timestamptz DEFAULT now(),
  updated_at timestamptz DEFAULT now(),
  confirmation_token text,
  recovery_token text,
  aud text DEFAULT 'authenticated',
  role text DEFAULT 'authenticated'
);

-- Enable RLS on auth.users (but policies allow service_role)
ALTER TABLE auth.users ENABLE ROW LEVEL SECURITY;

-- Functions: auth.uid(), auth.jwt(), auth.role()
-- These read from request.jwt.claims set by PostgREST

-- PostgREST sets ONE guc: request.jwt.claims = full claims JSON.
-- (It does NOT set request.jwt.claims.<name> per-claim gucs.)
CREATE OR REPLACE FUNCTION auth.uid()
RETURNS uuid
LANGUAGE sql
STABLE
AS $$
  SELECT NULLIF(current_setting('request.jwt.claims', true)::jsonb ->> 'sub', '')::uuid
$$;

CREATE OR REPLACE FUNCTION auth.jwt()
RETURNS jsonb
LANGUAGE sql
STABLE
AS $$
  SELECT COALESCE(NULLIF(current_setting('request.jwt.claims', true), ''), '{}')::jsonb
$$;

CREATE OR REPLACE FUNCTION auth.role()
RETURNS text
LANGUAGE sql
STABLE
AS $$
  SELECT COALESCE(current_setting('request.jwt.claims', true)::jsonb ->> 'role', 'anon')
$$;

-- Grant execute to all roles
GRANT EXECUTE ON FUNCTION auth.uid() TO anon, authenticated, service_role, authenticator;
GRANT EXECUTE ON FUNCTION auth.jwt() TO anon, authenticated, service_role, authenticator;
GRANT EXECUTE ON FUNCTION auth.role() TO anon, authenticated, service_role, authenticator;

-- Extension stubs (if not already created by 01/02)
CREATE EXTENSION IF NOT EXISTS pgcrypto WITH SCHEMA extensions;
CREATE EXTENSION IF NOT EXISTS btree_gist WITH SCHEMA extensions;

-- Schema usage (Supabase grants these; calling a function requires USAGE on its schema)
GRANT USAGE ON SCHEMA auth       TO anon, authenticated, service_role;
GRANT USAGE ON SCHEMA extensions TO anon, authenticated, service_role;
GRANT USAGE ON SCHEMA public     TO anon, authenticated, service_role;

-- Supabase-style default privileges: 01/02 grant NO table DML themselves; they rely
-- on the Supabase platform granting anon/authenticated/service_role all table DML
-- and then revoke selectively (02 revokes delete/truncate on append-only tables etc.)
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON TABLES    TO anon, authenticated, service_role;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON SEQUENCES TO anon, authenticated, service_role;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT EXECUTE ON FUNCTIONS TO anon, authenticated, service_role;

-- Helper: generate JWT for testing (not for production)
-- Usage: SELECT test_jwt('staff-uuid', 'owner', 'branch-uuid');
CREATE OR REPLACE FUNCTION public.test_jwt(p_sub uuid, p_role text, p_branch_id uuid DEFAULT NULL)
RETURNS text
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, extensions
AS $$
DECLARE
  v_header jsonb := '{"alg":"HS256","typ":"JWT"}';
  v_payload jsonb;
  v_secret text := 'test-jwt-secret-change-in-production';
  v_h text; v_p text; v_sig text;
BEGIN
  v_payload := jsonb_build_object(
    'sub', p_sub::text,
    'role', p_role,
    'branch_id', p_branch_id,
    'aud', 'authenticated',
    'exp', (EXTRACT(EPOCH FROM NOW()) + 3600)::bigint
  );
  -- base64url = RFC2045 base64 (pg wraps it with lone \n at 76 chars)
  -- with newlines stripped, '+/' -> '-_' and trailing '=' stripped
  v_h   := rtrim(translate(replace(replace(encode(convert_to(v_header::text,  'UTF8'), 'base64'), E'\n', ''), E'\r', ''), '+/', '-_'), '=');
  v_p   := rtrim(translate(replace(replace(encode(convert_to(v_payload::text, 'UTF8'), 'base64'), E'\n', ''), E'\r', ''), '+/', '-_'), '=');
  v_sig := rtrim(translate(replace(replace(encode(hmac(v_h || '.' || v_p, v_secret, 'sha256'), 'base64'), E'\n', ''), E'\r', ''), '+/', '-_'), '=');
  RETURN v_h || '.' || v_p || '.' || v_sig;
END $$;

GRANT EXECUTE ON FUNCTION public.test_jwt(uuid, text, uuid) TO authenticated, service_role, authenticator;

-- Set search_path for extensions
SET search_path = public, extensions;
