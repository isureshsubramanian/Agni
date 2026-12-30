# How we test Agni

[Back to the README](../README.md)

## How we try to break Agni

`Proved` is only worth something if it is never wrong. So besides our tests, we write programs
whose only job is to catch Agni making a mistake: false promises it must not prove, broken
code it must refuse, and random programs whose answers we already know.

It has been wrong. In December 2026 this hunt, and the repairs that followed, turned up ten
causes of a wrong `Proved` in Agni 1.1.3 and earlier. In one targeted attack, 66 of 324 programs
got a `Proved` they should not have had. **All ten are fixed in 1.1.4**, so please update if you
use an older version.

This is what the hunt tried, on a build of 1.1.3 with some later work in it:

| What we attacked | How much | What we found |
|---|---|---|
| False promises in ordinary code | 980 programs | no wrong `Proved` |
| False promises using advanced features | 1,620 promises, 55 programs and hand-written attacks | 6 causes of a wrong `Proved` |
| Results of running programs | about 4,900 random functions, over 200 hand-written cases | no wrong result, 1 crash |
| Broken code the compiler must refuse | 18,815 programs | 4 ways a wrong program was accepted, 2 kinds of internal error |
| Getting round an approval | about 60 ways to weaken a promise | bypasses, and lost or overwritten files |

The text functions, new in 1.2.0, got their own attack before release: 600,000 random cases and
14,640 random functions with promises, on macOS, Linux and Windows. It found no wrong result and
no wrong `Proved`, only an odd-looking example input, which is fixed.

Database access, new in 1.3.0, was tried with 47 real programs on each of SQLite, PostgreSQL and
SQL Server, on Linux. 20 false promises about database code were tried too, and none got a
`Proved`. A separate review then found five faults, such as a read inside a transaction that could
still change data on PostgreSQL. All five were fixed before release.

Reading JSON, new in 1.4.0, was compared with a second, separately written reader on 3,000,000 random
texts. The two never disagreed, and nothing crashed. Separate reviews found ten faults, such as a type
rule that made reading run without end. All ten were fixed before release.

Before 2.0.0, 390 programs, most of them combining two features of the language, went through
`agni check`, `verify`, `run`, `test` and `build` on Linux. Earlier rounds found faults, which were
fixed. The last round had no crash, no wrong result and no wrong `Proved`. In one program that calls itself without end, `agni run` and the native program both
stopped safely but named a different function. A native program was also tried on Linux, without
.NET, against a real SQL Server 2025.

Of the ten causes, the other four came from the targeted attack above and from the work on the
fixes. Before each of the main fixes, a script tried to break the same area in related ways. It
ran once before the fix and once after.

**What this does not show.** Finding no mistake is not a proof that there is none. This hunt did
not cover calls from C#, promises imported from library packages, programs of several files, or
Windows and Linux. The fixes themselves were tested on macOS, Linux and Windows.

Found a promise that is `Proved` but not true? Please
[open an issue](https://github.com/isureshsubramanian/Agni/issues) with the program. We treat
it as the most serious kind of bug.

## How we tested Agni.Web and Agni.Watch

The local shop sent 13 HTTP requests on each system. A visitor could read the
catalog. Ben in sales got HTTP 403 for warehouse stock. Ann in the warehouse
got HTTP 200. Agni.Watch matched Ben’s request number to a missing role. The
read-only switch paused quotes with HTTP 503, kept the catalog available and
allowed quotes again after it was turned off.

| Check | macOS | Linux | Windows |
|---|---:|---:|---:|
| Shop and Watch walkthrough | 13/13 | 13/13 | 13/13 |
| Focused compiler checks | 105/105 | 105/105 | 105/105 |
| Compiler smoke checks | 35/35 | 35/35 | 35/35 |
| Web checks passed after individual reruns | 143 | 143 | 144 |
| Web checks skipped because they require another operating system | 3 | 3 | 2 |

We selected 146 checks from 18 web groups per system. Each first run had one
failure. We corrected two test setups and reran the affected case on each
system. [Test details and limitations](../web/README.md#how-we-tested) explain
what changed and how to reproduce the demo.

The published `agniweb` tool provides builds, emergency switches and trap-key
management. It excludes the attack-testing command. These results cover the
listed checks only. They are not an independent security assessment.
