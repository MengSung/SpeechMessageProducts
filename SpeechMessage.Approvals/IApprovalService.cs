/*
 * 檔案整體說明
 * 目的與定位：F9 審核服務及 Web 組合根之間的窄契約；卡片建立、可選的平台同版首張卡續送、即時授權決定與已驗來源的 Actor 解析各有明確入口。
 * 主要功能與流程：建立回傳卡片，呼叫端另經 F5 權威 scope 送出；決定重驗 token、租戶與 F8，再以資料庫 RowVersion 原子更新。Actor resolver 只接受已驗 Webhook 的 Channel 與 source.userId。
 * 使用邊界與維護：介面不保存資料或連線；實作者每操作唯一持有短命 SDK 租約，SDK 完成後才 fault／Dispose，固定組織不能由 Actor 選路。呼叫端不得保存 bearer、來源或 Actor 到跨請求狀態。關閉須拒絕新操作並排空既有操作。
 */
using Microsoft.Xrm.Sdk;
using SpeechMessage.Access;

namespace SpeechMessage.Approvals;

/// <summary>共用審核入口；建立不猜收件人，決定不把 caller 提供的 Actor 當成授權結果。</summary>
public interface IApprovalService
{
    /// <summary>原子建立一個業務事件的審核單；同事件重建拒絕，未知提交不可換 ID 重送，明文憑證只回當次卡片。</summary>
    Task<ApprovalCard> CreateAsync(ApprovalRequest request, CancellationToken ct = default);

    /// <summary>驗證同租戶身分與即時權限後條件決定；已提交的成功不因晚到取消而改報取消。</summary>
    Task<ApprovalOutcome> DecideAsync(ApprovalDecisionInput input, Actor actor, CancellationToken ct = default);
}

/// <summary>可選的固定平台首張卡入口。只有 Host 核定的範圍及用途可建立或唯讀恢復相同待決審核。</summary>
public interface IPlatformApprovalCardService
{
    /// <summary>新建或恢復原事件及原效期。只有當前平台、同案同內容版本、待決未過期且重建摘要與資料庫一致時交付卡片。</summary>
    Task<ApprovalCard> CreateOrRecoverAsync(ApprovalRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Host 專用憑證重建器。只供已配置的平台 F9 流程，實作者必須隔離產品、組織、平台及業務事件。</summary>
public interface IPlatformApprovalCardProtector
{
    /// <summary>以正式審核 ID 及固定範圍產生限三十二位元組的憑證。金鑰與憑證不得留存於資料列或診斷。</summary>
    void Derive(Guid organizationId, Guid approvalId, ApprovalRequest request, Span<byte> credential);
}

/// <summary>在審核單的權威租戶內，將已驗 Channel 與 source.userId 解析為唯一有效 Contact；不使用 LIFF 目前租戶。</summary>
public interface IApprovalActorResolver
{
    /// <summary>只在固定產品與組織內查詢；零筆或多筆 Contact、Channel 配發不符均不得產生可信 Actor。</summary>
    Task<Actor?> ResolveAsync(Guid approvalId, string verifiedChannelKey, string sourceLineUserId, CancellationToken ct = default);
}

/// <summary>單次獨占 SDK 租約，由組合根轉接既有受管池；工廠必須提供有界傳輸逾時並驗證固定組織。</summary>
public interface IApprovalDataverseLease : IDisposable
{
    /// <summary>只有目前 owner 操作期間有效；不得保存或交其他請求使用。</summary>
    IOrganizationService Service { get; }

    /// <summary>不確定傳輸或操作故障後標記淘汰；SDK 返回後仍由同一 owner 確定 Dispose。</summary>
    void MarkFaulted();
}

/// <summary>資料庫已存在同一權威業務事件，拒絕重生一次性憑證；屬預期業務拒絕，不觸發系統例外告警。</summary>
public sealed class ApprovalEventAlreadyExistsException : InvalidOperationException
{
    /// <summary>只保存固定原因，不帶業務欄位、token 或遠端 SDK 本文，caller 不能據此重開審核。</summary>
    public ApprovalEventAlreadyExistsException() : base("The approval event already exists.") { }
}
