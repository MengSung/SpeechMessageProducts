/*
檔案整體說明
目的與定位：承接 G1-8 在單一操作內完成驗證的候選與去識別錯誤。
主要流程：驗證器只在全批有效時交付唯讀候選。預覽回應可讀取 SHA-256、筆數及錯誤，
候選內容由核心匯入流程借用，暫存於單一操作並限制於該批，不跨租戶或跨請求共用。
使用邊界與維護：錯誤含行號及固定代碼，排除姓名、電話與檔案內容。此檔不取得連線或背景資源。
無效批次仍回傳摘要，但候選數為零，由 ImportValidatorTests 驗證。
*/
using System;
using System.Collections.Generic;

namespace SpeechMessageProducts.GoodShepherd.Core.Import;

/// <summary>公開預覽只提供同批摘要與去識別診斷；核心使用該批已完成格式驗證的候選。</summary>
public sealed class ImportPreview
{
    /// <summary>接管本次操作唯讀集合，驗證器完成後才建立預覽，不持有原始上傳位元組。</summary>
    internal ImportPreview(string fileSha256, IReadOnlyList<ImportIssue> issues, IReadOnlyList<MemberImportRow> rows, int? acceptedCount = null)
    {
        FileSha256 = fileSha256;
        Issues = issues;
        Rows = rows;
        AcceptedCount = acceptedCount ?? rows.Count;
    }

    /// <summary>原始位元組的 SHA-256 大寫十六進位。未通過檔案大小驗證時為空字串。</summary>
    public string FileSha256 { get; }

    /// <summary>固定錯誤代碼及其所在行，供主機依語系轉成提示。</summary>
    public IReadOnlyList<ImportIssue> Issues { get; }

    /// <summary>指出整批格式是否合格。教會參照由後續權威解析確認。</summary>
    public bool IsValid => Issues.Count == 0;

    /// <summary>成功時顯示本批候選數；任何格式錯誤都將候選數歸零。</summary>
    public int AcceptedCount { get; }

    /// <summary>每一列的會友值只供本次核心操作使用，Web 回應只發布公開摘要。</summary>
    internal IReadOnlyList<MemberImportRow> Rows { get; }

    /// <summary>釋放權威候選內容，只交付公開預覽所需的純值及計數。</summary>
    internal ImportPreview Detach() => new(FileSha256, Issues, Array.Empty<MemberImportRow>(), AcceptedCount);

    /// <summary>產生無候選的拒絕摘要。檔案層錯誤使用第 0 行，實際行號從 1 起算。</summary>
    internal static ImportPreview Rejected(string hash, int line, string code) =>
        new(hash, Array.AsReadOnly(new[] { new ImportIssue(line, code) }), Array.Empty<MemberImportRow>());
}

/// <summary>無個資的定位資訊，呼叫端可依行號指出問題。</summary>
public sealed class ImportIssue
{
    /// <summary>只由核心建立固定代碼與物理行號的配對。</summary>
    internal ImportIssue(int line, string code) => (Line, Code) = (line, code);

    /// <summary>以 1 起算，0 表示整檔問題。</summary>
    public int Line { get; }

    /// <summary>核心驗證器發出的穩定代碼，不存放輸入文字。</summary>
    public string Code { get; }
}

/// <summary>完成格式檢核的操作內候選，牧養代碼仍須從同教會權威資料解析成正式 ID。</summary>
internal sealed class MemberImportRow
{
    /// <summary>接收同一原始列的已修剪姓名、正規化電話及選填牧養代碼。</summary>
    internal MemberImportRow(int line, string name, string phone, string pastoralCode) =>
        (Line, Name, Phone, PastoralCode) = (line, name, phone, pastoralCode);

    /// <summary>原檔物理行號，用於參照檢核失敗定位。</summary>
    internal int Line { get; }

    /// <summary>修剪後的可見姓名，與電話一併比對。</summary>
    internal string Name { get; }

    /// <summary>移除格式分隔符號的電話，保留開頭零與國碼標記。</summary>
    internal string Phone { get; }

    /// <summary>待依教會範圍讀取的代碼，空字串表示無指定節點。</summary>
    internal string PastoralCode { get; }
}
