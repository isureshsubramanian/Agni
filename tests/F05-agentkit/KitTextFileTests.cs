using System.Text;
using System.Text.RegularExpressions;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Tests.AgentKit;

internal static class KitTextFileTests
{
    [Test(Smoke = true)]
    private static Task Kit_files_have_the_required_structure_and_links(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("file lengths", The_kit_text_files_exist_and_each_is_under_the_line_limit),
                ("skill front matter and links", The_skill_file_keeps_its_front_matter_and_links_to_the_other_kit_files),
                ("heading links", Every_link_between_the_kit_files_reaches_a_heading),
                ("command table covers the catalog", async token =>
                {
                    string skill = await KitFiles.ReadTextAsync(KitFiles.SkillPath, token).ConfigureAwait(false);
                    string[] rows = skill.Split('\n');
                    foreach (CommandInfo command in CommandCatalog.All)
                    {
                        string prefix = $"| `agni {command.Name}` |";
                        Check.Equal(1, rows.Count(row => row.StartsWith(prefix, StringComparison.Ordinal)), command.Name);
                    }
                }),
            ],
            cancellationToken);

    private static async Task The_kit_text_files_exist_and_each_is_under_the_line_limit(CancellationToken cancellationToken)
    {
        foreach (string path in KitFiles.TextPaths)
        {
            Check.True(File.Exists(path), Path.GetFileName(path) + " is in skills/agni");
            int lines = (await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false)).Length;
            Check.True(lines < KitFiles.MostLinesPerTextFile, $"{Path.GetFileName(path)} has {lines} lines, fewer than {KitFiles.MostLinesPerTextFile}");
        }
    }

    private static async Task The_skill_file_keeps_its_front_matter_and_links_to_the_other_kit_files(CancellationToken cancellationToken)
    {
        string skill = await KitFiles.ReadTextAsync(KitFiles.SkillPath, cancellationToken).ConfigureAwait(false);
        Check.True(skill.StartsWith("---\nname: agni\n", StringComparison.Ordinal), "SKILL.md starts with its front matter");
        Check.Contains("## Where to read more", skill);
        foreach (string other in KitFiles.TextPaths.Skip(1))
        {
            Check.Contains("](" + Path.GetFileName(other) + "#", skill);
        }
    }

    private static async Task Every_link_between_the_kit_files_reaches_a_heading(CancellationToken cancellationToken)
    {
        var anchors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in KitFiles.TextPaths)
        {
            string text = await KitFiles.ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
            texts[Path.GetFileName(path)] = text;
            anchors[Path.GetFileName(path)] = [.. text.Split('\n').Where(static l => l.StartsWith('#')).Select(Slug)];
        }

        var link = new Regex(@"\]\(([A-Z][A-Z-]*\.md)(?:#([^)]*))?\)", RegexOptions.None, TimeSpan.FromSeconds(1));
        int count = 0;
        foreach ((string name, string text) in texts)
        {
            foreach (Match match in link.Matches(text))
            {
                count++;
                string target = match.Groups[1].Value;
                Check.True(anchors.ContainsKey(target), $"{name} links to {target}, a kit file");
                if (match.Groups[2].Success)
                {
                    Check.True(anchors[target].Contains(match.Groups[2].Value), $"{name} links to {target}#{match.Groups[2].Value}, a heading there");
                }
            }
        }

        Check.True(count > 10, "the kit files link to each other");
    }

    private static string Slug(string heading)
    {
        var slug = new StringBuilder();
        foreach (char c in heading.TrimStart('#').Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
            {
                slug.Append(c);
            }
            else if (c == ' ')
            {
                slug.Append('-');
            }
        }

        return slug.ToString();
    }
}
