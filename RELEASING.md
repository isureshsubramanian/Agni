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

The version lives in one place, `Version` in `Directory.Build.props` (now `1.2.0`). A release uses the version in the tag instead, so `v1.0.0` publishes 1.0.0 and `v1.1.0-preview.1` publishes 1.1.0-preview.1. Keep `Directory.Build.props` in step with the last release so local builds report the same version. Libraries packed with `agni build --pack` depend on `Agni.Runtime` at this same version.

## Starting a release

Either:

- push a tag: `git tag v1.2.0` then `git push origin v1.2.0`; or
- start it by hand: on GitHub open **Actions → release → Run workflow** and pick the tag (for example `v1.2.0`) under "Use workflow from". Starting it from a branch stops with a message; a release always comes from a tag.

The workflow then:

1. checks out the tagged code and installs .NET 11 as `global.json` says;
2. packs `Agni`, `Agni.Runtime` and `Agni.Sdk` in Release mode at the tag's version (the `.nupkg` packages and the `.snupkg` symbol packages);
3. signs in to nuget.org through Trusted Publishing as `NUGET_USER`;
4. pushes the packages and the symbol packages.

It runs no tests. Run the release tests on your own machines before tagging.

A version can be published only once on nuget.org. If a release fails part-way, fix the cause and release under a new version (for example `v1.0.1`).

## The VS Code extension

`.github/workflows/vscode-extension.yml` builds the VS Code extension and publishes it to the Visual Studio Marketplace through Trusted Publishing, so no token is stored. It runs only when a tag starting with `extension-vscode-` is pushed.

**One-time setup.** On https://marketplace.visualstudio.com/manage open the publisher, choose **Trusted Publishing → Create** and enter:

- Policy name: `VS Code extension`
- Repository owner: `isureshsubramanian`
- Repository: `Agni`
- Workflow: `vscode-extension.yml`
- Environment: leave empty

**Each version:**

1. set the new version in `integrations/vscode/package.json` and `package-lock.json`, and add a `## <version>` part to `integrations/vscode/CHANGELOG.md`;
2. run the extension's own tests on your machine; the workflow runs none;
3. merge to `main`, then push the tag from there, for example `git tag extension-vscode-0.1.3` and `git push origin extension-vscode-0.1.3`.

The workflow stops before publishing if the tag does not match the version in `package.json` or the changelog has no notes for it. A version can be published only once.

The Visual Studio extension is still uploaded by hand.
