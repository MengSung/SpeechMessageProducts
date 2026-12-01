/*
檔案整體說明
目的與定位：F9 c122 自有資料的正式清理計畫，只用已成功回讀的三筆確認記錄，不承接F12租戶清理。
主要功能與流程：對照權威測試租戶旗標、既有寫前清冊、審核事件及發送結果，構成一個以三個RowVersion各自鎖定的交易；缺列或不確定直接拒絕。
使用邊界與維護：外層須先驗固定組織、取得環境鎖、完成並排空所有發送，借入Entity僅在本次建構使用。型別不開連線、計時器、快取或工作，不刪正式資料；離線測試只驗SDK候選而不是實機。
*/
using System;
using System.Globalization;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>完整驗證本輪候選後才交付原子交易，不能使用刪除名稱查詢或盲目補償。</summary>
internal static class F9ApprovalLiveCleanup
{
    /// <summary>本輪測試事件專用類型，不得用此清理其他產品審核資料。</summary>
    internal const string EventType = "f9_live";
    /// <summary>測試事件使用固定主體類型及清冊在建單前生成的獨立正式事件主鍵。</summary>
    internal const string SubjectEntity = "new_approval";

    /// <summary>清冊先前已確認的本輪純值，不含憑證、姓名、收件人或SDK物件。</summary>
    /// <param name="Tenant">本輪F12確認的c122正式租戶。</param>
    /// <param name="First">已確定成功決定的第一張審核單主鍵。</param>
    /// <param name="Second">手機尚未驗收且待審的第二張審核單主鍵。</param>
    /// <param name="Send">第二張卡片的正式發送紀錄主鍵。</param>
    /// <param name="FirstSubject">第一張卡片的寫前正式事件。</param>
    /// <param name="SecondSubject">第二張卡片的寫前正式事件。</param>
    /// <param name="Channel">只接受固定核定的T01 Channel ID。</param>
    /// <param name="Correlation">先寫入清冊的本輪發送事件。</param>
    internal sealed record Identity(Guid Tenant, Guid First, Guid Second, Guid Send, Guid FirstSubject, Guid SecondSubject, string Channel, string Correlation);

    /// <summary>取一致候選的正式ID與RowVersion，不匹配任一項都不發布交易。</summary>
    internal static ExecuteTransactionRequest CreateRequest(Entity tenant, Entity first, Entity second, Entity send, Identity expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.First == expected.Second || expected.FirstSubject == Guid.Empty || expected.SecondSubject == Guid.Empty ||
            expected.FirstSubject == expected.SecondSubject || expected.Channel != "2012804957" ||
            expected.Correlation is not { Length: 40 } correlation || !correlation.StartsWith("f9-live-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(correlation.AsSpan(8), "N", out var run) || run == Guid.Empty ||
            !correlation.AsSpan(8).SequenceEqual(run.ToString("N"))) throw Rejected();
        RequireIdentity(tenant, "account", expected.Tenant);
        if (tenant.GetAttributeValue<string>("new_tenantcode") != "c122" || !Choice(tenant, "new_istenant", 100000001) ||
            !Choice(tenant, "new_istesttenant", 100000001) || !Choice(tenant, "statecode", 0)) throw Rejected();

        var firstDelete = Approval(first, expected.First, expected.Tenant, expected.FirstSubject, 100000001);
        var secondDelete = Approval(second, expected.Second, expected.Tenant, expected.SecondSubject, 100000000);
        RequireIdentity(send, "new_sendrecord", expected.Send);
        if (!InTenant(send, "new_tenant", expected.Tenant) || send.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            send.GetAttributeValue<string>("new_channelkey") != expected.Channel ||
            send.GetAttributeValue<string>("new_correlationid") != expected.Correlation ||
            !Choice(send, "new_result", (int)SendRecordOutcome.Accepted)) throw Rejected();
        return new ExecuteTransactionRequest
        {
            ReturnResponses = true,
            Requests = new OrganizationRequestCollection { ConditionalDelete(send), secondDelete, firstDelete }
        };
    }

    /// <summary>決定及待審記錄分別核對本輪事件與預期狀態，不接受其他類型、租戶或臨時鍵。</summary>
    private static DeleteRequest Approval(Entity row, Guid id, Guid tenant, Guid subject, int status)
    {
        RequireIdentity(row, "new_approval", id);
        if (!InTenant(row, "new_tenantid", tenant) || row.GetAttributeValue<string>("new_type") != EventType ||
            row.GetAttributeValue<string>("new_subjectentity") != SubjectEntity ||
            row.GetAttributeValue<string>("new_subjectid") != subject.ToString("N") ||
            !Choice(row, "new_status", status)) throw Rejected();
        return ConditionalDelete(row);
    }

    /// <summary>將當次精確RowVersion帶入SDK條件刪除，避免讀取後有他人改動時仍成功刪除。</summary>
    private static DeleteRequest ConditionalDelete(Entity row)
    {
        string? value = row.RowVersion;
        if (value is not { Length: >= 1 and <= 20 } || value[0] == '0' ||
            !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong number) || number == 0)
            throw Rejected();
        return new DeleteRequest
        {
            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = value },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>SDK的列ID及主鍵欄位都必須對應同一清冊正式主鍵。</summary>
    private static void RequireIdentity(Entity? row, string logicalName, Guid id)
    {
        if (id == Guid.Empty || row is null || row.Id != id || row.LogicalName != logicalName ||
            row.GetAttributeValue<Guid>(logicalName + "id") != id) throw Rejected();
    }
    /// <summary>lookup的表型別與正式ID必須同時對應，不以顯示名稱或本機測試代碼放行。</summary>
    private static bool InTenant(Entity row, string field, Guid tenant) =>
        row.Attributes.TryGetValue(field, out object? value) && value is EntityReference { LogicalName: "account" } reference && reference.Id == tenant;
    /// <summary>拒絕缺choice、裸整數或其他SDK型別，不自行猜狀態。</summary>
    private static bool Choice(Entity row, string field, int expected) =>
        row.Attributes.TryGetValue(field, out object? value) && value is OptionSetValue option && option.Value == expected;
    /// <summary>固定診斷不包含任何實機資料或識別。</summary>
    private static InvalidDataException Rejected() => new("F9 live cleanup ownership is not proved.");
}
