/*
檔案整體說明

目的與定位：承載 G1-6 單筆來源設定或準備寫入的候選。其業務識別為權威組織內的正式
教會與固定設定鍵，對齊 new_tenantsetting 的教會與設定鍵替代鍵。

主要功能與流程：保留儲存列版本及 JSON 原文，讓領域服務檢查列與 JSON 中的版本相同，
並確認範圍及內容。保留來源原值可讓後續儲存者記錄異動前後值或診斷版本衝突。

使用邊界與維護：此型別不查詢、驗證或寫入資料；呼叫者若要發布必須先經領域服務。
JSON 只隨單次操作交給已授權的消費者，不應寫到一般診斷。純值沒有 Session、背景
工作或需要清理的資源。
*/
#nullable enable
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

/// <summary>帶組織、教會、設定鍵與列版本的設定純值，供領域驗證與持久化使用。</summary>
public sealed class TenantSettingValue
{
    /// <summary>設定來源的組織正式識別。</summary>
    public Guid OrganizationId { get; }

    /// <summary>設定所屬教會的正式 account 識別。</summary>
    public Guid ChurchId { get; }

    /// <summary>與教會共同組成儲存業務識別的固定設定鍵。</summary>
    public string Key { get; }

    /// <summary>對應來源列的整數版本，可和 JSON 版本交叉比對。</summary>
    public int Version { get; }

    /// <summary>含版本與設定內容的 JSON 原文，依業務授權才可讀取。</summary>
    public string Json { get; }

    /// <summary>保留來源讀回欄位或領域服務產生的候選，供後續驗證。</summary>
    /// <param name="organizationId">來源組織正式識別。</param>
    /// <param name="churchId">來源教會正式識別。</param>
    /// <param name="key">來源設定列的穩定業務鍵。</param>
    /// <param name="version">來源儲存列的版本。</param>
    /// <param name="json">帶版本的來源 JSON 原文。</param>
    public TenantSettingValue(Guid organizationId, Guid churchId, string key, int version, string json)
    {
        OrganizationId = organizationId;
        ChurchId = churchId;
        Key = key;
        Version = version;
        Json = json;
    }
}
