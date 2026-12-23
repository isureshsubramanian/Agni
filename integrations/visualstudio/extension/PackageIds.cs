using System;

namespace Agni.VisualStudio;

internal static class PackageIds
{
    public const string Package = "3269777f-5dec-4de9-9894-41b555be481d";

    public const string AgniFileOpen = "9b7f01b7-ff77-4214-b627-8652ee3dfdbb";

    public static readonly Guid Commands = new("d4dd41de-272a-4791-a5f4-10f96f8863ad");

    public const int Run = 0x0100;

    public const int Test = 0x0101;

    public const int Verify = 0x0102;

    public const int Restart = 0x0103;

    public const int EditorRun = 0x0110;

    public const int EditorTest = 0x0111;

    public const int EditorVerify = 0x0112;
}
