# Agni GitHub Action

Check out your repository before calling the action. It sets up .NET, installs the Agni global tool, and runs each requested command in order. A failing command stops the step.

```yaml
steps:
  - uses: actions/checkout@v6
  - uses: isureshsubramanian/Agni/integrations/github-action@v1
    with:
      file: shop.agni
  - run: agni build shop.agni --pack
```

The final step packs a library. For a program in `main.agni`, omit that step and the `with` block.

| Input | Default | Description |
| --- | --- | --- |
| `file` | `main.agni` | Source file relative to the repository root. |
| `agni-version` | `latest` | Version of the Agni NuGet tool to install. |
| `dotnet-version` | `11.0.x` | .NET SDK version passed to `actions/setup-dotnet`. |
| `commands` | `check verify test` | Space-separated Agni subcommands. Each receives the source file as its argument. |
