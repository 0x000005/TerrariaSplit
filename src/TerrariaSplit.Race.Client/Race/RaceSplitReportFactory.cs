using TerrariaSplit.Configuration;
using TerrariaSplit.Models;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Client;

public static class RaceSplitReportFactory
{
    public static IReadOnlyList<RaceSplitReport> CreateProgressReports(
        string roomCode,
        string nickname,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        DateTimeOffset reportedAtUtc)
    {
        var reports = new List<RaceSplitReport>();
        for (int splitIndex = 0; splitIndex < statuses.Count; splitIndex++)
        {
            SplitStatusSnapshot status = statuses[splitIndex];
            if (status.IsSkipped)
            {
                continue;
            }

            AddConditionReports(
                reports,
                roomCode,
                nickname,
                splitIndex,
                status,
                reportedAtUtc);
        }

        return reports;
    }

    public static string CreateProgressKey(RaceSplitReport report)
    {
        return string.Join(
            "|",
            report.SplitIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            report.ConditionIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            report.FactKey ?? string.Empty,
            report.IsSplitComplete ? "complete" : "partial");
    }

    private static void AddConditionReports(
        List<RaceSplitReport> reports,
        string roomCode,
        string nickname,
        int splitIndex,
        SplitStatusSnapshot status,
        DateTimeOffset reportedAtUtc)
    {
        if (!IsMultiIconProgressDefinition(status.Definition))
        {
            AddCompletedSplitReport(reports, roomCode, nickname, splitIndex, status, reportedAtUtc);
            return;
        }

        SplitCondition[] facts = status.Definition.Condition.GetFactConditions().ToArray();

        for (int conditionIndex = 0; conditionIndex < facts.Length; conditionIndex++)
        {
            SplitCondition fact = facts[conditionIndex];
            if (!status.TryGetConditionTime(fact, out TimeSpan completion))
            {
                continue;
            }

            SplitTargetDefinition? target = SplitCatalog.TryGetTargetByFactKey(fact.FactKey, out SplitTargetDefinition resolved)
                ? resolved
                : null;
            bool isSplitComplete = status.Time.HasValue && status.Time.Value == completion;
            reports.Add(new RaceSplitReport(
                roomCode,
                nickname,
                splitIndex,
                status.Definition.Id,
                (long)Math.Round(completion.TotalMilliseconds),
                ReportedAtUtc: reportedAtUtc,
                ConditionIndex: conditionIndex,
                FactKey: fact.FactKey,
                TargetId: target?.Id,
                IconFileName: ResolveConditionIconFileName(status.Definition, target, conditionIndex) ??
                    ResolveFallbackIconFileName(status),
                IconDisplayName: target?.DisplayName,
                IsSplitComplete: isSplitComplete));
        }

        AddCompletedSplitReport(reports, roomCode, nickname, splitIndex, status, reportedAtUtc);
    }

    private static void AddCompletedSplitReport(
        List<RaceSplitReport> reports,
        string roomCode,
        string nickname,
        int splitIndex,
        SplitStatusSnapshot status,
        DateTimeOffset reportedAtUtc)
    {
        if (reports.Any(report =>
                report.SplitIndex == splitIndex &&
                string.Equals(report.SplitId, status.Definition.Id, StringComparison.OrdinalIgnoreCase) &&
                report.IsSplitComplete) ||
            status.Time is not TimeSpan elapsed)
        {
            return;
        }

        string? completedFact = ResolveCompletedFactKey(status);
        SplitTargetDefinition? fallbackTarget = !string.IsNullOrWhiteSpace(completedFact) &&
            SplitCatalog.TryGetTargetByFactKey(completedFact, out var target) ? target : null;
        reports.Add(new RaceSplitReport(
            roomCode,
            nickname,
            splitIndex,
            status.Definition.Id,
            (long)Math.Round(elapsed.TotalMilliseconds),
            ReportedAtUtc: reportedAtUtc,
            ConditionIndex: 0,
            FactKey: completedFact,
            TargetId: fallbackTarget?.Id,
            IconFileName: ResolveConditionIconFileName(status.Definition, fallbackTarget, 0) ??
                ResolveFallbackIconFileName(status),
            IconDisplayName: fallbackTarget?.DisplayName,
            IsSplitComplete: true));
    }

    private static bool IsMultiIconProgressDefinition(SplitDefinition definition)
    {
        return definition.IconLightingConditions.Count == 0 &&
            definition.IconFileNames.Count > 1 &&
            definition.IconKeys.Count > 1;
    }

    private static string? ResolveCompletedFactKey(SplitStatusSnapshot status)
    {
        string? latest = null;
        TimeSpan latestTime = TimeSpan.MinValue;
        foreach (var leaf in status.Definition.Condition.GetFactConditions())
        {
            if (!status.TryGetConditionTime(leaf, out var time) || time > status.Time) continue;
            if (time > latestTime || (time == latestTime &&
                StringComparer.OrdinalIgnoreCase.Compare(leaf.FactKey, latest) > 0))
            {
                latest = leaf.FactKey;
                latestTime = time;
            }
        }
        return latest ?? status.CompletedFactKeys.LastOrDefault();
    }

    private static string? ResolveFallbackIconFileName(SplitStatusSnapshot status)
    {
        return status.Definition.IconFileNames.Count > 0
            ? status.Definition.IconFileNames[0]
            : null;
    }

    private static string? ResolveConditionIconFileName(
        SplitDefinition definition,
        SplitTargetDefinition? target,
        int conditionIndex)
    {
        if (target is not null)
        {
            for (int index = 0; index < definition.IconKeys.Count && index < definition.IconFileNames.Count; index++)
            {
                if (string.Equals(definition.IconKeys[index], target.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return definition.IconFileNames[index];
                }
            }
        }

        if (definition.IconFileNames.Count == 1)
        {
            return definition.IconFileNames[0];
        }

        return conditionIndex >= 0 && conditionIndex < definition.IconFileNames.Count
            ? definition.IconFileNames[conditionIndex]
            : null;
    }
}
