/*
檔案整體說明
目的與定位：G1-7 LINE 邀請入口的 D365 公開 Channel 驗證器，供已驗簽 Webhook 尋找邀請前確認固定產品與測試組織的 Messaging Channel。
主要功能與流程：先以 Host 固定 LiffOptions 比對事件公開 Channel，再借用一次 WhoAmI 已驗的 Dataverse lease，以精確公開鍵讀取唯一 new_linechannel 列。
只有實體主鍵、產品、Channel 類型、啟用列狀態與營運／額滿 Channel 狀態均相符時，才返回空教會的 InviteScope；後續邀請服務必須以 new_codehash 唯一找出教會並重驗原 Channel。
信任邊界與生命週期：本檔不從 request 選組織或 Channel，LINE userId 僅做形狀檢查，不能視為身分授權。SDK lease 只在同步讀取內借用，完成或例外時由共用 lease owner 排空及釋放，沒有快取或背景工作。
失敗與驗證：錯公開鍵、未配置部署、未找到或不唯一的 Channel 均拒絕；SDK 例外保留原錯誤並由租約標記故障。合成 SDK 測試驗固定組織、Channel 欄位、空教會輸出、錯配拒絕與故障釋放，不代替測試站權限及 LiveGS2 讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>驗證唯一正式 Messaging Channel，將首次邀請的教會解析延後至持久碼雜湊權威。</summary>
internal sealed class D365InviteWebhookScopeResolver(
    IDataverseConnectionManager manager,
    SchedulingOptions deployment,
    LiffOptions liff) : IInviteWebhookScopeResolver
{
    private const string ChannelTable = "new_linechannel";
    private const string Product = "GoodShepherd2";
    private const int ProductPool = 100000001;
    private const int Operating = 100000001;
    private const int Full = 100000002;

    /// <summary>
    /// 只接受已驗事件中的固定公開 Messaging Channel 與符合 LINE userId 格式的 subject。
    /// 返回的 ChurchId 刻意為空，表示它不是教會授權；IInviteCodeService 必須再以邀請 Active 鍵找唯一原教會。
    /// </summary>
    public ValueTask<InviteScope?> ResolveAsync(string messagingChannelId, string lineUserId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != Product || deployment.OrganizationId == Guid.Empty || !liff.IsConfigured ||
            !string.Equals(messagingChannelId, liff.MessagingChannelKey, StringComparison.Ordinal) ||
            !D365InviteCodeHash.IsLineUser(lineUserId))
            return ValueTask.FromResult<InviteScope?>(null);

        var channelId = GoodShepherd2SchedulingCrmLease.Execute<Guid?>(manager, deployment.OrganizationId,
            service => ReadChannel(service, messagingChannelId, cancellationToken), cancellationToken);
        return ValueTask.FromResult<InviteScope?>(channelId is Guid id ? new InviteScope(Guid.Empty, id) : null);
    }

    /// <summary>有界讀回唯一啟用 Channel，任何其他租戶或狀態不能成為失敗計數的鍵。</summary>
    private static Guid? ReadChannel(IOrganizationService service, string messagingChannelId, CancellationToken ct)
    {
        var query = new QueryExpression(ChannelTable)
        {
            ColumnSet = new ColumnSet("new_channelid", "new_product", "new_channeltype",
                "new_channelstatus", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, messagingChannelId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count == 0)
            return null;
        if (rows.Entities.Count != 1)
            throw new InvalidOperationException("The invite Messaging Channel projection is not unique.");

        var row = rows.Entities[0];
        if (row is not { LogicalName: ChannelTable, Id: var channel } || channel == Guid.Empty ||
            row.GetAttributeValue<string>("new_channelid") != messagingChannelId ||
            row.GetAttributeValue<string>("new_product") != Product ||
            row.GetAttributeValue<OptionSetValue>("new_channeltype") is not { Value: ProductPool } ||
            row.GetAttributeValue<OptionSetValue>("new_channelstatus") is not { Value: Operating or Full } ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            return null;

        return channel;
    }
}
