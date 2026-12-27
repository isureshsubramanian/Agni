using System.Globalization;

namespace Agni.Cli;

public enum RequestKind
{
    Help,
    Version,
    Command,
}

public sealed record CommandLineInput(
    RequestKind Kind,
    CommandInfo? Command,
    bool Json,
    IReadOnlyList<string> Operands,
    IReadOnlyDictionary<string, string?> Options)
{
    public static (CommandLineInput? Input, IReadOnlyList<string> Problems) Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var problems = new List<string>();
        var operands = new List<string>();
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        bool json = false, help = false, version = false;
        CommandInfo? command = null;
        bool commandSeen = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (arg == "--json")
            {
                json = true;
            }
            else if (arg is "--help" or "-h")
            {
                help = true;
            }
            else if (arg == "--version" && command?.Name != AddCommand.Name)
            {
                version = true;
            }
            else if (!commandSeen && !arg.StartsWith('-'))
            {
                commandSeen = true;
                string commandName = arg;
                if (arg == "pack")
                {
                    commandName = "build";
                    options[LibraryBuild.PackOption] = null;
                }

                command = CommandCatalog.Find(commandName);
                if (command is null)
                {
                    string? suggestion = CommandCatalog.Suggest(arg);
                    problems.Add(suggestion is null
                        ? $"Unknown command '{arg}'. Run 'agni --help' to see the commands."
                        : $"Unknown command '{arg}'. Did you mean '{suggestion}'?");
                }
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                OptionInfo? option = command?.Options.FirstOrDefault(o => o.Name == arg);
                if (option is null)
                {
                    problems.Add(command is null
                        ? $"Unknown option '{arg}'. Run 'agni --help' to see the options."
                        : arg == ProofCache.Option
                        ? ProofCache.NotApplicable(command.Name)
                        : $"The command '{command.Name}' has no option '{arg}'. Run 'agni {command.Name} --help'.");
                }
                else if (option.ValueName is null)
                {
                    options[arg] = null;
                }
                else if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    string value = args[++i];
                    if (arg == "--bounded"
                        && !(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= Agni.Obligations.BoundedVerifier.LargestBound))
                    {
                        problems.Add($"--bounded needs a whole number from 1 to 1,000, for example --bounded 8, but '{value}' was given.");
                    }
                    else if (arg == TestCommand.TimeLimitOption && !TestCommand.TryParseTimeLimit(value, out _))
                    {
                        problems.Add($"--time-limit needs a whole number followed by s for seconds, m for minutes or h for hours, as in 30s, 5m or 1h, from 1 second to 24 hours, but '{value}' was given.");
                    }
                    else if (arg == AssistCommand.RoundsOption && !AssistCommand.TryParseRounds(value, out _))
                    {
                        problems.Add(AssistCommand.RoundsProblem(value));
                    }
                    else if (arg == AssistCommand.RunsOption && !AssistCommand.TryParseRuns(value, out _))
                    {
                        problems.Add(AssistCommand.RunsProblem(value));
                    }
                    else if (arg == GeneratedTestCommand.SeedOption && !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    {
                        problems.Add($"--seed needs a whole number from 0 up, for example --seed 7, but '{value}' was given.");
                    }
                    else if (arg == CommandCatalog.Report.Name && string.IsNullOrWhiteSpace(value))
                    {
                        problems.Add($"--report needs a file path, for example --report {CommandCatalog.Report.ValueName}.");
                    }
                    else
                    {
                        options[arg] = value;
                    }
                }
                else
                {
                    problems.Add($"{arg} needs a value, for example {arg} {option.ValueName}.");
                }
            }
            else if (arg.StartsWith('-') && arg.Length > 1)
            {
                problems.Add($"Unknown option '{arg}'. Run 'agni --help' to see the options.");
            }
            else
            {
                operands.Add(arg);
            }
        }

        if (options.ContainsKey(GeneratedTestCommand.SeedOption) && !options.ContainsKey(GeneratedTestCommand.Option))
        {
            problems.Add("--seed works only together with --generated.");
        }

        if (command?.Name == "test" && options.ContainsKey(GeneratedTestCommand.SaveOption) && !options.ContainsKey(GeneratedTestCommand.Option))
        {
            problems.Add("--save needs --generated, as in 'agni test math.agni --generated --save'.");
        }

        if (version && (commandSeen || help))
        {
            problems.Add("--version cannot be combined with a command or --help.");
        }

        if (problems.Count > 0)
        {
            return (null, problems);
        }

        RequestKind kind = version ? RequestKind.Version
            : help || !commandSeen ? RequestKind.Help
            : RequestKind.Command;
        return (new CommandLineInput(kind, command, json, operands, options), problems);
    }

    public static bool AsksForJson(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Contains("--json", StringComparer.Ordinal);
    }
}
