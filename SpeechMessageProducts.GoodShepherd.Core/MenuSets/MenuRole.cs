/*
檔案整體說明

目的與定位：定義好牧人 2.0 宮格規格使用的固定角色／狀態代碼，供 Core 的宮格服務、
規劃器與 MenuSync 共享。這些代碼描述要選用哪種宮格，不表示呼叫者已通過授權。

主要功能與流程：代碼對應規劃書 11.2 的七種一般宮格、兩種試用行政宮格及三種
Channel 共用宮格。管理流程須先由伺服器從已核身 Contact、教會、角色及訂閱狀態
判定代碼，再交給宮格服務處理；用戶端不得自行指定角色代碼以取得較高權限。

使用邊界與維護：本檔只含編譯期固定值，沒有 request、Session、快取、連線、背景工作
或可處置資源。新增值必須同步核對規劃書 11.2、模板 manifest、MenuSync、穩定 alias
與 G1-4 測試；不能重編既有數值，也不能把顯示名稱當成角色識別。
*/
namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>規劃書 11.2 的固定宮格角色與 Channel 共用狀態代碼，不是授權票證。</summary>
public enum MenuRole
{
    /// <summary>①：尚未綁定或註冊／審核中的人。</summary>
    RegistrationReview = 1,
    /// <summary>②：一般會友。</summary>
    Member = 2,
    /// <summary>③：小組長。</summary>
    GroupLeader = 3,
    /// <summary>④：同工的會友服務頁。</summary>
    StaffMemberService = 4,
    /// <summary>⑤：同工行政管理頁。</summary>
    StaffAdministration = 5,
    /// <summary>⑥：小組長同工的會友服務頁。</summary>
    GroupLeaderMemberService = 6,
    /// <summary>⑦：小組長同工的行政管理頁。</summary>
    GroupLeaderAdministration = 7,
    /// <summary>⑤T：試用中的同工行政管理頁。</summary>
    TrialStaffAdministration = 8,
    /// <summary>⑦T：試用中的小組長同工行政管理頁。</summary>
    TrialGroupLeaderAdministration = 9,
    /// <summary>M0：尚未選教會或帳號停用時使用的 Channel 預設頁。</summary>
    ChannelDefault = 10,
    /// <summary>S-A：服務暫停時供管理員使用的 Channel 共用頁。</summary>
    ServiceSuspendedAdministrator = 11,
    /// <summary>S-M：服務暫停時供其他使用者使用的 Channel 共用頁。</summary>
    ServiceSuspendedMember = 12
}
