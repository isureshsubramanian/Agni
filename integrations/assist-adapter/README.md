# agni-assist-adapter

A ready-made model program for `agni assist`, `agni spec` (read-back) and
`agni spec --second-opinion`. Agni itself holds no AI keys and uses no packages: it runs the
program named in `AGNI_MODEL_A` (and `AGNI_MODEL_B`), writes one UTF-8 JSON request to its
standard input and reads the answer from its standard output. This adapter is such a program.
It uses [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
to reach OpenAI, Azure OpenAI or Ollama.

The adapter is a separate project. It is not part of Agni's build, and it is the only place in
this repository that uses NuGet packages.

## Build

Needs the .NET 11 SDK.

```sh
cd integrations/assist-adapter
dotnet publish -c Release -o out
```

The program is `out/agni-assist-adapter` (macOS and Linux) or `out\agni-assist-adapter.exe`
(Windows).

## Point Agni at it

macOS and Linux:

```sh
export AGNI_MODEL_A="$PWD/out/agni-assist-adapter"
export AGNI_ADAPTER_PROVIDER=openai
export AGNI_ADAPTER_MODEL=gpt-4.1
export OPENAI_API_KEY=...            # from your OpenAI account
agni assist main.agni "add a function that applies a coupon"
```

Windows (PowerShell):

```powershell
$env:AGNI_MODEL_A = "$PWD\out\agni-assist-adapter.exe"
$env:AGNI_ADAPTER_PROVIDER = "azure"
$env:AGNI_ADAPTER_MODEL = "my-gpt-deployment"
$env:AGNI_ADAPTER_ENDPOINT = "https://my-resource.openai.azure.com"
$env:AZURE_OPENAI_API_KEY = "..."
agni assist main.agni "add a function that applies a coupon"
```

Windows (Command Prompt): `set AGNI_MODEL_A=C:\path\to\out\agni-assist-adapter.exe`, and the
other variables the same way.

`AGNI_MODEL_A` must name the program itself, with no arguments. For a second opinion, publish a
second copy (or use the same one) and set `AGNI_MODEL_B` too; each program reads the same
`AGNI_ADAPTER_*` variables, so run them with different variables (for example from a small
wrapper script) if they should use different models.

## Settings

All settings come from environment variables. The adapter never writes a key to a file or to
its output.

| Variable | Meaning |
|----------|---------|
| `AGNI_ADAPTER_PROVIDER` | `openai`, `azure` or `ollama` |
| `AGNI_ADAPTER_MODEL` | The model name (OpenAI, Ollama) or the deployment name (Azure) |
| `AGNI_ADAPTER_ENDPOINT` | Azure: the resource address, such as `https://my-resource.openai.azure.com` (required). Ollama: the server address (default `http://localhost:11434`). OpenAI: optional, for an OpenAI-compatible server |
| `OPENAI_API_KEY` | The key for `openai` |
| `AZURE_OPENAI_API_KEY` | The key for `azure` |

Azure OpenAI is reached through its v1 endpoint (`<resource>/openai/v1/`) with the OpenAI
client, so no separate Azure package is needed.

## What it answers

| `purpose` | `replyShape` | Answer |
|-----------|--------------|--------|
| `assist` | `agni-items` | Agni declarations only |
| `read-back` | `sentence` | One plain sentence |
| `same-meaning` | `yes-no-why` | `yes` or `no` and a reason |
| `second-opinion` | `promise-lines` | `requires` and `ensures` lines |

Any other purpose or shape is passed to the model with its name. The adapter removes a code
fence around the answer if the model adds one.

## Failures

On a failure the adapter prints one short line starting `agni-assist-adapter:` on standard error
and exits with 1 (the model could not be reached or refused) or 2 (a missing setting or a
malformed request). Agni then reports the model program as failed.
