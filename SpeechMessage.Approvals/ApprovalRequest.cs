/*
 * 檔案整體說明
 * 目的與定位：F9 建立卡片的完整不可變輸入，保存伺服器提供的租戶、業務事件、顯示欄位、退回清單與功能代碼，不含推播收件人。
 * 主要功能與流程：建構時先限制集合與字串大小，再逐值複製成唯讀快照；服務另驗租戶及 schema，使用 tenant／type／subjectentity／subjectid 資料庫唯一鍵禁止重建同一事件。
 * 使用邊界與維護：純資料不查詢、不授權、不擁有連線；呼叫端須從權威業務資料建立，不能直接信任 request body。標題與欄位可能含當次租戶資料，禁止記錄或跨租戶快取，ToString 固定遮罩，參照存續至當次卡片處理結束。
 */
namespace SpeechMessage.Approvals;

/// <summary>有界且完整分離的建立候選；集合內項目保留原順序與同名項目，不按顯示文字去重。</summary>
public sealed class ApprovalRequest
{
    /// <summary>完整複製有效候選再發布；長度上限避免不受信任來源在取得租約前造成無界配置。</summary>
    public ApprovalRequest(string Type, Guid TenantId, string SubjectEntity, Guid SubjectId, string Title,
        IReadOnlyList<KeyValuePair<string, string>> Fields, IReadOnlyList<string> RejectReasons, TimeSpan ValidFor, string ApproverFeature)
    {
        if (!Identifier(Type) || !Identifier(SubjectEntity) || !Identifier(ApproverFeature) || TenantId == Guid.Empty || SubjectId == Guid.Empty ||
            !Text(Title, 120) || Fields is null || Fields.Count > 20 || RejectReasons is null || RejectReasons.Count > 10 ||
            ValidFor < TimeSpan.FromSeconds(1) || ValidFor > TimeSpan.FromDays(7)) throw new ArgumentException("Invalid approval request.");
        var fields = new KeyValuePair<string, string>[Fields.Count];
        for (int i = 0; i < fields.Length; i++)
        {
            var field = Fields[i];
            if (!Text(field.Key, 100) || !Text(field.Value, 1000)) throw new ArgumentException("Invalid approval fields.");
            fields[i] = field;
        }
        var reasons = new string[RejectReasons.Count];
        for (int i = 0; i < reasons.Length; i++)
            reasons[i] = Text(RejectReasons[i], 20) ? RejectReasons[i] : throw new ArgumentException("Invalid approval reasons.");
        this.Type = Type; this.TenantId = TenantId; this.SubjectEntity = SubjectEntity; this.SubjectId = SubjectId; this.Title = Title;
        this.Fields = Array.AsReadOnly(fields); this.RejectReasons = Array.AsReadOnly(reasons); this.ValidFor = ValidFor; this.ApproverFeature = ApproverFeature;
    }

    /// <summary>伺服器固定事件種類，是資料庫唯一鍵的一部分，不以顯示標題辨識事件。</summary>
    public string Type { get; }
    /// <summary>權威業務記錄的正式租戶 Account，不是 caller 自報的授權。</summary>
    public Guid TenantId { get; }
    /// <summary>權威主體的實體邏輯名稱；不作連線或產品路由。</summary>
    public string SubjectEntity { get; }
    /// <summary>權威事件主鍵；新審核事件須有新的正式事件，不以內容相同就合併。</summary>
    public Guid SubjectId { get; }
    /// <summary>卡片標題，最多一百二十字；只保留於當次呼叫的輸出資料。</summary>
    public string Title { get; }
    /// <summary>逐項分離的顯示欄位，上限二十筆，允許合法同名欄位且保留順序。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Fields { get; }
    /// <summary>索引由伺服器保存的退回原因，上限十筆；不接收 postback 自由輸入。</summary>
    public IReadOnlyList<string> RejectReasons { get; }
    /// <summary>有效期一秒至七日，由服務的 UTC 時鐘轉成到期時間。</summary>
    public TimeSpan ValidFor { get; }
    /// <summary>每次決定重新送 F8 Update 的功能代碼，不能跨請求快取決策。</summary>
    public string ApproverFeature { get; }

    /// <summary>資料識別碼只接受 ASCII 小寫字母開頭及字母數字底線，禁止控制字元與 query 歧義。</summary>
    internal static bool Identifier(string? value) => value is { Length: >= 1 and <= 64 } && value[0] is >= 'a' and <= 'z' &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');
    /// <summary>顯示值不允許空白整串或控制字元，仍按原字串保留，不進行姓名或內容去重。</summary>
    internal static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
    /// <summary>避免一般診斷輸出當次租戶的標題與欄位。</summary>
    public override string ToString() => "ApprovalRequest(***)";
}
