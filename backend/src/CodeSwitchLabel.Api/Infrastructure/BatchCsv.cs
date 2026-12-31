using System.Data;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Api.Infrastructure;

internal static class BatchCsv
{
    private static string Cell(string? value)
    {
        value ??= "";
        // Spreadsheet readers can evaluate formulas even in quoted CSV fields.
        if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static async Task WriteAsync(CodeSwitchLabelDbContext db, HttpResponse response, string filename, BatchScriptQuery filter,
        Func<BatchScriptQuery, Task<PagedResult<ImportBatchScriptDto>>> load, CancellationToken ct)
    {
        // Every offset must refer to the same filtered set throughout the download.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var query = filter with { Page = 1, PageSize = 100 };
        var page = await load(query);
        response.ContentType = "text/csv; charset=utf-8";
        response.Headers.ContentDisposition = $"attachment; filename={filename}.csv";
        response.Headers.CacheControl = "no-store";
        await using var writer = new StreamWriter(response.Body, new UTF8Encoding(true), leaveOpen: true);
        await writer.WriteLineAsync("scriptId,csContent,viContent,domain,inventoryStatus,taskId,taskName,speakerName,reviewerName,errorReason");
        while (true)
        {
            foreach (var row in page.Items)
            {
                var line = string.Join(',', Cell(row.ScriptId), Cell(row.CsContent), Cell(row.ViContent),
                    Cell(row.Domain), Cell(row.InventoryStatus), Cell(row.TaskId?.ToString()), Cell(row.TaskName),
                    Cell(row.SpeakerName), Cell(row.ReviewerName), Cell(row.ErrorReason));
                await writer.WriteLineAsync(line.AsMemory(), ct);
            }
            if (!page.HasNext) break;
            query.Page++;
            page = await load(query);
        }
        await snapshot.CommitAsync(ct);
    }
}
