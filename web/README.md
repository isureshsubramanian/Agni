# Agni.Web

Agni.Web is a set of tools for writing websites in Agni. Your program says which
requests it accepts and what data it takes and gives. A request is a message
asking the website to do something. Today the website answers only on the
computer where it runs.

## Security review

**Agni.Web 0.3.0 is for local evaluation and has not undergone an independent security review.**
Use it only for local evaluation with test data. Do not deploy it to production
or expose it to the public internet.

If you find a security problem, follow the [private reporting instructions](../SECURITY.md#reporting-a-vulnerability).
Please keep sensitive details out of public issues.

## Install the evaluation packages

Install the .NET 11 SDK. For a new installation, use the following commands.
Use `dotnet tool update` in place of `dotnet tool install` for tools you already have.

```sh
dotnet tool install --global Agni --version 2.1.0
dotnet tool install --global Agni.Web.Tool --version 0.3.0
dotnet tool install --global Agni.Watch.Tool --version 0.3.0
```

To try the [hello example](example/), copy its `agni.toml` and `main.agni` into
a new directory and run `agni run main.agni` there. The project selects
`Agni.Web` 0.3.0. It brings in `Agni.Web.Wire` automatically. Use
`agniwatch now` in that directory in a second terminal.

## Try the web tour

From the repository root, run `python3 samples/agni-web/run.py` or
`py -3 samples\agni-web\run.py` on Windows. The [evaluation guide](../samples/agni-web/)
covers the interactive shop, Agni.Watch reports, permissions and service examples,
optional component checks and the two separate reference applications.

The tour builds the compiler in this checkout. Agni 2.0.0 rejects
the package name `Agni.Web`. With this checkout, `use package "Agni.Web"`
makes the module available as `web`.

## How we tested

Run `python3 samples/agni-web/run.py --interactive --components` from the
repository root to get the guided shop and six groups of component checks.
The [guide](../samples/agni-web/) explains what each switch runs. The generated
HTML report links a refused request to the evidence from Agni.Watch.

The [platform results](../docs/testing.md#how-we-tested-agniweb-and-agniwatch) cover
the local evaluation builds. The broader web check selected the repository’s
in-house groups F61 through F75 inclusive, F80, F81 and F85. These cover startup,
request handling, limits, access, data, browser rules, logging, native builds,
monitoring, alarms, switches, trap keys, runtime checks, addresses, HTTPS,
secret handling and cookies. The six groups in the demo overlap this selection.

| System | First pass | Failed initially | Platform skips | Passed after the individual rerun |
|---|---:|---:|---:|---:|
| macOS | 142 | 1 | 3 | 143 |
| Linux | 142 | 1 | 3 | 143 |
| Windows | 143 | 1 | 2 | 144 |

- On macOS and Linux a restrictive file-creation mask made the test folder
  private. The test now explicitly sets the intended permissions. The writer
  refused the open folder on both systems. The three Windows-only log
  permission tests were skipped on each of these systems.
- On Windows a previous test issuer with the same name affected certificate
  selection. A unique issuer name per run isolated the certificate chain.
  The test passed for both PEM and PFX files. The two skips require Unix
  permissions or a shell fixture.
- The fixes changed the test fixtures. The server kept its original validation.
  Only the failed cases were rerun.

We also installed the candidate compiler and both tools into an empty tool
directory on macOS. The packaged hello example returned HTTP 200 and
`agniwatch now` reported a working site. A separate local database walkthrough
submitted one change three times and observed one database change. It also
checked revoked file access and confirmed removal before restoring capacity.

The public `agniweb` package includes `build`, `switch` and `trap`. The
attack-testing command is excluded from the package and these results.
No penetration-test result or production certification is claimed. The
outside security review, independent operation of the approval site and
direct phone display of approvals remain open. The walkthrough does not
establish hardware binding of browser sessions.

## Try the example

Start with [`web/example/main.agni`](example/main.agni). Its
[`agni.toml`](example/agni.toml) tells Agni which package to use. A package is a
bundle of code. Use the compiler from this checkout and a local build of the Agni.Web packages.
The repository's [`web/pack.sh`](pack.sh) prepares those packages and the example.

From the repository's top folder, run:

```sh
bash web/pack.sh
export NUGET_PACKAGES="$PWD/web/packages"
cd web/example
dotnet ../../artifacts/bin/Agni.Cli/release/agni.dll run main.agni
```

Open `http://localhost:5180/hello` in a browser. `localhost` means this computer.
`5180` is the port, the number that picks the service on this computer.
`/hello` is the path. The answer is `{"greeting":"Hello from Agni"}` in JSON,
a text format for data with named fields.

`web.Site` lists the paths, who may use them, and what data they take and give.
An HTTP method is the action in a web request. `GET /hello` reads a greeting and
is open to everyone on this computer. `POST /echo` sends a `title` and a `count`
and gets them back. It needs a test key, a secret printed for each of the invented
people, `ann` and `ben`, at each start. Send the key as `Authorization: Bearer KEY`.
This is a header, a named bit of information sent with the request. Send the JSON
as the body, the data after the headers, with `Content-Type: application/json`.

`web.open` starts the site. Each copy of the program waits for checked requests
with `web.next` and replies with `web.answer`. The first argument to `web.answer`
is the status code, a number that tells the visitor what happened. `200` means OK.

## web.settings

Put `web.settings` in the folder you start the website from. It is optional.
Use one `name = value` per line. Blank lines and lines starting with `#` are
ignored. Use UTF-8, a way to store text, and keep the file at or below 65,536
bytes. A byte is a unit of size. Number ranges include both ends. Use whole
numbers. You can put an underscore between digits, as in `10_000`.

| Setting | Allowed values | Usual value | Meaning |
|---|---|---|---|
| `copies` | 1–64 | 8 | Number of copies of your program that can serve requests. |
| `address_bytes` | 2,048–16,384 | 8,192 | Maximum bytes in the first line of the request, including method and path. |
| `header_bytes` | 8,192–65,536 | 16,384 | Maximum bytes in the request headers together. |
| `header_count` | 30–200 | 100 | Maximum number of request headers. |
| `body_bytes` | 1,024–10,485,760 | 1,048,576 | Maximum bytes of data sent to the site. A path can set a lower limit. |
| `answer_bytes` | 1,024–10,485,760 | 1,048,576 | Maximum bytes in the program's answer body. |
| `header_seconds` | 1–60 | 10 | Time to receive the request headers. |
| `request_seconds` | 1–300 | 30 | Time allowed for reading the body, waiting for a copy, and running your program. |
| `idle_seconds` | 5–920 | 30 | Time a connection can wait unused. A connection is a link to a visitor. |
| `slowest_bytes_per_second` | 240–10,000 | 240 | Slowest allowed rate for reading request data or sending a reply. |
| `connections` | 100–50,000 | 10,000 | Maximum open connections at once. |
| `connections_per_network` | 10–1,000 | 200 | Maximum open connections from one network at once. |
| `requests_per_minute_person` | 1–3,000 | 300 | Requests allowed per minute for a visitor with a valid test key. |
| `requests_per_minute_network` | 1–12,000 | 1,200 | Requests allowed per minute from one network when there is no valid test key. |
| `target_milliseconds` | 10–60,000 | 1,000 | Goal for time spent inside the site, excluding time to receive the body or send the reply. A millisecond is a thousandth of a second. |
| `target_percent` | 50–100 | 99 | Goal for how many of every 100 measured answers meet that time. |
| `log_days` | 1–3,650 | 90 | How many days of old security log files to keep. A log is a written record of events. |
| `log_megabytes` | 100–1,000,000 | 10,000 | Size limit for the security log, in units of 1,048,576 bytes. |
| `log_folder` | Folder under the start folder. No empty parts, `.` or `..`, links, colons, control characters, or parts ending in a dot or space. | `logs` | Where the website keeps its records. A link here means a name that points to another file or folder. |
| `version` | 1–40 characters. Use `A`–`Z`, `a`–`z`, `0`–`9`, `.`, `+`, or `-`. | Agni.Web version (`0.3.0`) if omitted | Label for this build of your site. Change it between builds you want to compare. |

For the network limits, a network groups visitors by their connection address.
It is one address for IPv4 and a shared group of addresses for IPv6. These are
two forms of network address. Settings can be in range and still fail to start
if the estimated memory needed is too high.

## What a request must pass

The server first applies connection and request-reading limits. For a request
that reaches Agni.Web, these checks run in order. A failure can stop work early.
The site skips the per-minute and simultaneous-request limits for its own
health checks.

1. Check the site name, HTTP/1.1 format, path, method, and headers. HTTP/1.1 is the version of the rules for web messages.
2. Look up a test key, unless a switch turned keys off, then check the per-minute limit. A malformed request can still count against its network.
3. Check that memory has room. Then apply the emergency switches.
4. Refuse an `Authorization` header whose key is missing or wrong.
5. Look up the declared method and path.
6. Check whether the address is open to everyone, needs a key, or needs a role. A role is a named permission on a test person.
7. Check where the browser says the request came from. For example, another site cannot read in the background or send a change through the browser.
8. For methods other than `GET`, check that the security log is usable.
9. Check that there is room for another request at the same time.
10. Check the kind and size of the body. Read it, reject extra headers at its end, and check the JSON fields and their values against the address's rules.
11. For methods other than `GET`, check the log again after checking the data and just before handing work to a copy. Check the emergency switches again before handing over any request. The built-in health check has its own reply.
12. Check the program's status code, reply size, and declared fields. Send the reply. Replies sent this way carry an `X-Request-Number` header for looking up the request.

## agniwatch

`agniwatch` reads the site's records. From the repository's top folder, build
[`web/watch-tool`](watch-tool/) with `dotnet build web/watch-tool -c Release`.
You can use `dotnet` followed by the full path to
`artifacts/bin/AgniWatch.Tool/release/agniwatch.dll` in place of `agniwatch`.
Run it from the folder you started the website in, or use `--log` to give it a
different log folder. The examples below are excerpts from real runs on sample
records.

| Command | What it does | Example output |
|---|---|---|
| `agniwatch` | Shows help. | `agniwatch shows how your website is doing and answers questions about its security log.` |
| `agniwatch --help` | Shows help. | `agniwatch shows how your website is doing and answers questions about its security log.` |
| `agniwatch --version` | Prints the tool's version. | `0.3.0` |
| `agniwatch watch` | Watches for problems every two seconds. Stop watching with Ctrl+C. | `Watching the website for problems. Press Ctrl+C to stop watching.` |
| `agniwatch alarms` | Shows up to 50 saved alarms, open ones first. | `The newest alarms, open ones first.` |
| `agniwatch alarms close log --why "disk replaced"` | Closes the alarm about a damaged log after you looked into it. | `Closed at 2026-12-28 14:20:20 by ann` |
| `agniwatch alarms close answers --why "we tested it"` | The same for answers that are missing in the log. | `Closed at 2026-12-28 14:20:20 by ann` |
| `agniwatch live` | Shows how the site is doing every two seconds in an interactive command window. Stop the view with Ctrl+C. | `Ctrl+C ends this view. The website goes on.` |
| `agniwatch now` | Shows how the site is doing once. | `The website works.` |
| `agniwatch parts` | Shows how often each check ran, what it refused and how long it took. | `What each part of the website did since its start` |
| `agniwatch slow` | Lists recent slow and failed requests. | `The newest slow and failed requests` |
| `agniwatch dotnet` | Checks whether the website's .NET version has known security problems. | `.NET 11.0.1 is safe as far as known.` |
| `agniwatch number 7KGJ-Z6PG` | Looks up one request by its request number. | `Request 7KGJ-Z6PG` |
| `agniwatch person 1 --days 30` | Lists events for person 1 in time order. | `person 1 in the last 30 days` |
| `agniwatch refused` | Shows the most frequent refusals and their reasons. | `What was refused in the last 7 days` |
| `agniwatch compare` | Compares the last two versions seen in the log. | `What is different between two versions` |
| `agniwatch compare 1.4.1 1.4.2` | Compares two versions you name. | `What is different between two versions` |
| `agniwatch check --log logs` | Checks whether the selected log is whole. | `The log is whole, as far as this can be seen.` |
| `agniwatch incident 2026-12-27` | Reports from the start of that day to now, and says what is unknown. | `Incident report, 2026-12-27 00:00:00` |
| `agniwatch incident 2026-12-27 2026-12-29` | Reports through the end of the last day named. | `to 2026-12-29 23:59:59` |
| `agniwatch month` | Reports on this month. | `Security report for December 2026` |
| `agniwatch month 2026-12` | Reports on the month you name. | `Security report for December 2026` |
| `agniwatch now --json` | Gives data for another program to read. | `"title": "The website works."` |

`person` and `refused` look back 7 days by default. Use `--days` for 1–3,650
days. Without `--log`, the folder comes from `log_folder` in `web.settings`, usually `logs`.
If `web.settings` cannot be read, or its log folder does not exist, every command
says so and stops with exit code 2. It never guesses another folder. Use `--json` to get answers as JSON. `live`
shows one answer when the output is sent to a file or when `--json` is used.
`incident` also takes times like `"2026-12-27 14:00"`. Dates and times you enter
use this computer's clock. JSON output uses UTC, a common world time.

An answer is only called good when the records prove it. If a record is missing,
damaged or unreadable, the first sentence says that the answer is not known, and
the end gives the reason. There is one clock, the clock of this computer. A time
more than ten seconds in the future counts as now, and the answer says so.

### Review website addresses

Run `agniwatch addresses` to see who may use each address, what data it takes
and gives, and its size limit. Addresses open to everybody come first. Fields
marked personal are listed by name. Add `--json` to get the list as data.

At startup the website writes `logs/live/addresses.json`, including `GET /health`.
Before a release, save a copy in a private file and folder. After starting the
new version from the same start folder, run `agniwatch addresses --since <file>`.
It shows only what changed, putting addresses opened to more people first.
If startup says it could not write the list, check the log folder before using
the list for review. A list may be up to 16 MB.

Run `agniwatch watch` beside the website. It tells you when the website stops
or becomes unhealthy, the security log cannot be trusted, or requests are
refused or fail much more often than before. It also tells you if the website
reports replies while the log stays quiet. The watcher reads local files and
makes no requests to the website. It keeps one alarm for each ongoing problem
and tells you again when the problem gets much worse or ends. Run
`agniwatch alarms` to see the latest counts and what to do. Keep running
`watch` to look for new problems. An alarm ends only by something
the watcher reads after the alarm began and that shows that the problem is over.
A restart, a change of the clock, a missing or damaged file, or a quiet moment
ends nothing. An alarm about a single event, such as a used trap key, is put away
when the event was not seen again for 30 minutes or 7 days, and says so. The website counts as alive while its sign of life
keeps changing. If the clock of the computer is set back by more than ten
seconds, the watcher tells you and starts counting anew. It cannot know which
time is right, so check the clock yourself.

Two alarms are closed only by a person, because no record can prove their end:
the security log is damaged or was replaced, and answers are missing in the
security log. Look into the cause first, then run
`agniwatch alarms close log --why "your reason"` or
`agniwatch alarms close answers --why "your reason"`. It works with or without a
running watcher. While the problem can still be seen, closing is refused with
the reason. Your account name, the time and your reason are kept and shown by
`agniwatch alarms`. Keep private information out of the reason. If the problem
comes back, a new alarm begins. Use `alarms --json` to read the history as data.

## Emergency switches

On the computer running the site, go to the folder you started it from. Run
`agniweb switch` to see the settings. It says that the running website uses them
only when it can see this. Use `--log <folder>` if the site uses a log
folder other than `logs`. Give every change a reason of up to 200 characters.
Keep keys, names, and other private information out of reasons.

| Command | What happens |
|---|---|
| `agniweb switch read-only on --why "checking reports"` | Reads still work. Changes are refused with 503. Use `read-only off` to allow changes again. |
| `agniweb switch block person 2 --why "checking access"` | Person 2 is refused with 403. The number is their place in the site's list of people, starting at 1. Use `unblock person 2` to let them back in. The block works on the key: without a key the same human can still open what is open to everybody. |
| `agniweb switch block network 10.0.0.9 --why "too many requests"` | Requests from the address are refused with 403. IPv6 blocks cover a whole group of addresses that share their first half. Use `unblock network` with the same address to let it back in. The computer's own loopback address cannot be blocked. |
| `agniweb switch keys off --why "checking keys"` | Everyone is treated as signed out. Use `keys on` to accept keys again. |

The site checks the private `switches/switches.json` file in the log folder twice
a second and records the changes it applies. Settings survive a restart and
`/health` still answers. If the file or its folder is unsafe, the site pauses
changes and keeps the last settings it could read. Follow the message on the
site's screen to fix the file. Removing the file turns every switch off, also all blocks. If the file is
already damaged when the site starts, no key is accepted until it is repaired,
because nobody knows who was blocked. View
blocked people and addresses only in a private command window.

## /health

`GET /health` is built in. Open `http://localhost:5180/health` with the example
running. A healthy site returns `200` and `{"healthy":true}`. The site checks
itself, waiting ten seconds between checks. It reports `503`, meaning the service
is unavailable, after three failed checks in a row with no new replies from the
program copies. When the copies may just be busy with long work, it waits until
no copy has replied for `request_seconds` plus ten seconds. A successful check or
a new reply makes it healthy again.

## Trap keys

A trap key is a key nobody is ever given. Hide it where only someone looking
where they should not look would find it, for example in an old backup file.
Run these commands in the folder of your website:

- `agniweb trap "old backup"` makes one key, prints it once with where to hide
  it, and saves its name, date, and fingerprint in `web.traps`.
- `agniweb trap` lists the trap names and dates, never the keys. If no website was
  ever started from the folder, each trap command adds that this may be the wrong one.
- `agniweb trap remove "old backup"` removes that trap from `web.traps`.

Restart the website after a change: it reads the traps only at its start.

`web.traps` is optional, private to your account, and holds at most 100 traps.
The website reads it at the start and refuses to start if the file is damaged
or open to others. When a request carries a trap key, the visitor gets the exact
same refusal as for any wrong key, and the security log records an alarm
(`WEB-0410`) every time with the trap name, network address, and request address
if known. The alarm is written within two seconds. It looks for the key as
it was printed, in the `Authorization` header. A key in another place or another
form, or in a request that the web server refuses unread, is not noticed.

## Where the records go

All paths below are under the folder where you started the website. If you set
`log_folder`, that name replaces `logs`.

| Where | What is there |
|---|---|
| `logs` | `security.log` records starts, stops, answers, refusals, and other events. Older files are kept here until they age out. `security.lock` keeps two writers from opening the same log. |
| `logs/questions` | Its own `security.log` records who ran `number`, `person`, `refused`, or `incident` and what they asked. The tool writes this before giving an answer. |
| `logs/alarms` | The watcher keeps its own private record in `alarms.log`, with older parts in the same folder. It uses this record to remember alarms after a restart. |
| `logs/live` | `now.json` holds recent counts and status. `slow.json` holds details of slow and failed requests when there are any to write. |
| `logs/dotnet` | `last.json` holds the last good result of checking Microsoft's public .NET release list, so `agniwatch dotnet` can answer without network. |

On macOS and Linux, the tool requires owner-only access to the log folders and
files. Use the same computer account that owns the records to read them or run
`agniwatch`. On Windows only that account, the system and administrators may have
access. If others have access, the message names the command that repairs it.
Keep the folders private. They can contain visitor numbers and network addresses.
To see who asked a question, use `person` with their computer account name and
point `--log` at `logs/questions`.

## Build for a server

With `agniweb` from this source and the matching Agni.Web package, run
`agniweb build main.agni` from your site's source folder. The tool needs Agni
`2.0.0`, a current .NET 11 SDK (the tools that build .NET programs), and the
system tools for building programs. It checks the source and builds programs for
the same system and kind of processor as the build computer.

Copy the files it lists into one folder on the server. For the example, the
programs go in `bin` as `main` and `agniweb-front` (`main.exe` and
`agniweb-front.exe` on Windows). The front program receives and checks requests.
Copy `web.settings` too if you have one. Start your site program from that folder.
Both programs carry .NET with them. On Linux the tool also calls for OpenSSL 3, a
system library, and the same Linux version as the build computer or a newer one.
After a .NET security update, update the SDK, rebuild, and copy the files again.
`agniweb build` also checks Microsoft's public .NET release list when online and warns if the packed .NET has known problems; without network the build still succeeds.
The build still listens only on the computer running it.

On Windows, run `web\tool\try.ps1` in Windows PowerShell 5.1 after preparing
the local packages with `web/pack.sh`. The checks let .NET build helpers from
this run stay open until the script ends. The website and its programs must
close when stopped. If a process stays open unexpectedly, look for its name,
number, and command line in the failure. The script still runs checks that
have what they need.

## Evaluation limits

The basic example uses HTTP on localhost and invented identities. Separate
[account](reference/Accounts/) and [approval](reference/Approvals/) applications
demonstrate how a presentation layer can use the headless services. They need
an operator, local HTTPS, and the corresponding service configuration. The
[reviewed database and file services](data-checks/) also require explicit
permissions and infrastructure. The local tour never grants those permissions.
Keep all trials local while independent security review is outstanding.
