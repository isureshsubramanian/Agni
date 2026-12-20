using Agni.PackageFixture;

namespace Agni.PackageFixture.Extra;

public static class Shout
{
    public static string Loud(string name) => Greeter.Greet(name).ToUpperInvariant();
}
