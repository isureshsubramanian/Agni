namespace Agni.VisualStudio;

internal sealed class Hint
{
    public HintPosition? position { get; set; }

    public string? label { get; set; }

    public string? tooltip { get; set; }
}

internal sealed class HintPosition
{
    public int line { get; set; }

    public int character { get; set; }
}

internal sealed class VerifyAnswer
{
    public string? summary { get; set; }

    public bool ok { get; set; }

    public bool allProved { get; set; }

    public int errors { get; set; }

    public int broken { get; set; }
}
