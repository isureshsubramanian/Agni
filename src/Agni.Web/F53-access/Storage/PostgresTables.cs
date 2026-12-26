namespace Agni.Web.Access;

internal static class PostgresTables
{
    internal const string Version1 = """
        BEGIN;

        CREATE TABLE agni_schema_version (
            version integer NOT NULL,
            applied_at bigint NOT NULL,
            CONSTRAINT agni_schema_version_key PRIMARY KEY (version)
        );

        CREATE TABLE agni_people (
            person_number bigint GENERATED ALWAYS AS IDENTITY,
            person_id varchar(32) NOT NULL,
            account_name varchar(320) NOT NULL,
            password_hash varchar(100) NOT NULL,
            sealed_phone varchar(100) NOT NULL,
            last_phone_step bigint NOT NULL,
            credential_version varchar(32) NOT NULL,
            challenge_version varchar(32) NOT NULL,
            created_at bigint NOT NULL,
            CONSTRAINT agni_people_key PRIMARY KEY (person_number),
            CONSTRAINT agni_people_id UNIQUE (person_id),
            CONSTRAINT agni_people_name UNIQUE (account_name),
            CONSTRAINT agni_people_phone_step CHECK (last_phone_step >= -1)
        );

        CREATE TABLE agni_recovery_codes (
            person_number bigint NOT NULL,
            code_hash varchar(64) NOT NULL,
            CONSTRAINT agni_recovery_codes_key PRIMARY KEY (person_number, code_hash),
            CONSTRAINT agni_recovery_codes_person FOREIGN KEY (person_number) REFERENCES agni_people (person_number) ON DELETE CASCADE
        );

        CREATE TABLE agni_sessions (
            session_hash varchar(64) NOT NULL,
            person_number bigint NOT NULL,
            started_at bigint NOT NULL,
            used_at bigint NOT NULL,
            expires_at bigint NOT NULL,
            device_key varchar(200) NULL,
            pending_phone varchar(100) NULL,
            pending_phone_version varchar(32) NULL,
            pending_phone_until bigint NULL,
            CONSTRAINT agni_sessions_key PRIMARY KEY (session_hash),
            CONSTRAINT agni_sessions_person FOREIGN KEY (person_number) REFERENCES agni_people (person_number) ON DELETE CASCADE
        );
        CREATE INDEX agni_sessions_by_person ON agni_sessions (person_number);
        CREATE INDEX agni_sessions_by_expiry ON agni_sessions (expires_at);

        CREATE TABLE agni_sign_in_challenges (
            challenge_hash varchar(64) NOT NULL,
            person_number bigint NOT NULL,
            challenge_version varchar(32) NOT NULL,
            network_counter_key varchar(200) NOT NULL,
            account_counter_key varchar(200) NOT NULL,
            expires_at bigint NOT NULL,
            CONSTRAINT agni_sign_in_challenges_key PRIMARY KEY (challenge_hash),
            CONSTRAINT agni_sign_in_challenges_person FOREIGN KEY (person_number) REFERENCES agni_people (person_number) ON DELETE CASCADE
        );
        CREATE INDEX agni_sign_in_challenges_by_person ON agni_sign_in_challenges (person_number);
        CREATE INDEX agni_sign_in_challenges_by_expiry ON agni_sign_in_challenges (expires_at);

        CREATE TABLE agni_slow_down_counters (
            counter_key varchar(200) NOT NULL,
            tries integer NOT NULL,
            blocked_until bigint NOT NULL,
            expires_at bigint NOT NULL,
            CONSTRAINT agni_slow_down_counters_key PRIMARY KEY (counter_key),
            CONSTRAINT agni_slow_down_counters_tries CHECK (tries >= 0)
        );
        CREATE INDEX agni_slow_down_counters_by_expiry ON agni_slow_down_counters (expires_at);

        CREATE TABLE agni_cookie_keys (
            key_id varchar(32) NOT NULL,
            sealed_key varchar(100) NOT NULL,
            created_at bigint NOT NULL,
            expires_at bigint NOT NULL,
            CONSTRAINT agni_cookie_keys_key PRIMARY KEY (key_id)
        );
        CREATE INDEX agni_cookie_keys_by_age ON agni_cookie_keys (created_at);
        CREATE INDEX agni_cookie_keys_by_expiry ON agni_cookie_keys (expires_at);

        CREATE TABLE agni_reset_codes (
            code_hash varchar(64) NOT NULL,
            person_number bigint NOT NULL,
            credential_version varchar(32) NOT NULL,
            issued_at bigint NOT NULL,
            expires_at bigint NOT NULL,
            used_at bigint NULL,
            CONSTRAINT agni_reset_codes_key PRIMARY KEY (code_hash),
            CONSTRAINT agni_reset_codes_person FOREIGN KEY (person_number) REFERENCES agni_people (person_number) ON DELETE CASCADE
        );
        CREATE INDEX agni_reset_codes_by_person ON agni_reset_codes (person_number, issued_at);
        CREATE INDEX agni_reset_codes_by_expiry ON agni_reset_codes (expires_at);

        CREATE TABLE agni_program_keys (
            key_hash varchar(64) NOT NULL,
            key_id varchar(32) NOT NULL,
            person_number bigint NOT NULL,
            key_name varchar(200) NOT NULL,
            created_at bigint NOT NULL,
            expires_at bigint NULL,
            revoked_at bigint NULL,
            CONSTRAINT agni_program_keys_key PRIMARY KEY (key_hash),
            CONSTRAINT agni_program_keys_id UNIQUE (key_id),
            CONSTRAINT agni_program_keys_person FOREIGN KEY (person_number) REFERENCES agni_people (person_number) ON DELETE CASCADE
        );
        CREATE INDEX agni_program_keys_by_person ON agni_program_keys (person_number);
        CREATE INDEX agni_program_keys_by_expiry ON agni_program_keys (expires_at);

        CREATE TABLE agni_program_key_rights (
            key_hash varchar(64) NOT NULL,
            right_name varchar(100) NOT NULL,
            CONSTRAINT agni_program_key_rights_key PRIMARY KEY (key_hash, right_name),
            CONSTRAINT agni_program_key_rights_of FOREIGN KEY (key_hash) REFERENCES agni_program_keys (key_hash) ON DELETE CASCADE
        );

        CREATE TABLE agni_person_roles (
            person_number bigint NOT NULL,
            role_name varchar(100) NOT NULL,
            customer_number bigint NULL,
            assigned_at bigint NOT NULL,
            CONSTRAINT agni_person_roles_unique UNIQUE NULLS NOT DISTINCT (person_number, role_name, customer_number),
            CONSTRAINT agni_person_roles_customer CHECK (customer_number IS NULL OR customer_number > 0),
            CONSTRAINT agni_person_roles_person FOREIGN KEY (person_number) REFERENCES agni_people (person_number) ON DELETE CASCADE
        );
        CREATE INDEX agni_person_roles_by_customer ON agni_person_roles (customer_number, person_number);

        INSERT INTO agni_schema_version (version, applied_at) VALUES (1, (extract(epoch FROM clock_timestamp()) * 1000)::bigint);

        COMMIT;
        """;
}
