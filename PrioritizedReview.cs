namespace CodeReviewPipeline;

public class PrioritizedReview
{
    public string? Note { get; set; }
    public List<ReviewItem> Items { get; set; } = new();
}

public class ReviewItem
{
    public string Severity { get; set; } = "";
    public int? LineNumber { get; set; }
    public string Title { get; set; } = "";
    public string Explanation { get; set; } = "";
}
