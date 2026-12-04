/*
 * 檔案整體說明
 * 目的與定位：提供 F9 已驗簽事件的選擇性 typed-dispatch 擴充契約，供產品在不改變既有 F9 核准／駁回入口下處理固定類型事件。
 * 主要功能與流程：DataverseApprovalService 在驗證一次性 token、固定產品／租戶、平台 scope、已驗 Channel／來源及 F8 即時權限後，將完整權威 F9 列投影成 ApprovalTypedEvent，再交給本次呼叫提供的 handler。handler 必須從持久化事件資料解析業務動作，不得讀取 postback 的項目或目標值。
 * 使用邊界與維護：事件純值只存續於當次 await；介面不保存 SDK、Actor、來源、token、Entity 或跨請求狀態。F9 CAS 已完成而產品 CAS 中斷時，只有同一 F9 ID 與完全相同的持久化事件可再次分派；handler 必須以事件 ID 作產品端冪等鍵。未註冊 handler 的現有 F9 路徑不變。
 * 失敗與驗證：無效 token／scope／決定回傳封閉結果，SDK 與 handler 真故障保留例外並由 F9 lease owner 完成 fault／Dispose。ApprovalServiceTests 驗證平台範圍、事件識別、CAS 衝突恢復、不同事件拒絕及租約排空；離線測試不代表 Dataverse 或 LINE 實機。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Access;

namespace SpeechMessage.Approvals;

/// <summary>由權威 F9 列投影的不可變 typed event；呼叫端不得由 postback 重建事件內容。</summary>
public sealed record ApprovalTypedEvent(Guid ApprovalId, Guid TenantId, string Type, string SubjectEntity,
    Guid SubjectId, string ApproverFeature)
{
    /// <summary>遮罩可連回業務記錄的租戶與主體識別，避免診斷意外保留跨租戶資料。</summary>
    public override string ToString() => "ApprovalTypedEvent(***)";
}

/// <summary>typed-dispatch 的固定結果；預期拒絕不使用例外或含資料本文的訊息。</summary>
public enum ApprovalTypedDispatchStatus
{
    /// <summary>持久化事件不屬於此產品 handler，呼叫端可執行原有 F9 路徑。</summary>
    NotHandled,
    /// <summary>產品 handler 已完成本次事件操作。</summary>
    Applied,
    /// <summary>相同 F9 事件已完成，冪等重播未再次改變產品狀態。</summary>
    AlreadyProcessed,
    /// <summary>目前已驗身分不具備事件的必要 F8／scope 權限。</summary>
    Forbidden,
    /// <summary>事件憑證已到期。</summary>
    Expired,
    /// <summary>token、事件內容或決定格式無效。</summary>
    Invalid,
    /// <summary>產品資料列版本已前進，且目前事件不能恢復該 CAS。</summary>
    StaleVersion
}

/// <summary>typed handler 執行結果的最小回傳純值。</summary>
public sealed record ApprovalTypedDispatchResult(ApprovalTypedDispatchStatus Status);

/// <summary>單次 typed F9 操作的產品處理器；實作者不保存本次事件或 Actor。</summary>
public interface IApprovalTypedEventProcessor
{
    /// <summary>僅依權威 F9 type 與固定 subject schema 判斷是否支援，不讀取呼叫端 postback 字串。</summary>
    bool CanHandle(ApprovalTypedEvent approvalEvent);

    /// <summary>在 F9 CAS 後執行產品 CAS；event ID、subject 及版本皆取自同一筆已驗證記錄。</summary>
    Task<ApprovalTypedDispatchStatus> HandleAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        string verifiedSourceLineUserId, CancellationToken cancellationToken);
}

/// <summary>共用 F9 的選擇性 typed-dispatch 入口；不改動既有審核服務與 Actor resolver 簽章。</summary>
public interface IApprovalTypedEventDispatcher
{
    /// <summary>驗證並消耗 F9 一次性事件後呼叫處理器；CAS 已提交但處理器中斷時只允許同一事件恢復。</summary>
    Task<ApprovalTypedDispatchResult> DispatchAsync(ApprovalDecisionInput input, string verifiedChannelKey,
        string sourceLineUserId, IApprovalTypedEventProcessor processor, CancellationToken cancellationToken = default);
}
