/*
檔案整體說明
目的與定位：定義 G1-7 發碼、兌換與分派使用的跨線資料，供 G1-5 管理員及會友註冊共同使用。
主要功能與流程：伺服器傳入已核對的教會與 Channel；首次未綁定 Webhook 可先傳入已驗 Channel、ChurchId 留空，持久服務再以邀請碼唯一解析正式教會。交接命令須由伺服器核對發碼者後建立。發碼結果僅供一次交付，兌換回執
帶正式邀請識別及由已驗來源事件衍生的 OperationId／WebhookEventId，供下游作業冪等與原事件讀回。請求與回執的診斷文字不展開邀請碼、個資或穩定識別。
使用邊界與維護：固定產品和組織由 Host 綁定。型別不核身、不保存全域資料或擁有資源。
明碼、LINE 主體和 Contact 只由當次伺服器流程持有，不能加入日誌或診斷。事件識別與回執的隔離及有界保存由服務負責。
*/
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.Invites;

/// <summary>支援的邀請目的，持久層須以已發布的選項語意轉換。</summary>
public enum InvitePurpose
{
    /// <summary>交給線 A 的管理員綁定流程。</summary>
    Administrator = 1,

    /// <summary>綁定已核對的既有會友。</summary>
    MemberBinding,

    /// <summary>接續代註冊的指定流程。</summary>
    ProxyRegistration
}

/// <summary>固定產品組織內已核對的發碼範圍，或首次 Webhook 的已驗 Channel 前置範圍。</summary>
/// <param name="ChurchId">正式教會帳戶。首次 Webhook 前置值可為空，兌換持久層必須由邀請 Active 鍵讀回正式教會。</param>
/// <param name="ChannelId">正式 Channel 資料列識別。</param>
public readonly record struct InviteScope(Guid ChurchId, Guid ChannelId)
{
    /// <summary>只輸出型別名稱，避免日誌展開教會及 Channel 的識別。</summary>
    public override string ToString() => nameof(InviteScope);
}

/// <summary>伺服器已授權的發碼命令，不能直接使用 HTTP 或 LINE 本文映射的資料。</summary>
/// <param name="Scope">發碼時已核對的教會與 Channel。</param>
/// <param name="Purpose">由發碼流程核定的用途。</param>
/// <param name="OperationId">伺服器為該次發碼意圖配置的穩定識別。遺失回覆時沿用同值。</param>
/// <param name="IssuerContactId">權威發碼者 Contact。經核准的系統開通沒有 Contact 時可為空。</param>
/// <param name="TargetContactId">已核對的指定會友。用途沒有指定會友時可為空。</param>
public sealed record InviteIssueRequest(InviteScope Scope, InvitePurpose Purpose, Guid OperationId, Guid? IssuerContactId,
    Guid? TargetContactId)
{
    /// <summary>
    /// 表示現任管理員發起的交接用途。發碼儲存以此區分原作業的效期，兌換仍交給既有管理員處理器。
    /// </summary>
    public bool IsAdministratorHandover { get; private init; }

    /// <summary>
    /// 由伺服器在重驗現任管理員與同教會 Channel 後建立交接發碼命令。
    /// 此命令不提供授權證明，也不接收客戶端指定的效期。
    /// </summary>
    /// <param name="scope">已驗證的正式教會及 Channel。</param>
    /// <param name="operationId">回覆遺失時沿用的伺服器原作業識別。</param>
    /// <param name="issuerContactId">已核對的現任管理員 Contact。</param>
    /// <returns>供原發碼服務使用的管理員交接命令。</returns>
    public static InviteIssueRequest ForAdministratorHandover(InviteScope scope, Guid operationId, Guid issuerContactId)
    {
        if (issuerContactId == Guid.Empty)
            throw new ArgumentException("交接邀請需要現任管理員。", nameof(issuerContactId));

        return new InviteIssueRequest(scope, InvitePurpose.Administrator, operationId, issuerContactId, null)
        {
            IsAdministratorHandover = true
        };
    }

    /// <summary>只輸出型別名稱，避免日誌展開身分欄位。</summary>
    public override string ToString() => nameof(InviteIssueRequest);
}

/// <summary>已保存的邀請與需交付的明碼，限發碼流程短暫持有。</summary>
/// <param name="InviteId">正式邀請識別，可用於授權撤銷。</param>
/// <param name="Code">一次性明碼。只交付給受邀人，不序列化至一般日誌或重試狀態。</param>
/// <param name="ExpiresAt">已保存的邀請到期時刻。</param>
public sealed record IssuedInvite(Guid InviteId, string Code, DateTimeOffset ExpiresAt)
{
    /// <summary>只輸出型別名稱，避免日誌展開明碼或邀請識別。</summary>
    public override string ToString() => nameof(IssuedInvite);
}

/// <summary>已驗證來源的兌換命令。明碼是唯一由訊息本文帶入的值。</summary>
/// <param name="Scope">Host 由已驗事件推導的 Channel；首次 Webhook 的 ChurchId 可為空，持久層須由邀請列唯一讀回正式教會。</param>
/// <param name="LineUserId">已驗證事件的 LINE 主體。</param>
/// <param name="OperationId">伺服器依正式來源事件產生的穩定識別，原事件重送沿用同值。</param>
/// <param name="Code">使用者輸入的一次性明碼，僅在本次呼叫使用。</param>
public sealed record InviteRedeemRequest(InviteScope Scope, string LineUserId, Guid OperationId, string Code)
{
    /// <summary>
    /// 驗簽邊界確認的 LINE 原事件識別，供持久交易核對原來源和衍生作業。非 webhook 的既有呼叫可以不提供。
    /// 此值只在當次伺服器命令流轉，不替代組織、教會、頻道或同案授權，也不進一般診斷。
    /// </summary>
    public string? SourceWebhookEventId { get; init; }

    /// <summary>只輸出型別名稱，避免日誌展開明碼或主體。</summary>
    public override string ToString() => nameof(InviteRedeemRequest);
}

/// <summary>權威儲存確認的兌換回執，供伺服器續辦已核定的用途。</summary>
/// <param name="InviteId">正式邀請主鍵，同一兌換的下游作業沿用它。</param>
/// <param name="Scope">權威邀請所屬教會和 Channel。</param>
/// <param name="Purpose">由保存的邀請讀回的用途。</param>
/// <param name="LineUserId">已回讀相符的 LINE 主體，僅供此次伺服器流程使用。</param>
/// <param name="TargetContactId">發碼時已核對的指定會友，續辦時仍需即時重驗。</param>
public sealed record InviteRedemption(Guid InviteId, InviteScope Scope, InvitePurpose Purpose, string LineUserId, Guid? TargetContactId)
{
    /// <summary>原已驗 Webhook 導出的伺服器操作識別，重送同一原事件必須沿用，供下游原子交易冪等。</summary>
    public Guid OperationId { get; init; }

    /// <summary>對應操作的已驗來源事件識別，只在本次伺服器流程使用，不進一般診斷。</summary>
    public string? SourceWebhookEventId { get; init; }

    /// <summary>只輸出型別名稱，避免日誌展開兌換身分。</summary>
    public override string ToString() => nameof(InviteRedemption);
}
