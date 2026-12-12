/*
 * 檔案整體說明
 * 目的與定位：保護 G3-4 差勤、停班及醫療附件的 HTTP 邊界，以完整 Program 與 Kestrel 驗證。
 * 主要功能與流程：以獨立 Kestrel Host 的真實 Program.BuildApplication、F6、F8 與 MapLaneA 驗證匿名拒絕、approved development organization 的 fail-closed authority 解析、Host-local 假 authority 路由，以及固定 goodshepherd20 D365LeaveEntryOptions adapter 的完整選項 HTTP 請求。
 * 使用邊界與維護：合成 token、metadata、account、staff profile、contact、SDK lease 與 F8 決策只由各測試建立；不讀 secrets、不連 D365、SQL、LINE、銀行或真人資料。metadata gate／同教會結果是合成 adapter 證據，不代表 D365 發布或 LiveGS2。
 * 合成 F9 向量涵蓋不符用途、非正規案件版本及不同教會，驗證權威資料端完全未觸及。
 * 失敗與排空：HTTP 回應由呼叫端 Dispose，Host 停止後 Kestrel 埠與 temp root 釋放；每個 SDK lease 成功歸還或故障標記後歸還。驗證匿名回 401、已核准開發組態解析服務且持久權威固定拒絕不回 503、合成有效選項回 200/no-store。
 */
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>由真實驗證 Filter 與 MapLaneA 封鎖匿名及未接權威服務的業務入口。</summary>
[Collection("F2Host")]
public sealed class LeaveEndpointTests
{
    /// <summary>經真實 F6、F8、MapLaneA 與 Kestrel 呼叫已註冊 D365 adapter，確認固定測試組態不回 503。</summary>
    [Fact]
    public async Task Leave_D365EntryOptionsThroughProgramHost_ReturnsAuthorizedOptionsWithout503()
    {
        var applicantId = D365LeaveEntryOptionsTests.ApplicantId;
        var tenantId = D365LeaveEntryOptionsTests.TenantId;
        var slotId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-000000000002");
        var channelId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-000000000003");
        var identityProjection = LiffContact(applicantId, tenantId, slotId, channelId);
        var sdk = D365LeaveEntryOptionsTests.CreateService(query =>
        {
            var contact = query.Criteria.Conditions.Single(condition => condition.AttributeName == "new_contactid")
                .Values.Single();
            Assert.Equal(applicantId, Assert.IsType<Guid>(contact));
            return new EntityCollection([LeaveStaffProfile(applicantId, tenantId)]);
        }, liffActor: identityProjection);

        int acquired = 0;
        int released = 0;
        var leases = new List<Mock<IClientLease>>();
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Interlocked.Increment(ref acquired);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(sdk.Object);
            lease.Setup(value => value.MarkFaulted());
            lease.Setup(value => value.Dispose()).Callback(() => Interlocked.Increment(ref released));
            leases.Add(lease);
            return lease.Object;
        });
        manager.Setup(value => value.GetMetrics()).Returns(new DataversePoolMetrics());
        manager.Setup(value => value.Dispose());

        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(value => value.AuthorizeAsync(
                It.Is<Actor>(actor => actor.ContactId == applicantId && actor.TenantId == tenantId),
                "leave.apply", AccessOperation.Create,
                new DataScope(tenantId, applicantId, null), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic-tenant-read"));

        await using var host = new GoodShepherd2TestHost(services =>
        {
            // 直接註冊實際 adapter，隔離 D365 呼叫與 F3 Channel 啟動路徑；Program 的完整組合另由 CompositionTests 覆蓋。
            services.RemoveAll<IDataverseConnectionManager>();
            services.AddSingleton<IDataverseConnectionManager>(manager.Object);
            services.AddSingleton<IAccessPolicy>(policy.Object);
            services.AddScoped<D365LeaveEntryOptions>();
            services.AddScoped<ILeaveEntryOptions>(provider => provider.GetRequiredService<D365LeaveEntryOptions>());
        }, new Dictionary<string, string?>
        {
            // 明確清除隨應用程式複製的部署 Channel 值，避免從測試設定啟動 D365／LINE 通道。
            ["Channels:OrganizationId"] = null,
            ["LineChannels:TokenKey"] = null
        });
        await host.InitializeAsync();

        using var response = await host.GetAsync("/api/leave/options", bearer: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        Assert.Empty(payload.RootElement.GetProperty("types").EnumerateArray());
        Assert.Empty(payload.RootElement.GetProperty("deputies").EnumerateArray());
        Assert.Equal(2, acquired);
        Assert.Equal(2, released);
        Assert.All(leases, lease => lease.Verify(value => value.Dispose(), Times.Once));
        policy.Verify(value => value.AuthorizeAsync(It.IsAny<Actor>(), "leave.apply", AccessOperation.Create,
            new DataScope(tenantId, applicantId, null), It.IsAny<CancellationToken>()), Times.Once);

        var tempRoot = host.ContentRootPath;
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.False(Directory.Exists(tempRoot));
    }

    /// <summary>全球同源 API 仍須驗身分；approved development organization 下資料服務已解析，缺發布權威以固定 500 邊界拒絕而非 503。</summary>
    [Fact]
    public async Task Leave_RoutesRequireIdentityAndAuthority()
    {
        var id = Guid.NewGuid();
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();

        string path = $"/api/leave/requests/{id:D}";
        using var anonymous = await host.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var member = await host.GetAsync(path, true, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.InternalServerError, member.StatusCode);
        Assert.True(member.Headers.CacheControl?.NoStore);

        using var typhoon = new HttpRequestMessage(HttpMethod.Post, "/api/leave/typhoon");
        typhoon.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-b");
        using var denied = await host.SendAsync(typhoon);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    /// <summary>固定 goodshepherd20 Test Host 必須解析所有 G3-4 服務；未發布資料權威時授權請求不得因缺 DI 回 503。</summary>
    [Fact]
    public async Task Leave_TestOrganizationComposition_ResolvesFailClosedAuthoritiesWithout503()
    {
        var accessPolicy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        accessPolicy.Setup(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), It.IsAny<string>(),
                It.IsAny<AccessOperation>(), It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic-allowed"));
        var options = new SyntheticLeaveEntryOptions();
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<IAccessPolicy>(accessPolicy.Object);
            services.AddSingleton<ILeaveEntryOptions>(options);
        });
        await host.InitializeAsync();

        using (var scope = host.Services.CreateScope())
        {
            var adapter = Assert.IsType<LeavePersistenceContractAdapter>(
                scope.ServiceProvider.GetRequiredService<ILeaveAuthority>());
            Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<ILeaveTypeDefaultAuthority>());
            Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentGrantSource>());
            Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentRetentionStore>());
            Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentUpload>());
            Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<IPrivateAttachmentStore>());
            Assert.IsType<LeaveRequestService>(scope.ServiceProvider.GetRequiredService<LeaveRequestService>());
            Assert.IsType<LeaveAttachmentAccessService>(scope.ServiceProvider.GetRequiredService<LeaveAttachmentAccessService>());
            Assert.IsType<AttachmentRetentionJob>(scope.ServiceProvider.GetRequiredService<AttachmentRetentionJob>());
        }

        var requestId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var responses = new List<HttpResponseMessage>();
        try
        {
            responses.Add(await host.GetAsync("/api/leave/options", bearer: true));
            responses.Add(await host.GetAsync($"/api/leave/requests/{requestId:D}", bearer: true));
            responses.Add(await SendJsonAsync($"/api/leave/initialize", "{}"));
            responses.Add(await SendJsonAsync("/api/leave/requests",
                $"{{\"leaveTypeCode\":\"annual\",\"deputyContactId\":\"{Guid.NewGuid():D}\",\"startsAtLocal\":\"2026-12-11T09:00:00\",\"endsAtLocal\":\"2026-12-11T10:00:00\"}}"));
            responses.Add(await SendJsonAsync("/api/leave/typhoon", "{\"date\":\"2026-12-11\"}"));
            using (var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/leave/requests/{requestId:D}/attachments"))
            {
                upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-a");
                upload.Headers.Add("Idempotency-Key", "synthetic-upload-key");
                upload.Content = new ByteArrayContent([0x01, 0x02, 0x03]);
                upload.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                responses.Add(await host.SendAsync(upload));
            }
            responses.Add(await host.GetAsync(
                $"/api/leave/requests/{requestId:D}/attachments/{attachmentId:D}", bearer: true));

            Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, responses[^1].StatusCode);
            Assert.All(responses, response => Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode));
            foreach (var response in responses.Where(response => response.StatusCode == HttpStatusCode.InternalServerError))
                Assert.DoesNotContain(LeavePersistenceContractException.SafeMessage,
                    await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            accessPolicy.Verify(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), It.IsAny<string>(),
                It.IsAny<AccessOperation>(), It.IsAny<DataScope>(), It.IsAny<CancellationToken>()), Times.Exactly(5));
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }

        Assert.Equal(0, host.ActiveLeases);

        async Task<HttpResponseMessage> SendJsonAsync(string path, string json)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-a");
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            return await host.SendAsync(request);
        }
    }

    /// <summary>以完整 Program／Kestrel 管線證明合成 G3-4 authority 已註冊時服務可解析、匿名請求仍拒絕，已驗身分不回 503。</summary>
    [Fact]
    public async Task Leave_CompositionWithHostLocalAuthorities_ResolvesServicesAndServesOptions()
    {
        var leaveAuthority = new Mock<ILeaveAuthority>(MockBehavior.Strict).Object;
        var leaveTypeAuthority = new Mock<ILeaveTypeDefaultAuthority>(MockBehavior.Strict).Object;
        var attachmentGrants = new Mock<ILeaveAttachmentGrantSource>(MockBehavior.Strict).Object;
        var retentionStore = new Mock<ILeaveAttachmentRetentionStore>(MockBehavior.Strict).Object;
        var attachmentStore = new Mock<IPrivateAttachmentStore>(MockBehavior.Strict).Object;
        var attachmentUpload = new SyntheticLeaveAttachmentUpload();
        var entryOptions = new SyntheticLeaveEntryOptions();
        var accessPolicy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        accessPolicy.Setup(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "leave.apply", AccessOperation.Create,
                It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic-allowed"));

        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(leaveAuthority);
            services.AddSingleton(leaveTypeAuthority);
            services.AddSingleton(attachmentGrants);
            services.AddSingleton(retentionStore);
            services.AddSingleton(attachmentStore);
            services.AddSingleton<ILeaveAttachmentUpload>(attachmentUpload);
            services.AddSingleton<ILeaveEntryOptions>(entryOptions);
            services.AddSingleton(accessPolicy.Object);
        });
        await host.InitializeAsync();

        using var scope = host.Services.CreateScope();
        Assert.Same(leaveAuthority, scope.ServiceProvider.GetRequiredService<ILeaveAuthority>());
        Assert.IsType<LeaveRequestService>(scope.ServiceProvider.GetRequiredService<LeaveRequestService>());
        Assert.Same(leaveTypeAuthority, scope.ServiceProvider.GetRequiredService<ILeaveTypeDefaultAuthority>());
        Assert.Same(attachmentGrants, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentGrantSource>());
        Assert.Same(retentionStore, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentRetentionStore>());
        Assert.Same(attachmentUpload, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentUpload>());
        Assert.Same(entryOptions, scope.ServiceProvider.GetRequiredService<ILeaveEntryOptions>());
        Assert.IsType<LeaveAttachmentAccessService>(scope.ServiceProvider.GetRequiredService<LeaveAttachmentAccessService>());
        Assert.IsType<AttachmentRetentionJob>(scope.ServiceProvider.GetRequiredService<AttachmentRetentionJob>());

        using var anonymous = await host.GetAsync("/api/leave/options");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var authenticated = await host.GetAsync("/api/leave/options", true);
        Assert.Equal(HttpStatusCode.OK, authenticated.StatusCode);
        Assert.True(authenticated.Headers.CacheControl?.NoStore);
        Assert.Equal(1, entryOptions.ReadCalls);
        accessPolicy.Verify(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "leave.apply", AccessOperation.Create,
            It.IsAny<DataScope>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>只提供本測試的空選項投影，依當次已驗身份回傳教會與申請人而不保存跨請求狀態。</summary>
    private sealed class SyntheticLeaveEntryOptions : ILeaveEntryOptions
    {
        /// <summary>已授權路由實際讀取選項的次數。</summary>
        public int ReadCalls { get; private set; }

        /// <summary>回傳由呼叫端範圍建立的空選項，供測試驗證完整管線而不模擬 D365 資料。</summary>
        public Task<LeaveEntryOptions?> ReadAsync(LeaveActorScope scope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalls++;
            return Task.FromResult<LeaveEntryOptions?>(new LeaveEntryOptions(scope.TenantId, scope.ContactId, [], []));
        }
    }

    /// <summary>建立 F6 joined projection，所有租戶、名額與 Channel Lookup 均採固定正式 ID。</summary>
    private static Entity LiffContact(Guid applicantId, Guid tenantId, Guid slotId, Guid channelId)
    {
        var contact = new Entity("contact", applicantId)
        {
            ["new_lineid"] = "synthetic-a",
            ["parentcustomerid"] = new EntityReference("account", tenantId)
        };
        Add("tenant", "account", "accountid", tenantId);
        Add("tenant", "account", "name", "好牧人測試教會 A");
        Add("tenant", "account", "new_istenant", new OptionSetValue(100000001));
        Add("tenant", "account", "new_channelslot", new EntityReference("new_channelslot", slotId));
        Add("slot", "new_channelslot", "new_channelslotid", slotId);
        Add("slot", "new_channelslot", "new_tenant", new EntityReference("account", tenantId));
        Add("slot", "new_channelslot", "new_channel", new EntityReference("new_linechannel", channelId));
        Add("channel", "new_linechannel", "new_linechannelid", channelId);
        Add("channel", "new_linechannel", "new_product", "GoodShepherd2");
        Add("channel", "new_linechannel", "new_channelid", "2012804957");
        return contact;

        void Add(string alias, string entityName, string attribute, object value) =>
            contact[alias + "." + attribute] = new AliasedValue(entityName, attribute, value);
    }

    /// <summary>建立固定測試教會的合成啟用 StaffProfile，不透過字串或姓名指定 Contact 歸屬。</summary>
    private static Entity LeaveStaffProfile(Guid applicantId, Guid tenantId) => new("new_staffprofile",
        Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-000000000004"))
    {
        ["new_tenantid"] = new EntityReference("account", tenantId),
        ["new_contactid"] = new EntityReference("contact", applicantId),
        ["new_isemployee"] = new OptionSetValue(100000001),
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>不讀取或寫入本文的附件 upload 替身，測試只要求 Host 能解析其介面。</summary>
    private sealed class SyntheticLeaveAttachmentUpload : ILeaveAttachmentUpload
    {
        /// <summary>未被此組合測試呼叫，避免產生附件或留下任何持久狀態。</summary>
        public Task<LeaveAttachmentKey?> SaveForApplicantAsync(LeaveActorScope applicant, Guid requestId,
            string idempotencyKey, Stream content, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LeaveAttachmentKey?>(null);
        }
    }

    /// <summary>同一權威 F9 掛勾拒絕錯實體、格式不符版本與異教會操作者，所有拒絕皆發生於資料端存取之前。</summary>
    [Fact]
    public async Task Leave_F9WrongScopeAndMalformedVersion_NeverReadRequest()
    {
        var authority = new Mock<ILeaveAuthority>(MockBehavior.Strict);
        var processor = new LeaveApprovalHandler(new LeaveRequestService(authority.Object, new LeaveCalculator()));
        var sender = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        var record = new ApprovalTypedEvent(Guid.NewGuid(), Guid.NewGuid(), "gs2_leave_v1",
            "new_leaverequest", Guid.NewGuid(), "leave_approve");
        Assert.False(processor.CanHandle(record with { SubjectEntity = "new_tenantapplication" }));
        Assert.False(processor.CanHandle(record with { Type = "gs2_leave_v01" }));
        Assert.True(processor.CanHandle(record));

        var result = await processor.HandleAsync(record, sender, ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.Equal(ApprovalTypedDispatchStatus.Forbidden, result);
        authority.VerifyNoOtherCalls();
    }
}
