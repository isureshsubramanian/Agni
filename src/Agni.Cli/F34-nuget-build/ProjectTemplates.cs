namespace Agni.Cli;

internal static class ProjectTemplates
{
    public static string Tasks(string source, bool library) =>
        $$"""
        {
          "version": "2.0.0",
          "problemMatcher": {
            "owner": "agni",
            "fileLocation": ["relative", "${workspaceFolder}"],
            "pattern": {
              "regexp": "^(.+):(\\d+):(\\d+): (error|warning) (AGNI\\d+): (.*)$",
              "file": 1,
              "line": 2,
              "column": 3,
              "severity": 4,
              "code": 5,
              "message": 6
            }
          },
          "tasks": [
            {
              "label": "agni build",
              "type": "process",
              "command": "agni",
              "args": ["build", "{{source}}"],
              "group": { "kind": "build", "isDefault": true }
            },
        {{(library ? "" : RunTask(source))}}    {
              "label": "agni test",
              "type": "process",
              "command": "agni",
              "args": ["test", "{{source}}"],
              "group": { "kind": "test", "isDefault": true }
            },
            {
              "label": "agni verify",
              "type": "process",
              "command": "agni",
              "args": ["verify", "{{source}}"]
            }
          ]
        }
        """ + "\n";

    private static string RunTask(string source) =>
        "    {\n"
        + "      \"label\": \"agni run\",\n"
        + "      \"type\": \"process\",\n"
        + "      \"command\": \"agni\",\n"
        + $"      \"args\": [\"run\", \"{source}\"]\n"
        + "    },\n"
        + "    {\n"
        + "      \"label\": \"agni build for debugging\",\n"
        + "      \"type\": \"process\",\n"
        + "      \"command\": \"agni\",\n"
        + $"      \"args\": [\"build\", \"{source}\", \"--msbuild\"]\n"
        + "    },\n";

    public const string Launch =
        """
        {
          "version": "0.2.0",
          "configurations": [
            {
              "name": "Debug Agni program",
              "type": "coreclr",
              "request": "launch",
              "preLaunchTask": "agni build for debugging",
              "program": "${workspaceFolder}/bin/main.dll",
              "cwd": "${workspaceFolder}",
              "sourceFileMap": { "/_/": "${workspaceFolder}/" }
            }
          ]
        }
        """ + "\n";

    public static readonly string Settings = (
        """
        {
          "files.associations": { "*.agni": "agni" },
          "search.exclude": {
            "%ANY%/bin": true,
            "%ANY%/obj": true,
            "%ANY%/.agni": true
          },
          "files.watcherExclude": {
            "%ANY%/bin/%ANY%": true,
            "%ANY%/obj/%ANY%": true,
            "%ANY%/.agni/%ANY%": true
          }
        }
        """ + "\n").Replace("%ANY%", "**", StringComparison.Ordinal);

    public const string Extensions =
        """
        {
          "recommendations": ["ms-dotnettools.csharp"]
        }
        """ + "\n";

    public static string Workflow(string source, bool library, string agniVersion) =>
        $"""
        name: Agni
        "on": [push, pull_request]

        permissions:
          contents: read

        jobs:
          agni:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v6
              - uses: isureshsubramanian/Agni/integrations/github-action@v{agniVersion}
                with:
                  file: {source}
                  agni-version: {agniVersion}
        """ + "\n" + (library ? $"      - run: agni build {source} --pack\n" : "");
}
