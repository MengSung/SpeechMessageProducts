/*
 * 檔案整體說明
 *
 * 目的與定位：保存 G1-2 營運審核所需的 GS-D14 三項申請人資格核驗結果，供 TenantApplication
 * 純模型承載及審核服務判斷。G1-1 新建申請必須以全 false 清單起始。
 *
 * 主要功能與流程：三個唯讀旗標分別表示統編或立案資料及名稱比對、透過教會公開電話回撥、
 * 申請人代表聲明。IsComplete 僅在三項皆完成時為 true。Items 每次建立唯讀且 detached 的
 * 三值快照，呼叫端不得藉由集合轉型修改清單內部狀態。
 *
 * 使用邊界與維護：每個核驗項目最多保留最近一次操作的核驗者、UTC 時間與遞增序號，不保存電話內容。
 * 核驗者識別只供權威案件稽核，由資料庫的案件保留政策管理；卡片與一般結果不可投影此值。
 * 項目序號、已驗 Webhook 事件識別與核驗目標須在同一個案件 CAS 內保存。
 * 模型沒有外部資源、共享可變狀態、背景工作或跨操作保留。
 * 新增核驗項目前需同步規劃書、資料欄位與核准完整性規則，避免清單與審核門檻分歧。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>三個固定核驗按鈕代碼對應的業務項目，提交端不能新增其他核驗欄位。</summary>
public enum VerificationItem
{
    /// <summary>查證統編或立案資料及名稱。</summary>
    IdentityAndName,
    /// <summary>使用教會公開電話回撥。</summary>
    PublicPhoneCallback,
    /// <summary>核對申請人代表聲明。</summary>
    AuthorizedRepresentative
}

/// <summary>同一項目的最近一次勾選或取消紀錄，供資料庫保存及控制卡片重播。</summary>
public sealed class VerificationAudit
{
    /// <summary>建立一次操作的稽核證據，拒絕無效的序號、LINE 識別及非 UTC 時間。</summary>
    /// <param name="eventId">固定平台已驗簽 LINE Webhook 事件 ID，供相同事件重送時核對。</param>
    /// <param name="revision">該核驗項目單調遞增的操作序號，必須大於零。</param>
    /// <param name="operatorLineUserId">由已驗 Channel 事件解析並經 F8 驗權的操作人 LINE ID。</param>
    /// <param name="recordedAtUtc">服務端記錄之零時差 UTC 操作時間。</param>
    public VerificationAudit(string eventId, int revision, string operatorLineUserId, DateTimeOffset recordedAtUtc)
    {
        if (!IsValidEvent(eventId)) throw new ArgumentException("Invalid verification event identity.", nameof(eventId));
#if NETFRAMEWORK
        if (revision <= 0) throw new ArgumentOutOfRangeException(nameof(revision));
#else
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
#endif
        if (!IsValidOperator(operatorLineUserId))
            throw new ArgumentException("Invalid operator identity.", nameof(operatorLineUserId));
        if (recordedAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Verification audit requires UTC.", nameof(recordedAtUtc));
        EventId = eventId;
        Revision = revision;
        OperatorLineUserId = operatorLineUserId;
        RecordedAtUtc = recordedAtUtc;
    }

    /// <summary>已驗來源的事件識別，與此次核驗結果一同保存。</summary>
    public string EventId { get; }
    /// <summary>該項目單調遞增的操作序號，由核驗服務受資料列 CAS 保護。</summary>
    public int Revision { get; }
    /// <summary>由已驗證的平台 Channel 事件及營運身分解析提供的核驗者 LINE 識別。</summary>
    public string OperatorLineUserId { get; }
    /// <summary>伺服器記錄的 UTC 核驗或取消時間。</summary>
    public DateTimeOffset RecordedAtUtc { get; }

    /// <summary>只檢查 LINE userId 的正式格式，授權仍由服務的角色和來源驗證負責。</summary>
    internal static bool IsValidOperator(string? value)
    {
        if (value is null || value.Length != 33 || value[0] != 'U') return false;
        for (int index = 1; index < value.Length; index++)
        {
            char digit = value[index];
            if (digit is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        }
        return true;
    }

    /// <summary>沿用 Webhook 事件識別的 ASCII 範圍及長度，身分由上游驗簽保證。</summary>
    internal static bool IsValidEvent(string? value)
    {
        if (value is not { Length: > 0 and <= 64 }) return false;
        foreach (char c in value)
            if (c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.')) return false;
        return true;
    }
}

/// <summary>不可變的 GS-D14 三項申請人資格核驗結果。</summary>
public sealed class VerificationChecklist
{
    /// <summary>以核驗結果建立清單；無參數建構式建立 G1-1 所需的全未核驗值。</summary>
    /// <param name="identityAndNameVerified">統編或立案資料可查且名稱相符。</param>
    /// <param name="publicPhoneCallbackVerified">已透過非申請人提供的公開電話完成回撥。</param>
    /// <param name="authorizedRepresentativeDeclared">申請人已聲明為教會授權代表。</param>
    /// <param name="identityAudit">統編或立案資料項目最近一次核驗稽核，沒有紀錄時為 null。</param>
    /// <param name="callbackAudit">公開電話回撥項目最近一次核驗稽核，沒有紀錄時為 null。</param>
    /// <param name="representativeAudit">代表聲明項目最近一次核驗稽核，沒有紀錄時為 null。</param>
    public VerificationChecklist(bool identityAndNameVerified = false,
        bool publicPhoneCallbackVerified = false, bool authorizedRepresentativeDeclared = false,
        VerificationAudit? identityAudit = null, VerificationAudit? callbackAudit = null,
        VerificationAudit? representativeAudit = null)
    {
        IdentityAndNameVerified = identityAndNameVerified;
        PublicPhoneCallbackVerified = publicPhoneCallbackVerified;
        AuthorizedRepresentativeDeclared = authorizedRepresentativeDeclared;
        IdentityAudit = identityAudit;
        CallbackAudit = callbackAudit;
        RepresentativeAudit = representativeAudit;
    }

    /// <summary>統編或立案證明及名稱相符的核驗結果。</summary>
    public bool IdentityAndNameVerified { get; }

    /// <summary>以教會公開電話回撥完成資格核驗的結果。</summary>
    public bool PublicPhoneCallbackVerified { get; }

    /// <summary>申請人授權代表聲明的核驗結果。</summary>
    public bool AuthorizedRepresentativeDeclared { get; }

    /// <summary>統編或立案證明項目的最近核驗操作，未操作或歷史件缺證據時為 null。</summary>
    public VerificationAudit? IdentityAudit { get; }
    /// <summary>公開電話項目的最近核驗操作，與該項旗標一同保存。</summary>
    public VerificationAudit? CallbackAudit { get; }
    /// <summary>代表聲明項目的最近核驗操作，與該項旗標一同保存。</summary>
    public VerificationAudit? RepresentativeAudit { get; }

    /// <summary>由權威清單取得當前項目序號，首次操作前為 0。</summary>
    public int GetRevision(VerificationItem item) => item switch
    {
        VerificationItem.IdentityAndName => IdentityAudit?.Revision ?? 0,
        VerificationItem.PublicPhoneCallback => CallbackAudit?.Revision ?? 0,
        VerificationItem.AuthorizedRepresentative => RepresentativeAudit?.Revision ?? 0,
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    /// <summary>取得指定項目目前的權威核驗狀態。</summary>
    public bool IsVerified(VerificationItem item) => item switch
    {
        VerificationItem.IdentityAndName => IdentityAndNameVerified,
        VerificationItem.PublicPhoneCallback => PublicPhoneCallbackVerified,
        VerificationItem.AuthorizedRepresentative => AuthorizedRepresentativeDeclared,
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    /// <summary>保存指定項目的明確目標與稽核，其餘值沿用權威快照。</summary>
    public VerificationChecklist Set(VerificationItem item, bool verified, VerificationAudit audit) => item switch
    {
        VerificationItem.IdentityAndName => new(verified, PublicPhoneCallbackVerified,
            AuthorizedRepresentativeDeclared, audit, CallbackAudit, RepresentativeAudit),
        VerificationItem.PublicPhoneCallback => new(IdentityAndNameVerified, verified,
            AuthorizedRepresentativeDeclared, IdentityAudit, audit, RepresentativeAudit),
        VerificationItem.AuthorizedRepresentative => new(IdentityAndNameVerified, PublicPhoneCallbackVerified,
            verified, IdentityAudit, CallbackAudit, audit),
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    /// <summary>只有三項核驗都完成才允許後續核准流程。</summary>
    public bool IsComplete => IdentityAndNameVerified && PublicPhoneCallbackVerified &&
        AuthorizedRepresentativeDeclared;

    /// <summary>取得順序固定的 detached 唯讀核驗旗標快照。</summary>
    public IReadOnlyList<bool> Items => new ReadOnlyCollection<bool>(new[]
    {
        IdentityAndNameVerified,
        PublicPhoneCallbackVerified,
        AuthorizedRepresentativeDeclared
    });
}
