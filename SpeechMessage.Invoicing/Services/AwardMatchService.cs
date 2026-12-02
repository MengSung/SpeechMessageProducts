/*
檔案整體說明
目的與定位：執行 E0504 中獎名單讀取、完整候選驗證及同賣方發票匹配的應用服務。
主要流程：await foreach 單一擁有來源列舉，最多保留固定上限候選；先驗證全部列的期別、A/Y/Z/X、發票號碼及唯一穩定鍵，來源正常結束後才把不可變發布候選交給 SQL 單交易處理。Y 類型明確回報需賣方處理。
使用邊界與維護：來源只在傳入的已授權 SellerScope 下讀取；候選集合只在本次呼叫存活，不作共享快取。await foreach 負責釋放來源 reader／stream，任何故障或取消都不呼叫發布。服務不保留 Session、連線、背景工作或來源物件以外的使用者狀態。
失敗與驗證：期別固定為三碼民國年加偶數月；格式錯誤、同號重複或超過 100,000 列立即拒絕。SQL 端再次做完整賣方匹配及唯一鍵檢查。EiSql 測試注入列舉中途故障並驗證零部分寫入及 Y 標記。
*/
using System.Collections.Immutable;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>先完整讀取及驗證 E0504，再原子發布與該賣方發票相符的中獎結果。</summary>
/// <param name="source">由組合根提供的 E0504 資料來源；每個列舉由本次 await foreach 取得並釋放。</param>
/// <param name="store">執行授權賣方匹配與單交易發布的持久化邊界。</param>
public sealed class AwardMatchService(IAwardListSource source, IAwardAndReconciliationStore store)
{
    /// <summary>避免外部或錯誤資料源以無界串流耗盡服務記憶體。</summary>
    private const int MaximumEntries = 100_000;

    /// <summary>讀取整份 E0504 並驗證完成後才發布；來源中途故障或取消不會寫入部分名單。</summary>
    /// <param name="scope">已由伺服器解析並授權的完整賣方範圍。</param>
    /// <param name="yearMonth">民國年三碼及偶數月份兩碼，例如 11502。</param>
    /// <param name="cancellationToken">取消讀取或發布，未提交交易由 SQL 儲存層回滾。</param>
    /// <returns>同賣方匹配數及需賣方處理的 Y 紙本數。</returns>
    public async Task<AwardMatchResult> ImportAsync(SellerScope scope, string yearMonth,
        CancellationToken cancellationToken)
    {
        ValidatePeriod(yearMonth);
        if (scope.SellerId == Guid.Empty) throw new UnauthorizedAccessException("An authorized invoice seller scope is required.");

        var candidates = ImmutableArray.CreateBuilder<AwardRecordCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var entry in source.ReadAsync(scope, yearMonth, cancellationToken)
            .WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (candidates.Count >= MaximumEntries) throw new InvalidDataException("The award list exceeds its entry limit.");
            if (entry is null || !string.Equals(entry.YearMonth, yearMonth, StringComparison.Ordinal)
                || !IsInvoiceNumber(entry.InvoiceNumber) || entry.ListType is not ('A' or 'Y' or 'Z' or 'X'))
            {
                throw new InvalidDataException("The award list contains an invalid period, invoice number, or list type.");
            }

            if (!seen.Add(entry.InvoiceNumber)) throw new InvalidDataException("The award list contains a duplicate invoice identity.");
            candidates.Add(new AwardRecordCandidate(entry.InvoiceNumber, entry.ListType));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await store.PublishAwardsAsync(scope, new AwardPublication(yearMonth, candidates.ToImmutable()),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只接受臺灣期別使用的三碼民國年與偶數月份，不以伺服器時區或寬鬆解析修正輸入。</summary>
    private static void ValidatePeriod(string? value)
    {
        if (value is not { Length: 5 } || !value.All(char.IsAsciiDigit)
            || value.AsSpan(0, 3).SequenceEqual("000")
            || !int.TryParse(value.AsSpan(3, 2), out var month) || month is < 2 or > 12 || month % 2 != 0)
        {
            throw new ArgumentException("A valid ROC invoice period is required.", nameof(value));
        }
    }

    /// <summary>限制為 MIG 發票號碼的兩個大寫英文字母及八位數字。</summary>
    private static bool IsInvoiceNumber(string? value) => value is { Length: 10 }
        && char.IsAsciiLetterUpper(value[0]) && char.IsAsciiLetterUpper(value[1])
        && value.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;
}
