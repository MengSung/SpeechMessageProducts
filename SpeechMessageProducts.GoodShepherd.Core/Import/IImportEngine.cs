/*
檔案整體說明
目的與定位：G1-8 會友匯入的核心介面，由主機與彩排入口共用。
主要流程：預覽驗證當次 CSV 與權威教會參照，確認時重新檢核同一 SHA-256 後提交。
使用邊界與維護：主機先確認組織、教會、操作人及匯入權限，核心借用當次 SDK 並驗證操作人歸屬。
呼叫端擁有 SDK 租約、上傳緩衝及外部傳輸逾時，必須等同步操作返回才歸還租約。
本介面不引入跨請求快取、共享資料、背景工作或其他資源。
*/
using System;
using System.Threading;
using Microsoft.Xrm.Sdk;

namespace SpeechMessageProducts.GoodShepherd.Core.Import;

/// <summary>會友範本的預覽與交易式確認入口，授權範圍由伺服器提供。</summary>
public interface IImportEngine
{
    /// <summary>以該次輸入重讀權威資料與驗證候選，回傳可公開的預覽摘要。</summary>
    ImportPreview Preview(IOrganizationService service, Guid tenant, Guid actor, byte[] file,
        CancellationToken ct = default);

    /// <summary>重新驗證確認的原檔雜湊與權威參照，再提交整批或回傳原完成摘要。</summary>
    ImportSummary Confirm(IOrganizationService service, Guid tenant, Guid actor, byte[] file,
        string expectedSha256, CancellationToken ct = default);
}
