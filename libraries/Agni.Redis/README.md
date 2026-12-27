# Agni.Redis

Write `use package "Agni.Redis"`, configure `REDIS_URL` in the environment,
and call `await redis.open()` from an async function. It returns
`Result<redis.Redis, redis.RedisError>`.

Call `get`, `set`, `add` and `remove` on the store. Both `set` and `add`
require a `seconds:` argument from 1 to 31,536,000. Use Redis for short-lived
values and counters. Agni tests never make a live Redis connection.

Agni bundles the package and its connection code. Remote connections use
TLS with certificate validation. Plain connections require a numeric loopback
address. Use a dedicated Redis user with only the keys and commands it needs.

Use `agni build main.agni` for a native executable or
`agni build main.agni --msbuild` for a managed DLL.

See the [Redis guide](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/REDIS.md)
for call signatures, limits and setup.
