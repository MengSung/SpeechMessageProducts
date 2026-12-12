/*
檔案整體說明
目的與定位：驗證 CX-034 F12 Xrm 續作只刪除已封存清冊且讀回正式版本的同一帳戶。
主要流程：建立清理中的合成保留及實際 SDK DeleteRequest，變造錯 Lookup、外部清冊不完整和無法確認的資料讀回。
只有正式主鍵、核定原帳戶、當前 RowVersion 與清冊相符時，才可要求刪除；未知結果不進成功路徑。帶有效或異常保留識別的帳戶在 Begin／Finish 的保留 CAS 和清冊準備之前拒絕，即使原保留用途為壓力彩排或線 A。
使用邊界與維護：每案擁有替身、參數與快照，無外部資料庫、LINE、真清理或背景資源。
模擬親自比對 SDK 訊息，不以本機測試當作 D365 實際交易或已清理的證據。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>只清本回合原帳戶，帳戶版本及清冊漂移在 SDK 刪除之前拒絕。</summary>
public sealed class F12XrmCleanupTests
{
    /// <summary>注入不同來源的失敗，僅完整權威案例可發送一筆帶版本的精確刪除。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign-lookup")]
    [InlineData("unknown-read")]
    [InlineData("inventory")]
    [InlineData("no-cleanup-command")]
    [InlineData("retained-begin")]
    [InlineData("retained-finish")]
    [InlineData("invalid-retention")]
    [InlineData("retained-stress-finish")]
    [InlineData("retained-lane-a-begin")]
    public void Cleanup_DoesNotReplaceUnknownOrUnownedAccount(string fault)
    {
        var row = Fixture(fault);
        bool begin = fault is "retained-begin" or "retained-lane-a-begin";
        bool retained = begin || fault is "retained-finish" or "retained-stress-finish" or "invalid-retention";
        if (begin)
            row = row with { State = F12State.Created, CleanupOperation = Guid.Empty, CleanupRequestGeneration = 0 };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var expected = row.Account!;
        var reads = 0;
        service.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(raw =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal(2, query.TopCount);
            if (query.EntityName == "new_f12reservation")
            {
                var wire = F12ReservationProjection.Write(row);
                wire.RowVersion = "91";
                return new EntityCollection { Entities = { wire } };
            }

            Assert.Equal("account", query.EntityName);
            Assert.Equal(expected.Id, Assert.Single(Assert.Single(query.Criteria.Conditions).Values));
            Assert.Contains("new_f12rehearsalbaselineid", query.ColumnSet.Columns);
            reads++;
            if (fault == "unknown-read")
                throw new TimeoutException();
            var account = new Entity("account", expected.Id)
            {
                RowVersion = expected.Version,
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000000),
                ["new_tenantcode"] = expected.Code,
                ["new_f12protectedcode"] = expected.Code,
                ["new_applicationid"] = new EntityReference(fault == "foreign-lookup" ? "contact" : "new_tenantapplication", expected.ApplicationId),
            };
            if (retained)
                account["new_f12rehearsalbaselineid"] = expected.Id.ToString("D");
            if (fault == "invalid-retention")
                account["new_f12rehearsalbaselineid"] = 17;
            return new EntityCollection { Entities = { account } };
        });
        service.Setup(x => x.Execute(It.IsAny<DeleteRequest>())).Callback<OrganizationRequest>(raw =>
        {
            var delete = Assert.IsType<DeleteRequest>(raw);
            Assert.Equal("account", delete.Target.LogicalName);
            Assert.Equal(expected.Id, delete.Target.Id);
            Assert.Equal(expected.Version, delete.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
        }).Returns(new DeleteResponse());

        var context = Context(row, fault);
        var authority = new CleanupEvidence(fault != "inventory");
        var adapter = new F12XrmReservationTransaction(service.Object, context, row.Authorization, context.UserId, authority);
        var command = new F12Command(row.Scope, row.Id, row.Generation,
            begin ? Guid.NewGuid() : row.CleanupOperation);
        Exception? error;
        if (begin)
            error = Record.Exception(() => F12ReservationAction.BeginCleanup(adapter, row.Authorization, command, expected.Id));
        else if (retained)
            error = Record.Exception(() => F12ReservationAction.FinishCleanup(adapter, row.Authorization, command, expected.Id));
        else
        {
            Assert.Equal(row, adapter.FindReservation(row.Id));
            error = Record.Exception(() => adapter.RemoveOwnedAccount(row, expected));
        }
        if (fault == "valid") Assert.Null(error);
        else if (fault == "unknown-read") Assert.IsType<TimeoutException>(error);
        else if (retained)
        {
            Assert.Equal("GS2_F12_REHEARSAL_BASELINE_RETAINED", Assert.IsType<InvalidOperationException>(error).Message);
            service.Verify(x => x.Execute(It.IsAny<OrganizationRequest>()), Times.Never());
        }
        else Assert.IsType<InvalidOperationException>(error);
        service.Verify(x => x.Execute(It.IsAny<DeleteRequest>()), fault == "valid" ? Times.Once() : Times.Never());
        Assert.Equal(fault == "no-cleanup-command" ? 0 : 1, reads);
        Assert.Equal(fault is "valid" or "inventory" ? 1 : 0, authority.PrepareAttempts);
    }

    /// <summary>以各用途核定碼段組成合成原帳戶，旗標為未確認的正式 false。保留欄由測項刻意注入。</summary>
    private static F12Reservation Fixture(string fault)
    {
        var code = fault switch
        {
            "retained-lane-a-begin" => "g101",
            "retained-stress-finish" => "g050",
            _ => "g001",
        };
        bool rehearsal = fault != "retained-lane-a-begin";
        var authorization = new F12Authorization("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Guid.NewGuid(), Guid.NewGuid(), rehearsal, rehearsal ? code : null)
        {
            IsStressRound = fault == "retained-stress-finish",
        };
        var scope = new F12Scope(Guid.NewGuid(), "433", code);
        var started = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);
        var id = Guid.NewGuid();
        var create = Guid.NewGuid();
        return new F12Reservation(id, authorization, scope, Guid.NewGuid(), 8, started, started.AddMinutes(10))
        {
            State = F12State.Cleaning, Generation = 2, CleanupOperation = Guid.NewGuid(), CleanupRequestGeneration = 1,
            CreateOperation = create,
            Account = new F12Account(Guid.NewGuid(), scope.ApplicationId, scope.Code, "432", false)
            {
                ReservationId = id, CreateOperation = create, ApplicationTable = "new_tenantapplication",
            }
        };
    }

    /// <summary>同一輪合法同步訊息，或只變造消息名來測試更新拒絕。</summary>
    private static IPluginExecutionContext Context(F12Reservation row, string fault)
    {
        var mock = new Mock<IPluginExecutionContext>();
        var executor = Guid.NewGuid();
        mock.SetupGet(x => x.OrganizationId).Returns(row.Authorization.OrganizationId);
        mock.SetupGet(x => x.OrganizationName).Returns(row.Authorization.OrganizationName);
        mock.SetupGet(x => x.IsInTransaction).Returns(true);
        mock.SetupGet(x => x.Stage).Returns(30);
        mock.SetupGet(x => x.Depth).Returns(1);
        mock.SetupGet(x => x.InitiatingUserId).Returns(row.Authorization.Operator);
        mock.SetupGet(x => x.UserId).Returns(executor);
        mock.SetupGet(x => x.MessageName).Returns(fault switch
        {
            "no-cleanup-command" => "Update",
            "retained-begin" or "retained-lane-a-begin" => "new_F12BeginReservedCleanup",
            _ => "new_F12FinishReservedCleanup",
        });
        return mock.Object;
    }

    /// <summary>模擬當次正式精確清冊來源，不能觸發或驗證其他動詞。</summary>
    private sealed class CleanupEvidence(bool valid) : IF12RoundEvidence
    {
        /// <summary>僅當案使用的權威查核次數。</summary>
        internal int PrepareAttempts { get; private set; }

        /// <summary>此案例只驗清理接點，若借用權威則由固定測試配置提供。</summary>
        public bool IsReady(IPluginExecutionContext context, F12Authorization authorization) => true;

        /// <summary>清理接點不讀取原審核資料。</summary>
        public F12OriginalApproval? AuthorizeOriginal(F12Authorization authorization, F12Scope scope) => throw new NotSupportedException();

        /// <summary>刪除接點不從時間取清理授權。</summary>
        public F12ClockObservation ObserveClock(F12Authorization authorization) => throw new NotSupportedException();

        /// <summary>只交本案合成清冊是否完整的結果。</summary>
        public bool PrepareAccountRemoval(F12Reservation reservation, F12Account account)
        {
            PrepareAttempts++;
            return valid;
        }

        /// <summary>不在此案例驗外部完整回到基線。</summary>
        public bool CleanupMatchesBaseline(F12Reservation reservation) => throw new NotSupportedException();
    }
}
