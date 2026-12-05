/*
檔案整體說明

目的與定位：把單一 Channel／教會的宮格模板列組成待發布候選，作為預算核對及外部建置前的
原子驗證邊界。Planner 僅在 Core 中處理資料，不呼叫 LINE、不寫 D365、不修改現有快取。

主要功能與流程：先完整複製輸入列，再驗證 Channel／教會識別、候選筆數、每列正式模板 GUID、
MenuRole、非空顯示名稱，以及同一集合內角色與模板 GUID 唯一。驗證成功後以固定 GUID 順序
建立唯讀快照；顯示名稱不參與身份、分組或去重，因此同名不同 ID 均保留。任何錯誤都在
候選發布或供應商 I/O 前 fail closed。

使用邊界與維護：呼叫端須先完成 Channel／教會授權，並將模板 GUID 來源限定在伺服器擁有的
範本 manifest 或權威資料。模板 alias 可缺省於沒有個人 alias 的固定宮格，不可由顯示名稱
推算。候選只持有不可變純值，無快取、連線、背景工作或 Dispose 需求；外部真正建立／換版仍由
F4 限流、MenuSwapOrchestrator 保護舊版並在完成後才發布。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>伺服器管理的單一宮格模板列；TemplateId 是穩定身份，DisplayName 僅供呈現。</summary>
public sealed class MenuSetTemplateEntry
{
    /// <summary>伺服器管理的穩定模板 GUID，不得以顯示名稱或集合位置代替。</summary>
    public Guid TemplateId { get; }
    /// <summary>規劃書定義的宮格功能代碼，不代表呼叫者具備該角色權限。</summary>
    public MenuRole Role { get; }
    /// <summary>模板呈現名稱；不同 TemplateId 可以有相同名稱。</summary>
    public string DisplayName { get; }
    /// <summary>可選 alias；固定共用／註冊宮格未綁定個人 alias 時為 null。</summary>
    public string? Alias { get; }

    /// <summary>建立不可變模板列，拒絕欠缺正式 ID、未知角色或不完整呈現值。</summary>
    /// <param name="templateId">伺服器管理的正式穩定模板 GUID。</param>
    /// <param name="role">已知固定的宮格角色代碼。</param>
    /// <param name="displayName">非空呈現文字；不得作為資料身份。</param>
    /// <param name="alias">選用 alias；提供時不得為空白。</param>
    /// <exception cref="ArgumentException">模板 ID 或必要文字缺失。</exception>
    /// <exception cref="ArgumentOutOfRangeException">角色代碼未知。</exception>
    public MenuSetTemplateEntry(Guid templateId, MenuRole role, string displayName, string? alias)
    {
        if (templateId == Guid.Empty)
            throw new ArgumentException("A stable menu template identity is required.", nameof(templateId));
#if NET10_0_OR_GREATER
        if (!Enum.IsDefined(role))
#else
        if (!Enum.IsDefined(typeof(MenuRole), role))
#endif
            throw new ArgumentOutOfRangeException(nameof(role));
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("A menu display name is required.", nameof(displayName));
        if (alias is not null && string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("A provided menu alias cannot be blank.", nameof(alias));

        TemplateId = templateId;
        Role = role;
        DisplayName = displayName;
        Alias = alias;
    }
}

/// <summary>已驗證的單一 Channel／教會宮格候選，不可原地增刪內容。</summary>
public sealed class MenuSetCandidate
{
    /// <summary>本候選所屬 Channel 正式 GUID。</summary>
    public Guid ChannelId { get; }
    /// <summary>本候選所屬教會正式 GUID。</summary>
    public Guid ChurchId { get; }
    /// <summary>排序後且無重複身份的唯讀模板快照。</summary>
    public IReadOnlyList<MenuSetTemplateEntry> Entries { get; }

    internal MenuSetCandidate(Guid channelId, Guid churchId, MenuSetTemplateEntry[] entries)
    {
        ChannelId = channelId;
        ChurchId = churchId;
        Entries = new ReadOnlyCollection<MenuSetTemplateEntry>(entries);
    }
}

    /// <summary>在任何供應商建立或發布前完整驗證宮格候選；只讀取上限加一筆以保持記憶體有界。</summary>
public static class MenuSetPlanner
{
    /// <summary>複製並驗證候選，角色、模板 ID 或 alias 衝突時不回傳可發布物件。</summary>
    /// <param name="channelId">已由伺服器核對的 Channel GUID。</param>
    /// <param name="churchId">已由伺服器核對的教會 GUID。</param>
    /// <param name="entries">完整候選列；超過每教會上限即停止列舉，呼叫期間來源須由呼叫端獨占。</param>
    /// <param name="perChurchLimit">由經驗證設定快照取得的每教會上限，範圍 1 至平台 Channel 硬上限。</param>
    /// <returns>以 TemplateId 排序的不可變候選快照。</returns>
    /// <exception cref="ArgumentException">識別為空或候選為空。</exception>
    /// <exception cref="ArgumentNullException">entries 或其中一列為 null。</exception>
    /// <exception cref="InvalidOperationException">候選超量或角色、ID、alias 重複。</exception>
    public static MenuSetCandidate BuildCandidate(Guid channelId, Guid churchId,
        IEnumerable<MenuSetTemplateEntry> entries, int perChurchLimit)
    {
        if (channelId == Guid.Empty) throw new ArgumentException("A Channel identity is required.", nameof(channelId));
        if (churchId == Guid.Empty) throw new ArgumentException("A church identity is required.", nameof(churchId));
        if (perChurchLimit < 1 || perChurchLimit > MenuBudget.PlatformChannelLimit)
            throw new ArgumentOutOfRangeException(nameof(perChurchLimit));
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(entries);
#else
        if (entries is null) throw new ArgumentNullException(nameof(entries));
#endif

        var candidate = new List<MenuSetTemplateEntry>(Math.Min(perChurchLimit, 32));
        var templateIds = new HashSet<Guid>();
        var roles = new HashSet<MenuRole>();
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null) throw new ArgumentException("A menu candidate row cannot be null.", nameof(entries));
            if (candidate.Count == perChurchLimit)
                throw new InvalidOperationException("The menu candidate exceeds the configured per-church limit.");
            if (!templateIds.Add(entry.TemplateId))
                throw new InvalidOperationException("The menu candidate contains a duplicate stable template identity.");
            if (!roles.Add(entry.Role))
                throw new InvalidOperationException("The menu candidate contains a duplicate role.");
            if (entry.Alias is not null && !aliases.Add(entry.Alias))
                throw new InvalidOperationException("The menu candidate contains a duplicate alias.");
            candidate.Add(entry);
        }

        if (candidate.Count == 0) throw new ArgumentException("A menu candidate cannot be empty.", nameof(entries));
        candidate.Sort((left, right) => left.TemplateId.CompareTo(right.TemplateId));
        return new MenuSetCandidate(channelId, churchId, candidate.ToArray());
    }
}
