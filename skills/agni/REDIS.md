# Short-lived values in Redis

`Agni.Redis` keeps texts and numbers in a Redis server for a limited time, for example a counter or a
value that is slow to work out again. It is no place for data that must not be lost: use the
[database](DATABASE.md) for that.

```agni
use package "Agni.Redis"

async fn visits(store: redis.Redis, name: Text) -> Result<Int, redis.RedisError> {
    await store.set("shop:last", name, seconds: 3600)?
    let last: Text? = await store.get("shop:last")?
    print("{last}")
    return await store.add("shop:visits", 1, seconds: 86_400)
}

async fn main() {
    match await redis.open() {
        Ok(store) => print("{await visits(store, "ann")}")
        Err(problem) => print("no connection: {problem}")
    }
}
```

The package comes with Agni at its own version. Keep it out of `[packages]`. It needs no driver and no
section in `agni.toml`.

## Call it

| Call | What it does | Result |
|---|---|---|
| `await redis.open()` | connects to the address in `REDIS_URL` | `Result<redis.Redis, redis.RedisError>` |
| `await store.get(key)` | reads a text; `None` when the name is absent or its time has ended | `Result<Text?, redis.RedisError>` |
| `await store.set(key, value, seconds: 60)` | keeps the text for that time and replaces the old text and its lifetime | `Result<Nothing, redis.RedisError>` |
| `await store.add(key, 1, seconds: 60)` | adds a number, also a negative one, in one step that no other program can come between | `Result<Int, redis.RedisError>` with the new number |
| `await store.remove(key)` | removes the name; an absent name is no failure | `Result<Nothing, redis.RedisError>` |

- `seconds:` is required, from 1 to 31,536,000 (one year).
- `add` gives a new name its lifetime. A name that is already there keeps the lifetime it has, so a
  counter ends at a fixed time after its first use.
- A name has 1 to 512 bytes in UTF-8. A text has at most 1 MiB.
- Open once, in `main`, and give the store to the functions that need it. Opening again for each use is
  much slower and can use up the connections of the computer.
- A `redis.Redis` is a parameter or a local value. It cannot be kept in a record, a list or a sequence,
  and it cannot be used in `parallel` work. A `redis.RedisError` is made only by Agni.
- `add` leaves a number that has no lifetime as it is. Agni always writes one, so only another program can have
  made such a number.
- A full Redis may remove names before their time ends, if its administrator set it so. Expect `None`.
- Other Redis commands are not available. `agni test` never connects to a real Redis.

## When a call fails

`redis.RedisError` has the fields `kind` and `message`. They never hold the address, the password, a
name or a value.

| `kind` | Meaning |
|---|---|
| `NoAddress` | `REDIS_URL` is missing or not written as below |
| `NotEncrypted` | the connection is not encrypted, or the certificate failed the check named in the message. A server that does not answer in TLS can give `TimeLimit` |
| `CannotConnect` | the server cannot be reached, refused the sign-in or accepts no more connections |
| `NotAllowed` | a name, text or lifetime is outside the limits, or the Redis user has no right for this call |
| `Refused` | Redis refused, for example because its memory is full, the stored value is not a whole number, or it is a Redis list or another type Agni does not use |
| `BadValue` | `get` found something that is not text or is larger than 1 MiB |
| `Blocked` | all connections of the store were busy for 5 seconds |
| `TimeLimit` | opening, or connecting again during a call, took more than 10 seconds, or a call more than 30 |
| `ConnectionLost` | the connection ended while opening or during the call |
| `Other` | `add` was done only in part, because the rights of the Redis user do not fit; the message says which part |

After `TimeLimit` and `ConnectionLost` the message of `set`, `add` and `remove` says when the change may
or may not have been made. Do not simply repeat an `add` then: it could count twice. After `Refused`,
`NotAllowed`, `CannotConnect` and `Blocked` the call itself changed nothing.

## What a person sets up

A person puts the address in `REDIS_URL`. Never write it in the source or in `agni.toml`.

- `rediss://user:password@host:6380` is encrypted. The certificate must be valid for the host, come from
  an issuer the computer trusts, and have a withdrawal list (CRL or OCSP) that can be reached.
- `redis://user:password@127.0.0.1:6379` is not encrypted and works only for the same computer, written
  as a number (`127.0.0.1` or `[::1]`).
- User, password and port are required. For a server that has only a password, the user is `default`.
  Special characters are written as in web addresses, such as `%40` for `@`.
- Agni sends no certificate of its own, so an encrypted server needs `tls-auth-clients no`.
- Give the program its own Redis user with only the rights it uses, on its own names. This user may
  use only names that begin with `shop:`, such as `"shop:visits"`:

```text
ACL SETUSER shop on >password ~shop:* +get +set +del +multi +incrby +exec
```

After changing the password or switching the user off, restart the program: open connections keep working.

`get` uses GET, `set` uses SET, `remove` uses DEL, and `add` uses MULTI, SET, INCRBY and EXEC.
