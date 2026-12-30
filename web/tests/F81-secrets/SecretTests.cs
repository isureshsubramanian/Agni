using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agni.TestRunner;
using AgniWatch;

namespace AgniWeb.Tests.Secrets;

internal static class SecretTests
{
    private const string Name = "F81_TOKEN";
    private const string Variable = "AGNI_SECRET_F81_TOKEN";
    private const string Marker = "known-private-f81-5d42";
    private const string Old = "former-private-f81";
    private const string Place = "orders";
    private const string Purpose = "contact:1";
    private const string Key = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    private const string OtherKey = "AQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    private const string NewKey = "AgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
    private static readonly SecretNeed[] Needs = [new(Name, Place), new(Name, "billing")];

    [Test]
    private static async Task Unsafe_files_are_refused(CancellationToken cancellationToken)
    {
        (string Attack, string Message)[] rows =
        [
            ("linked file", "links"),
            ("dangling link", "links"),
            ("hard link", "links"),
            ("extended access rights", "permissions"),
            ("named pipe", "ordinary file"),
            ("folder in place of file", "ordinary file"),
            ("other users can read", "permissions"),
            ("oversized file", "too large"),
            ("invalid UTF-8", "damaged"),
            ("malformed assignment", "damaged"),
            ("invalid name", "damaged"),
            ("empty value", "damaged"),
            ("duplicate assignment", "F81_TOKEN"),
        ];

        foreach ((string attack, string message) in rows)
        {
            if ((attack == "extended access rights" && !OperatingSystem.IsMacOS())
                || (attack == "named pipe" && OperatingSystem.IsWindows()))
            {
                continue;
            }

            using SecretTestFolder folder = new();
            byte[] input = attack switch
            {
                "oversized file" => Encoding.UTF8.GetBytes(Variable + "=" + Marker + "\n#" + new string('x', 65537 - Variable.Length - Marker.Length - 3)),
                "invalid UTF-8" => [.. Encoding.UTF8.GetBytes(Variable + "="), 0xff],
                "malformed assignment" => Encoding.UTF8.GetBytes(Variable + "=" + Marker + "\n" + Old),
                "invalid name" => Encoding.UTF8.GetBytes("AGNI_SECRET_bad=" + Marker),
                "empty value" => Encoding.UTF8.GetBytes(Variable + "=\n"),
                "duplicate assignment" => Encoding.UTF8.GetBytes(Variable + "=" + Marker + "\n" + Variable + "=" + Old + "\n"),
                _ => Encoding.UTF8.GetBytes(Variable + "=" + Marker + "\n"),
            };

            if (attack == "folder in place of file")
            {
                Directory.CreateDirectory(folder.Path);
            }
            else if (attack is "linked file" or "dangling link")
            {
                string target = System.IO.Path.Combine(folder.Folder, "target");
                if (attack == "linked file")
                {
                    await SecretTestFolder.WriteAsync(target, input, cancellationToken);
                }

                File.CreateSymbolicLink(folder.Path, target);
            }
            else if (attack == "hard link")
            {
                string target = System.IO.Path.Combine(folder.Folder, "target");
                await SecretTestFolder.WriteAsync(target, input, cancellationToken);
                int status = OperatingSystem.IsWindows()
                    ? await SecretTestFolder.RunAsync("fsutil.exe", ["hardlink", "create", folder.Path, target], cancellationToken)
                    : await SecretTestFolder.RunAsync("/bin/ln", [target, folder.Path], cancellationToken);
                Check.Equal(0, status, attack);
            }
            else if (attack == "named pipe")
            {
                Check.Equal(0, await SecretTestFolder.RunAsync("mkfifo", ["-m", "600", folder.Path], cancellationToken), attack);
            }
            else
            {
                await SecretTestFolder.WriteAsync(folder.Path, input, cancellationToken);
                if (attack == "other users can read")
                {
                    Expose(folder.Path);
                }
                else if (attack == "extended access rights")
                {
                    Check.Equal(0, await SecretTestFolder.RunAsync("/bin/chmod",
                        ["+a", "everyone allow read", folder.Path], cancellationToken), attack);
                }
            }

            SecretProblem problem = await RefusedAsync(folder.Folder, cancellationToken);
            Check.True(problem.Message.Contains(message, StringComparison.Ordinal), attack + " gave the wrong refusal");
            Check.True(!problem.ToString().Contains(Marker, StringComparison.Ordinal), "the refusal exposed a secret");
        }
    }

    [Test]
    private static async Task Git_rejects_files_without_an_effective_plain_ignore(CancellationToken cancellationToken)
    {
        (string Attack, string? Ignore, bool Allowed)[] rows =
        [
            ("no rule", null, false),
            ("similar name", "/web.secrets.bak\n", false),
            ("negated rule", "/web.secrets\n!/web.secrets\n", false),
            ("wildcard only", "*.secrets\n", false),
            ("already tracked", "/web.secrets\n", false),
            ("plain local rule", "/web.secrets\n", true),
            ("plain ancestor rule", "/site/web.secrets\n", true),
        ];

        foreach ((string attack, string? ignore, bool allowed) in rows)
        {
            using SecretTestFolder root = new();
            using SecretTestFolder site = new(System.IO.Path.Combine(root.Folder, "site"));
            Check.Equal(0, await root.GitAsync(["init", "--quiet", "--template="], cancellationToken), attack);
            await site.WriteAsync(Variable + "=" + Marker, cancellationToken);
            if (ignore is not null)
            {
                string folder = attack == "plain ancestor rule" ? root.Folder : site.Folder;
                await File.WriteAllTextAsync(System.IO.Path.Combine(folder, ".gitignore"), ignore, cancellationToken);
            }

            if (attack == "already tracked")
            {
                Check.Equal(0, await root.GitAsync(["add", "-f", "--", "site/web.secrets"], cancellationToken));
            }

            if (allowed)
            {
                SecretStore store = await LoadAsync(site.Folder, cancellationToken);
                Check.True(store.Ask(Name, Place).Matches(Marker), attack);
            }
            else
            {
                SecretProblem problem = await RefusedAsync(site.Folder, cancellationToken);
                Check.True(problem.Message.Contains(".gitignore", StringComparison.Ordinal), attack + " gave the wrong refusal");
            }
        }
    }

    [Test]
    private static async Task Environment_is_cleared_on_success_failure_and_cancellation(CancellationToken cancellationToken)
    {
        (string Attack, string? File, bool Cancel, string? Message)[] rows =
        [
            ("environment inheritance", null, false, null),
            ("duplicate sources", Variable + "=" + Old, false, Name),
            ("missing declared name", null, false, Name),
            ("cancelled startup", null, true, null),
            ("cancelled field keys", null, true, null),
        ];

        foreach ((string attack, string? file, bool cancel, string? message) in rows)
        {
            using SecretTestFolder folder = new();
            if (file is not null)
            {
                await folder.WriteAsync(file, cancellationToken);
            }

            Environment.SetEnvironmentVariable(Variable, attack == "missing declared name" ? null : Marker);
            Environment.SetEnvironmentVariable("AGNI_SECRET_F81_UNUSED", Marker);
            try
            {
                if (cancel)
                {
                    using CancellationTokenSource stop = Cancelled(cancellationToken);
                    try
                    {
                        if (attack == "cancelled field keys")
                        {
                            using FieldKeySet unused = await FieldKeySet.LoadAsync(folder.Folder, new(1, Name), [], stop.Token);
                        }
                        else
                        {
                            await LoadAsync(folder.Folder, stop.Token);
                        }

                        throw new InvalidOperationException("Cancelled loading succeeded.");
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                    }
                }
                else if (message is not null)
                {
                    SecretProblem problem = await RefusedAsync(folder.Folder, cancellationToken);
                    Check.True(problem.Message.Contains(message, StringComparison.Ordinal), attack + " gave the wrong refusal");
                    Check.True(!problem.ToString().Contains(Marker, StringComparison.Ordinal), "the refusal exposed a secret");
                }
                else
                {
                    SecretStore store = await LoadAsync(folder.Folder, cancellationToken);
                    Check.True(store.Ask(Name, Place).Matches(Marker), attack);
                }

                Check.True(Environment.GetEnvironmentVariable(Variable) is null, attack);
                Check.True(Environment.GetEnvironmentVariable("AGNI_SECRET_F81_UNUSED") is null, attack);
                Check.True(await SecretTestFolder.ChildHasNoSecretAsync(Variable, cancellationToken), attack);
            }
            finally
            {
                Environment.SetEnvironmentVariable(Variable, null);
                Environment.SetEnvironmentVariable("AGNI_SECRET_F81_UNUSED", null);
            }
        }
    }

    [Test]
    private static async Task Old_values_are_only_accepted_during_their_window(CancellationToken cancellationToken)
    {
        (string Attack, string? Days, TimeSpan Since, bool Valid)[] rows =
        [
            ("match current and old", null, TimeSpan.FromDays(7), true),
            ("maximum overlap", "30", TimeSpan.FromDays(30), true),
            ("overlong overlap", "31", TimeSpan.Zero, false),
            ("empty overlap", "0", TimeSpan.Zero, false),
            ("future start", null, TimeSpan.FromSeconds(-1), false),
        ];

        foreach ((string attack, string? days, TimeSpan since, bool valid) in rows)
        {
            using SecretTestFolder folder = new();
            TestClock clock = new() { Now = Start };
            TimeSpan age = valid ? since - TimeSpan.FromSeconds(1) : since;
            await folder.WriteAsync(Rotation(Start - age, days), cancellationToken);
            if (!valid)
            {
                SecretProblem problem = await RefusedAsync(folder.Folder, cancellationToken, clock);
                Check.True(problem.Message.Contains(Name, StringComparison.Ordinal), attack + " gave the wrong refusal");
                continue;
            }

            SecretStore store = await LoadAsync(folder.Folder, cancellationToken, clock);
            SecretEntry entry = store.Ask(Name, Place);
            Check.True(entry.Matches(Marker), attack);
            Check.True(entry.Matches(Old), attack);
            Check.True(!entry.Matches(Marker + "!"), attack);
            Check.True(!entry.Matches("x"), attack);
            Check.True(entry.Current.Reveal() == Marker, attack);
            Check.Equal(0, store.Expired().Count, attack);
            clock.Now += TimeSpan.FromSeconds(1);
            Check.True(!entry.Matches(Old), "old value at the exact cutoff");
            Check.True(entry.Matches(Marker), "current value at the cutoff");
            Check.Contains("can be deleted", store.Expired().Single().Message);
            clock.Now -= TimeSpan.FromSeconds(1);
            Check.True(!entry.Matches(Old), "clock moved back");
            clock.Now += TimeSpan.FromDays(1);
            store = await LoadAsync(folder.Folder, cancellationToken, clock);
            Check.True(!store.Ask(Name, Place).Matches(Old), "restart must not extend the cutoff");
            Check.Contains("can be deleted", store.Expired().Single().Message);
        }
    }

    [Test]
    private static async Task Reload_keeps_startup_secrets_and_preserves_the_live_snapshot(CancellationToken cancellationToken)
    {
        using SecretTestFolder folder = new();
        TestClock clock = new() { Now = Start };
        const string otherName = "F81_STABLE";
        const string otherVariable = "AGNI_SECRET_" + otherName;
        await folder.WriteAsync(Variable + "=" + Old, cancellationToken);
        Environment.SetEnvironmentVariable(otherVariable, "only-in-environment");
        SecretStore live;
        try
        {
            live = await SecretStore.LoadAsync(folder.Folder,
                [new(Name, Place), new(otherName, Place)], clock, cancellationToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable(otherVariable, null);
        }

        Check.True(live.Ask(Name, Place).Matches(Old), "initial snapshot");
        foreach ((string attack, string text, bool valid) in new (string, string, bool)[]
        {
            ("partial replacement", Variable + "=", false),
            ("healthy rotation", Rotation(Start, null), true),
        })
        {
            string next = folder.Path + ".next";
            await SecretTestFolder.WriteAsync(next, Encoding.UTF8.GetBytes(text), cancellationToken);
            File.Move(next, folder.Path, overwrite: true);
            SecretStore? loaded = null;
            try
            {
                loaded = await live.ReloadAsync(cancellationToken);
            }
            catch (SecretProblem) when (!valid)
            {
            }

            Check.True((loaded is not null) == valid, attack);
            Check.True(live.Ask(Name, Place).Current.Reveal() == Old, "old snapshot stays usable");
            if (loaded is not null)
            {
                Check.SameItems(live.Overview(), loaded.Overview());
                Check.True(loaded.Ask(otherName, Place).Matches("only-in-environment"), "scrubbed startup secret is retained");
                Check.True(loaded.Ask(Name, Place).Matches(Old) && loaded.Ask(Name, Place).Matches(Marker), "zero-gap rotation");
                Check.True(loaded.Ask(Name, Place).Current.Reveal() == Marker, "new work uses the replacement");
            }
        }

        FieldKey first = new(1, Name);
        FieldKey second = new(2, otherName);
        const string initial = Variable + "=" + Key;
        string pending = folder.Path + ".next";
        await SecretTestFolder.WriteAsync(pending, Encoding.UTF8.GetBytes(initial), cancellationToken);
        File.Move(pending, folder.Path, overwrite: true);
        Environment.SetEnvironmentVariable(otherVariable, OtherKey);
        try
        {
            using FieldKeySet keys = await FieldKeySet.LoadAsync(folder.Folder, first, [], cancellationToken);
            Check.True(Environment.GetEnvironmentVariable(otherVariable) is null, "a future key was captured at startup");
            string original = keys.Seal(Purpose, Marker);
            using FieldKeySet.Lease started = keys.Acquire();
            FieldKey[] retained = [first];
            await keys.ReloadAsync(second, retained, cancellationToken);
            retained[0] = second;
            FieldKeyInfo[] expected = [new(2, otherName, true), new(1, Name, false)];
            Check.SameItems(expected, keys.Overview());
            string replacement = keys.Seal(Purpose, Old);
            Check.True(keys.Open(Purpose, original) == Marker, "the former key is still readable");
            Check.True(keys.Open(Purpose, replacement) == Old, "new writes use the active key");

            using CancellationTokenSource cancelled = Cancelled(cancellationToken);
            string fallback = Variable + "=" + Marker + "\n" + Variable + "__OLD=" + Key
                + "\n" + Variable + "__SINCE=" + DateTimeOffset.UtcNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            (string Attack, FieldKey Active, FieldKey[] Older, string File)[] rotations =
            [
                ("missing name", second, [first, new(3, "F81_MISSING")], initial),
                ("bad name", new(3, "bad"), [], initial),
                ("bad number", new(0, Name), [], initial),
                ("duplicate name", second, [new(3, otherName)], initial),
                ("duplicate number", second, [new(2, Name)], initial),
                ("duplicate material", second, [first], Variable + "=" + OtherKey),
                ("changed material", second, [first], Variable + "=" + NewKey),
                ("renumbered key", second, [new(3, Name)], initial),
                ("old value is no fallback", second, [first], fallback),
                ("cancelled replacement", second, [], initial),
            ];
            foreach ((string attack, FieldKey active, FieldKey[] older, string file) in rotations)
            {
                await SecretTestFolder.WriteAsync(pending, Encoding.UTF8.GetBytes(file), cancellationToken);
                File.Move(pending, folder.Path, overwrite: true);
                bool cancel = attack == "cancelled replacement";
                try
                {
                    await keys.ReloadAsync(active, older, cancel ? cancelled.Token : cancellationToken);
                    throw new InvalidOperationException("Accepted " + attack);
                }
                catch (InvalidDataException error) when (!cancel)
                {
                    Check.True(!error.ToString().Contains(Marker, StringComparison.Ordinal)
                        && !error.ToString().Contains(NewKey, StringComparison.Ordinal), attack);
                }
                catch (OperationCanceledException) when (cancel)
                {
                }

                Check.SameItems(expected, keys.Overview());
                Check.True(keys.Open(Purpose, original) == Marker && keys.Open(Purpose, replacement) == Old, attack);
            }

            await Task.WhenAll(keys.ReloadAsync(first, [second], cancellationToken),
                keys.ReloadAsync(second, [first], cancellationToken));
            await keys.ReloadAsync(second, [], cancellationToken);
            Check.True(keys.Open(Purpose, replacement) == Old, "the replacement wrote with the new key");
            string inFlight = started.Seal(Purpose, Marker);
            foreach (string olderText in new[] { original, inFlight })
            {
                Check.True(started.Open(Purpose, olderText) == Marker, "an operation retains one snapshot");
                try
                {
                    keys.Open(Purpose, olderText);
                    throw new InvalidOperationException("A retired key was available to new operations.");
                }
                catch (InvalidDataException)
                {
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(otherVariable, null);
        }
    }

    [Test]
    private static async Task Ciphertext_has_one_refusal_and_binds_its_context(CancellationToken cancellationToken)
    {
        using SecretTestFolder folder = new();
        await folder.WriteAsync($"AGNI_SECRET_F81_KEY={Key}\nAGNI_SECRET_F81_OTHER={OtherKey}\nAGNI_SECRET_F81_NEW={NewKey}", cancellationToken);
        SecretStore store = await SecretStore.LoadAsync(folder.Folder,
            [new("F81_KEY", Place), new("F81_OTHER", Place), new("F81_NEW", Place)], TimeProvider.System, cancellationToken);
        SecretEntry first = store.Ask("F81_KEY", Place);
        SecretEntry other = store.Ask("F81_OTHER", Place);
        SecretEntry next = store.Ask("F81_NEW", Place);
        FieldCipher original = new(1, first, []);
        string sealedText = original.Seal(Purpose, new SecretValue(Marker));
        Check.Equal(sealedText.Length, FieldCipher.StoredLimit(Encoding.UTF8.GetByteCount(Marker)));
        string otherText = original.Seal("contact:2", new SecretValue(Marker));
        FieldCipher rotated = new(2, next, [new(1, first)]);
        FieldCipher wrong = new(1, other, []);
        FieldCipher renumbered = new(2, first, []);
        byte[] renumber = Convert.FromBase64String(sealedText[1..]);
        renumber[3] = 2;
        byte[] changed = Convert.FromBase64String(sealedText[1..]);
        changed[^1] ^= 1;

        (string Attack, FieldCipher Cipher, string Purpose, string Text)[] rows =
        [
            ("wrong key", wrong, Purpose, sealedText),
            ("unknown key number", new(2, next, []), Purpose, sealedText),
            ("cut data", rotated, Purpose, sealedText[..^4]),
            ("changed data", rotated, Purpose, sealedText[..1] + Convert.ToBase64String(changed)),
            ("swap fields", rotated, Purpose, otherText),
            ("rewrite key number", renumbered, Purpose, sealedText[..1] + Convert.ToBase64String(renumber)),
            ("unknown version", rotated, Purpose, "Z" + sealedText[1..]),
            ("broken encoding", rotated, Purpose, "A%"),
        ];

        string? refusal = null;
        foreach ((string attack, FieldCipher cipher, string purpose, string text) in rows)
        {
            Check.True(!cipher.TryOpen(purpose, text, out SecretValue? opened, out string? problem), attack);
            Check.True(opened is null && problem is not null, attack);
            refusal ??= problem;
            Check.Equal(refusal, problem, attack);
        }

        Check.True(rotated.TryOpen(Purpose, sealedText, out SecretValue? oldRead, out _) && oldRead.Reveal() == Marker, "old keys still decrypt");
        string nextText = rotated.Seal(Purpose, new SecretValue(Marker));
        Check.True(rotated.TryOpen(Purpose, nextText, out SecretValue? newRead, out _) && newRead.Reveal() == Marker, "the current key decrypts");
        Check.True(!original.TryOpen(Purpose, nextText, out _, out _), "old key must not encrypt new fields");
        Check.True(nextText != rotated.Seal(Purpose, new SecretValue(Marker)), "nonce must change");
    }

    [Test]
    private static async Task Search_finds_only_names_and_safe_messages(CancellationToken cancellationToken)
    {
        using SecretTestFolder folder = new();
        TestClock clock = new() { Now = Start.AddDays(7) };
        await folder.WriteAsync(Rotation(Start, null), cancellationToken);
        SecretStore store = await LoadAsync(folder.Folder, cancellationToken, clock);
        Check.Equal(0, store.Overview().Count);
        SecretEntry entry = store.Ask(Name, Place);
        store.Ask(Name, "billing");
        store.Ask(Name, Place);
        Check.SameItems(new SecretNeed[] { new(Name, "billing"), new(Name, Place) }, store.Overview());
        SecretValue value = entry.Current;
        Happening log = store.Expired().Single().ForLog(Events.Started);
        string json = JsonSerializer.Serialize(log, F81TestJson.Default.Happening);
        LogLine line = LogLine.FromEvent(log, clock.GetUtcNow());
        string written = Encoding.UTF8.GetString(line.Encode(new ArrayBufferWriter<byte>(), "test", 1, new byte[32], null).Bytes);
        string? jsonRefusal = null;
        try
        {
            JsonSerializer.Serialize(value, F81TestJson.Default.SecretValue);
        }
        catch (NotSupportedException problem)
        {
            jsonRefusal = problem.ToString();
        }

        Check.True(jsonRefusal is not null, "JSON refused the secret");
        string? refusedUse = null;
        try
        {
            store.Ask(Name, Marker);
        }
        catch (SecretProblem problem)
        {
            refusedUse = problem.ToString();
        }

        Check.True(refusedUse is not null, "undeclared place was refused");
        string? weakKey = null;
        try
        {
            _ = new FieldCipher(1, entry, []);
        }
        catch (SecretProblem problem)
        {
            weakKey = problem.ToString();
        }

        Check.True(weakKey is not null, "invalid encryption key was refused");
        foreach ((string place, string? output) in new (string, string?)[]
        {
            ("ToString", value.ToString()),
            ("entry", entry.ToString()),
            ("store", store.ToString()),
            ("JSON refusal", jsonRefusal),
            ("exception", refusedUse),
            ("encryption key exception", weakKey),
            ("log JSON", json),
            ("log event", log.ToString()),
            ("written log line", written),
            ("debugger value", DebuggerText(typeof(SecretValue))),
            ("debugger entry", DebuggerText(typeof(SecretEntry))),
            ("debugger store", DebuggerText(typeof(SecretStore))),
            ("debugger cipher", DebuggerText(typeof(FieldCipher))),
            ("debugger field keys", DebuggerText(typeof(FieldKeySet))),
            ("debugger field key lease", DebuggerText(typeof(FieldKeySet.Lease))),
        })
        {
            Check.True(output?.Contains(Marker, StringComparison.Ordinal) != true, place + " exposed the current value");
            Check.True(output?.Contains(Old, StringComparison.Ordinal) != true, place + " exposed the old value");
        }

        Check.Contains(Name, json);
        Check.Contains(Name, written);
    }

    private static string DebuggerText(Type type)
    {
        DebuggerDisplayAttribute? display = (DebuggerDisplayAttribute?)Attribute.GetCustomAttribute(type, typeof(DebuggerDisplayAttribute));
        Check.Equal("[removed]", display?.Value);
        foreach (System.Reflection.FieldInfo field in type.GetFields(System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
        {
            if (field.FieldType == typeof(Secret) || field.FieldType == typeof(SecretValue) || field.FieldType == typeof(byte[])
                || field.FieldType.IsGenericType && field.FieldType.GetGenericArguments().Any(t => t == typeof(SecretEntry) || t == typeof(SecretValue) || t == typeof(byte[])))
            {
                DebuggerBrowsableAttribute? hidden = (DebuggerBrowsableAttribute?)Attribute.GetCustomAttribute(field, typeof(DebuggerBrowsableAttribute));
                Check.Equal(DebuggerBrowsableState.Never, hidden?.State, field.Name);
            }
        }

        return display?.Value ?? "";
    }

    private static async Task<SecretProblem> RefusedAsync(string folder, CancellationToken cancellationToken, TimeProvider? clock = null)
    {
        try
        {
            await LoadAsync(folder, cancellationToken, clock);
        }
        catch (SecretProblem problem)
        {
            return problem;
        }

        throw new InvalidOperationException("An unsafe secret source was accepted.");
    }

    private static Task<SecretStore> LoadAsync(string folder, CancellationToken cancellationToken, TimeProvider? clock = null) =>
        SecretStore.LoadAsync(folder, Needs, clock ?? TimeProvider.System, cancellationToken);

    private static string Rotation(DateTimeOffset since, string? days) =>
        Variable + "=" + Marker + "\nAGNI_SECRET_F81_TOKEN__OLD=" + Old + "\nAGNI_SECRET_F81_TOKEN__SINCE="
        + since.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
        + (days is null ? "" : "\nAGNI_SECRET_F81_TOKEN__DAYS=" + days);

    private static CancellationTokenSource Cancelled(CancellationToken cancellationToken)
    {
        CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.Cancel();
        return source;
    }

    private static void Expose(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            FileInfo file = new(path);
            FileSecurity security = file.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.ReadData, AccessControlType.Allow));
            file.SetAccessControl(security);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

[JsonSerializable(typeof(SecretValue))]
[JsonSerializable(typeof(Happening))]
internal sealed partial class F81TestJson : JsonSerializerContext;
