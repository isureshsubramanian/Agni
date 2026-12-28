using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWatch.Alarms;

internal sealed record CloseRequest(int Key, string Who, string Why, Guid Id);

internal sealed record CloseReply(bool Done, string Text);

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(CloseRequest))]
[JsonSerializable(typeof(CloseReply))]
internal sealed partial class CloseJson : JsonSerializerContext;

internal static class AlarmClosing
{
    private const int Largest = 8 * 1024;
    private const string Asked = "*.request";
    private const string Answered = "*.reply";

    public static void Ask(string alarms, CloseRequest request)
    {
        LogFile.MakeFolder(alarms);
        Write(alarms, request.Id + ".request", JsonSerializer.SerializeToUtf8Bytes(request, CloseJson.Default.CloseRequest));
    }

    public static void Reply(string alarms, Guid id, CloseReply reply) =>
        Write(alarms, id + ".reply", JsonSerializer.SerializeToUtf8Bytes(reply, CloseJson.Default.CloseReply));

    public static CloseReply? ReplyTo(string alarms, Guid id) =>
        Take(Path.Combine(alarms, id + ".reply")) is { } content ? JsonSerializer.Deserialize(content, CloseJson.Default.CloseReply) : null;

    public static bool Withdraw(string alarms, Guid id)
    {
        try
        {
            return Take(Path.Combine(alarms, id + ".request")) is not null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static IReadOnlyList<CloseRequest> TakeAll(string alarms)
    {
        List<CloseRequest> requests = [];
        foreach (string path in Directory.Exists(alarms) ? Directory.GetFiles(alarms, Asked) : [])
        {
            try
            {
                if (Take(path) is { } content && JsonSerializer.Deserialize(content, CloseJson.Default.CloseRequest) is { } request)
                {
                    requests.Add(request);
                }
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }
        }

        return requests;
    }

    public static void Clear(string alarms)
    {
        foreach (string pattern in Directory.Exists(alarms) ? new[] { Asked, Answered } : [])
        {
            foreach (string path in Directory.GetFiles(alarms, pattern))
            {
                File.Delete(path);
            }
        }
    }

    private static void Write(string alarms, string name, byte[] content)
    {
        string path = Path.Combine(alarms, name), next = path + ".next";
        using (FileStream file = LogFile.CreatePrivate(next, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None }))
        {
            file.Write(content);
        }

        File.Move(next, path);
    }

    private static byte[]? Take(string path)
    {
        string taken = path + ".taken";
        try
        {
            File.Move(path, taken);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        try
        {
            using FileStream file = LogFile.OpenRead(taken);
            byte[] content = new byte[Math.Min(file.Length, Largest)];
            file.ReadExactly(content);
            return content;
        }
        finally
        {
            File.Delete(taken);
        }
    }
}
