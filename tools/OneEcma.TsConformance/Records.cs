using System.Text.Json.Serialization;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>One unit of work: a suite file, or one source file of a corpus package.</summary>
internal sealed record Job(string Id, string Root, string Path, bool Corpus, string Stages);

internal sealed record Finding(string File, int Line, string Code, string Message, string Source);

internal sealed class TestResult
{
    public string Id { get; set; } = "";

    /// <summary>"accept", "reject" (both as the baseline), "deferred", "false-reject", "false-accept"; null when not measured.</summary>
    public string? Parse { get; set; }

    public string? ParseSkip { get; set; }

    public List<Finding> ParseFindings { get; set; } = [];

    public string? CheckSkip { get; set; }

    public bool Checked { get; set; }

    public bool BaselineClean { get; set; }

    public int Matched { get; set; }

    public int OtherCode { get; set; }

    /// <summary>All false errors; the list below is cut off.</summary>
    public int FalseCount { get; set; }

    public List<Finding> FalseErrors { get; set; } = [];

    public List<string> Missed { get; set; } = [];

    /// <summary>"same", "different", "not-lowered"; null when not attempted.</summary>
    public string? Run { get; set; }

    public string? RunSkip { get; set; }

    public string? RunDetail { get; set; }

    /// <summary>"crash", "hang", "memory" or "internal", with the stage it happened in.</summary>
    public string? Failure { get; set; }

    public string? FailureStage { get; set; }

    public string? FailureDetail { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(Job))]
[JsonSerializable(typeof(TestResult))]
[JsonSerializable(typeof(Summary))]
internal sealed partial class Json : JsonSerializerContext;
