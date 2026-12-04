/*
檔案整體說明

目的與定位：承載 G1-6 一次完整讀取的教會名稱、Logo 版本、署名、主題色與功能預設 JSON。
呼叫端可將快照傳給多個消費端，避免訊息品牌與預設值混用不同設定版本。

主要功能與流程：建構時驗證組織、教會、版本及功能鍵，複製功能預設到唯讀字典。功能值
保留來源 JSON 字串，由設定服務驗證個別功能格式與版本。重複鍵拒絕整份候選。

使用邊界與維護：來源負責提供同組織、同教會並已授權的資料。版本代表完整快照的世代，
不能由呼叫端任意指定作為權限。此純資料由取得者按用途持有，沒有全域快取、請求身分、
連線、背景工作或其他須釋放的資源。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

/// <summary>提供與來源集合隔離的教會設定快照；相同組織與教會內的完整版本由來源決定。</summary>
public sealed class TenantSettingsSnapshot
{
    /// <summary>設定來源的正式組織識別，與教會識別共同限定資料邊界。</summary>
    public Guid OrganizationId { get; }

    /// <summary>設定所屬教會的正式 account 識別。</summary>
    public Guid ChurchId { get; }

    /// <summary>設定來源提供的正整數完整快照版本；消費端可用於判斷是否必須重載。</summary>
    public long Version { get; }

    /// <summary>此版本公開使用的教會顯示名稱。</summary>
    public string ChurchName { get; }

    /// <summary>對應此版本 Logo 的識別；尚無教會 Logo 時為空值。</summary>
    public string? LogoVersion { get; }

    /// <summary>此版本訊息所用的教會署名；來源未設定時為空值。</summary>
    public string? Signature { get; }

    /// <summary>來源確認可搭配白字的大寫 #RRGGBB 色碼，未設定時由消費端選用預設。</summary>
    public string? ThemeColor { get; }

    /// <summary>由伺服器設定鍵索引的唯讀功能預設 JSON，不公開來源可變字典。</summary>
    public IReadOnlyDictionary<string, string> FeatureDefaults { get; }

    /// <summary>由權威設定投影建立與輸入集合分離的完整快照。</summary>
    /// <param name="organizationId">來源組織的正式識別。</param>
    /// <param name="churchId">來源教會的正式 account 識別。</param>
    /// <param name="version">來源選定的完整快照世代。</param>
    /// <param name="churchName">此版本的教會顯示名稱。</param>
    /// <param name="logoVersion">可選的 Logo 版本識別。</param>
    /// <param name="signature">可選的教會署名。</param>
    /// <param name="featureDefaults">來源已驗證的各功能 JSON；建構期間由呼叫端保持穩定。</param>
    /// <exception cref="ArgumentException">識別缺漏、名稱空白、功能鍵重複或設定值缺漏。</exception>
    /// <exception cref="ArgumentOutOfRangeException">版本不是正整數。</exception>
    public TenantSettingsSnapshot(
        Guid organizationId, Guid churchId, long version, string churchName, string? logoVersion,
        string? signature, IReadOnlyDictionary<string, string> featureDefaults)
        : this(organizationId, churchId, version, churchName, logoVersion, signature, featureDefaults, themeColor: null)
    {
    }

    /// <summary>由版本服務發布完整品牌投影，來源主題色須在建立快照前完成驗證。</summary>
    /// <param name="organizationId">來源組織的正式識別。</param>
    /// <param name="churchId">來源教會的正式 account 識別。</param>
    /// <param name="version">來源選定的完整快照世代。</param>
    /// <param name="churchName">此版本的教會顯示名稱。</param>
    /// <param name="logoVersion">可選的 Logo 版本識別。</param>
    /// <param name="signature">可選的教會署名。</param>
    /// <param name="featureDefaults">來源已驗證的各功能 JSON。</param>
    /// <param name="themeColor">已和白字對比核對過的主題色，未設定時為空值。</param>
    internal TenantSettingsSnapshot(
        Guid organizationId, Guid churchId, long version, string churchName, string? logoVersion,
        string? signature, IReadOnlyDictionary<string, string> featureDefaults, string? themeColor)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("缺少組織識別。", nameof(organizationId));
        if (churchId == Guid.Empty)
            throw new ArgumentException("缺少教會識別。", nameof(churchId));
        if (string.IsNullOrWhiteSpace(churchName))
            throw new ArgumentException("缺少教會名稱。", nameof(churchName));
#if NET10_0_OR_GREATER
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentNullException.ThrowIfNull(featureDefaults);
#else
        if (version <= 0)
            throw new ArgumentOutOfRangeException(nameof(version));
        if (featureDefaults is null)
            throw new ArgumentNullException(nameof(featureDefaults));
#endif

        var defaults = new Dictionary<string, string>(featureDefaults.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in featureDefaults)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                throw new ArgumentException("功能預設缺少鍵或 JSON 值。", nameof(featureDefaults));
            if (defaults.ContainsKey(pair.Key))
                throw new ArgumentException("功能預設識別重複。", nameof(featureDefaults));
            defaults.Add(pair.Key, pair.Value);
        }

        OrganizationId = organizationId;
        ChurchId = churchId;
        Version = version;
        ChurchName = churchName;
        LogoVersion = logoVersion;
        Signature = signature;
        ThemeColor = themeColor;
        FeatureDefaults = new ReadOnlyDictionary<string, string>(defaults);
    }
}
