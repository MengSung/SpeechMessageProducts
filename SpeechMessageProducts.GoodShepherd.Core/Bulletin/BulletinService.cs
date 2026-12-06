/*
檔案整體說明
目的與定位：G1-9 佈告寫入規則，準備草稿及發布、下架的狀態候選，與會友查詢共用正式狀態。
主要功能與流程：以伺服器作業識別及已授權教會產生穩定草稿代碼，依已發布欄位限制驗證內容。
針對同教會權威正式列準備狀態轉換，保留正式主鍵與首次發布時間，並拒絕過期草稿及非法轉換。
使用邊界與維護：Host 先驗組織、教會、操作者、權限與群組歸屬。儲存端必須用正式替代鍵、
列版本及同交易稽核提交，重送沿原作業確認；本檔只計算單次候選，沒有 I/O、快取、
時鐘或非同步資源。雙目標合成測試核對資料限制、狀態與已發布讀取邊界。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Bulletin;

/// <summary>經 Host 查回並核對所屬組織的正式小組識別，供同教會寫入再核對。</summary>
/// <param name="ChurchId">小組所屬教會主鍵。</param>
/// <param name="Id">有效小組的正式主鍵。</param>
public readonly record struct BulletinGroup(Guid ChurchId, Guid Id)
{
    /// <summary>回傳固定型別名稱，避免例外診斷帶入教會或小組識別。</summary>
    public override string ToString() => nameof(BulletinGroup);
}

/// <summary>經驗證的新草稿欄位，正式主鍵與列版本由持久層確認後另行取得。</summary>
/// <param name="ChurchId">已授權教會主鍵。</param>
/// <param name="Code">本教會及伺服器作業的固定代碼，與教會欄位構成替代鍵。</param>
/// <param name="Title">裁去首尾空白的佈告標題。</param>
/// <param name="Body">可選全文，保留原有文字及排版。</param>
/// <param name="Audience">伺服器核對後的讀取對象。</param>
/// <param name="GroupId">指定小組對象對應的正式小組主鍵，其他對象保持空白。</param>
public readonly record struct BulletinDraft(Guid ChurchId, string Code, string Title, string? Body,
    BulletinAudience Audience, Guid? GroupId)
{
    /// <summary>回傳固定型別名稱，避免診斷輸出尚未發布的內容。</summary>
    public override string ToString() => nameof(BulletinDraft);
}

/// <summary>計算 G1-9 草稿及發布狀態候選，Host 以同教會的權威資料完成交易。</summary>
public static class BulletinService
{
    /// <summary>以同教會同伺服器作業生成原草稿碼，檢查欄位容量與受眾。</summary>
    /// <param name="churchId">Host 由當次授權取得的正式教會。</param>
    /// <param name="operationId">伺服器產生並驗證歸屬的草稿作業，重送沿用原值。</param>
    /// <param name="title">待保存標題，先裁去首尾空白再檢查欄位大小。</param>
    /// <param name="body">待保存內容，支援至多四千個 UTF-16 字元。</param>
    /// <param name="audience">待保存的公告對象。</param>
    /// <param name="group">由 Host 權威查詢取得的小組歸屬。其他對象不帶小組。</param>
    /// <returns>用於條件建立的新草稿。遇既有代碼，持久層須核對是否為原作業。</returns>
    public static BulletinDraft PrepareDraft(Guid churchId, Guid operationId, string title, string? body,
        BulletinAudience audience, BulletinGroup? group)
    {
        if (churchId == Guid.Empty || operationId == Guid.Empty)
            throw new ArgumentException("草稿缺少已授權教會或伺服器作業。");

        var normalized = title?.Trim();
        if (normalized is not { Length: >= 1 and <= 100 })
            throw new ArgumentException("佈告標題必須為一至一百個字元。", nameof(title));
        if (body is { Length: > 4000 })
            throw new ArgumentException("佈告內容超出欄位容量。", nameof(body));
        if (!ValidAudience(audience, group?.Id) || group is { } selected && selected.ChurchId != churchId)
            throw new ArgumentException("佈告受眾或小組歸屬不符。", nameof(group));

        var code = DeterministicGuid.Create("gs2.bulletin.draft.v1", churchId, operationId).ToString("D");
        return new BulletinDraft(churchId, code, normalized, body, audience, group?.Id);
    }

    /// <summary>準備發布同教會草稿。已發布列可沿原時刻讀回，草稿須尚未到期。</summary>
    /// <param name="churchId">當次已授權教會主鍵。</param>
    /// <param name="current">同一次權威查詢取得的正式佈告列。</param>
    /// <param name="now">伺服器確認的當次時間。</param>
    /// <returns>應依原列版本提交的候選，已發布重送則返回原列。</returns>
    public static BulletinRow Publish(Guid churchId, BulletinRow current, DateTimeOffset now)
    {
        ValidateScope(churchId, current);
        if (current.Status == BulletinStatus.Published && current.PublishedAt is not null)
            return current;

        if (current.Status != BulletinStatus.Draft || current.PublishedAt is not null || current.ExpiresAt <= now)
            throw new InvalidOperationException("此佈告狀態或期限無法發布。");

        return current with { Status = BulletinStatus.Published, PublishedAt = now.ToUniversalTime() };
    }

    /// <summary>準備下架曾發布的同教會正式佈告，保留首次發布時間及正式主鍵。</summary>
    /// <param name="churchId">當次已授權教會主鍵。</param>
    /// <param name="current">同一次權威查詢取得的正式佈告列。</param>
    /// <returns>應依原列版本提交的下架候選，已下架重送則返回原列。</returns>
    public static BulletinRow Withdraw(Guid churchId, BulletinRow current)
    {
        ValidateScope(churchId, current);
        if (current.PublishedAt is null || current.Status is not (BulletinStatus.Published or BulletinStatus.Withdrawn))
            throw new InvalidOperationException("此佈告狀態無法下架。");

        return current.Status == BulletinStatus.Withdrawn ? current : current with { Status = BulletinStatus.Withdrawn };
    }

    /// <summary>任何正式狀態操作都以原主鍵與教會歸屬為界，並拒絕不完整的受眾欄位。</summary>
    private static void ValidateScope(Guid churchId, BulletinRow current)
    {
        if (churchId == Guid.Empty || current.ChurchId != churchId || current.Id == Guid.Empty ||
            !ValidAudience(current.Audience, current.GroupId))
            throw new InvalidOperationException("佈告正式識別、教會或受眾不符。");
    }

    /// <summary>只允許已知受眾，指定小組必須攜帶正式識別，其他對象保持空白。</summary>
    private static bool ValidAudience(BulletinAudience audience, Guid? groupId) => audience switch
    {
        BulletinAudience.Everyone or BulletinAudience.Coworkers or BulletinAudience.GroupLeaders => groupId is null,
        BulletinAudience.Group => groupId is { } id && id != Guid.Empty,
        _ => false
    };
}
