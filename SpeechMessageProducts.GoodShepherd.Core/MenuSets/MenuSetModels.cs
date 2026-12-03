/*
檔案整體說明

目的與定位：定義 `IMenuSetService` 接收的建立／換版／清理請求，以及指定會友切換
宮格的請求純值。模型由 Core 呼叫端在完成伺服器授權後建立，不直接依賴 Web、LINE、
Dataverse、F4 排程器或任何供應商 SDK。

主要功能與流程：每個請求攜帶正式 Channel GUID、正式教會 GUID 與由伺服器產生、重試時
沿用的冪等鍵；會友切換另帶正式 Contact GUID 與固定 `MenuRole`。建構時拒絕空識別與
未知角色，屬性唯讀，避免 caller 在排程或非同步工作開始後改變操作本文。

使用邊界與維護：純值的有效格式不證明授權；HTTP 路由、postback 或用戶端提供的 Channel、
教會、Contact、角色與冪等鍵都不能作為權限依據。呼叫端須從 F6 身分與權威資料衍生完整範圍。
模型不含個資文字、token、圖片、可變集合或資源，沒有快取、清理或 Dispose 責任。
欄位變更須同步檢查介面相容性與兩目標測試。
*/
#nullable enable
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>建立、換版或清理單次操作的不可變識別；不是 Channel 或教會授權證明。</summary>
public sealed class MenuSetOperationRequest
{
    /// <summary>由伺服器權威設定推導的正式 Channel GUID。</summary>
    public Guid ChannelId { get; }

    /// <summary>由伺服器權威資料推導的教會正式 GUID。</summary>
    public Guid ChurchId { get; }

    /// <summary>由伺服器產生、同一業務意圖重試沿用的冪等鍵。</summary>
    public Guid IdempotencyKey { get; }

    /// <summary>建立並驗證單次教會宮格操作的純值輸入。</summary>
    /// <param name="channelId">已由伺服器解析的正式 Channel GUID，不可取自路由或 postback。</param>
    /// <param name="churchId">由伺服器資料核對的 account 正式 GUID；本物件本身不授權。</param>
    /// <param name="idempotencyKey">由伺服器產生且在重試時沿用的操作鍵，不可取自任意用戶端欄位。</param>
    /// <exception cref="ArgumentException">任一識別為空 GUID。</exception>
    public MenuSetOperationRequest(Guid channelId, Guid churchId, Guid idempotencyKey)
    {
        if (channelId == Guid.Empty)
            throw new ArgumentException("A channel identity is required.", nameof(channelId));
        if (churchId == Guid.Empty)
            throw new ArgumentException("A church identity is required.", nameof(churchId));
        if (idempotencyKey == Guid.Empty)
            throw new ArgumentException("A server operation key is required.", nameof(idempotencyKey));

        ChannelId = channelId;
        ChurchId = churchId;
        IdempotencyKey = idempotencyKey;
    }
}

/// <summary>切換單一會友宮格的不可變純值輸入；Contact 與角色仍須由伺服器重新授權。</summary>
public sealed class MenuSetMemberSwitchRequest
{
    /// <summary>由伺服器權威設定推導的正式 Channel GUID。</summary>
    public Guid ChannelId { get; }

    /// <summary>由伺服器權威資料推導的教會正式 GUID。</summary>
    public Guid ChurchId { get; }

    /// <summary>由伺服器查得且已核對教會歸屬的 Contact 正式 GUID。</summary>
    public Guid ContactId { get; }

    /// <summary>由伺服器產生、同一業務意圖重試沿用的冪等鍵。</summary>
    public Guid IdempotencyKey { get; }

    /// <summary>由伺服器角色與狀態判定的固定宮格代碼。</summary>
    public MenuRole MenuRole { get; }

    /// <summary>建立並驗證單一會友宮格切換的純值輸入。</summary>
    /// <param name="channelId">已由伺服器解析的正式 Channel GUID，不可取自路由或 postback。</param>
    /// <param name="churchId">由伺服器資料核對的 account 正式 GUID；本物件本身不授權。</param>
    /// <param name="contactId">已由伺服器讀回並核對教會歸屬的 Contact GUID。</param>
    /// <param name="idempotencyKey">由伺服器產生且在重試時沿用的操作鍵。</param>
    /// <param name="menuRole">伺服器判定的規劃書角色代碼，不接受用戶端權限提示。</param>
    /// <exception cref="ArgumentException">教會、Contact 或冪等鍵為空 GUID。</exception>
    /// <exception cref="ArgumentOutOfRangeException">宮格角色不是本檔定義的固定代碼。</exception>
    public MenuSetMemberSwitchRequest(Guid channelId, Guid churchId, Guid contactId, Guid idempotencyKey, MenuRole menuRole)
    {
        if (channelId == Guid.Empty)
            throw new ArgumentException("A channel identity is required.", nameof(channelId));
        if (churchId == Guid.Empty)
            throw new ArgumentException("A church identity is required.", nameof(churchId));
        if (contactId == Guid.Empty)
            throw new ArgumentException("A contact identity is required.", nameof(contactId));
        if (idempotencyKey == Guid.Empty)
            throw new ArgumentException("A server operation key is required.", nameof(idempotencyKey));
#if NET10_0_OR_GREATER
        if (!Enum.IsDefined(menuRole))
#else
        if (!Enum.IsDefined(typeof(MenuRole), menuRole))
#endif
            throw new ArgumentOutOfRangeException(nameof(menuRole));

        ChannelId = channelId;
        ChurchId = churchId;
        ContactId = contactId;
        IdempotencyKey = idempotencyKey;
        MenuRole = menuRole;
    }
}
