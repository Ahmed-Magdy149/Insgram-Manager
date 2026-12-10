using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>The date ranges in the words that Instagram uses on its export screens.</summary>
public static class BackupText
{
    public static string GetLabel(BackupDateRange range) => range switch
    {
        BackupDateRange.LastWeek => "Last week",
        BackupDateRange.LastMonth => "Last month",
        BackupDateRange.LastThreeMonths => "Last 3 months",
        BackupDateRange.LastSixMonths => "Last 6 months",
        BackupDateRange.LastYear => "Last year",
        BackupDateRange.LastThreeYears => "Last 3 years",
        _ => "All time"
    };
}
