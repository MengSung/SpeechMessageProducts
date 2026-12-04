/*
檔案整體說明

目的與定位：本檔定義 SpeechMessage.Dynamics.Deployment 的純值新實體表單 manifest，供 layers.json 的 forms 區塊及 deterministic FormXml 產生器共用。
主要功能與流程：每份 manifest 以正式 entity 邏輯名稱、表單名稱、tab、section、欄數及有序 attribute 白名單描述主表單版面。SchemaFiles 在完成組織 layer 合併後驗證 entity 為新實體、欄位存在於該 entity schema、階段有效且 tab／section／欄位 identity 不重複；FormXmlGenerator 再依原宣告順序產生有界、可重現的 XML。
輸入輸出與呼叫關係：JSON parser 僅建立此資料物件；本檔不解析 JSON、不產生 XML、不連線 D365，也不執行部署。FormXml、正式 systemform ID 及 SDK 物件由後續 operation-local 階段建立與持有。
適用範圍與不變條件：manifest 只能指向明確列入當次組織 schema 的 new_ 新實體，不能用於 account、contact、list 或任何既有實體。Tabs、Sections 與 Attributes 保留核准順序，重複欄位、未知欄位及重複表單身份由完整 schema 驗證拒絕。
隔離與生命週期：此 record 只保存 schema 識別字，不含教會資料、使用者輸入列、連線、憑證、Session、HttpContext、快取或背景資源；集合由單次載入候選持有，不跨命令或組織共用。
失敗處理與驗證：本檔不自行提供預設或修補值，空集合及錯誤候選由 SchemaFiles fail closed。SchemaLayerTests 驗證合法分層合併、既有實體拒絕、未知欄位拒絕與重複 form identity 拒絕；這些離線測試不代表表單已部署或 D365 讀回通過。
*/
using System;
using System.Collections.Generic;

namespace SpeechMessage.Dynamics.Deployment.Ui;

/// <summary>單一新實體主表單的純版面 manifest；只保存穩定邏輯身份、tab／section 與欄位順序，不保存 XML、資料列或 SDK 狀態。</summary>
internal sealed record FormManifest
{
    /// <summary>正式 schema entity 邏輯名稱；完整組織 schema 驗證必須確認它是本次候選的新實體。</summary>
    public string Entity { get; init; } = "";

    /// <summary>D365 主表單名稱；作為同一 entity 內的穩定顯示身份並參與 schema 雜湊。</summary>
    public string Name { get; init; } = "";

    /// <summary>按核准順序顯示的分頁集合；每張表單至少一個 tab，最多八個，完整 schema 驗證拒絕重複名稱。</summary>
    public IReadOnlyList<FormTabManifest> Tabs { get; init; } = Array.Empty<FormTabManifest>();
}

/// <summary>主表單的一個 tab；label 與名稱是部署定義，不包含使用者輸入或組織列資料。</summary>
internal sealed record FormTabManifest
{
    /// <summary>tab 在單一表單內的穩定邏輯名稱，供 XML 產生器建立節點身份。</summary>
    public string Name { get; init; } = "";

    /// <summary>顯示於表單的核准 label，產生 XML 時由 XElement 逸出。</summary>
    public string Label { get; init; } = "";

    /// <summary>按核准順序顯示的 section 集合；每個 tab 至少一個 section，最多八個。</summary>
    public IReadOnlyList<FormSectionManifest> Sections { get; init; } = Array.Empty<FormSectionManifest>();
}

/// <summary>主表單一個 section 的欄位版面；attributes 順序決定控制項順序，columns 只控制每列格數。</summary>
internal sealed record FormSectionManifest
{
    /// <summary>section 在所屬 tab 內的穩定邏輯名稱，不以顯示文字當元件身份。</summary>
    public string Name { get; init; } = "";

    /// <summary>顯示於 section 標題的核准 label。</summary>
    public string Label { get; init; } = "";

    /// <summary>每列欄位格數，僅接受一至四欄，避免任意版面尺寸進入 FormXml。</summary>
    public int Columns { get; init; } = 1;

    /// <summary>按核准順序顯示的 entity attribute 邏輯名稱；完整組織 schema 驗證確認存在且不跨 section 重複。</summary>
    public IReadOnlyList<string> Attributes { get; init; } = Array.Empty<string>();
}
