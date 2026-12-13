/*
檔案整體說明
目的與定位：驗證 G2-4 D365 greeting adapter 候選的固定組織範圍、缺權威拒絕及 AddLaneB 組合順序。
主要功能與流程：以合成 metadata gate 與 DI service collection 測試規劃、授權、派送共用 scoped adapter，額度獨立；
權威缺席時 adapter 於任何業務資料列 I/O 前明確拒絕，AddLaneB 不把候選介面誤當成完整 F4 readiness；
當四個完整 owner 由 Host 明確提供時，F4 規劃與派送 handler 才能註冊。
使用邊界與維護：測試不連線 D365、SQL、F4 runtime 或 LINE。每個容器與 scope 均由 using 釋放，替身不保留跨測例狀態。
另以嚴格 SDK 替身注入錯序、重複、跨教會及取消，驗證日期最小化與完整分頁後才回傳。
驗證契約：保護組織隔離、owner completeness、metadata blocker fail closed 及 F4 路由條件；成功只證 DI／拒絕行為，
不代表 published schema、原子額度、現行授權、F5 原鍵或 LiveGS2 已完成。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Greeting;

/// <summary>驗證 G2-4 固定部署 adapter 的依賴接線與 F4 fail-closed 條件。</summary>
public sealed class D365GreetingAdapterTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] MetadataBlockers = ["contact.new_gs2blessingenabled 尚未發布"];

    /// <summary>固定 goodshepherd20 註冊三個介面至同一 scoped 候選及獨立額度服務，但欠正式 owner 時不發布 Greeting F4 handler。</summary>
    [Fact]
    public void AddLaneB_ResolvesOneD365GreetingCandidateWithoutEnablingF4()
    {
        var builder = CreateBuilder(OrganizationId);
        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var plan = scope.ServiceProvider.GetRequiredService<IGreetingPlanAuthority>();
        Assert.Same(plan, scope.ServiceProvider.GetRequiredService<IGreetingAuthority>());
        Assert.IsType<D365GreetingCapStore>(scope.ServiceProvider.GetRequiredService<IGreetingCapStore>());
        Assert.NotSame(plan, scope.ServiceProvider.GetRequiredService<IGreetingCapStore>());
        Assert.Same(plan, scope.ServiceProvider.GetRequiredService<IGreetingDelivery>());
        Assert.IsType<D365GreetingAdapterCandidate>(plan);
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler.Name is "greeting-plan" or "greeting-dispatch");
    }

    /// <summary>錯誤 Channels 組織不解析或註冊固定 goodshepherd20 Greeting adapter。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterGreetingCandidateForAnotherOrganization()
    {
        var builder = CreateBuilder(Guid.NewGuid());
        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<IGreetingPlanAuthority>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingAuthority>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingCapStore>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingDelivery>());
    }

    /// <summary>缺少 Host 擁有的教會時鐘時不註冊 Greeting adapter，避免以工作站時間查詢生日資料。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterGreetingCandidateWithoutChurchClock()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Channels:OrganizationId"] = OrganizationId.ToString("D");
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());

        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<IGreetingPlanAuthority>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingAuthority>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingDelivery>());
    }

    /// <summary>真正四個權威 owner 在組合前已完整註冊時，AddLaneB 接入兩個固定 Greeting F4 路由。</summary>
    [Fact]
    public void AddLaneB_RegistersGreetingF4HandlersOnlyWhenAllOwnersAreProvided()
    {
        var builder = CreateBuilder(OrganizationId);
        builder.Services.AddSingleton<IGreetingPlanAuthority, EmptyPlanAuthority>();
        builder.Services.AddSingleton(Mock.Of<IGreetingAuthority>());
        builder.Services.AddSingleton(Mock.Of<IGreetingCapStore>());
        builder.Services.AddSingleton(Mock.Of<IGreetingDelivery>());
        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var names = scope.ServiceProvider.GetServices<IScheduledJobHandler>()
            .Select(handler => handler.Name).ToArray();
        Assert.Contains("greeting-plan", names);
        Assert.Contains("greeting-dispatch", names);
    }

    /// <summary>業務權威缺件時先走 schema gate，再以固定 blocker 拒絕規劃資料列讀取。</summary>
    [Fact]
    public async Task PlanAdapter_RejectsUnavailableAuthorityBeforeAnyBusinessRowRead()
    {
        var capabilityCalls = 0;
        var readiness = new GreetingSchemaReadiness(false, false, false,
            Array.AsReadOnly(MetadataBlockers));
        var adapter = new D365GreetingAdapterCandidate(_ =>
        {
            capabilityCalls++;
            return readiness;
        }, OrganizationId);

        var error = await Assert.ThrowsAsync<D365GreetingAdapterUnavailableException>(() =>
            ((IGreetingPlanAuthority)adapter).ReadPageAsync(new GreetingScope(OrganizationId, Guid.NewGuid()),
                new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero), Guid.Empty, 50, CancellationToken.None));

        Assert.Equal(1, capabilityCalls);
        Assert.Contains("正式祝福授權與 F5 同鍵交易尚未實作", error.Blockers);
    }

    /// <summary>合成 SDK 反序交回相同日期的兩個正式 ID，確認依 .NET 游標分頁，停用的紀念日不列入查詢。</summary>
    [Fact]
    public void PlanContacts_DescendingSdkOrderReturnsBothIdsAndOnlyEnabledDates()
    {
        var scope = new GreetingScope(OrganizationId, Guid.NewGuid());
        var first = Guid.Parse("00000001-0000-0000-0000-000000000002");
        var last = Guid.Parse("00000002-0000-0000-0000-000000000001");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("contact", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, item => item.AttributeName == "parentcustomerid" &&
                Equals(item.Values.Single(), scope.ChurchId));
            Assert.DoesNotContain("anniversary", query.ColumnSet.Columns);
            if (!query.ColumnSet.Columns.Contains("birthdate"))
                return new EntityCollection([Contact(scope, last), Contact(scope, first)]);
            var id = Assert.IsType<Guid>(query.Criteria.Conditions.Single(item =>
                item.AttributeName == "contactid").Values.Single());
            var row = Contact(scope, id);
            row["birthdate"] = new DateTime(1995, 12, 31, 16, 0, 0, DateTimeKind.Utc);
            return new EntityCollection([row]);
        });
        var policy = new BlessingSettingsView(1, false, true, false, "08:15", 10, null);
        var scheduled = new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero);
        var page = D365GreetingAdapterCandidate.ReadContacts(sdk.Object, new ChurchClock(), scope, scheduled,
            Guid.Empty, 1, policy, default);
        Assert.True(page.HasMore);
        Assert.Equal(new TimeSpan(8, 15, 0), page.SendAt);
        Assert.Equal(new GreetingContact(scope, first, new DateTime(1996, 1, 1), null), Assert.Single(page.Contacts));
        var next = D365GreetingAdapterCandidate.ReadContacts(sdk.Object, new ChurchClock(), scope, scheduled,
            first, 1, policy, default);
        Assert.False(next.HasMore);
        Assert.Equal(new GreetingContact(scope, last, new DateTime(1996, 1, 1), null), Assert.Single(next.Contacts));
    }

    /// <summary>注入重複 ID、外教會、缺頁憑證或二次讀回移轉教會，驗證任何不完整頁面整體拒絕。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("cookie")]
    [InlineData("moved")]
    public void PlanContacts_RejectsInvalidIdentityAndPaging(string fault)
    {
        var scope = new GreetingScope(OrganizationId, Guid.NewGuid());
        var id = Guid.NewGuid();
        var local = Contact(scope, id);
        var foreign = Contact(scope with { ChurchId = Guid.NewGuid() }, id);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.SetupSequence(x => x.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(fault switch
            {
                "duplicate" => new EntityCollection([local, local]),
                "foreign" => new EntityCollection([foreign]),
                "cookie" => new EntityCollection([local]) { MoreRecords = true },
                _ => new EntityCollection([local])
            })
            .Returns(new EntityCollection([foreign]));
        Assert.Throws<InvalidOperationException>(() => D365GreetingAdapterCandidate.ReadContacts(
            sdk.Object, new ChurchClock(), scope, default, Guid.Empty, 1,
            new BlessingSettingsView(1, false, true, false, "08:15", 10, null), default));
        sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Exactly(fault == "moved" ? 2 : 1));
    }

    /// <summary>索引讀取返回時取消，確認取消訊號傳出且無後續生日查詢。測例獨佔並釋放取消來源。</summary>
    [Fact]
    public void PlanContacts_CancelAfterIndexStopsBeforeDates()
    {
        using var cancellation = new CancellationTokenSource();
        var scope = new GreetingScope(OrganizationId, Guid.NewGuid());
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Callback(() => cancellation.Cancel())
            .Returns(new EntityCollection([Contact(scope, Guid.NewGuid())]));
        Assert.Throws<OperationCanceledException>(() => D365GreetingAdapterCandidate.ReadContacts(
            sdk.Object, new ChurchClock(), scope, default, Guid.Empty, 1,
            new BlessingSettingsView(1, false, true, false, "08:15", 10, null), cancellation.Token));
        sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
    }

    /// <summary>每次新建獨立合成 Contact，僅帶查詢必須重驗的直接教會、主鍵與啟用狀態。</summary>
    private static Entity Contact(GreetingScope scope, Guid id) => new("contact", id)
    {
        ["contactid"] = id,
        ["parentcustomerid"] = new EntityReference("account", scope.ChurchId),
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>建構固定組織的離線 Host，不啟動服務或外部連線。</summary>
    private static WebApplicationBuilder CreateBuilder(Guid channelOrganization)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Channels:OrganizationId"] = channelOrganization.ToString("D");
        builder.Configuration["Care:Detection:RecentWeeks"] = "6";
        builder.Configuration["Care:Detection:BaselineWeeks"] = "6";
        builder.Configuration["Care:Detection:MinimumFrequencyDropPercentagePoints"] = "25";
        builder.Configuration["Care:Detection:NewVisitorFollowUpWeeks"] = "4";
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        return builder;
    }

    /// <summary>組合測試用空頁替身；只回報無新頁，不持有 Contact 資料或外部資源。</summary>
    private sealed class EmptyPlanAuthority : IGreetingPlanAuthority
    {
        /// <summary>遵守呼叫端取消訊號並回傳沒有下一頁的合成來源結果。</summary>
        public Task<GreetingPlanPage?> ReadPageAsync(GreetingScope scope, DateTimeOffset scheduledUtc,
            Guid afterContactId, int maximumRows, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<GreetingPlanPage?>(null);
        }
    }
}
