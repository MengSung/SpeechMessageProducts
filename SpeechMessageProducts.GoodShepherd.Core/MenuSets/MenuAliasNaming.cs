/*
檔案整體說明

目的與定位：定義好牧人 2.0 每教會四個使用者服務宮格 alias 的純值命名規則，以及發布前
的 Channel 內 alias 所有權衝突檢查。LINE API、Dataverse 與 F4 呼叫由 Web／Hosting adapter 負責。

主要功能與流程：tenantCode 嚴格限定為小寫 ASCII 英數與連字號且最多 20 字，依 11.2／11.3
固定映射 staff-m、staff-a、lead-m、lead-a；不修剪、不轉小寫、不截字。建立前先複製有界
Channel alias 清單，拒絕缺少／重複正式識別，發現候選 alias 指向另一教會時在 I/O 前 fail closed。

信任邊界與生命週期：tenantCode、Channel、教會及宮格身分須由伺服器權威資料提供，alias 本身
不是授權。現有清單最多 1,000 筆，僅在此單次操作保存，方法回傳後不留快取或遠端資料參照。
Channel 內不同教會不可佔用同一 alias；不同 Channel 的相同文字 alias 各自獨立。此檢查不提供
跨程序鎖，真正發布仍須由 Channel 分批工作與供應商唯一性回應共同保護。
*/
#nullable enable
using System;
using System.Collections.Generic;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>規劃書 11.2 使用者可切換的四個固定教會 alias 槽位。</summary>
public enum MenuAliasRole
{
    /// <summary>同工的會友服務頁。</summary>
    StaffMemberService = 1,
    /// <summary>同工的行政管理頁。</summary>
    StaffAdministration = 2,
    /// <summary>小組長同工的會友服務頁。</summary>
    GroupLeaderMemberService = 3,
    /// <summary>小組長同工的行政管理頁。</summary>
    GroupLeaderAdministration = 4
}

/// <summary>供單次 Channel 所有權檢查使用的伺服器讀回 alias 純值。</summary>
public sealed class MenuAliasBinding
{
    /// <summary>alias 所屬的 LINE Channel GUID。</summary>
    public Guid ChannelId { get; }
    /// <summary>alias 所屬教會正式 GUID。</summary>
    public Guid ChurchId { get; }
    /// <summary>Channel 內唯一的 alias 文字。</summary>
    public string Alias { get; }
    /// <summary>LINE 回傳的宮格正式識別；只作讀回診斷，不作教會授權。</summary>
    public string MenuId { get; }

    /// <summary>建立已讀回 alias 與所有權的不可變純值。</summary>
    /// <param name="channelId">正式 Channel GUID。</param>
    /// <param name="churchId">伺服器確認的擁有教會 GUID。</param>
    /// <param name="alias">Channel 內的 alias。</param>
    /// <param name="menuId">供應商正式宮格識別。</param>
    public MenuAliasBinding(Guid channelId, Guid churchId, string alias, string menuId)
    {
        if (channelId == Guid.Empty) throw new ArgumentException("A Channel identity is required.", nameof(channelId));
        if (churchId == Guid.Empty) throw new ArgumentException("A church identity is required.", nameof(churchId));
        if (string.IsNullOrWhiteSpace(alias) || alias.Length > 32)
            throw new ArgumentException("A bounded alias identity is required.", nameof(alias));
        if (string.IsNullOrWhiteSpace(menuId) || menuId.Length > 64)
            throw new ArgumentException("A bounded provider menu identity is required.", nameof(menuId));

        ChannelId = channelId;
        ChurchId = churchId;
        Alias = alias;
        MenuId = menuId;
    }
}

/// <summary>提供嚴格 alias 命名與發布前 Channel 所有權驗證。</summary>
public static class MenuAliasNaming
{
    /// <summary>規劃書允許的 tenantCode 最大長度。</summary>
    public const int MaximumTenantCodeLength = 20;
    /// <summary>LINE Messaging API 單一 alias 字串最大長度。</summary>
    public const int MaximumAliasLength = 32;

    /// <summary>組合固定 suffix，tenantCode 非小寫 ASCII 或超長時拒絕而不清洗碰撞。</summary>
    /// <param name="tenantCode">伺服器權威 account tenantCode，須為小寫英數與連字號。</param>
    /// <param name="role">四種固定個人宮格 alias 槽位之一。</param>
    /// <returns>Channel 內使用的穩定 alias。</returns>
    public static string BuildChurchAlias(string tenantCode, MenuAliasRole role)
    {
        ValidateTenantCode(tenantCode);
        var suffix = role switch
        {
            MenuAliasRole.StaffMemberService => "staff-m",
            MenuAliasRole.StaffAdministration => "staff-a",
            MenuAliasRole.GroupLeaderMemberService => "lead-m",
            MenuAliasRole.GroupLeaderAdministration => "lead-a",
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
        var alias = tenantCode + "-" + suffix;
        if (alias.Length > MaximumAliasLength)
            throw new ArgumentException("The composed menu alias exceeds the provider limit.", nameof(tenantCode));
        return alias;
    }

    /// <summary>候選 alias 與當下 Channel 清單比對；異主或實際清單重複均在發布前拒絕。</summary>
    /// <param name="candidate">已完成模板身份驗證的單一 Channel／教會候選。</param>
    /// <param name="existingBindings">本次從該部署環境讀回的 bounded alias 清單，呼叫期間由 caller 獨占。</param>
    /// <exception cref="ArgumentNullException">候選或清單為 null。</exception>
    /// <exception cref="InvalidOperationException">清單超量、alias 在 Channel 內重複或由其他教會持有。</exception>
    public static void EnsureAvailable(MenuSetCandidate candidate, IEnumerable<MenuAliasBinding> existingBindings)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(existingBindings);
#else
        if (candidate is null) throw new ArgumentNullException(nameof(candidate));
        if (existingBindings is null) throw new ArgumentNullException(nameof(existingBindings));
#endif
        var owners = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var count = 0;
        foreach (var binding in existingBindings)
        {
            if (++count > MenuBudget.PlatformChannelLimit)
                throw new InvalidOperationException("The provider alias list exceeds its bounded capacity.");
            if (binding is null) throw new InvalidOperationException("The provider alias list contains a null row.");
            if (binding.ChannelId != candidate.ChannelId) continue;
            if (owners.ContainsKey(binding.Alias))
                throw new InvalidOperationException("The provider returned duplicate aliases in one Channel.");
            owners.Add(binding.Alias, binding.ChurchId);
        }

        foreach (var entry in candidate.Entries)
        {
            if (entry.Alias is not null && owners.TryGetValue(entry.Alias, out var ownerChurchId) &&
                ownerChurchId != candidate.ChurchId)
                throw new InvalidOperationException("A menu alias is owned by another church in this Channel.");
        }
    }

    private static void ValidateTenantCode(string tenantCode)
    {
        if (string.IsNullOrEmpty(tenantCode) || tenantCode.Length > MaximumTenantCodeLength)
            throw new ArgumentException("A bounded tenant code is required.", nameof(tenantCode));
        foreach (var character in tenantCode)
        {
            if (!IsAsciiLowerOrDigit(character) && character != '-')
                throw new ArgumentException("Tenant codes cannot be normalized or contain unsupported characters.", nameof(tenantCode));
        }
        if (!IsAsciiLowerOrDigit(tenantCode[0]) || !IsAsciiLowerOrDigit(tenantCode[tenantCode.Length - 1]))
            throw new ArgumentException("Tenant code must begin and end with a lowercase ASCII letter or digit.", nameof(tenantCode));
    }

    private static bool IsAsciiLowerOrDigit(char value) =>
        value is >= 'a' and <= 'z' or >= '0' and <= '9';
}
