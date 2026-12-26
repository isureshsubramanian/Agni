namespace Agni.Semantics;

public static partial class BuiltInTypes
{
    public const string TestServerName = "TestServer";

    public const string TestVisitorName = "Visitor";

    public const string TestAnswerName = "TestAnswer";

    public const string TestProblemName = "TestProblem";

    public const string TestProblemPartName = "TestProblemPart";

    public const string TestNumberField = "$number";

    public const string TestStatusField = "status";

    public const string TestTextField = "text";

    public const string TestHeadersField = "$headers";

    public static AgniType TestServer { get; } = MakeRecord(TestServerName, [(TestNumberField, AgniType.IntType)]);

    public static AgniType TestVisitor { get; } = MakeRecord(TestVisitorName, [(TestNumberField, AgniType.IntType)]);

    public static AgniType TestAnswer { get; } = MakeRecord(TestAnswerName,
        [(TestStatusField, AgniType.IntType), (TestTextField, AgniType.Text), (TestHeadersField, AgniType.Text)]);

    public static AgniType TestProblemPart { get; } = MakeRecord(TestProblemPartName, [("place", AgniType.Text), (TestTextField, AgniType.Text)]);

    public static AgniType TestProblem { get; } = MakeRecord(TestProblemName,
        [(TestStatusField, AgniType.IntType), ("title", AgniType.Text), ("problems", CollectionTypes.ListOf(TestProblemPart))]);

    public static IReadOnlyList<AgniType> WebTestTypes { get; } = [TestServer, TestVisitor, TestAnswer, TestProblem, TestProblemPart];

    public static bool IsWebTestType(AgniType type) =>
        ReferenceEquals(type, TestServer) || ReferenceEquals(type, TestVisitor) || ReferenceEquals(type, TestAnswer)
        || ReferenceEquals(type, TestProblem) || ReferenceEquals(type, TestProblemPart);

    public static bool HasWebTestFunctions(AgniType type) =>
        ReferenceEquals(type, TestServer) || ReferenceEquals(type, TestVisitor) || ReferenceEquals(type, TestAnswer);
}
