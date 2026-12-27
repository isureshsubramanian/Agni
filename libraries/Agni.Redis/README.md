# Agni.Redis

Import `Agni.Redis`, put the address in `REDIS_URL`, then use `await redis.open()`.

It needs no driver. The connection is encrypted and the certificate is checked, except for a Redis on the same computer.

The calls, limits, failures and the rights the Redis user needs are in the [Redis guide](https://github.com/isureshsubramanian/agni/blob/main/skills/agni/REDIS.md).
