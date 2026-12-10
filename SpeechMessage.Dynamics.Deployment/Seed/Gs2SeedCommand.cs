/*
 * 檔案整體說明
 *
 * 目的與定位：G3-0 測試教會種子清冊的嚴格解析及純值候選投影，只供部署工具的專用命令使用。
 * 主要功能與流程：先核對 goodshepherd20 正式組織 ID、伺服器 Account 的產品／狀態／測試旗標，
 * 再驗三份封閉 JSON 清冊、61 個職分、5 組互斥及其成員、9 個 provisional 假別，最後投影為
 * 以 UserOwned 表既有 Active 替代鍵隔離的純 Entity 候選。Dataverse 會把空字串讀回為 null，
 * 因此空白的選填說明欄不送入 Create；清冊不完整或關聯懸空時整批拒絕。
 * 信任邊界與生命週期：本類不持有 SDK client、鎖或租約，不直接連線或寫資料；呼叫端仍須在首寫前
 * 以當次部署工具租約重驗 Account 與所有目標 Active keys，交易寫入後逐鍵讀回。沒有跨命令快取、
 * Session 或背景工作，候選只活在單次呼叫的有界集合中。
 * 驗證：合成測試檢查完整數量、替代鍵與 Lookup key reference，並注入重複代碼及懸空成員拒絕。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Seed;

/// <summary>測試教會種子的第一道純值守門，完整資料及發行授權齊備後才可接正式寫入。</summary>
internal static class Gs2SeedCommand
{
    private const int MaximumSeedRows = 100;
    // 規則會存進純文字欄位而非 HTML，輸出保留繁中以按 Dataverse 字元長度驗證；JSON 控制字元仍由序列化器跳脫。
    private static readonly JsonSerializerOptions SeedJsonOptions = new()
    {
        AllowTrailingCommas = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 16,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// 由已獨立核對服務端組織 GUID 的呼叫端傳入正式帳戶純值。
    /// 任何未知、缺失或不一致一律拒絕，沒有快取、查詢或授權替代來源。
    /// </summary>
    internal static void RequireTestChurch(string organization, Guid organizationId, Guid tenantId, Entity account)
    {
        if (organization != "goodshepherd20" || organizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            tenantId == Guid.Empty || account is not { LogicalName: "account" } || account.Id != tenantId ||
            account.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            !TestTenantService.IsAllowedCode("GoodShepherd2", account.GetAttributeValue<string>("new_tenantcode")) ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001)
            throw new InvalidDataException("The G3 seed target is not the verified test church.");
    }

    /// <summary>
    /// 整批種子候選必須有固定三份權威清冊，先拒絕越界目標，再確認固定路徑。
    /// 檔名出現只允許後續進行清單驗證，任何條件都不代表已有寫入權或種子可以被套用。
    /// </summary>
    internal static void RequireSeedSources(string repositoryRoot, string organization, Guid organizationId, Guid tenantId, Entity account)
    {
        RequireTestChurch(organization, organizationId, tenantId, account);
        var directory = Path.Combine(repositoryRoot, "d365", "seed", "goodshepherd");
        string[] files = ["service-roles-61.json", "conflict-groups-5.json", "leave-types.json"];
        foreach (var file in files)
        {
            var path = Path.Combine(directory, file);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 1_048_576 })
                throw new InvalidDataException("The G3 authoritative seed file is unavailable: " + file);
        }
    }

    /// <summary>解析並投影完整種子清冊；只產生純 Entity 候選，不連線或修改 D365。</summary>
    /// <param name="repositoryRoot">部署工具核定的本機 repo 根目錄，不由請求路徑替換。</param>
    /// <param name="tenantId">已由呼叫端讀取並通過 RequireTestChurch 的正式 Account GUID。</param>
    /// <returns>最多 100 筆、每筆具穩定 Alternate Key 的不可跨呼叫保存候選。</returns>
    internal static IReadOnlyList<Entity> PrepareRows(string repositoryRoot, Guid tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        if (tenantId == Guid.Empty) throw new InvalidDataException("The G3 seed church identity is invalid.");
        var directory = Path.Combine(repositoryRoot, "d365", "seed", "goodshepherd");
        var roles = ReadSeed<ServiceRoleDocument>(directory, "service-roles-61.json");
        var groups = ReadSeed<ConflictGroupDocument>(directory, "conflict-groups-5.json");
        var leaveTypes = ReadSeed<LeaveTypeDocument>(directory, "leave-types.json");
        ValidateRoles(roles);
        ValidateGroups(groups, roles.Rows.Select(row => row.Code).ToHashSet(StringComparer.Ordinal));
        ValidateLeaveTypes(leaveTypes);

        var roleCodes = roles.Rows.ToDictionary(row => row.Code, StringComparer.Ordinal);
        var candidates = new List<Entity>(95);
        foreach (var row in roles.Rows.OrderBy(row => row.Code, StringComparer.Ordinal))
        {
            var candidate = new Entity("new_servicerole")
            {
                KeyAttributes = new KeyAttributeCollection
                {
                    ["new_tenantid"] = tenantId,
                    ["new_code"] = row.Code
                },
                ["new_name"] = row.Name,
                ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_code"] = row.Code,
                ["new_category"] = new OptionSetValue(row.Category),
                ["new_aliases"] = string.Join("、", row.Aliases),
                ["new_isactive"] = new OptionSetValue(row.DefaultEnabled ? 100000001 : 100000000),
                ["new_requiredcount"] = row.MinimumCount
            };
            if (row.Description.Length != 0) candidate["new_qualification"] = row.Description;
            candidates.Add(candidate);
        }

        foreach (var group in groups.Rows.OrderBy(row => row.Code, StringComparer.Ordinal))
        {
            candidates.Add(new Entity("new_conflictgroup")
            {
                KeyAttributes = new KeyAttributeCollection
                {
                    ["new_tenantid"] = tenantId,
                    ["new_code"] = group.Code
                },
                ["new_name"] = group.Name,
                ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_code"] = group.Code,
                ["new_level"] = new OptionSetValue(group.Level)
            });
        }

        foreach (var group in groups.Rows.OrderBy(row => row.Code, StringComparer.Ordinal))
        foreach (var code in group.RoleCodes.Order(StringComparer.Ordinal))
        {
            var role = roleCodes[code];
            var groupReference = new EntityReference("new_conflictgroup", Guid.Empty)
            {
                KeyAttributes = new KeyAttributeCollection { ["new_tenantid"] = tenantId, ["new_code"] = group.Code }
            };
            var roleReference = new EntityReference("new_servicerole", Guid.Empty)
            {
                KeyAttributes = new KeyAttributeCollection { ["new_tenantid"] = tenantId, ["new_code"] = role.Code }
            };
            candidates.Add(new Entity("new_conflictmember")
            {
                KeyAttributes = new KeyAttributeCollection
                {
                    ["new_conflictgroupid"] = groupReference,
                    ["new_serviceroleid"] = roleReference
                },
                ["new_name"] = group.Code + ":" + role.Code,
                ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_conflictgroupid"] = groupReference,
                ["new_serviceroleid"] = roleReference
            });
        }

        foreach (var row in leaveTypes.Rows.OrderBy(row => row.Code, StringComparer.Ordinal))
        {
            var rules = JsonSerializer.Serialize(row.Rules, SeedJsonOptions);
            if (rules.Length > 2000) throw new InvalidDataException("A provisional leave rule exceeds the published field limit.");
            var effectiveFrom = DateTime.ParseExact(row.EffectiveFrom, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None);
            effectiveFrom = DateTime.SpecifyKind(effectiveFrom, DateTimeKind.Unspecified);
            candidates.Add(new Entity("new_leavetype")
            {
                KeyAttributes = new KeyAttributeCollection
                {
                    ["new_tenantid"] = tenantId,
                    ["new_code"] = row.Code,
                    ["new_version"] = row.Version
                },
                ["new_name"] = row.Name,
                ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_code"] = row.Code,
                ["new_version"] = row.Version,
                ["new_rules"] = rules,
                ["new_effectivefrom"] = effectiveFrom
            });
        }

        if (candidates.Count != 95 || candidates.Count > MaximumSeedRows)
            throw new InvalidDataException("The G3 seed candidate count does not match its fixed manifest.");
        return candidates.AsReadOnly();
    }

    private static T ReadSeed<T>(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is <= 0 or > 1_048_576)
            throw new InvalidDataException("The G3 authoritative seed file is unavailable: " + name);
        try
        {
            using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = JsonSerializer.Deserialize<T>(stream, SeedJsonOptions);
            return result ?? throw new InvalidDataException("The G3 authoritative seed document is empty: " + name);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The G3 authoritative seed document is invalid: " + name, exception);
        }
    }

    private static void ValidateRoles(ServiceRoleDocument document)
    {
        if (document.SchemaVersion != 1 || document.Source is not
            { Document: "AT-HMR-SRS-SVC-021", Version: "2.1", Section: "1.2", Sha256: "40E4269C979785253C2A79628DA6AEB3F8045F25225200193BD792268ABF6567" } ||
            document.Rows is not { Count: 61 } rows ||
            rows.Any(row => string.IsNullOrWhiteSpace(row.Code) || row.Code.Length > 50 ||
                string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 100 || row.Category is < 100000000 or > 100000007 ||
                row.Aliases is null || row.Aliases.Any(string.IsNullOrWhiteSpace) || string.Join("、", row.Aliases).Length > 200 ||
                row.MinimumCount < 0 || row.MaximumCount < row.MinimumCount || row.MaximumCount > 100 ||
                row.Description is null || row.Description.Length > 200) ||
            rows.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count() != rows.Count)
            throw new InvalidDataException("The service role seed does not match the fixed 61-row contract.");
    }

    private static void ValidateGroups(ConflictGroupDocument document, HashSet<string> roleCodes)
    {
        if (document.SchemaVersion != 1 || document.Source is not
            { Document: "AT-HMR-SRS-SVC-021", Version: "2.1", Section: "2.1", Sha256: "40E4269C979785253C2A79628DA6AEB3F8045F25225200193BD792268ABF6567" } ||
            document.Rows is not { Count: 5 } rows ||
            rows.Any(row => string.IsNullOrWhiteSpace(row.Code) || row.Code.Length > 50 || string.IsNullOrWhiteSpace(row.Name) ||
                row.Name.Length > 100 || row.Level is not (100000000 or 100000001) || row.RoleCodes is not { Count: > 0 } ||
                row.RoleCodes.Distinct(StringComparer.Ordinal).Count() != row.RoleCodes.Count ||
                row.RoleCodes.Any(code => !roleCodes.Contains(code)) || string.IsNullOrWhiteSpace(row.Reason) || row.Reason.Length > 1000) ||
            rows.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count() != rows.Count)
            throw new InvalidDataException("The conflict group seed does not match the fixed five-group contract.");
    }

    private static void ValidateLeaveTypes(LeaveTypeDocument document)
    {
        if (document.SchemaVersion != 1 || document.Source is not
            { TemplateVersion: 2, Status: "provisional", ChurchConfirmationRequired: true,
                EligibilityField: "new_isemployee", EligibilityValue: true,
                EntitlementValues: "statutory-minimums-filled-provisional" } || document.Rows is not { Count: 9 } rows)
            throw new InvalidDataException("The provisional leave seed does not match the fixed nine-row contract.");

        var invalidCodes = rows.Where(row => string.IsNullOrWhiteSpace(row.Code) || row.Code.Length > 30 ||
                row.Version != 2 || string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 100 ||
                !HasProvisionalLeaveRules(row.Rules) || string.IsNullOrWhiteSpace(row.EffectiveFrom))
            .Select(row => string.IsNullOrWhiteSpace(row.Code) ? "<empty>" : row.Code).ToArray();
        if (invalidCodes.Length != 0 || rows.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count() != rows.Count)
            throw new InvalidDataException("The provisional leave seed has invalid rows: " + string.Join(",", invalidCodes));
    }

    private static bool HasProvisionalLeaveRules(JsonElement rules)
    {
        if (rules.ValueKind != JsonValueKind.Object || JsonSerializer.Serialize(rules, SeedJsonOptions).Length > 2000)
            return false;

        return rules.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
            status.GetString() == "provisional" &&
            rules.TryGetProperty("churchConfirmationRequired", out var confirmation) &&
            confirmation.ValueKind == JsonValueKind.True &&
            rules.TryGetProperty("eligibilityField", out var eligibilityField) &&
            eligibilityField.ValueKind == JsonValueKind.String && eligibilityField.GetString() == "new_isemployee" &&
            rules.TryGetProperty("eligibilityValue", out var eligibilityValue) &&
            eligibilityValue.ValueKind == JsonValueKind.True &&
            rules.TryGetProperty("legalBasis", out var legalBasis) && legalBasis.ValueKind == JsonValueKind.Array &&
            legalBasis.GetArrayLength() > 0 && legalBasis.EnumerateArray().All(value =>
                value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()));
    }

    private sealed record ServiceRoleDocument(int SchemaVersion, ServiceSource Source, List<ServiceRoleRow> Rows);
    private sealed record ServiceSource(string Document, string Version, string Section, string Sha256);
    private sealed record ServiceRoleRow(string Code, string Name, int Category, List<string> Aliases,
        int MinimumCount, int MaximumCount, bool DefaultEnabled, string Description);
    private sealed record ConflictGroupDocument(int SchemaVersion, ServiceSource Source, List<ConflictGroupRow> Rows);
    private sealed record ConflictGroupRow(string Code, string Name, int Level, List<string> RoleCodes, string Reason);
    private sealed record LeaveTypeDocument(int SchemaVersion, LeaveTypeSource Source, List<LeaveTypeRow> Rows);
    private sealed record LeaveTypeSource(string Document, int TemplateVersion, string TemplateDate, string LegalBaselineAsOf,
        string Status, bool ChurchConfirmationRequired, string EntitlementValues, string EligibilityField,
        bool EligibilityValue, string EligibilityPolicy);
    private sealed record LeaveTypeRow(string Code, int Version, string Name, string EffectiveFrom, JsonElement Rules);
}
