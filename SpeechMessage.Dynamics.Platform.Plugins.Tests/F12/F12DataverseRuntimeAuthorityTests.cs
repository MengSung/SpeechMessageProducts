/*
檔案整體說明
目的與定位：保護正式 F12DataverseRuntimeAuthority 的執行身分、API 繫結、專用權限與時鐘證據閘門。
主要流程：每項案例建立自己的 strict SDK mock、根交易 context 和合成時鐘；正例逐一供應唯一 Published Custom API、執行者 Global Read、new_f12execute 系統 privilege、WhoAmI 及完整獨立時鐘錨點。拒絕案例只改一個條件，檢查在錯誤來源進入後續查詢前即停止。
使用邊界與維護：只用合成 SDK 與固定記憶體值，不連 D365、不建立檔案／程序／計時器，也不持有跨測試資源。每案結束即由 Moq 測試 owner 釋放所有參照。
驗證意義：本測試證明 authority 的資料形狀與 fail-closed 分支，不代表 D365 主機、角色、已註冊父動作或六項首次註冊證據已通過。
*/
using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>以 strict SDK 和一次性合成時鐘核對正式 authority 的允許與拒絕條件。</summary>
public sealed class F12DataverseRuntimeAuthorityTests
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid ExecutorId = Guid.NewGuid();
    private static readonly Guid OperatorId = Guid.NewGuid();
    private static readonly Guid ApiId = Guid.NewGuid();
    private static readonly Guid PluginId = Guid.NewGuid();
    private static readonly Guid PrivilegeId = Guid.NewGuid();
    private static readonly Guid BootId = Guid.NewGuid();
    private static readonly DateTime AnchorUtc = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>只有實際 Custom API、執行者 Global Read、標記表 privilege、WhoAmI 與同機錨點同時相符才允許。</summary>
    [Fact]
    public void VerifiesApiExecutorPrivilegeAndIndependentClock()
    {
        var context = Context();
        var sdk = Service();
        var runtime = new F12DataverseRuntimeAuthority(sdk.Object, context,
            () => new F12ClockObservation("D365APP01", BootId, 31_000, 1_000, AnchorUtc.AddMilliseconds(29_500)));

        Assert.True(runtime.VerifyExecution(context, Authorization(), ApiId, PluginId, PrivilegeId));
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Exactly(2));
        sdk.Verify(service => service.Execute(It.IsAny<OrganizationRequest>()), Times.Exactly(3));
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>API 身分、實際執行者 privilege 或主機啟動時鐘不符時不得執行原案或交易清理。</summary>
    [Theory]
    [InlineData("wrong-api")]
    [InlineData("missing-global-privilege")]
    [InlineData("wrong-marker-privilege")]
    [InlineData("wrong-organization")]
    [InlineData("wrong-clock")]
    public void RefusesUnprovenRuntimeAuthority(string fault)
    {
        var context = Context(fault);
        var sdk = Service(fault);
        var runtime = new F12DataverseRuntimeAuthority(sdk.Object, context,
            () => fault == "wrong-clock"
                ? new F12ClockObservation("D365APP02", BootId, 31_000, 1_000, AnchorUtc.AddMilliseconds(29_500))
                : new F12ClockObservation("D365APP01", BootId, 31_000, 1_000, AnchorUtc.AddMilliseconds(29_500)));

        if (fault == "wrong-clock")
            Assert.Throws<InvalidOperationException>(() => runtime.VerifyExecution(context, Authorization(), ApiId, PluginId, PrivilegeId));
        else
            Assert.False(runtime.VerifyExecution(context, Authorization(),
                fault == "wrong-api" ? Guid.NewGuid() : ApiId, PluginId, PrivilegeId));
        VerifyCalls(sdk, fault);
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>錯誤的 root context 在任何 SDK 查詢前拒絕，且不沿用先前成功執行的測試物件。</summary>
    [Fact]
    public void RefusesDifferentContextBeforeSdkAccess()
    {
        var root = Context();
        var other = Context();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var runtime = new F12DataverseRuntimeAuthority(sdk.Object, root,
            () => new F12ClockObservation("D365APP01", BootId, 31_000, 1_000, AnchorUtc.AddMilliseconds(29_500)));

        Assert.False(runtime.VerifyExecution(other, Authorization(), ApiId, PluginId, PrivilegeId));
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>每個測項使用獨立 platform context，只有根同步 Reserve 動詞符合固定驗證邊界。</summary>
    private static IPluginExecutionContext Context(string fault = "valid")
    {
        var context = new Mock<IPluginExecutionContext>(MockBehavior.Strict);
        context.SetupGet(item => item.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(item => item.OrganizationId).Returns(fault == "wrong-organization" ? Guid.NewGuid() : OrganizationId);
        context.SetupGet(item => item.UserId).Returns(ExecutorId);
        context.SetupGet(item => item.InitiatingUserId).Returns(OperatorId);
        context.SetupGet(item => item.MessageName).Returns("new_F12ReserveAccount");
        context.SetupGet(item => item.CorrelationId).Returns(Guid.NewGuid());
        context.SetupGet(item => item.Depth).Returns(1);
        context.SetupGet(item => item.Stage).Returns(30);
        context.SetupGet(item => item.Mode).Returns(0);
        context.SetupGet(item => item.IsInTransaction).Returns(true);
        context.SetupGet(item => item.ParentContext).Returns((IPluginExecutionContext)null!);
        return context.Object;
    }

    /// <summary>SDK 輸入中沒有 authority，授權只由固定組織與本次 platform 主體構成。</summary>
    private static F12Authorization Authorization() => new("goodshepherd20", OrganizationId, OperatorId, Guid.NewGuid(), false, null);

    /// <summary>Strict SDK 只接受本案例明列的 Published API、權限、WhoAmI 與獨立時鐘查詢。</summary>
    private static Mock<IOrganizationService> Service(string fault = "valid")
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(raw =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal(2, query.TopCount);
            Assert.False(query.ColumnSet.AllColumns);
            if (query.EntityName == "customapi")
            {
                Assert.Equal("uniquename", Assert.Single(query.Criteria.Conditions).AttributeName);
                var api = new Entity("customapi", ApiId)
                {
                    ["uniquename"] = "new_F12ReserveAccount",
                    ["bindingtype"] = new OptionSetValue(0),
                    ["isfunction"] = false,
                    ["allowedcustomprocessingsteptype"] = new OptionSetValue(0),
                    ["executeprivilegename"] = "prvReadnew_f12execute",
                    ["plugintypeid"] = new EntityReference("plugintype", PluginId),
                };
                return new EntityCollection { Entities = { api } };
            }

            Assert.Equal("new_f12clockauthority", query.EntityName);
            Assert.Equal("new_name", Assert.Single(query.Criteria.Conditions).AttributeName);
            var clock = new Entity("new_f12clockauthority", Guid.NewGuid())
            {
                ["new_name"] = "D365APP01",
                ["new_host"] = "D365APP01",
                ["new_bootidentity"] = BootId.ToString("D"),
                ["new_epoch"] = 7,
                ["new_anchorutc"] = AnchorUtc,
                ["new_anchorticks"] = "1000",
                ["new_tickfrequency"] = "1000",
                ["new_highwaterutc"] = AnchorUtc.AddSeconds(29),
                ["new_validthroughutc"] = AnchorUtc.AddMinutes(1),
                ["new_maxwallskewms"] = 2_000,
            };
            return new EntityCollection { Entities = { clock } };
        });
        service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request => request switch
        {
            RetrieveUserPrivilegesRequest user => UserPrivileges(user, fault),
            RetrieveEntityRequest marker => MarkerPrivilege(marker, fault),
            WhoAmIRequest => WhoAmI(),
            _ => throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.")
        });
        return service;
    }

    /// <summary>執行者只需持有該唯一 Global Read 權限，不接受局部深度。</summary>
    private static RetrieveUserPrivilegesResponse UserPrivileges(RetrieveUserPrivilegesRequest request, string fault)
    {
        Assert.Equal(ExecutorId, request.UserId);
        var grant = new RolePrivilege
        {
            PrivilegeId = fault == "missing-global-privilege" ? Guid.NewGuid() : PrivilegeId,
            Depth = PrivilegeDepth.Global,
        };
        return new RetrieveUserPrivilegesResponse { Results = { ["RolePrivileges"] = new[] { grant } } };
    }

    /// <summary>Published 標記表只提供固定系統 Read privilege，不以其他表權限替代。</summary>
    private static RetrieveEntityResponse MarkerPrivilege(RetrieveEntityRequest request, string fault)
    {
        Assert.Equal("new_f12execute", request.LogicalName);
        Assert.Equal(EntityFilters.Privileges, request.EntityFilters);
        Assert.False(request.RetrieveAsIfPublished);
        var metadata = new EntityMetadata { LogicalName = "new_f12execute" };
        var privilege = (SecurityPrivilegeMetadata)Activator.CreateInstance(typeof(SecurityPrivilegeMetadata), true)!;
        Set(privilege, "PrivilegeType", PrivilegeType.Read);
        Set(privilege, "Name", "prvReadnew_f12execute");
        Set(privilege, "PrivilegeId", fault == "wrong-marker-privilege" ? Guid.NewGuid() : PrivilegeId);
        Set(metadata, "Privileges", new[] { privilege });
        return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
    }

    /// <summary>WhoAmI 必須回傳與執行 context 相同的 goodshepherd20 executor。</summary>
    private static WhoAmIResponse WhoAmI() => new()
    {
        Results = { ["OrganizationId"] = OrganizationId, ["UserId"] = ExecutorId }
    };

    /// <summary>測試專用設定唯讀 SDK metadata 的系統欄，產品程式不得手動建立正式識別。</summary>
    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    /// <summary>各拒絕案例只可走到首次失敗閘門，不得繼續讀取下游權威或寫入資料。</summary>
    private static void VerifyCalls(Mock<IOrganizationService> service, string fault)
    {
        var queries = fault switch
        {
            "wrong-organization" => 0,
            "wrong-api" or "missing-global-privilege" or "wrong-marker-privilege" => 1,
            _ => 2,
        };
        var requests = fault switch
        {
            "wrong-organization" or "wrong-api" => 0,
            "missing-global-privilege" => 1,
            "wrong-marker-privilege" => 2,
            _ => 3,
        };
        service.Verify(item => item.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Exactly(queries));
        service.Verify(item => item.Execute(It.IsAny<OrganizationRequest>()), Times.Exactly(requests));
    }
}
