/*
檔案整體說明
目的與定位：定義 G1-8 確認結果，以及 Dataverse 批次備註的無個資計數格式。
主要流程：成功交付正式批次 ID、SHA-256 與建立／更新／略過計數。驗證失敗只發布去識別錯誤。
使用邊界與維護：不保存原始位元組、會友、授權或 SDK 參照。重送讀到不明或損壞的摘要會停止，
避免把缺值判成已完成。每個結果是當次運算的純值，沒有資源所有權或背景作業。
*/
using System;
using System.Collections.Generic;
using System.Globalization;

namespace SpeechMessageProducts.GoodShepherd.Core.Import;

/// <summary>只公開正式批次身分、筆數與去識別驗證結果。</summary>
public sealed class ImportSummary
{
    /// <summary>由完整交易成功回應或已驗過的權威批次建立。</summary>
    internal ImportSummary(Guid jobId, string hash, int created, int updated, int skipped, bool replay,
        IReadOnlyList<ImportIssue> issues)
    {
        JobId = jobId;
        FileSha256 = hash;
        CreatedCount = created;
        UpdatedCount = updated;
        SkippedCount = skipped;
        IsReplay = replay;
        Issues = issues;
    }

    /// <summary>由資料庫承載的本次完成批次 ID。驗證失敗保留空值。</summary>
    public Guid JobId { get; }

    /// <summary>所處理檔案的固定大寫 SHA-256。</summary>
    public string FileSha256 { get; }

    /// <summary>完成交易才發布新增會友數。</summary>
    public int CreatedCount { get; }

    /// <summary>完成交易才發布更新會友數。</summary>
    public int UpdatedCount { get; }

    /// <summary>已符合匯入值的會友數。</summary>
    public int SkippedCount { get; }

    /// <summary>同檔重送經權威讀回的完成結果。</summary>
    public bool IsReplay { get; }

    /// <summary>去識別的錯誤行號與固定代碼，供呼叫端顯示。</summary>
    public IReadOnlyList<ImportIssue> Issues { get; }

    /// <summary>核心驗證拒絕的固定結果，任何欄位錯誤皆不交付部分成功資訊。</summary>
    internal static ImportSummary Reject(ImportPreview preview) =>
        new(Guid.Empty, preview.FileSha256, 0, 0, 0, false, preview.Issues);

    /// <summary>持久化只包含三種計數，使用固定文化避免伺服器語系改變格式。</summary>
    internal string EncodeCounts() =>
        string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", CreatedCount, UpdatedCount, SkippedCount);

    /// <summary>從同一核對過的批次恢復計數。缺欄、有多餘資料或筆數不符均拒絕。</summary>
    internal static ImportSummary Replay(Guid id, string hash, int rowCount, string? encoded)
    {
        var parts = encoded?.Split(',');
        if (parts is not { Length: 3 } ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var created) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var updated) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var skipped) ||
            (long)created + updated + skipped != rowCount)
            throw new InvalidOperationException("Member import summary is incomplete.");
        return new ImportSummary(id, hash, created, updated, skipped, true, Array.Empty<ImportIssue>());
    }
}
