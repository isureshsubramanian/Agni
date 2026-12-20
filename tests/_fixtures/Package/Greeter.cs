namespace Agni.PackageFixture;

public static class Greeter
{
    public static string Greet(string name) => "Hello, " + name + "!";

    public static long Twice(long value) => checked(value * 2);
}
