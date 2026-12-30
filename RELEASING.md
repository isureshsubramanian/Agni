# Releasing Agni

The compiler and its eight companion packages share a version.

- `Agni`: the `agni` command, installed with `dotnet tool install -g Agni`.
- `Agni.Runtime`: the support library used by managed builds and linked into native programs.
- `Agni.Sdk`: lets `dotnet build` build `.agniproj` projects. It carries its own copy of the compiler.
- `Agni.Sql`: shared database types, checked SQL and transactions.
- `Agni.Sqlite`, `Agni.Postgres` and `Agni.SqlServer`: SQL providers. Each uses a separate .NET driver.
- `Agni.Redis`: short-lived values and counters, with its own connection code.
- `Agni.Money`: exact amounts of money for C# and other .NET programs. It stands alone and is not bundled with the compiler. Published from 2.3.0.

Starting with 2.2.0, the VS Code and Visual Studio extensions use the version
of the Agni compiler they bundle. Web packages keep their own versions.
Agni.Formats, Agni.Workflows and Agni.Vault remain source previews.

Agni 2.1.0 also ships the separate 0.3.0 evaluation packages `Agni.Web`,
`Agni.Web.Wire`, `Agni.Web.Tool` and `Agni.Watch.Tool`. Only this compiler tag
includes that web release. New web releases need fresh version numbers and a
new explicit selection in `eng/release-pack.sh`. Keep the independent review
notice until it has been completed. Public packages are for local evaluation.

The four SQL libraries and `Agni.Redis` are packed separately and bundled with the Agni tool, the SDK and the
editors. Each has a runtime assembly and a checking assembly.

The NuGet packages are published to nuget.org by one GitHub Actions workflow, `.github/workflows/release.yml`. It runs only when you start a release. Ordinary pushes, branches and pull requests never run it. No tests run on GitHub. GitHub's own code scanning (CodeQL), dependency updates and Copilot review run separately from the repository's workflows.

The `publish` job in this repository's `release.yml` grants `id-token: write` for
nuget.org **Trusted Publishing**. Instead of a stored password (an "API key"), GitHub vouches for the workflow each time it runs and nuget.org hands it a key that works for about an hour. There is no key to keep, rotate or leak, and the repository has no `NUGET_API_KEY` secret.

## One-time setup

1. **nuget.org trust policy.** Sign in to nuget.org with the account that will own the packages. Open your account menu, choose **Trusted Publishing**, and add a policy:
   - Repository owner: the GitHub user or organisation that owns the Agni repository.
   - Repository: the repository's name.
   - Workflow file: `release.yml` (the file name only, without `.github/workflows/`).
   - Environment: `release`.
   The policy lets only a job in the approved `release` environment of this one workflow publish under your account.
2. **The `NUGET_USER` variable.** In the GitHub repository, open **Settings → Secrets and variables → Actions → Variables** and add a repository *variable* (not a secret) named `NUGET_USER` whose value is your nuget.org user name (your profile name, not your e-mail address). The workflow tells nuget.org which account it is publishing for with it.
3. **Repository address.** `Directory.Build.props` sets `RepositoryUrl` and `PackageProjectUrl` to https://github.com/isureshsubramanian/Agni, so the packages on nuget.org link to the repository as their source and project website. Change both there if the repository moves.

4. **The `release` environment.** In **Settings → Environments → release**, the owner is the required reviewer, administrators cannot skip the approval, and only tags starting with `v` or `extensions-` may use it. Leave "Prevent self-review" off while there is one maintainer, or nobody can approve.
5. **Tags and releases.** The `release tags` ruleset stops release tags from being moved or deleted. **Immutable releases** stops the files of a published release from being changed.

## Choosing the version

The version lives in one place, `Version` in `Directory.Build.props` (currently `2.2.1`). A release uses the version in the tag instead, so `v1.0.0` publishes 1.0.0 and `v1.1.0-preview.1` publishes 1.1.0-preview.1. Keep `Directory.Build.props` in step with the last release so local builds report the same version. Libraries packed with `agni build --pack` depend on `Agni.Runtime` at this same version.

## Starting a release

In the platform test runs,
verify the native executable can start without .NET, `run` and `test` work,
and the managed debug build still produces a DLL.

First run every test on macOS, Linux and Windows, on exactly the commit to release. On a Mac, from a clean checkout, with the names of a Linux and a Windows machine you can reach over SSH:

```
eng/release-tests.sh <linux host> <windows host>
```

It copies the commit to each machine, builds it there and runs all tests. When every test passes on all three, it writes a record: one line per system with the counts and the commit. Then either:

- push a tag that carries the record: `git tag -a v2.2.1 -F <record file>` then `git push origin v2.2.1`; or
- start it by hand: on GitHub open **Actions → release → Run workflow** and pick the tag (for example `v2.2.1`) under "Use workflow from". Starting it from a branch stops with a message; a release always comes from a tag.

The workflow then:

1. **pack**, which cannot publish: checks out the tagged code, and stops before anything else unless the tag's record shows the same full run (at least 1,000 tests, none failed, cancelled or skipped) on all three systems for this commit (`eng/release-check.sh`). It then runs `eng/release-pack.sh` and writes a parts list (`eng/release-parts.py`, SPDX format) and `SHA256SUMS`;
2. **publish**, which builds nothing: waits until you open the run on GitHub, choose **Review deployments** and approve `release`. It then checks the files against `SHA256SUMS`, records a signed proof of origin, signs in to nuget.org through Trusted Publishing as `NUGET_USER`, and pushes the packages and the symbol packages;
3. **github-release**: attaches the packages, the parts list and `SHA256SUMS` to a draft, then publishes it. Do not create the GitHub release by hand first: a published release cannot be changed, so this job would stop.

Before approving, check that you started this release and that the tag and commit are the ones you tested.

To check where a package from the GitHub release was built:

```
gh attestation verify Agni.<version>.nupkg --repo isureshsubramanian/Agni
```

nuget.org adds its own signature file to each package. A copy downloaded from there has a different checksum, so use the copy from the GitHub release for this check.

The outside actions in both workflows are fixed to exact commits. To update one, change the commit and the version in the comment behind it together.

It runs no tests itself; it only reads the record. The record is plain text in the tag, so it guards against forgetting the full run, not against someone who writes a false one.

A version can be published only once on nuget.org. If a release fails part-way, fix the cause and release under a new version (for example `v1.0.1`).

## The editor extensions

`.github/workflows/extensions.yml` builds the VS Code and the Visual Studio extension and publishes both to the Visual Studio Marketplace through Trusted Publishing, so no token is stored. It runs only when a tag starting with `extensions-` is pushed. Both extensions always have the same version.

**One-time setup.** On https://marketplace.visualstudio.com/manage open the publisher, choose **Trusted Publishing → Create** and enter:

- Policy name: `Agni extensions`
- Provider: GitHub Actions
- Repository owner: `isureshsubramanian`
- Repository: `Agni`
- Workflow: `extensions.yml`
- Environment: `release`

**Each version:**

1. Use the compiler version in `Directory.Build.props`. Add release notes under `## <version>` in `integrations/vscode/CHANGELOG.md` and `### <version>` in `integrations/visualstudio/extension/overview.md`.
2. From the repository root, run `python3 eng/extension-version.py --write` to update both manifests and the VS Code lockfile. Commit those changes with the notes. Run the command without `--write` to check them.
3. Run both extensions' tests on your own machines. The publishing workflow runs no tests.
4. Merge to `main`. For an approved release, push the matching extension tag from there, for example `git tag extensions-2.2.1` and `git push origin extensions-2.2.1`.

The workflow checks the tag, both manifests and the lockfile against the compiler version. A mismatch or missing release notes stops publication. It builds each extension in a job that cannot publish, then waits for your approval of `release` before the upload. Each extension gets a signed proof of origin and a signed parts list. The two extensions publish separately. If one fails, run only the failed job again. A version can be published only once.

A rerun uses the original tagged commit, not a later workflow fix. If a fix is needed after one extension has already been published, publish the missing VSIX manually or prepare a new version of both extensions.
