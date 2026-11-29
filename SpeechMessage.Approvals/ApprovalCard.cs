/*
 * 檔案整體說明
 * 目的與定位：F9 建立後交給呼叫端的當次卡片，包含正式審核 ID、UTC 到期時間及可供 F5 推播的 Flex；不猜測收件人或自行呼叫 LINE。
 * 主要功能與流程：保留已分離的建立候選及一次性明文 token，Messages 每次重建完整 SDK 圖形，呼叫端修改某次結果不影響其他結果；postback 只帶固定格式，不將顯示內容當身分。
 * 使用邊界與維護：token 只有此卡片與當次發送流程持有，D365 僅保存 hash；不得記錄、快取或跨請求保留。純 DTO 沒有可釋放資源，參照由呼叫端於發送完成後丟棄；卡片遺失不能從 hash 恢復或重開相同事件。
 */
using Line.Messaging;

namespace SpeechMessage.Approvals;

/// <summary>操作專屬的卡片 owner；SDK 訊息可變，因此每次取值都建立分離的完整圖形。</summary>
public sealed class ApprovalCard
{
    private readonly ApprovalRequest request;
    private readonly string token;

    /// <summary>服務完成持久化與租約清理後才回此 owner；不能由外部構造未建立的正式卡片。</summary>
    internal ApprovalCard(Guid id, DateTimeOffset expires, ApprovalRequest request, string token)
    { ApprovalId = id; ExpiresAt = expires; this.request = request; this.token = token; }

    /// <summary>已建立且由資料庫確認的正式審核主鍵，不是臨時 draft key。</summary>
    public Guid ApprovalId { get; }
    /// <summary>伺服器 UTC 到期時間，不能由手機延長。</summary>
    public DateTimeOffset ExpiresAt { get; }
    /// <summary>當次完整 Flex 快照；呼叫端經 F5 傳送，修改圖形不影響下一次取值。</summary>
    public IReadOnlyList<ISendMessage> Messages
    {
        get
        {
            var body = new BoxComponent(BoxLayout.Vertical);
            body.Contents.Add(new TextComponent(request.Title) { Wrap = true });
            foreach (var item in request.Fields)
                body.Contents.Add(new TextComponent($"{item.Key}：{item.Value}") { Wrap = true });
            var footer = new BoxComponent(BoxLayout.Vertical);
            footer.Contents.Add(Button("核准", "approve", null));
            if (request.RejectReasons.Count == 0) footer.Contents.Add(Button("退回", "reject", null));
            else for (int i = 0; i < request.RejectReasons.Count; i++) footer.Contents.Add(Button(request.RejectReasons[i], "reject", i));
            return Array.AsReadOnly<ISendMessage>([new FlexMessage(request.Title) { Contents = new BubbleContainer { Body = body, Footer = footer } }]);
        }
    }

    /// <summary>只以固定參數建立 action，不送出卡片、不把 token 放在顯示文字或一般診斷。</summary>
    private ButtonComponent Button(string label, string decision, int? reason) =>
        new(new PostbackTemplateAction(label, $"ap={ApprovalId:N}&t={token}&d={decision}" + (reason.HasValue ? $"&r={reason.Value}" : "")));

    /// <summary>避免一般記錄列印明文 token、標題或欄位。</summary>
    public override string ToString() => "ApprovalCard(***)";
}
