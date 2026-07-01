namespace CodeReviewPipeline;

public class CodeInput
{
    public string SourceDescription { get; set; } = "";
    public List<CodeLine> Lines { get; set; } = new();
}

public class CodeLine
{
    public int LineNumber { get; set; }
    public string Content { get; set; } = "";
    public LineType Type { get; set; }
}

public enum LineType
{
    Added,
    Removed,
    Context
}
