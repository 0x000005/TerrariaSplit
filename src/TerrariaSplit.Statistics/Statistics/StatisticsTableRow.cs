namespace TerrariaSplit.Statistics;

public sealed record StatisticsTableRow(
    SplitConditionDataRow ConditionRow,
    string ReferenceTimeText,
    string PersonalTimeText,
    string ReferenceSegmentText,
    string PersonalSegmentText,
    string PersonalBestText,
    string PersonalBestSegmentText,
    int GroupRowCount,
    int GroupOffset)
{
    public string DisplayName => ConditionRow.DisplayName;

    public TimeSpan? Delta => TimeText.TryParse(PersonalTimeText, out TimeSpan actual) &&
        TimeText.TryParse(ReferenceTimeText, out TimeSpan reference) ? actual - reference : null;

    public bool IsBestSegment => TimeText.TryParse(PersonalSegmentText, out TimeSpan segment) &&
        TimeText.TryParse(PersonalBestSegmentText, out TimeSpan best) && segment <= best;
}
