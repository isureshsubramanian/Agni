# Try Agni.Web and Agni.Watch

See the same request from two sides. The shop tells Ben that he cannot see
warehouse stock. Agni.Watch explains which permission was missing and shows the
request number that connects the two answers.

**Local preview only. Agni.Web has not had an independent security review.**
Use invented data. Keep the site on this computer. A successful run describes
these examples and gives no assurance about a production deployment.

## Run the tour

Use this checkout with the .NET 11 SDK and Python 3.11 or later. From the
repository root on macOS or Linux, run

```sh
python3 samples/agni-web/run.py
```

On Windows, use

```powershell
py -3 samples\agni-web\run.py
```

The first build takes longer. The launcher builds the compiler from this
checkout because the released Agni 2.0.0 cannot import `Agni.Web`. It uses
a temporary local package source and leaves globally installed tools alone.
No phone, security key, database, Docker, package token or Python packages are
needed for the basic tour.

Open the **file link printed at the end**. The report works offline without
scripts. Expand a command to see its output. Each run creates a separate
`artifacts/web-evaluation/visit-*.html` file. Delete these reports when you
finish. The temporary package cache, test identities and site logs are
discarded at shutdown. Normal .NET build output remains in `artifacts/`.

| Option | What you can do |
|---|---|
| `--interactive` | Keep the shop running. Use the menu to repeat requests as Ann or Ben, pause quotes, or look up the latest denial. Open the printed catalog URL in a browser. Press Enter to finish. |
| `--monitor` | Run the extra `agniwatch watch` process during the visit. It may retrieve Microsoft's public .NET release list. An empty saved alarm list is normal for this short visit. |
| `--components` | Run six existing groups of framework checks. This also needs Git. Expand the results in the report to see exactly which checks ran. |

Combine options as needed. For example, run
`python3 samples/agni-web/run.py --interactive --monitor --components`.

## Follow the evidence

1. In the [shop](quickstart/main.agni), a visitor can read the catalog. A
   quote requires sign-in. Ben can get a quote for two notebooks. Six exceeds
   the allowed quantity and returns HTTP 422. The contact is marked personal.
2. Read the two stock rows side by side. Sales receives HTTP 403. Warehouse
   receives HTTP 200 and a quantity of 42. Compare Ben's request number with
   the matching `agniwatch number` entry. Watch identifies the missing role.
3. The launcher uses the [read-only switch](../../web/README.md#emergency-switches).
   Quotes pause with HTTP 503, reads continue, and quotes resume after the
   switch is restored. The quote calculates a price without saving an order.
4. Expand **agniwatch addresses** to see the exposed routes and personal field.
   Use **parts** for individual checks, **refused** for reasons, and **person 2**
   for Ben's history. The report also includes current health, slow or failed
   requests, saved alarms, an incident excerpt, the month and log continuity.
   Read the limitations at the end of **check**. Missing evidence matters.

The launcher checks the HTTP replies and confirms the request number, route,
person, status and missing role in the corresponding Watch entry.
It exits with an error if these disagree. It uses short-lived local test keys
kept inside the launcher. A test identity does not demonstrate real sign-in.

## Try the other features

The examples below separate running requests from reviewing permissions and
from checks that use test fixtures. The site owner supplies application rules.

| Area | Where to start | What the tour demonstrates |
|---|---|---|
| Request limits, health and JSON replies | [Settings](quickstart/web.settings), [shop](quickstart/main.agni), [hello and echo](../../web/example/main.agni) | A live site on an automatically selected local port. Public reads, headers only, sign-in, roles, types, sizes, bounds, unknown addresses and methods. |
| Monitor and respond | [Watch commands](../../web/README.md#agniwatch), [switches](../../web/README.md#emergency-switches) | Actual records for this visit. The command guide also covers version comparisons, live views, operator actions and runtime checks that need more history or an operator. |
| Records and guest orders | [Permissions](permissions/main.agni) | Inspect the ten actions in the proposal. A published item is public. A guest can submit an order. Receipt details require separate proof for that one record. An order number alone is insufficient. |
| Shared access and changes | [Permissions](permissions/main.agni) | An owner, linked supervisor or HR can read leave status. Sales and warehouse can list active stock. Team membership and ownership restrict draft creation, edits, removal, counting and totals. |
| Accounts and browser sessions | [Account application](../../web/reference/Accounts/), [account API](../../web/front/Accounts/AccountRoutes.cs), [session examples](../../web/tests/F85-cookies/CookieTests.cs) | The reference app builds separately. The report lists account operations. Component checks cover cookies, form protection, redirects, session expiry and sign-out. |
| Recovery and notifications | [Account services](../../web/data-checks/Accounts/), [outbox](../../web/front/Outbox/) | Inspect the commands for recovery and held delivery. No accounts are recovered and no messages are delivered. |
| Approvals and service identities | [Review sample](review/Program.cs), [approval app](../../web/reference/Approvals/), [program services](../../web/data-checks/Programs/) | A policy changes when the required number of reviewers changes. Naming the same reviewer twice is rejected. Inspect program access and expiry commands. |
| Protected files | [Services](services/main.agni), [file service](../../web/data-checks/Operations/ReviewedFileService.cs) | Review upload, download and removal permissions separately. The sample permits five bytes of text. Component checks also exercise file types, download decisions and storage allowances. |
| Repeat submissions and calls | [Services](services/main.agni), [request service](../../web/data-checks/Operations/ReviewedRequestService.cs), [calls](../../web/front/Outside/) | Compare a saved change with a read, a repeatable send and a send whose outcome may be uncertain. The example destinations use the reserved `.example` domain. No call is sent. |
| Data providers | [Provider preview](review/Program.cs) | Inspect proposed command names for SQLite, PostgreSQL and SQL Server. All three refuse to open the account service with an empty list. This tour executes no SQL. |
| Transport and secret handling | [HTTPS](../../web/tests/F80-encryption/), [secrets](../../web/tests/F81-secrets/), [browser](../../web/tests/F66-browser/) | Component checks use temporary fixtures. The shop itself uses HTTP on localhost. |
| Native builds and deployment layout | [Build guide](../../web/README.md#build-for-a-server) | The tour uses managed builds. Native packaging has platform-specific prerequisites. |

`--components` runs only `F64-access`, `F65-data`, `F66-browser`,
`F80-encryption`, `F81-secrets` and `F85-cookies` with the repository's test
runner. Component checks exercise individual behaviors in isolation.

## What requires an operator

The permissions and services examples deliberately stop at the **human review**
step. The launcher displays their proposals and checks that both decisions
remain empty. A real deployment needs reviewed policies, the private data
service, a separately provisioned database and application-specific handlers.
The framework never decides who supervises an employee or who can share a file.

The account and approval applications are separate UI examples. For a device
trial, an operator supplies a trusted localhost certificate, a running account
API and an enrolled test account. The account app uses `AGNIWEB_HTTPS_FOLDER`
and distinct `AGNIWEB_ORIGIN_PORT` and `AGNIWEB_API_PORT` values. The
[approval host](../../web/reference/Approvals/MobileApprovalSite.cs) takes a
pending change and a certificate. Keep private keys and device prompts out of
the source tree. Neither device approval nor hardware-bound sessions are
simulated by the tour.
