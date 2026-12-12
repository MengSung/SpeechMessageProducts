/*
檔案整體說明

目的與定位：CX-034 父 Action 從 goodshepherd20 已提交的原案回合授權清冊核對實際 SDK 執行者、原始操作者與用途，
將同一組織、原案、版次、代碼與核准證據交給原交易。只讀固定服務端清冊，外部參數只用作原案查詢提示。
主要流程：先以 WhoAmI 驗證借用的 SDK 與正式管線相符，再按唯一原案件鍵查最多兩筆。精確核對啟用狀態、回合、
兩個平台使用者、D19 版次、碼段、營運審核與基準用途。資料庫權限須確保執行者只能讀清冊，清冊由獨立 owner 維護。
使用邊界與維護：一案只有一筆核定清冊；清冊身分繫結不得就地改派。撤銷及維護須與既有父交易受控排空協調。
本檔不證明有效角色、不建立資料或連線；SDK 及事務由同一次同步平台操作持有。資料無跨請求快取或保存。
空值、錯組織、重複及畸形資料以固定拒絕退出，SDK 例外原樣向外拋。離線驗證首寫前拒絕及原回執相容。
*/
using System;
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>逐次嚴格讀取 F12 專用正式清冊，建立只供當次父交易的最小核准投影。</summary>
internal static class F12RoundGrantReader
{
    private const string Organization = "goodshepherd20";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Table = "new_f12roundgrant";

    /// <summary>以平台上下文及實際 SDK 身分雙重鎖定測試複本。讀回僅承認可證明同一案件的唯一啟用清冊。</summary>
    internal static F12OriginalApproval? Read(IOrganizationService service, IPluginExecutionContext context, F12Scope scope)
    {
        if (context.OrganizationName != Organization || context.OrganizationId != OrganizationId ||
            !context.IsInTransaction || context.Stage != 30 || context.Mode != 0 || context.Depth != 1 ||
            context.ParentContext is not null || context.UserId == Guid.Empty || context.InitiatingUserId == Guid.Empty ||
            context.CorrelationId == Guid.Empty || scope.ApplicationId == Guid.Empty ||
            !long.TryParse(scope.ApplicationVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision <= 0 || scope.ApplicationVersion != revision.ToString(CultureInfo.InvariantCulture))
            return null;

        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse caller ||
            caller.OrganizationId != OrganizationId || caller.UserId != context.UserId)
            return null;

        var query = new QueryExpression(Table)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("statecode", "new_applicationguid", "new_applicationversion", "new_code",
                "new_executorid", "new_operatorid", "new_roundguid", "new_purpose", "new_reviewerguid",
                "new_reviewversion", "new_reviewedutc", "new_retainbaseline", "versionnumber"),
        };
        var originalId = scope.ApplicationId.ToString("D");
        query.Criteria.AddCondition("new_applicationguid", ConditionOperator.Equal, originalId);
        var rows = service.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 1)
            return null;

        var row = rows.Entities[0];
        if (row.LogicalName != Table || row.Id == Guid.Empty || !F12ReservationRowClaim.ValidVersion(row.RowVersion) ||
            Read<OptionSetValue>(row, "statecode")?.Value != 0 ||
            Read<string>(row, "new_applicationguid") != originalId ||
            Read<string>(row, "new_applicationversion") != revision.ToString("D19", CultureInfo.InvariantCulture) ||
            Read<string>(row, "new_code") != scope.Code ||
            Read<string>(row, "new_executorid") != context.UserId.ToString("D") ||
            Read<string>(row, "new_operatorid") != context.InitiatingUserId.ToString("D") ||
            !ReadGuid(row, "new_roundguid", out var round) || !ReadGuid(row, "new_reviewerguid", out var reviewer) ||
            Read<int?>(row, "new_reviewversion") is not (> 0 and var reviewVersion) ||
            Read<DateTime?>(row, "new_reviewedutc") is not { } reviewed || reviewed == default || reviewed.Kind == DateTimeKind.Local ||
            Read<int?>(row, "new_retainbaseline") is not ((0 or 1) and var retention) ||
            Read<OptionSetValue>(row, "new_purpose")?.Value is not ((100000000 or 100000001 or 100000002) and var purpose))
            return null;

        var rehearsal = purpose != 100000000;
        var authorization = new F12Authorization(Organization, OrganizationId, context.InitiatingUserId, round,
            rehearsal, rehearsal ? scope.Code : null)
        {
            IsStressRound = purpose == 100000002,
        };
        var retain = retention == 1;
        if (!authorization.AllowsCode(scope.Code) || retain && purpose != 100000001)
            return null;

        return new F12OriginalApproval(authorization, scope, reviewer, reviewVersion,
            DateTime.SpecifyKind(reviewed, DateTimeKind.Utc), retain);
    }

    /// <summary>只讀存在且為指定 SDK 型別的值。錯型別不得被轉為另一種權威值。</summary>
    private static T? Read<T>(Entity entity, string name) =>
        entity.Attributes.TryGetValue(name, out var value) && value is T typed ? typed : default;

    /// <summary>只接受小寫 D 格式的非空正式識別，沒有別名與替代身分。</summary>
    private static bool ReadGuid(Entity entity, string name, out Guid value)
    {
        var raw = Read<string>(entity, name);
        return Guid.TryParseExact(raw, "D", out value) && value != Guid.Empty && raw == value.ToString("D");
    }
}
