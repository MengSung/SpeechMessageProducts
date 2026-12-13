/*
檔案整體說明
目的與定位：G1-7 在 goodshepherd20 以 F12 g201 的 T01 配發和合成主體驗證邀請存儲並行兌換。
主要功能與流程：先驗正式欄鍵、測試旗標及空基線，存下原作業，再由兩個不同事件競爭同一張代註冊邀請。
只接受一名勝方及一筆對應敗方摘要，重送勝方後兩列原生版次均應相同。此案不呼叫 LINE 或建立會友。
使用邊界與維護：鎖依 D365、LINE 順序取得。當次保護器及邀請碼只在記憶體，回執不含碼值或主體。
兩項工作全部返回後才釋放租約容器。失敗時使用獨立期限核對本輪主鍵、作業及範圍，拒絕刪除不明列。
清理以同一筆 CAS 交易執行，讀回空基線後才確認。診斷、容器與鎖由測試反序釋放。
*/
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>沿用草稿實機的核定清冊與單案回執機制，另以子標籤選取尚未驗收的邀請存儲。</summary>
public sealed partial class RegistrationDraftLiveTests
{
    /// <summary>以合成事件同時兌換，透過不同租約確認正式勝方、封鎖摘要、原事件冪等與清理結果。</summary>
    [Fact]
    [Trait("WP", "G1-7-Invite")]
    public async Task Invite_ConcurrentRedeem_OneWins_D365()
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var d365 = AcquireLock(common, "test-env-d365.lock");
        using var line = AcquireLock(common, "test-env-line.lock");
        var account = ReadManifestAccount(common);
        var operation = Guid.NewGuid();
        var directory = Path.Combine(common, "evidence", "gs2", "G1-7", "invite-live-" + operation.ToString("N"));
        Directory.CreateDirectory(directory);
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(directory, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct = deadline.Token;
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions(Product, Organization, "Server=127.0.0.1,1;Database=unused;Connect Timeout=1");
        var authority = new MenuJobChannelAuthority(manager, deployment, ReadPublicT01Options());
        var service = new D365InviteCodeService(manager, deployment, authority, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var stage = "scope";
        InviteRun? run = null;
        string? hash = null;
        Guid? winner = null;
        string? faultCode = null;
        int? location = null;
        bool verified = false;
        bool cleaned = false;
        bool attempted = false;
        try
        {
            if (authority.ResolveRegistrationScope(TenantCode, ct) is not { } scope || scope.ChurchId != account)
                throw new InvalidOperationException("配發不符。");
            string subject = "U" + Guid.NewGuid().ToString("N");
            run = new InviteRun(scope, operation, D365InviteCodeHash.HashSubject(subject), Guid.NewGuid(), Guid.NewGuid());
            stage = "baseline";
            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
            {
                D365InviteCodeService.VerifyInviteSchema(sdk);
                D365InviteCodeService.VerifyFailureSchema(sdk);
                run.RequireEmpty(sdk);
                return true;
            }, ct);
            await WriteNewAsync(directory, "intent.json", new { account, scope.ChannelId, operation, run.First, run.Second, run.FailureId });
            stage = "issue";
            attempted = true;
            var issued = await service.IssueAsync(new InviteIssueRequest(scope, InvitePurpose.ProxyRegistration, operation, null, null), ct);
            hash = D365InviteCodeHash.HashCode(issued.Code);
            Assert.Equal(operation, issued.InviteId);
            stage = "race";
            InviteRedeemRequest Request(Guid id) => new(new InviteScope(Guid.Empty, scope.ChannelId), subject, id, issued.Code)
            {
                SourceWebhookEventId = id.ToString("N")
            };
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<InviteRedemption?> Race(Guid id)
            {
                await start.Task;
                return await service.RedeemAsync(Request(id), ct);
            }
            var first = Task.Run(() => Race(run.First));
            var second = Task.Run(() => Race(run.Second));
            start.SetResult();
            var results = await Task.WhenAll(first, second);
            var result = Assert.Single(results.OfType<InviteRedemption>());
            winner = results[0] is null ? run.Second : run.First;
            Assert.Equal(winner.Value, result.OperationId);
            Assert.Equal(operation, result.InviteId);
            Assert.Equal(scope, result.Scope);
            stage = "replay";
            var before = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                sdk => run.ReadVersions(sdk, hash, winner.Value), ct);
            Assert.Equal(result, await service.RedeemAsync(Request(winner.Value), ct));
            var after = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                sdk => run.ReadVersions(sdk, hash, winner.Value), ct);
            Assert.Equal(before, after);
            verified = true;
        }
        catch (Exception exception)
        {
            if (exception is System.ServiceModel.FaultException<OrganizationServiceFault> fault)
                faultCode = fault.Detail?.ErrorCode.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
            location = new System.Diagnostics.StackTrace(exception, true).GetFrames()
                .FirstOrDefault(frame => frame.GetMethod()?.DeclaringType?.Namespace ==
                    typeof(D365InviteCodeService).Namespace)?.GetFileLineNumber();
            diagnostics.Report(exception, "G1-7.Live.Invite." + stage, notify: false);
        }
        finally
        {
            if (attempted && run is not null)
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    cleaned = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                        sdk => run.Cleanup(sdk, hash, cleanup.Token), cleanup.Token);
                }
                catch (Exception exception)
                {
                    diagnostics.Report(exception, "G1-7.Live.Invite.Cleanup", notify: false);
                }
            }
            await WriteNewAsync(directory, "readback.json", new { operation, stage, winner, verified, attempted, cleaned, faultCode, location });
        }
        if (!verified || !cleaned)
            throw new InvalidOperationException($"邀請實機於 {stage} 或清理階段失敗，請核對 {operation:N}。");
    }

    /// <summary>單案範圍只含合成主體摘要及伺服器作業，查詢與清理禁止跨案或依顯示名稱推斷所有權。</summary>
    internal sealed record InviteRun(InviteScope Scope, Guid Id, string Digest, Guid First, Guid Second)
    {
        private const string Invite = "new_memberinvite";
        private const string Failure = "new_inviteredeemfailure";

        /// <summary>沿用正式失敗視窗的穩定主鍵，另依 Channel 與主體摘要雙向驗證。</summary>
        internal Guid FailureId => DeterministicGuid.Create("Gs2.Invite.Failure.v1", Scope.ChannelId, Digest);

        /// <summary>先驗 g201 測試旗標，再以兩個原鍵讀回，任一基線非空即停止。</summary>
        internal void RequireEmpty(IOrganizationService sdk)
        {
            VerifyAccount(sdk);
            if (Read(sdk, Invite) is not null || Read(sdk, Failure) is not null)
                throw new InvalidOperationException("本輪原鍵應為空。");
        }

        /// <summary>確認兩個事件恰好分別對應消耗及失敗，跨租約只帶出版次。</summary>
        internal (string Invite, string Failure) ReadVersions(IOrganizationService sdk, string hash, Guid winner)
        {
            var invite = Read(sdk, Invite) ?? throw new InvalidOperationException("缺邀請。");
            var failure = Read(sdk, Failure) ?? throw new InvalidOperationException("缺失敗摘要。");
            if (VerifyRows(invite, failure, hash) != winner)
                throw new InvalidOperationException("勝方不符。");
            return (RequireVersion(invite), RequireVersion(failure));
        }

        /// <summary>前置核對通過才建立刪除請求。獨立期限屆滿或並行漂移時保留原意圖供對帳。</summary>
        internal bool Cleanup(IOrganizationService sdk, string? hash, CancellationToken ct)
        {
            VerifyAccount(sdk);
            var invite = Read(sdk, Invite);
            var failure = Read(sdk, Failure);
            if (invite is null && failure is null) return true;
            if (invite is null || hash is null)
                throw new InvalidOperationException("無法核對發碼回執。");
            VerifyRows(invite, failure, hash);
            var requests = new OrganizationRequestCollection { ConditionalDelete(invite) };
            if (failure is not null) requests.Add(ConditionalDelete(failure));
            ct.ThrowIfCancellationRequested();
            if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests }) is not ExecuteTransactionResponse)
                throw new InvalidOperationException("清理交易未確認。");
            RequireEmpty(sdk);
            return true;
        }

        /// <summary>同輪發碼後若只有一方已提交，仍須證明每一筆待清理列均屬本案，否則整批保留。</summary>
        internal Guid? VerifyRows(Entity invite, Entity? failure, string hash)
        {
            if (invite.LogicalName != Invite || invite.Id != Id ||
                invite.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
                tenant.Id != Scope.ChurchId || !MatchesChannel(invite) ||
                invite.GetAttributeValue<OptionSetValue>("new_purpose")?.Value != 100000002 ||
                invite.GetAttributeValue<string>("new_codehash") != hash ||
                invite.Contains("new_revokedon") || invite.Contains("new_contactid") || invite.Contains("new_usedbycontactid"))
                throw new InvalidOperationException("邀請所有權不符。");
            var operation = invite.GetAttributeValue<string>("new_redeemoperationid");
            Guid? used = operation == First.ToString("D") ? First : operation == Second.ToString("D") ? Second : null;
            if (used.HasValue)
            {
                if (invite.GetAttributeValue<string>("new_redeemersubjectdigest") != Digest ||
                    invite.GetAttributeValue<DateTime?>("new_usedon") is not { Kind: DateTimeKind.Utc })
                    throw new InvalidOperationException("兌換主體不符。");
            }
            else if (operation is not null || invite.Contains("new_usedon") || invite.Contains("new_redeemersubjectdigest"))
                throw new InvalidOperationException("兌換作業不符。");
            if (failure is null) return used;
            if (used is null || failure.LogicalName != Failure || failure.Id != FailureId || !MatchesChannel(failure) ||
                failure.GetAttributeValue<string>("new_subjectdigest") != Digest ||
                failure.GetAttributeValue<int?>("new_failedattempts") != 1 || failure.Contains("new_lockoutuntil"))
                throw new InvalidOperationException("失敗視窗所有權不符。");
            using var json = JsonDocument.Parse(failure.GetAttributeValue<string>("new_recentattempts") ?? "",
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            var loser = used == First ? Second : First;
            if (json.RootElement.GetArrayLength() != 1 ||
                json.RootElement[0].GetProperty("OperationId").GetString() != loser.ToString("D"))
                throw new InvalidOperationException("失敗事件不符。");
            return used;
        }

        /// <summary>原始 Lookup 型別、正式識別及啟用狀態都須相符，避免把停用資料當作本輪結果。</summary>
        private bool MatchesChannel(Entity row) =>
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
            row.GetAttributeValue<EntityReference>("new_channelid") is { LogicalName: "new_linechannel" } channel &&
            channel.Id == Scope.ChannelId;

        /// <summary>清理前再查測試教會，教會已改派或旗標不明時不執行刪除。</summary>
        private void VerifyAccount(IOrganizationService sdk)
        {
            var account = sdk.Retrieve("account", Scope.ChurchId, new ColumnSet("new_tenantcode", "new_istesttenant"));
            if (account.Id != Scope.ChurchId || account.LogicalName != "account" ||
                account.GetAttributeValue<string>("new_tenantcode") != TenantCode ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001)
                throw new InvalidOperationException("測試教會不符。");
        }

        /// <summary>至多取兩筆偵測歧義，失敗視窗任一主鍵或業務鍵命中都必須經完整核對。</summary>
        private Entity? Read(IOrganizationService sdk, string table)
        {
            var query = new QueryExpression(table) { TopCount = 2 };
            query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, table == Invite ? Id : FailureId);
            if (table == Invite)
                query.ColumnSet = new ColumnSet("new_tenantid", "new_channelid", "new_codehash", "new_purpose",
                    "new_revokedon", "new_contactid", "new_usedbycontactid", "new_usedon", "new_redeemoperationid",
                    "new_redeemersubjectdigest", "statecode", "versionnumber");
            else
            {
                query.Criteria.FilterOperator = LogicalOperator.Or;
                var key = query.Criteria.AddFilter(LogicalOperator.And);
                key.AddCondition("new_channelid", ConditionOperator.Equal, Scope.ChannelId);
                key.AddCondition("new_subjectdigest", ConditionOperator.Equal, Digest);
                query.ColumnSet = new ColumnSet("new_channelid", "new_subjectdigest", "new_recentattempts",
                    "new_failedattempts", "new_lockoutuntil", "statecode", "versionnumber");
            }
            var rows = sdk.RetrieveMultiple(query);
            if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
                throw new InvalidOperationException("原鍵讀回不完整。");
            return rows.Entities.SingleOrDefault();
        }
    }
}
