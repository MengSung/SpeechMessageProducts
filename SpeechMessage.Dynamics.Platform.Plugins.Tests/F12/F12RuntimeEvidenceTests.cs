/*
檔案整體說明
目的與定位：保護 F12 父動作在同次 goodshepherd20 根交易的執行證據契約，避免把回合核准誤當作部署驗收。
主要流程：每案建立獨立合成 SDK、父管線及驗收來源，逐一注入外掛繫結、權限、並行、索引、上下文及回合漂移，
核對拒絕、原例外傳遞、零寫入及未驗收時不能借用時鐘或清理。正例核對四張表與八把鍵皆逐一讀回發布版。
使用邊界與維護：所有替身與識別只在單案存活，無外部連線、計時器、背景工作或真實帳戶。合成驗收不構成
D365 已註冊、具有實際權限、Windows 原生時鐘可用、清理完成或交易回滾的證據。
*/
using System;
using System.Collections.Generic;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>以嚴格 SDK 替身限制所有允許的唯讀路徑，任何未預期的寫入會直接使測試失敗。</summary>
public sealed class F12RuntimeEvidenceTests
{
    /// <summary>即使完整發布讀回符合，也必須由獨立驗收權威核對同一執行人、回合及已註冊元件。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("no-owner")]
    [InlineData("rejected")]
    [InlineData("same-user")]
    [InlineData("wrong-org")]
    [InlineData("wrong-context")]
    [InlineData("wrong-privilege")]
    [InlineData("wrong-plugin")]
    [InlineData("duplicate")]
    [InlineData("partial")]
    [InlineData("not-granted")]
    [InlineData("local")]
    [InlineData("wrong-marker")]
    [InlineData("reservation-read")]
    [InlineData("wrong-privilege-source")]
    [InlineData("no-concurrency")]
    [InlineData("pending")]
    [InlineData("wrong-field")]
    [InlineData("duplicate-id")]
    [InlineData("timeout")]
    public void RequiresCurrentExecutionAndCompletePublishedEvidence(string fault)
    {
        var auth = new F12Authorization("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Guid.NewGuid(), Guid.NewGuid(), false, null);
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(x => x.OrganizationName).Returns(auth.OrganizationName);
        context.SetupGet(x => x.OrganizationId).Returns(fault == "wrong-org" ? Guid.NewGuid() : auth.OrganizationId);
        context.SetupGet(x => x.InitiatingUserId).Returns(auth.Operator);
        context.SetupGet(x => x.UserId).Returns(fault == "same-user" ? auth.Operator : Guid.NewGuid());
        context.SetupGet(x => x.CorrelationId).Returns(Guid.NewGuid());
        context.SetupGet(x => x.MessageName).Returns("new_F12ReserveAccount");
        context.SetupGet(x => x.Depth).Returns(1);
        context.SetupGet(x => x.Stage).Returns(30);
        context.SetupGet(x => x.IsInTransaction).Returns(true);
        var sdk = new PublishedSdk(auth.Operator, fault);
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(sdk.Query);
        service.Setup(x => x.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(sdk.Execute);
        var owner = new Authority(context.Object, auth, sdk, fault);
        var runtime = fault == "no-owner"
            ? new F12RuntimeEvidence(service.Object, context.Object)
            : new F12RuntimeEvidence(service.Object, context.Object, owner);
        var caller = fault == "wrong-context" ? Mock.Of<IPluginExecutionContext>() : context.Object;
        if (fault == "timeout")
            Assert.Throws<TimeoutException>(() => runtime.IsReady(caller, auth));
        else
            Assert.Equal(fault == "valid", runtime.IsReady(caller, auth));

        if (fault == "valid")
        {
            Assert.Equal(4, sdk.Tables.Count);
            Assert.Equal(8, sdk.Keys.Count);
            Assert.True(owner.Called);
            Assert.False(runtime.IsReady(caller, auth with { Round = Guid.NewGuid() }));
        }
        Assert.Throws<InvalidOperationException>(() => runtime.ObserveClock(auth));
        var row = new F12Reservation(Guid.NewGuid(), auth, new F12Scope(Guid.NewGuid(), "1", "g101"),
            Guid.NewGuid(), 1, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(10));
        Assert.False(runtime.PrepareAccountRemoval(row, new F12Account(Guid.NewGuid(), row.Scope.ApplicationId, "g101", "1", false)));
        Assert.False(runtime.CleanupMatchesBaseline(row));
    }

    /// <summary>只允許本案正式識別進入最後驗收，拒絕其他動詞借用本次合成清冊。</summary>
    private sealed class Authority(IPluginExecutionContext root, F12Authorization expected, PublishedSdk sdk, string fault)
        : IF12RuntimeAuthority
    {
        /// <summary>記錄當次是否經過獨立核對，避免正例略過最後一關。</summary>
        internal bool Called { get; private set; }

        /// <summary>驗收結果由本測項注入，其他所有故障應在進入本方法之前拒絕。</summary>
        public bool VerifyExecution(IPluginExecutionContext context, F12Authorization authorization, Guid api, Guid plugin, Guid privilege)
        {
            Assert.Same(root, context);
            Assert.Equal(expected, authorization);
            Assert.Equal(sdk.Api, api);
            Assert.Equal(sdk.Plugin, plugin);
            Assert.Equal(sdk.Privilege, privilege);
            Assert.True(fault is "valid" or "rejected");
            Called = true;
            return fault == "valid";
        }

        /// <summary>Reserve 不得進入帳戶刪除準備，若誤用則直接使測試失敗。</summary>
        public bool PrepareAccountRemoval(F12Reservation reservation, F12Account account) => throw new NotSupportedException();

        /// <summary>Reserve 不得確認原回合基線，若誤用則直接使測試失敗。</summary>
        public bool CleanupMatchesBaseline(F12Reservation reservation) => throw new NotSupportedException();
    }

    /// <summary>單一測項的唯讀 SDK 回覆工廠，追蹤當輪讀回集合及同一組正式識別，不保存任何跨案資料。</summary>
    private sealed class PublishedSdk(Guid subject, string fault)
    {
        private const string Name = "prvReadnew_f12execute";
        /// <summary>合成父動作主鍵，驗收來源必須收到原正式識別。</summary>
        internal Guid Api { get; } = Guid.NewGuid();
        /// <summary>合成外掛主鍵，錯綁候選不應送往驗收。</summary>
        internal Guid Plugin { get; } = Guid.NewGuid();
        /// <summary>合成權限主鍵，發布表與操作者權限必須吻合。</summary>
        internal Guid Privilege { get; } = Guid.NewGuid();
        /// <summary>此次已驗並行能力的表，重複讀取即失敗。</summary>
        internal HashSet<string> Tables { get; } = new();
        /// <summary>逐鍵專用讀回清單，避免只驗鍵數卻重複同一索引。</summary>
        internal HashSet<string> Keys { get; } = new();

        /// <summary>僅模擬本動詞的唯一父登錄，分頁及衝突皆不可回傳首筆。</summary>
        internal EntityCollection Query(QueryBase raw)
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal("customapi", query.EntityName);
            Assert.Equal(2, query.TopCount);
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("uniquename", condition.AttributeName);
            Assert.Equal("new_F12ReserveAccount", Assert.Single(condition.Values));
            var row = new Entity("customapi", Api)
            {
                ["uniquename"] = "new_F12ReserveAccount",
                ["bindingtype"] = new OptionSetValue(0),
                ["allowedcustomprocessingsteptype"] = new OptionSetValue(0),
                ["isfunction"] = false,
                ["executeprivilegename"] = fault switch
                {
                    "wrong-privilege" => "prvReadAccount",
                    "reservation-read" => "prvReadnew_f12reservation",
                    _ => Name
                },
                ["plugintypeid"] = new EntityReference(fault == "wrong-plugin" ? "account" : "plugintype", Plugin)
            };
            var result = new EntityCollection { Entities = { row }, MoreRecords = fault == "partial" };
            if (fault == "duplicate")
                result.Entities.Add(row);
            return result;
        }

        /// <summary>使用實際 SDK 回應型別注入發布能力、角色與鍵狀態故障，拒絕任何未知或寫入要求。</summary>
        internal OrganizationResponse Execute(OrganizationRequest request)
        {
            if (fault == "timeout")
                throw new TimeoutException();
            if (request is RetrieveUserPrivilegesRequest user)
            {
                Assert.Equal(subject, user.UserId);
                var granted = new RolePrivilege
                {
                    PrivilegeId = fault == "not-granted" ? Guid.NewGuid() : Privilege,
                    Depth = fault == "local" ? PrivilegeDepth.Local : PrivilegeDepth.Global
                };
                return new RetrieveUserPrivilegesResponse { Results = { ["RolePrivileges"] = new[] { granted } } };
            }
            if (request is RetrieveEntityRequest table)
            {
                Assert.False(table.RetrieveAsIfPublished);
                var entity = new EntityMetadata { LogicalName = table.LogicalName, MetadataId = Guid.NewGuid() };
                if (table.LogicalName == "new_f12execute")
                {
                    Assert.Equal(EntityFilters.Privileges, table.EntityFilters);
                    var read = (SecurityPrivilegeMetadata)Activator.CreateInstance(typeof(SecurityPrivilegeMetadata), true)!;
                    Set(read, "PrivilegeType", PrivilegeType.Read);
                    Set(read, "Name", Name);
                    Set(read, "PrivilegeId", fault == "wrong-marker" ? Guid.NewGuid() : Privilege);
                    Set(entity, "Privileges", new[] { read });
                    if (fault == "wrong-privilege-source")
                        entity.LogicalName = "new_f12reservation";
                }
                else
                {
                    Assert.Equal(EntityFilters.Entity, table.EntityFilters);
                    Assert.True(Tables.Add(table.LogicalName));
                    Set(entity, "IsOptimisticConcurrencyEnabled", fault != "no-concurrency");
                }
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entity } };
            }
            var key = Assert.IsType<RetrieveEntityKeyRequest>(request);
            Assert.False(key.RetrieveAsIfPublished);
            Assert.True(Keys.Add(key.LogicalName));
            var column = (key.EntityLogicalName, key.LogicalName) switch
            {
                ("account", "new_ak_tenant") => "new_tenantcode",
                ("account", "new_ak_tenantapplication") => "new_applicationid",
                ("account", "new_ak_f12protectedcode") => "new_f12protectedcode",
                ("new_f12reservation", "new_ak_f12app") => "new_applicationguid",
                ("new_f12reservation", "new_ak_f12code") => "new_code",
                ("new_f12reservation", "new_ak_f12reservationop") => "new_reserveoperation",
                ("new_f12roundgrant", "new_ak_f12roundgrant_application") => "new_applicationguid",
                ("new_f12clockauthority", "new_ak_f12clockauthority") => "new_name",
                _ => throw new InvalidOperationException()
            };
            var metadata = new EntityKeyMetadata
            {
                LogicalName = key.LogicalName, MetadataId = fault == "duplicate-id" ? Api : Guid.NewGuid(),
                KeyAttributes = new[] { fault == "wrong-field" ? "new_wrong" : column }
            };
            Set(metadata, "EntityLogicalName", key.EntityLogicalName);
            Set(metadata, "EntityKeyIndexStatus", fault == "pending" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
            return new RetrieveEntityKeyResponse { Results = { ["EntityKeyMetadata"] = metadata } };
        }

        /// <summary>僅測試設定 SDK 由伺服器填入的唯讀欄，產品程式必須從發布回覆取值。</summary>
        private static void Set(object target, string property, object value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);
    }
}
