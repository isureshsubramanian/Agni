# Milestone 10 Q2 report

## What works

- **Issue 5.** The kit explains that list indexing and iteration preserve the range types of record fields for arithmetic. It also describes the separate limit on `forall` and `exists` over records. The built CLI proved 23 of 23 promises, 15 of 15 arithmetic checks, and 1 of 1 assert in the supplied invoice. A separate CLI probe proved the direct indexed and iterated field products, the running sum bound, and both loop invariants. Its two quantified promises stayed `not sure`. LANGUAGE.md is 791 lines and PROOFS.md is 798.
- **Issue 8.** The SDK build log names the resolved input, for example `Agni build "invoice.agni"`. The CLI reports the path after entry selection, so the log follows the same rule as the compiler.
- **Issue 9.** A one-line value `if` in a match arm follows the existing inline-block rule. A CLI check accepted a second formatting pass for both inline and mixed-layout arms. Running the sample before and after formatting printed `100 100 0` in both cases.
- **Issue 10.** The text contract sheet lists the function header paths to record and choice case field range facts, including paths through collections. The invoice sheet showed both LineItem fields for `line_total`, `subtotal` and `price_order`, and the Discount fields for `discount_amount` and `price_order`. The existing JSON and baseline representation still applies.

## Files changed

| File | Change |
| --- | --- |
| `skills/agni/SKILL.md` | Clarified the proof boundary and showed a value `if` in a match arm. |
| `skills/agni/PROOFS.md` | Reconciled the proof and counterexample descriptions and illustrated the field paths on the contract sheet. |
| `src/Agni.Sdk/Sdk/Sdk.targets` | Suppressed the raw command echo for SDK build and target-name lookup. |
| `src/Agni.Cli/F02-tooling/SingleFileCommands.cs` | Logged the resolved input for MSBuild after entry selection. |
| `src/Agni.Syntax/F02-tooling/FormatPlanner.cs` | Applied the value `if` inline rule to direct match arms. |
| `src/Agni.SpecQuality/F17-contracts-lock/TypeFacts.cs` | Collected field paths through headers and stopped at recursive type cycles. |
| `src/Agni.SpecQuality/F17-contracts-lock/ContractSheet.cs` | Stored the field paths for text rendering. |
| `src/Agni.SpecQuality/F17-contracts-lock/SheetOutput.cs` | Rendered the field paths on `Applies to:` lines. |
| `tests/F02-tooling/FormatterRuleTests.cs` | Extended the formatter layout table. |
| `tests/F17-contracts-lock/TypeFactsTests.cs` | Updated contract-sheet and CLI assertions. |
| `tests/F34-nuget-build/SdkBuildTests.cs` | Checked the normal-verbosity log in the no-main library scenario. |
| `REPORT.md` | Recorded the implementation and verification. |

## Test table rows

- **F02** Added two cases under `formatter layouts` for a compact `if` and an `if` with a multiline branch. These check inline preservation and the existing treatment of multiline blocks.
- **F17** Updated `text format` to check paths for direct parameters, a list nested in a choice case, and both parameter and result uses of a choice case field. Updated `CLI refuses changed rules` to expect the two field paths before checking approval behavior.
- **F34** Updated `build a library with no main.agni and pass it an AgniList from C# with only a ProjectReference` to assert that the log names `invoice.agni` and omits the placeholder command.

## Build and feature test runs

Ran `dotnet build Agni.slnx -nologo -v q -m:1 -p:UseSharedCompilation=false` twice in sequence. The first build provided the CLI for the proof and formatting probes. The second included the final formatter test input. Both reported 0 warnings and 0 errors.

The runner automatically included its shared kernel checks in each feature run.

| Command | Last result line |
| --- | --- |
| `dotnet run --project tests/Agni.Tests.csproj --no-build -- --feature F05-agentkit` | `Result: 68 passed, 1 failed, 0 cancelled, 69 total in 78.7 s` |
| `dotnet run --project tests/Agni.Tests.csproj --no-build -- --feature F02-tooling` | `Result: 60 passed, 0 failed, 0 cancelled, 60 total in 60.3 s` |
| `dotnet run --project tests/Agni.Tests.csproj --no-build -- --feature F17-contracts-lock` | `Result: 55 passed, 0 failed, 0 cancelled, 55 total in 66.3 s` |
| `dotnet run --project tests/Agni.Tests.csproj --no-build -- --feature F38-structured-edit` | `Result: 62 passed, 0 failed, 0 cancelled, 62 total in 45.0 s` |
| `dotnet run --project tests/Agni.Tests.csproj --no-build -- --feature F01-functions` | `Result: 71 passed, 0 failed, 0 cancelled, 71 total in 67.4 s` |
| `dotnet run --project tests/Agni.Tests.csproj --no-build -- --feature F34-nuget-build` | `Result: 55 passed, 1 failed, 0 cancelled, 56 total in 202.3 s` |

- **F05:** The kit test expected the original heading phrase. I restored it with the qualifier “under quantifiers” and independently checked the assertions in the affected row and the following documentation rows. The feature run above predates that wording correction. The runner accepts feature selection and has no named-test filter, so the failing test was checked at the assertion level after the fix.
- **F34:** The SDK build test passed. The sole failure, `NetworkSampleTests.Network_sample_runs_in_both_engines`, hit `SocketException (13): Permission denied` while constructing the loopback listener. The network test itself is unchanged.

## Questions for the owner

- Should field paths also appear in `agni contracts --json` or become part of what the approval lock tracks?
- Should the test runner support selecting a test by name for the brief’s single-test reruns?
