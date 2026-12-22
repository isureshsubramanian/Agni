# Agni GitHub Action

Check out your repository before calling the action. Use the release tag of the Agni version you work with (`v` followed by the version, as `agni --version` shows it); `agni new` writes this for you, pinned to the version that made the project. To move to a newer Agni, change both the tag and `agni-version`. It sets up .NET, installs the Agni global tool, and runs each requested command in order. A failing command stops the step. In the example, replace 1.2.3 with your Agni version.

```yaml
steps:
  - uses: actions/checkout@v6
  - uses: isureshsubramanian/Agni/integrations/github-action@v1.2.3
    with:
      file: shop.agni
      agni-version: 1.2.3
  - run: agni build shop.agni --pack
```

The final step packs a library. For a program in `main.agni`, omit that step and the `with` block.

| Input | Default | Description |
| --- | --- | --- |
| `file` | `main.agni` | Source file relative to the repository root. |
| `agni-version` | `latest` | Version of the Agni NuGet tool to install. |
| `dotnet-version` | `11.0.x` | .NET SDK version passed to `actions/setup-dotnet`. |
| `commands` | `check verify test` | Space-separated Agni subcommands. Each receives the source file as its argument. |
