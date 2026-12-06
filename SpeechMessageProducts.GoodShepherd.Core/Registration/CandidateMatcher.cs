/*
檔案整體說明
目的與定位：供 G1-7 會友註冊按姓名及電話產生審核候選。依 GS-D4，這項比對不構成綁定授權。
主要功能與流程：從伺服器限定且完整的候選批次篩出同教會資料，先驗證正式識別，再以姓名
及電話格式值比對。多筆同名同電話候選保留各自的 Contact ID，結果只交付這些識別。
使用邊界與維護：呼叫端由已驗證主體推導教會，並在資料來源查詢套用相同範圍及筆數上限。
候選和驗證集合只活在單次操作內，無 I/O、快取、背景程序或持續資源。截斷或資料衝突
時拒絕整批，異常只提供固定原因，不含姓名、電話或正式識別。離線測試核對範圍、重複及完整性。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using SpeechMessageProducts.GoodShepherd.Core.Import;

namespace SpeechMessageProducts.GoodShepherd.Core.Registration;

/// <summary>伺服器資料來源的 Contact 投影，僅供單次候選比對，不能作為呼叫端授權依據。</summary>
/// <param name="ChurchId">來源 Contact 的正式教會識別。</param>
/// <param name="ContactId">非空的正式 Contact 主鍵。</param>
/// <param name="Name">來源姓名，舊資料缺值時無法成為匹配。</param>
/// <param name="Phone">來源電話，舊資料缺值時無法成為匹配。</param>
public readonly record struct RegistrationCandidate(Guid ChurchId, Guid ContactId, string? Name, string? Phone)
{
    /// <summary>傳回固定診斷名稱，避免一般插值輸出來源個資。</summary>
    public override string ToString() => nameof(RegistrationCandidate);
}

/// <summary>只產生供審核使用的同教會候選身分，沒有接受、拒絕或自動綁定操作。</summary>
public static class CandidateMatcher
{
    /// <summary>來源及單次比對共同使用的候選批次上限。超出時按資料來源異常處理。</summary>
    public const int MaximumRecords = 1000;

    /// <summary>驗證完整的同教會候選批次，交付獨立於輸入清單的唯讀正式 Contact ID。</summary>
    /// <param name="churchId">Host 從已驗證的上下文推導的教會識別，禁止取自表單。</param>
    /// <param name="name">註冊資料的姓名，去除首尾空白後逐字比對。</param>
    /// <param name="phone">註冊資料的電話，沿用匯入允許的格式正規化，保留前導零與加號。</param>
    /// <param name="records">單次操作擁有的候選批次，已由來源限制於授權教會及筆數上限。</param>
    /// <param name="hasMoreRecords">資料來源回報結果是否截斷。如有後續資料，不交付部分結果。</param>
    /// <param name="cancellationToken">當次操作的取消訊號，逐筆檢查及發布前再核對。</param>
    /// <returns>同教會的候選正式 ID，沒有命中時為空清單。任何結果都須經業務流程送審。</returns>
    public static IReadOnlyList<Guid> FindForReview(Guid churchId, string name, string phone,
        IReadOnlyList<RegistrationCandidate> records, bool hasMoreRecords = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (churchId == Guid.Empty) throw new ArgumentOutOfRangeException(nameof(churchId));
        if (records is null) throw new ArgumentNullException(nameof(records));
#else
        ArgumentOutOfRangeException.ThrowIfEqual(churchId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(records);
#endif
        if (hasMoreRecords || records.Count > MaximumRecords)
            throw new InvalidOperationException("會友比對來源未提供完整且有界的資料。");

        var (normalizedName, normalizedPhone) = Normalize(name, phone);

        var identities = new HashSet<Guid>();
        var matches = new List<Guid>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.ChurchId != churchId)
                continue;
            // 即使此列不會命中，重複的正式 ID 仍代表同教會這批來源資料不能發布。
            if (record.ContactId == Guid.Empty || !identities.Add(record.ContactId))
                throw new InvalidOperationException("會友比對來源含缺失或重複的正式識別。");
            if (string.Equals(record.Name?.Trim(), normalizedName, StringComparison.Ordinal) &&
                record.Phone is { } sourcePhone &&
                string.Equals(ImportValidator.NormalizePhone(sourcePhone), normalizedPhone, StringComparison.Ordinal))
                matches.Add(record.ContactId);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return matches.AsReadOnly();
    }

    /// <summary>統一候選查詢、比對與待審資料的姓名電話規則，避免三處採用不同的正規化。</summary>
    internal static (string Name, string Phone) Normalize(string name, string phone)
    {
        var normalizedName = name?.Trim();
        if (normalizedName is null || normalizedName.Length is 0 or > 50)
            throw new ArgumentException("會友比對的姓名無效。", nameof(name));
        foreach (var character in normalizedName)
            if (char.IsControl(character))
                throw new ArgumentException("會友比對的姓名無效。", nameof(name));
        var normalizedPhone = phone is null ? null : ImportValidator.NormalizePhone(phone);
        if (normalizedPhone is null)
            throw new ArgumentException("會友比對的電話無效。", nameof(phone));

        return (normalizedName, normalizedPhone);
    }
}
