namespace Agni.Web.Access;

internal static class SqliteTables
{
    internal const string Version1 = """
        BEGIN IMMEDIATE;

        CREATE TABLE agni_schema_version (
            version INTEGER NOT NULL PRIMARY KEY,
            applied_at INTEGER NOT NULL
        ) STRICT;

        CREATE TABLE agni_people (
            person_number INTEGER PRIMARY KEY AUTOINCREMENT,
            person_id TEXT NOT NULL CHECK (length(person_id) <= 32),
            account_name TEXT NOT NULL CHECK (length(account_name) <= 320),
            password_hash TEXT NOT NULL CHECK (length(password_hash) <= 100),
            sealed_phone TEXT NOT NULL CHECK (length(sealed_phone) <= 100),
            last_phone_step INTEGER NOT NULL CHECK (last_phone_step >= -1),
            credential_version TEXT NOT NULL CHECK (length(credential_version) <= 32),
            challenge_version TEXT NOT NULL CHECK (length(challenge_version) <= 32),
            created_at INTEGER NOT NULL,
            CONSTRAINT agni_people_id UNIQUE (person_id),
            CONSTRAINT agni_people_name UNIQUE (account_name)
        ) STRICT;

        CREATE TABLE agni_recovery_codes (
            person_number INTEGER NOT NULL REFERENCES agni_people (person_number) ON DELETE CASCADE,
            code_hash TEXT NOT NULL CHECK (length(code_hash) <= 64),
            PRIMARY KEY (person_number, code_hash)
        ) STRICT;

        CREATE TABLE agni_sessions (
            session_hash TEXT NOT NULL PRIMARY KEY CHECK (length(session_hash) <= 64),
            person_number INTEGER NOT NULL REFERENCES agni_people (person_number) ON DELETE CASCADE,
            started_at INTEGER NOT NULL,
            used_at INTEGER NOT NULL,
            expires_at INTEGER NOT NULL,
            device_key TEXT NULL CHECK (length(device_key) <= 200),
            pending_phone TEXT NULL CHECK (length(pending_phone) <= 100),
            pending_phone_version TEXT NULL CHECK (length(pending_phone_version) <= 32),
            pending_phone_until INTEGER NULL
        ) STRICT;
        CREATE INDEX agni_sessions_by_person ON agni_sessions (person_number);
        CREATE INDEX agni_sessions_by_expiry ON agni_sessions (expires_at);

        CREATE TABLE agni_sign_in_challenges (
            challenge_hash TEXT NOT NULL PRIMARY KEY CHECK (length(challenge_hash) <= 64),
            person_number INTEGER NOT NULL REFERENCES agni_people (person_number) ON DELETE CASCADE,
            challenge_version TEXT NOT NULL CHECK (length(challenge_version) <= 32),
            network_counter_key TEXT NOT NULL CHECK (length(network_counter_key) <= 200),
            account_counter_key TEXT NOT NULL CHECK (length(account_counter_key) <= 200),
            expires_at INTEGER NOT NULL
        ) STRICT;
        CREATE INDEX agni_sign_in_challenges_by_person ON agni_sign_in_challenges (person_number);
        CREATE INDEX agni_sign_in_challenges_by_expiry ON agni_sign_in_challenges (expires_at);

        CREATE TABLE agni_slow_down_counters (
            counter_key TEXT NOT NULL PRIMARY KEY CHECK (length(counter_key) <= 200),
            tries INTEGER NOT NULL CHECK (tries >= 0),
            blocked_until INTEGER NOT NULL,
            expires_at INTEGER NOT NULL
        ) STRICT;
        CREATE INDEX agni_slow_down_counters_by_expiry ON agni_slow_down_counters (expires_at);

        CREATE TABLE agni_cookie_keys (
            key_id TEXT NOT NULL PRIMARY KEY CHECK (length(key_id) <= 32),
            sealed_key TEXT NOT NULL CHECK (length(sealed_key) <= 100),
            created_at INTEGER NOT NULL,
            expires_at INTEGER NOT NULL
        ) STRICT;
        CREATE INDEX agni_cookie_keys_by_age ON agni_cookie_keys (created_at);
        CREATE INDEX agni_cookie_keys_by_expiry ON agni_cookie_keys (expires_at);

        CREATE TABLE agni_reset_codes (
            code_hash TEXT NOT NULL PRIMARY KEY CHECK (length(code_hash) <= 64),
            person_number INTEGER NOT NULL REFERENCES agni_people (person_number) ON DELETE CASCADE,
            credential_version TEXT NOT NULL CHECK (length(credential_version) <= 32),
            issued_at INTEGER NOT NULL,
            expires_at INTEGER NOT NULL,
            used_at INTEGER NULL
        ) STRICT;
        CREATE INDEX agni_reset_codes_by_person ON agni_reset_codes (person_number, issued_at);
        CREATE INDEX agni_reset_codes_by_expiry ON agni_reset_codes (expires_at);

        CREATE TABLE agni_program_keys (
            key_hash TEXT NOT NULL PRIMARY KEY CHECK (length(key_hash) <= 64),
            key_id TEXT NOT NULL CHECK (length(key_id) <= 32),
            person_number INTEGER NOT NULL REFERENCES agni_people (person_number) ON DELETE CASCADE,
            key_name TEXT NOT NULL CHECK (length(key_name) <= 200),
            created_at INTEGER NOT NULL,
            expires_at INTEGER NULL,
            revoked_at INTEGER NULL,
            CONSTRAINT agni_program_keys_id UNIQUE (key_id)
        ) STRICT;
        CREATE INDEX agni_program_keys_by_person ON agni_program_keys (person_number);
        CREATE INDEX agni_program_keys_by_expiry ON agni_program_keys (expires_at);

        CREATE TABLE agni_program_key_rights (
            key_hash TEXT NOT NULL REFERENCES agni_program_keys (key_hash) ON DELETE CASCADE,
            right_name TEXT NOT NULL CHECK (length(right_name) <= 100),
            PRIMARY KEY (key_hash, right_name)
        ) STRICT;

        CREATE TABLE agni_person_roles (
            person_number INTEGER NOT NULL REFERENCES agni_people (person_number) ON DELETE CASCADE,
            role_name TEXT NOT NULL CHECK (length(role_name) <= 100),
            customer_number INTEGER NULL CHECK (customer_number IS NULL OR customer_number > 0),
            assigned_at INTEGER NOT NULL
        ) STRICT;
        CREATE UNIQUE INDEX agni_person_roles_unique ON agni_person_roles (person_number, role_name, ifnull(customer_number, 0));
        CREATE INDEX agni_person_roles_by_customer ON agni_person_roles (customer_number, person_number);

        INSERT INTO agni_schema_version (version, applied_at)
            VALUES (1, CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER));

        COMMIT;

        PRAGMA journal_mode = WAL;
        """;
}
