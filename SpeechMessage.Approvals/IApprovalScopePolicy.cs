/*
檔案整體說明
目的與定位：提供 F9 產品特定審核範圍與舊卡判斷的選擇性擴充點，讓新型業務範圍能沿用一次性憑據、版本、CAS 與生命週期。
主要功能與流程：service 先以固定伺服器組態分類 account 是否為平台範圍；只有明確註冊 policy 且範圍符合時，才把建立、已驗 Channel／來源解析及決定委派至平台權威檢查。policy 不在時保留既有教會路徑。
信任與隔離：任何 tenant、subject、Channel 或 user 都只是待查鍵。實作須由固定組織的 SDK 重新讀取 account、案件、平台 roster、Channel 及申請人關聯；不得由 postback 或候選直接授權。平台與教會範圍互斥。
資源與失敗：service 每次操作提供借入 IOrganizationService 與取消權杖；policy 不得保存服務、Entity、token、Actor 或跨操作狀態，所有查詢完成前呼叫不得返回。資料錯誤須 fail closed 並交原有 service 診斷與 lease owner 清理。
驗證方式：ApprovalServiceTests 驗證未註冊時教會既有行為不變；平台測試以偽造候選與精確權威讀回分別拒絕建立、解析及決定。此契約不建立新的推播出口。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Access;

namespace SpeechMessage.Approvals;

/// <summary>F9 可選的第二個受限範圍驗證器；未註冊時所有呼叫沿用既有教會驗證。</summary>
public interface IApprovalScopePolicy
{
    /// <summary>以組合根固定的 account ID 分類平台範圍，不讀任何 request 值。</summary>
    bool IsPlatformTenant(Guid tenantId);

    /// <summary>驗證建立候選屬於正確的平台案件與狀態，並確認該平台 account 可作 F8 範圍。</summary>
    Task<bool> ValidatePlatformCreateAsync(IOrganizationService service, ApprovalRequest request,
        CancellationToken cancellationToken);

    /// <summary>由平台案件、專屬 Channel、原申請人與 F8 roster 驗證已簽章事件來源，成功才回 Actor。</summary>
    Task<Actor?> ResolvePlatformActorAsync(IOrganizationService service, Guid tenantId, string approvalType,
        string subjectEntity, Guid subjectId, string verifiedChannelKey, string verifiedSourceLineUserId,
        CancellationToken cancellationToken);

    /// <summary>重新核對平台案件／用途及 Actor Contact 屬性；之後 F9 仍須執行 F8 即時 Update 權限。</summary>
    Task<bool> ValidatePlatformDecisionAsync(IOrganizationService service, Guid tenantId, string approvalType,
        string subjectEntity, Guid subjectId, Actor actor, CancellationToken cancellationToken);
}

/// <summary>僅供已驗憑證的 typed dispatch，在持久化前辨識仍在授權範圍內的案件補件。</summary>
public interface IApprovalTypedScopePolicy : IApprovalScopePolicy
{
    /// <summary>只有固定平台、正式案件與有效 Contact 均成立，才可用 StaleVersion 表示已有新版；其他拒絕只回 Forbidden。</summary>
    Task<ApprovalTypedDispatchStatus> ValidateTypedPlatformDecisionAsync(IOrganizationService service, Guid tenantId,
        string approvalType, string subjectEntity, Guid subjectId, Actor actor, CancellationToken cancellationToken);
}
