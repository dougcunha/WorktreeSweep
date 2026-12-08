using System.Text.Json;

namespace WorktreeSweep;

internal static class ReportWriter
{
    public static string Label(Verdict verdict) => verdict switch
    {
        Verdict.Remove => "REMOVE",
        Verdict.Review => "REVIEW",
        _ => "KEEP",
    };

    public static void WriteJson(TextWriter output, SweepReport report, bool applied)
    {
        var payload = new JsonReport(
            applied,
            report.RepositoriesScanned,
            new ReportSummary(
                report.Items.Count(i => i.Verdict == Verdict.Remove),
                report.Items.Count(i => i.Verdict == Verdict.Review),
                report.Items.Count(i => i.Verdict == Verdict.Keep)),
            report.Items,
            report.Errors);
        output.WriteLine(JsonSerializer.Serialize(payload, SweepJsonContext.Readable.JsonReport));
    }

    public static void WriteTable(TextWriter output, IReadOnlyList<SweepItem> items, bool verbose)
    {
        if (items.Count == 0)
        {
            output.WriteLine("No items found.");
            return;
        }

        var sorted = items
            .OrderBy(i => i.Verdict)
            .ThenBy(i => RepoName(i), StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rows = sorted
            .Select(i => new[]
            {
                i.Applied is null ? Label(i.Verdict) : i.Applied.Value ? "OK" : "FAILED",
                RepoName(i),
                i.Branch ?? (i.Kind == ItemKind.DetachedWorktree ? "(detached HEAD)" : "-"),
                i.WorktreePath is null ? "-" : Paths.Display(i.WorktreePath),
                i.Result is null ? i.Reason : $"{i.Result} ({i.Reason})",
            })
            .ToList();

        string[] header = ["ACTION", "REPOSITORY", "BRANCH", "WORKTREE", "REASON"];
        var widths = Enumerable.Range(0, 4)
            .Select(c => Math.Min(c == 3 ? 48 : 40, rows.Select(r => r[c].Length).Append(header[c].Length).Max()))
            .ToArray();

        output.WriteLine(Format(header, widths));
        foreach (var (row, item) in rows.Zip(sorted))
        {
            output.WriteLine(Format(row, widths));
            if (verbose)
            {
                foreach (var change in item.IgnoredChanges)
                {
                    output.WriteLine($"{new string(' ', widths[0] + 2)}  accepted: {change}");
                }

                foreach (var change in item.Changes)
                {
                    output.WriteLine($"{new string(' ', widths[0] + 2)}  blocks: {change}");
                }
            }
        }
    }

    public static void WriteSummary(TextWriter output, SweepReport report, bool clean, bool applied)
    {
        var remove = report.Items.Count(i => i.Verdict == Verdict.Remove);
        var review = report.Items.Count(i => i.Verdict == Verdict.Review);
        var keep = report.Items.Count(i => i.Verdict == Verdict.Keep);
        output.WriteLine();
        output.WriteLine($"{report.RepositoriesScanned} repositories scanned: {remove} to remove, {review} to review, {keep} to keep.");

        if (applied)
        {
            var ok = report.Items.Count(i => i.Applied == true);
            var failed = report.Items.Count(i => i.Applied == false);
            output.WriteLine($"Removed: {ok}. Skipped or failed: {failed}.");
        }
        else if (remove > 0)
        {
            output.WriteLine(clean
                ? $"Nothing was removed. Run \"wtsweep clean --apply\" to remove the {remove} items above."
                : $"Run \"wtsweep clean\" to see the plan and \"wtsweep clean --apply\" to remove the {remove} items.");
        }

        foreach (var error in report.Errors)
        {
            output.WriteLine($"Error: {error}");
        }
    }

    private static string RepoName(SweepItem item)
    {
        if (item.Kind == ItemKind.LeftoverFolder)
        {
            return Paths.Display(item.Repo);
        }

        // Submodule: shows "repo/_lib". Normal repository: only the folder name.
        var name = Path.GetFileName(item.Repo);
        var parent = Path.GetDirectoryName(item.Repo);
        return parent is not null && Directory.Exists(Path.Combine(parent, ".git"))
            ? $"{Path.GetFileName(parent)}/{name}"
            : name;
    }

    private static string Format(string[] row, int[] widths)
    {
        var cells = row.Take(4).Select((cell, c) => Fit(cell, widths[c]).PadRight(widths[c]));
        return string.Join("  ", cells) + "  " + row[4];
    }

    private static string Fit(string text, int width) =>
        text.Length <= width ? text : "…" + text[^(width - 1)..];
}
