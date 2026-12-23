# Releasing Agni

Agni ships as three NuGet packages, always at the same version:

- `Agni`: the `agni` command, installed with `dotnet tool install -g Agni`.
- `Agni.Runtime`: the library that compiled Agni programs and libraries use.
- `Agni.Sdk`: lets `dotnet build` build `.agniproj` projects. It carries its own copy of the compiler.

They are published to nuget.org by one GitHub Actions workflow, `.github/workflows/release.yml`. It runs only when you start a release. Ordinary pushes, branches and pull requests never run it, and nothing else in the repository runs on GitHub.

The workflow uses nuget.org **Trusted Publishing**: instead of a stored password (an "API key"), GitHub vouches for the workflow each time it runs and nuget.org hands it a key that works for about an hour. There is no key to keep, rotate or leak, and the repository has no `NUGET_API_KEY` secret.

## One-time setup

1. **nuget.org trust policy.** Sign in to nuget.org with the account that will own the packages. Open your account menu, choose **Trusted Publishing**, and add a policy:
   - Repository owner: the GitHub user or organisation that owns the Agni repository.
   - Repository: the repository's name.
   - Workflow file: `release.yml` (the file name only, without `.github/workflows/`).
   - Environment: leave empty.
   The policy lets this one workflow in this one repository publish under your account, nothing else.
2. **The `NUGET_USER` variable.** In the GitHub repository, open **Settings → Secrets and variables → Actions → Variables** and add a repository *variable* (not a secret) named `NUGET_USER` whose value is your nuget.org user name (your profile name, not your e-mail address). The workflow tells nuget.org which account it is publishing for with it.
3. **Repository address.** `Directory.Build.props` sets `RepositoryUrl` and `PackageProjectUrl` to https://github.com/isureshsubramanian/Agni, so the packages on nuget.org link to the repository as their source and project website. Change both there if the repository moves.

## Choosing the version

The version lives in one place, `Version` in `Directory.Build.props` (now `1.1.2`). A release uses the version in the tag instead, so `v1.0.0` publishes 1.0.0 and `v1.1.0-preview.1` publishes 1.1.0-preview.1. Keep `Directory.Build.props` in step with the last release so local builds report the same version. Libraries packed with `agni build --pack` depend on `Agni.Runtime` at this same version.

## Starting a release

Either:

- push a tag: `git tag v1.1.2` then `git push origin v1.1.2`; or
- start it by hand: on GitHub open **Actions → release → Run workflow** and pick the tag (for example `v1.1.2`) under "Use workflow from". Starting it from a branch stops with a message; a release always comes from a tag.

The workflow then:

1. checks out the tagged code and installs .NET 11 as `global.json` says;
2. packs `Agni`, `Agni.Runtime` and `Agni.Sdk` in Release mode at the tag's version (the `.nupkg` packages and the `.snupkg` symbol packages);
3. signs in to nuget.org through Trusted Publishing as `NUGET_USER`;
4. pushes the packages and the symbol packages.

It runs no tests. Run the release tests on your own machines before tagging.

A version can be published only once on nuget.org. If a release fails part-way, fix the cause and release under a new version (for example `v1.0.1`).
