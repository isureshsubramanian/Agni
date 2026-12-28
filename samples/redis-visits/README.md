# Redis visits

This program imports `Agni.Redis`, stores the last visitor's name for an hour and
increments a visit counter. Redis needs a dedicated user with access to the sample's
`last` and `visits` keys and the commands it uses. Configure `REDIS_URL` in the process environment. See the
[Redis guide](../../skills/agni/REDIS.md) for connection and permission setup.

Run `agni run main.agni` to try it. To build a standalone executable, run
`agni build main.agni`, then run `./bin/main` on macOS or Linux or
`bin\main.exe` on Windows. The executable reads `REDIS_URL` when it runs.
Agni tests never open a live Redis connection.
