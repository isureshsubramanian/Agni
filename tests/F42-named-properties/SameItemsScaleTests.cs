using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.NamedProperties;

internal static class SameItemsScaleTests
{
    [Test(FullGate = true)]
    private static async Task Fast_counts_match_the_old_counts_on_random_lists(CancellationToken cancellationToken)
    {
        (string Name, string Type, string Pool)[] cases =
        [
            ("ints", "Int", "[-9, 0, 1, 1, 42, 4294967297]"),
            ("bytes", "Byte", "[0, 1, 1, 128, 255]"),
            ("floats", "Float", "[nan, -nan, zero, -zero, 1.0, -1.0, 1.0 / zero, -1.0 / zero]"),
            ("texts", "Text", """["", "a", "A", "é", "e\u{301}", "a"]"""),
            ("bools", "Bool", "[true, true, false]"),
            ("records", "Sample", "[Sample(x: nan), Sample(x: zero), Sample(x: -zero), Sample(x: 1.0)]"),
            ("choices", "Shape", "[Dot, Point(x: nan), Point(x: zero), Point(x: -zero), Point(x: 2.0)]"),
            ("options", "Float?", "[None, Some(nan), Some(zero), Some(-zero), Some(1.0)]"),
            ("nested", "List<Float>", "[[], [nan], [nan, 2.0], [zero], [-zero], [1.0, 0.0], [0.0, 1.0]]"),
            ("maps", "Map<Int, Float>", "[[1: zero, 2: 1.0], [2: 1.0, 1: -zero], [1: nan], [2: 1.0]]"),
            ("sets", "Set<Int>", "[Set([1, 2]), Set([2, 1]), Set([2]), Set([1]), Set([1, 3])]"),
            ("results", "Result<Float, Int>", "[Ok(nan), Ok(zero), Ok(-zero), Err(1), Err(2)]"),
        ];

        var source = new StringBuilder();
        source.AppendLine("""
            record Sample {
                x: Float
            }

            choice Shape {
                Dot
                Point(x: Float)
            }
            """);
        foreach ((string name, string type, _) in cases)
        {
            source.AppendLine(RandomCheck(name, type));
        }

        source.AppendLine("""
            fn main() {
                let zero = 0.0
                let nan = zero / zero
            """);
        foreach ((string name, _, string pool) in cases)
        {
            source.Append("    check_").Append(name).Append('(').Append(pool).AppendLine(")");
        }

        source.AppendLine("    print(\"done\")").AppendLine("}");
        await BehaviourKit.SameAsInterpreterAsync("sameitemsrandom", source.ToString(), "done\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    private static string RandomCheck(string name, string type) => $$"""
        fn old_pass_{{name}}(wanted_items: List<{{type}}>, a: List<{{type}}>, b: List<{{type}}>) -> Bool {
            for wanted in wanted_items {
                var in_a = 0
                var in_b = 0
                for i in 0..a.length {
                    if a[i] == wanted {
                        in_a += 1
                    }
                    if b[i] == wanted {
                        in_b += 1
                    }
                }
                if in_a != in_b {
                    return false
                }
            }
            return true
        }

        fn check_{{name}}(pool: List<{{type}}>) {
            var state = 17
            for trial in 0..2500 {
                var a: List<{{type}}> = []
                var b: List<{{type}}> = []
                state = (state * 91 + 23) % 32749
                let size = state % 6
                for i in 0..size {
                    state = (state * 91 + 23) % 32749
                    mut a.push(pool[state % pool.length])
                }
                for i in 0..size {
                    state = (state * 91 + 23) % 32749
                    if trial % 3 == 0 {
                        mut b.push(a[size - 1 - i])
                    } else {
                        mut b.push(pool[state % pool.length])
                    }
                }
                if trial % 13 == 0 {
                    mut b.push(pool[0])
                }
                let old_answer = a.length == b.length and old_pass_{{name}}(a, a, b) and old_pass_{{name}}(b, a, b)
                assert same_items(a, b) == old_answer
            }
        }

        """;

    [Test]
    private static async Task One_hundred_thousand_distinct_ints_finish_quickly(CancellationToken cancellationToken)
    {
        const string source = """
            fn compare(a: List<Int>, b: List<Int>) -> Bool {
                return same_items(a, b)
            }

            fn main() {}
            """;
        const int size = 100_000;
        var first = new AgniList<long>(size);
        var second = new AgniList<long>(size);
        for (int i = 0; i < size; i++)
        {
            first.Add(i);
            second.Add(size - 1L - i);
        }

        var interpretedFirst = Enumerable.Range(0, size).Select(static i => (object)(long)i).ToImmutableList();
        var interpretedSecond = interpretedFirst.Reverse();
        Stopwatch timer = Stopwatch.StartNew();
        object? interpreted = await BehaviourKit.CallInterpretedAsync(source, "compare", [interpretedFirst, interpretedSecond], cancellationToken).ConfigureAwait(false);
        Check.Equal(true, interpreted, "interpreted result");
        Check.True(timer.Elapsed < TimeSpan.FromSeconds(15), "interpreted 100,000 items in " + timer.Elapsed);

        timer.Restart();
        object? compiled = await BehaviourKit.CallCompiledAsync("sameitemsscale", source, "compare", [first, second], cancellationToken).ConfigureAwait(false);
        Check.Equal(true, compiled, "compiled result");
        Check.True(timer.Elapsed < TimeSpan.FromSeconds(15), "compiled and compared 100,000 items in " + timer.Elapsed);
    }

    [Test]
    private static async Task Old_preserves_a_changed_list_without_a_copy_note(CancellationToken cancellationToken)
    {
        const string source = """
            fn grow(mut items: List<Int>)
                ensures old(items) == [4]
            {
                mut items.push(7)
            }

            fn main() {
                var items = [4]
                grow(mut items)
                print("{items}")
            }
            """;
        Check.Equal(0, CoreKit.Checked(source).AllDiagnostics.Count(static d => d.Code == DiagnosticCodes.CollectionCopied.Code), "no copy note");
        await BehaviourKit.SameAsInterpreterAsync("oldlist", source, "[4, 7]\n", 0, null, cancellationToken).ConfigureAwait(false);
    }
}
