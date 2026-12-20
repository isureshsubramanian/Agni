using System.Runtime.CompilerServices;

namespace Agni.TestRunner;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class TestAttribute : Attribute
{
    public TestAttribute([CallerFilePath] string sourceFile = "")
    {
        SourceFile = sourceFile;
    }

    public string SourceFile { get; }

    public bool Smoke { get; set; }

    public bool FullGate { get; set; }

    public int TimeoutSeconds { get; set; }
}
