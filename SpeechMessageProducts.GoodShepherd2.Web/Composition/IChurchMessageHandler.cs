/*
檔案整體說明
目的與定位：定義好牧人 2.0 教會 Channel 功能 handler 的 Web 組合邊界，供線 A、B、C 在各自 Composition 入口註冊。
主要功能與流程：組合根以固定名稱、優先序和 postback 前綴描述 handler；Dispatcher 保留 F9 `ap=`，並對單筆已驗
WebhookEnvelope 選擇至多一個最適用的 handler，完整 await 後才讓 bounded queue 釋放本事件 scope 與容量。
信任與隔離：Channel 驗簽不等於教會授權。handler 必須以 F6 ID Token／事件 userId 依 F6→Contact→Account
推導教會並依 F8 驗角色，不可採用事件、文字、postback 或 route 中的 caller tenant。Envelope、ReplyToken 及
使用者資料只借用至 HandleAsync 結束，不得保存至 singleton、static、cache 或另一事件。
資源與失敗：handler 不得 fire-and-forget；須觀察 caller／queue cancellation，於返回前排空子工作和借入資源。
真正故障原樣拋出交既有 queue diagnostics；未匹配事件不 Reply、不 Push。驗證由 CompositionTests 及整合 queue 測試負責。
*/
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;

namespace SpeechMessageProducts.GoodShepherd2.Web.Composition;

/// <summary>單次教會 Channel 訊息的可選功能處理器；不得保存事件身分、tenant 或 scoped 服務至下一事件。</summary>
internal interface IChurchMessageHandler
{
    /// <summary>組合內唯一穩定名稱，只供啟動診斷，不可含使用者或教會資料。</summary>
    string Name { get; }

    /// <summary>多個合法候選的固定優先序；數值只在當次組合內比較。</summary>
    int Priority { get; }

    /// <summary>此 handler 負責的 postback 字面前綴；文字事件可使用空集合並以 CanHandle 判斷。</summary>
    IReadOnlyCollection<string> PostbackPrefixes { get; }

    /// <summary>以已驗 envelope 判斷當次事件是否屬於此功能；postback 命中時必須符合已宣告前綴，不得攔截保留 F9 前綴。</summary>
    /// <param name="envelope">由 Webhook adapter 驗簽後建立並由本次 queue scope 持有的不可變事件。</param>
    /// <returns>本 handler 是否可處理事件；相交候選由 Dispatcher 依優先序選擇，同優先序衝突 fail closed。</returns>
    bool CanHandle(WebhookEnvelope envelope);

    /// <summary>完整處理一筆事件並等待所有子工作完成；返回前不得留下 timer、task、subscription 或外借 lease。</summary>
    /// <param name="envelope">只借用至本次呼叫完成的事件資料，不能跨 request 或 event 保留。</param>
    /// <param name="cancellationToken">Webhook queue 的事件期限與 Host drain token；取消時仍須確定釋放本 handler 資源。</param>
    /// <returns>包含所有 I/O 及清理的可觀察工作；真正故障須保留 Exception 原樣傳播。</returns>
    ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken);
}
