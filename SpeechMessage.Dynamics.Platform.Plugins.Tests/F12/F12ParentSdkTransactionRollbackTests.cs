/*
檔案整體說明
目的與定位：替好牧人 2.0 的 CX-034 父 Action 驗證 V2 分派、真實 Xrm 交易轉接器和正式
SDK 請求之間的接合。此離線測試使用合成組織及原案，不提供 D365 實機同步交易或清理資格。
主要流程：同一父次借用一次合成 SDK 交易。確認案例在旗標 CAS 並讀回新版後注入最後保留寫入
故障，另驗 Claim 之後缺已提交時鐘時不變更帳戶。清理案例在原帳戶帶版本刪除後故意使清冊基線失敗。正向控制用相同接線核對回執及終態。原案測試隔離核定清冊與 SDK 案件列，注入實際服務身分、原操作者、回合、版次、核驗及查詢故障，確認首寫前拒絕且沒有回執。
使用邊界與維護：以一次案例獨占的資料快照模擬提交，失敗即丟棄候選，再從獨立的合成唯讀
服務讀回原保留、版本、旗標及同頻道另一教會。該教會只為合成對照，不測 LINE 副作用。
子 Create 另從同一借用 SDK 讀回核定清冊、父交易預先保存的原保留及核准原案，確認普通建戶沒有額外資料查詢。
本檔不建立平台租約、連線、背景工作或真實個資，測試結束後不保留任何實體參照或快照。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SpeechMessage.Dynamics.F12.Plugins;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>證明父次例外離開分派且不發布回執，並由測試事務 owner 撤銷原帳戶及保留的候選寫入。</summary>
public sealed class F12ParentSdkTransactionRollbackTests
{
    private const string ReservationTable = "new_f12reservation";
    private const string AccountTable = "account";
    private const string ConfirmMessage = "new_F12ConfirmReservedAccount";
    private const string FinishMessage = "new_F12FinishReservedCleanup";
    private static readonly string[] ExpectedAuthorizationReads = ["whoami", "grant", "original"];
    private static readonly string[] ExpectedConfirmPath =
    [
        "claim", "reservation-read", "fence", "reservation-read", "flag", "flag-read", "receipt"
    ];

    /// <summary>確認失敗必須發生在旗標已寫後讀回時。用相同平台接點的成功案例確認測試真的走到持久化。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Confirm_Uses_One_Sdk_Transaction_And_Publishes_Only_A_Complete_Receipt(bool failReceipt)
    {
        var row = Reservation(cleaning: false);
        var account = row.Account!;
        var other = OtherAccount();
        var owner = new SyntheticTransaction(row, other);
        var context = RootContext(ConfirmMessage, row, Guid.NewGuid());
        var evidence = new RoundEvidence(row, owner, baselineMatches: true);

        var fault = Record.Exception(() => owner.Run(context, row.Authorization, evidence, failReceipt));
        string[] expectedPath = failReceipt ? ExpectedConfirmPath : [.. ExpectedConfirmPath, "reservation-read"];
        Assert.Equal(expectedPath, owner.ConfirmPath);
        if (failReceipt)
        {
            Assert.Same(owner.ReceiptFault, fault);
            Assert.Empty(context.OutputParameters);
            AssertOriginalRows(owner, row, other);
            return;
        }

        Assert.Null(fault);
        var reader = owner.OpenReadback();
        var savedEntity = reader.Retrieve(ReservationTable, row.Id, new ColumnSet());
        var saved = F12ReservationProjection.Read(savedEntity);
        var receipt = Assert.IsType<F12Confirmation>(saved.Confirmation);
        Assert.Equal(F12State.Confirmed, saved.State);
        Assert.Equal(row.Generation + 1, saved.Generation);
        Assert.Equal("14", savedEntity.RowVersion);
        Assert.Equal("22", receipt.Account.Version);
        Assert.Equal(receipt.Id.ToString("D"), context.OutputParameters["ConfirmationId"]);
        Assert.Equal(account.Id.ToString("D"), context.OutputParameters["AccountId"]);
        Assert.Equal("2", context.OutputParameters["WireVersion"]);
        Assert.Equal(100000001, Flag(reader.Retrieve(AccountTable, account.Id, new ColumnSet())));
        AssertOtherAccount(reader, other);
    }

    /// <summary>正式錨點缺列時，已送出的保留 Claim 也須回滾，且原旗標、版本與鄰教會均不變。</summary>
    [Fact]
    public void Confirm_Missing_Committed_Clock_Rolls_Back_Claim()
    {
        var row = Reservation(cleaning: false);
        var other = OtherAccount();
        var owner = new SyntheticTransaction(row, other);
        var context = RootContext(ConfirmMessage, row, Guid.NewGuid());
        var evidence = new RoundEvidence(row, owner, baselineMatches: true);

        Assert.Throws<InvalidOperationException>(() =>
            owner.Run(context, row.Authorization, evidence, failReceipt: false, missingClock: true));
        Assert.Equal(ExpectedConfirmPath.Take(2), owner.ConfirmPath);
        Assert.Empty(context.OutputParameters);
        AssertOriginalRows(owner, row, other);
    }

    /// <summary>不同回合的核准不查原案；核准清冊與 SDK 案件不一致或傳輸未知時，拒絕任何保留及帳戶異動。</summary>
    [Theory]
    [InlineData("wrong-round")]
    [InlineData("wrong-code")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("more-records")]
    [InlineData("different-id")]
    [InlineData("stale-version")]
    [InlineData("foreign-product")]
    [InlineData("inactive")]
    [InlineData("rejected")]
    [InlineData("review-version")]
    [InlineData("reviewer")]
    [InlineData("verified-time")]
    [InlineData("rejection-reason")]
    [InlineData("invalid-label")]
    [InlineData("checklist-missing")]
    [InlineData("checklist-legacy")]
    [InlineData("checklist-false")]
    [InlineData("checklist-string-true")]
    [InlineData("checklist-null-audit")]
    [InlineData("checklist-duplicate-audit")]
    [InlineData("checklist-late-audit")]
    [InlineData("checklist-no-timezone")]
    [InlineData("checklist-bad-operator")]
    [InlineData("checklist-bad-revision")]
    [InlineData("checklist-duplicate-property")]
    [InlineData("checklist-too-long")]
    [InlineData("checklist-malformed")]
    [InlineData("timeout")]
    public void Confirm_Requires_Original_Approval_Before_Any_Write(string failure)
    {
        var row = Reservation(cleaning: false);
        var other = OtherAccount();
        var owner = new SyntheticTransaction(row, other);
        var context = RootContext(ConfirmMessage, row, Guid.NewGuid());
        var authority = new RoundEvidence(row, owner, baselineMatches: true, failure);

        var error = Record.Exception(() => owner.Run(context, row.Authorization, authority, failReceipt: false));
        if (failure == "timeout") Assert.Same(authority.OriginalFault, error);
        else Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(failure is "wrong-round" or "wrong-code" ? 0 : 1, authority.OriginalReads);
        Assert.Empty(owner.ConfirmPath);
        Assert.Empty(context.OutputParameters);
        AssertOriginalRows(owner, row, other);
    }

    /// <summary>經真正的 V2 組合入口讀持久回合及 SDK 身分。變造任何權威值均在原案查詢或首筆寫入前拒絕。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-service-user")]
    [InlineData("wrong-service-org")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("partial")]
    [InlineData("foreign-app")]
    [InlineData("wrong-code")]
    [InlineData("old-version")]
    [InlineData("unpadded-version")]
    [InlineData("wrong-executor")]
    [InlineData("wrong-operator")]
    [InlineData("wrong-round")]
    [InlineData("disabled")]
    [InlineData("missing-retain")]
    [InlineData("wrong-retain-type")]
    [InlineData("out-of-range-retain")]
    [InlineData("wrong-purpose")]
    [InlineData("wrong-reviewer")]
    [InlineData("unknown-sdk")]
    public void Confirm_Binds_Persisted_Grant_And_Actual_Sdk_Principal(string failure)
    {
        var row = Reservation(cleaning: false);
        var other = OtherAccount();
        var owner = new SyntheticTransaction(row, other);
        var context = RootContext(ConfirmMessage, row, Guid.NewGuid());
        var authority = new RoundEvidence(row, owner, baselineMatches: true);

        var result = Record.Exception(() => owner.Run(context, row.Authorization, authority, failReceipt: false,
            persistedGrant: failure));

        if (failure == "valid")
        {
            Assert.Null(result);
            Assert.Equal(row.Authorization.Round.ToString("D"), context.OutputParameters["RoundId"]);
            Assert.Equal(row.Account!.Id.ToString("D"), context.OutputParameters["AccountId"]);
            Assert.Equal(1, authority.OriginalReads);
            Assert.Equal(ExpectedAuthorizationReads, owner.AuthorizationReads);
            Assert.Equal(F12State.Confirmed, F12ReservationProjection.Read(owner.OpenReadback()
                .Retrieve(ReservationTable, row.Id, new ColumnSet())).State);
            return;
        }

        if (failure == "unknown-sdk") Assert.Same(authority.OriginalFault, result);
        else Assert.IsType<InvalidOperationException>(result);
        string[] expectedReads = failure switch
        {
            "wrong-service-user" or "wrong-service-org" => ["whoami"],
            "wrong-reviewer" => ExpectedAuthorizationReads,
            _ => ["whoami", "grant"],
        };
        Assert.Equal(expectedReads, owner.AuthorizationReads);
        Assert.Empty(owner.ConfirmPath);
        Assert.Empty(context.OutputParameters);
        AssertOriginalRows(owner, row, other);
    }

    /// <summary>子 Create 攔住直送專用欄，僅信同一 SDK 身分、原案清冊和父交易已寫入的預定帳戶。</summary>
    [Theory]
    [InlineData("authorized")]
    [InlineData("retained")]
    [InlineData("ordinary")]
    [InlineData("direct-marker")]
    [InlineData("direct-shadow")]
    [InlineData("foreign-org")]
    [InlineData("correlation")]
    [InlineData("wrong-user")]
    [InlineData("wrong-generation")]
    [InlineData("wrong-operation")]
    [InlineData("wrong-id")]
    [InlineData("wrong-name")]
    [InlineData("extra-field")]
    [InlineData("original-missing")]
    [InlineData("lost-sdk")]
    public void CreateGuard_RevalidatesThePersistedPendingAccount(string fault)
    {
        var created = Reservation(cleaning: false);
        var planned = created.Account! with { Version = string.Empty };
        var hold = created with { State = F12State.Reserved, Account = planned };
        var authority = new RoundEvidence(hold, new SyntheticTransaction(created, OtherAccount()), baselineMatches: true,
            originalFailure: fault is "original-missing" ? "missing" : fault is "lost-sdk" ? "timeout" : "");
        var parent = RootContext(F12ParentRequest.CreateMessage, hold with
        {
            Generation = fault == "wrong-generation" ? 1 : 0,
        }, fault == "wrong-operation" ? Guid.NewGuid() : hold.CreateOperation);
        var ordinary = fault is "ordinary" or "direct-marker" or "direct-shadow";
        var child = new Mock<IPluginExecutionContext>();
        child.SetupGet(x => x.OrganizationName).Returns(parent.OrganizationName);
        child.SetupGet(x => x.OrganizationId).Returns(fault == "foreign-org" ? Guid.NewGuid() : parent.OrganizationId);
        child.SetupGet(x => x.UserId).Returns(fault == "wrong-user" ? Guid.NewGuid() : parent.UserId);
        child.SetupGet(x => x.InitiatingUserId).Returns(parent.InitiatingUserId);
        child.SetupGet(x => x.CorrelationId).Returns(fault == "correlation" ? Guid.NewGuid() : parent.CorrelationId);
        child.SetupGet(x => x.MessageName).Returns("Create");
        child.SetupGet(x => x.PrimaryEntityName).Returns(AccountTable);
        child.SetupGet(x => x.Stage).Returns(20);
        child.SetupGet(x => x.Mode).Returns(0);
        child.SetupGet(x => x.Depth).Returns(ordinary ? 1 : 2);
        child.SetupGet(x => x.IsInTransaction).Returns(true);
        child.SetupGet(x => x.ParentContext).Returns(ordinary ? null! : parent);
        var target = new Entity(AccountTable, fault == "wrong-id" ? Guid.NewGuid() : planned.Id)
        {
            ["name"] = fault == "wrong-name" ? "其他合成教會" : fault == "retained" ? "彩排基準合成教會" : "合成教會",
        };
        if (!ordinary)
        {
            target["new_product"] = "GoodShepherd2";
            target["new_istenant"] = new OptionSetValue(100000001);
            target["new_tenantcode"] = hold.Scope.Code;
            target["new_f12protectedcode"] = hold.Scope.Code;
            target["new_applicationid"] = new EntityReference(planned.ApplicationTable, planned.ApplicationId);
            target["new_lifecyclestatus"] = new OptionSetValue(100000001);
        }
        if (fault is "direct-marker" or "retained")
            target[F12AccountCreation.RehearsalBaseline] = fault == "retained" ? planned.Id.ToString("D") : null;
        if (fault == "direct-shadow")
            target["NEW_F12PROTECTEDCODE"] = hold.Scope.Code;
        if (fault == "extra-field")
            target["description"] = "不屬於原建戶命令";
        child.SetupGet(x => x.InputParameters).Returns(new ParameterCollection { ["Target"] = target });

        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var reads = new List<string>();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(() =>
        {
            reads.Add("whoami");
            return new WhoAmIResponse
            {
                Results = new ParameterCollection { ["UserId"] = parent.UserId, ["OrganizationId"] = parent.OrganizationId },
            };
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(raw =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal(2, query.TopCount);
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal(ConditionOperator.Equal, condition.Operator);
            reads.Add(query.EntityName);
            switch (query.EntityName)
            {
                case "new_f12roundgrant":
                    Assert.Equal(hold.Scope.ApplicationId.ToString("D"), Assert.Single(condition.Values));
                    var grant = authority.ReadGrant(parent.UserId, "valid");
                    grant.Entities[0]["new_retainbaseline"] = fault == "retained" ? 1 : 0;
                    return grant;
                case ReservationTable:
                    Assert.Equal(hold.Id, Assert.Single(condition.Values));
                    var row = F12ReservationProjection.Write(hold);
                    row.RowVersion = "11";
                    return new EntityCollection { Entities = { row } };
                case "new_tenantapplication":
                    var original = authority.ReadOriginal((Guid)Assert.Single(condition.Values));
                    if (fault == "retained")
                        original.Entities[0]["new_orgname"] = "彩排基準合成教會";
                    return original;
                default:
                    throw new InvalidOperationException("Unexpected synthetic query.");
            }
        });
        var factory = new Mock<IOrganizationServiceFactory>(MockBehavior.Strict);
        factory.Setup(x => x.CreateOrganizationService(parent.UserId)).Returns(sdk.Object);
        var services = new Mock<IServiceProvider>(MockBehavior.Strict);
        services.Setup(x => x.GetService(typeof(IPluginExecutionContext))).Returns(child.Object);
        services.Setup(x => x.GetService(typeof(IOrganizationServiceFactory))).Returns(factory.Object);

        var result = Record.Exception(() => new F12AccountCreateGuardPlugin().Execute(services.Object));
        if (fault is "authorized" or "retained" or "ordinary") Assert.Null(result);
        else if (fault == "lost-sdk") Assert.Same(authority.OriginalFault, result);
        else Assert.IsType<InvalidPluginExecutionException>(result);

        string[] expectedReads = fault switch
        {
            "ordinary" or "direct-marker" or "direct-shadow" or "foreign-org" or "correlation" or "wrong-user" => [],
            "wrong-generation" or "wrong-operation" => ["whoami", "new_f12roundgrant", ReservationTable],
            _ => ["whoami", "new_f12roundgrant", ReservationTable, "new_tenantapplication"],
        };
        Assert.Equal(expectedReads, reads);
        factory.Verify(x => x.CreateOrganizationService(parent.UserId), expectedReads.Length == 0 ? Times.Never() : Times.Once());
    }

    /// <summary>清冊比較在精確刪除後發生。比較失敗時保留原 Cleaning；只有等值時才能發布 Retired。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Finish_Cleanup_Rolls_Back_Exact_Delete_When_Baseline_Is_Unproven(bool baselineMatches)
    {
        var row = Reservation(cleaning: true);
        var account = row.Account!;
        var other = OtherAccount();
        var owner = new SyntheticTransaction(row, other);
        var context = RootContext(FinishMessage, row, row.CleanupOperation);
        var evidence = new RoundEvidence(row, owner, baselineMatches);

        var error = Record.Exception(() => owner.Run(context, row.Authorization, evidence, failReceipt: false));
        Assert.Equal(1, evidence.Preparations);
        Assert.Equal(1, evidence.BaselineChecks);
        if (!baselineMatches)
        {
            Assert.IsType<InvalidOperationException>(error);
            Assert.Empty(context.OutputParameters);
            AssertOriginalRows(owner, row, other);
            return;
        }

        Assert.Null(error);
        var reader = owner.OpenReadback();
        var savedEntity = reader.Retrieve(ReservationTable, row.Id, new ColumnSet());
        var saved = F12ReservationProjection.Read(savedEntity);
        Assert.Equal(F12State.Retired, saved.State);
        Assert.Equal(row.Generation + 1, saved.Generation);
        Assert.Equal("13", savedEntity.RowVersion);
        Assert.Equal(row.CleanupOperation, saved.CleanupOperation);
        Assert.Null(saved.Confirmation);
        Assert.Null(reader.Retrieve(AccountTable, account.Id, new ColumnSet()));
        Assert.Equal((int)F12State.Retired, context.OutputParameters["State"]);
        Assert.Equal(account.Id.ToString("D"), context.OutputParameters["AccountId"]);
        AssertOtherAccount(reader, other);
    }

    /// <summary>執行完成後使用另一個合成 SDK 快照核對提交版本，避免從作業的候選物件判定回滾。</summary>
    private static void AssertOriginalRows(SyntheticTransaction owner, F12Reservation original, Entity other)
    {
        var reader = owner.OpenReadback();
        var reservation = reader.Retrieve(ReservationTable, original.Id, new ColumnSet());
        Assert.Equal("11", reservation.RowVersion);
        Assert.Equal(original, F12ReservationProjection.Read(reservation));
        var account = original.Account!;
        var actual = reader.Retrieve(AccountTable, account.Id, new ColumnSet());
        Assert.Equal(account.Version, actual.RowVersion);
        Assert.Equal(account.TestTenant ? 100000001 : 100000000, Flag(actual));
        Assert.Equal(account.ApplicationId, actual.GetAttributeValue<EntityReference>("new_applicationid").Id);
        AssertOtherAccount(reader, other);
    }

    /// <summary>相同合成頻道的另一教會維持主鍵、關聯、旗標、代碼及版本，範圍以正式帳戶鍵區隔。</summary>
    private static void AssertOtherAccount(IOrganizationService reader, Entity before)
    {
        var after = reader.Retrieve(AccountTable, before.Id, new ColumnSet());
        Assert.Equal(before.RowVersion, after.RowVersion);
        Assert.Equal(before.GetAttributeValue<string>("new_tenantcode"), after.GetAttributeValue<string>("new_tenantcode"));
        Assert.Equal(before.GetAttributeValue<EntityReference>("new_applicationid").Id,
            after.GetAttributeValue<EntityReference>("new_applicationid").Id);
        Assert.Equal(Flag(before), Flag(after));
        Assert.Equal(before.GetAttributeValue<EntityReference>("new_linechannelid").Id,
            after.GetAttributeValue<EntityReference>("new_linechannelid").Id);
    }

    /// <summary>合成根同步主要操作。原作業與正式主鍵按 V2 用字串傳入，身分由上下文提供。</summary>
    private static IPluginExecutionContext RootContext(string message, F12Reservation row, Guid operation)
    {
        var input = new ParameterCollection
        {
            ["WireVersion"] = "2", ["ApplicationId"] = row.Scope.ApplicationId.ToString("D"),
            ["ApplicationVersion"] = row.Scope.ApplicationVersion, ["TenantCode"] = row.Scope.Code,
            ["OperationId"] = operation.ToString("D"), ["ReservationId"] = row.Id.ToString("D"),
            ["Generation"] = row.Generation,
        };
        if (message != F12ParentRequest.CreateMessage)
            input["AccountId"] = row.Account!.Id.ToString("D");
        if (message == ConfirmMessage)
            input["AccountVersion"] = row.Account!.Version;
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(x => x.OrganizationName).Returns(row.Authorization.OrganizationName);
        context.SetupGet(x => x.OrganizationId).Returns(row.Authorization.OrganizationId);
        context.SetupGet(x => x.UserId).Returns(Guid.NewGuid());
        context.SetupGet(x => x.InitiatingUserId).Returns(row.Authorization.Operator);
        context.SetupGet(x => x.CorrelationId).Returns(Guid.NewGuid());
        context.SetupGet(x => x.MessageName).Returns(message);
        context.SetupGet(x => x.Stage).Returns(30);
        context.SetupGet(x => x.Mode).Returns(0);
        context.SetupGet(x => x.Depth).Returns(1);
        context.SetupGet(x => x.IsInTransaction).Returns(true);
        context.SetupGet(x => x.InputParameters).Returns(input);
        context.SetupGet(x => x.OutputParameters).Returns(new ParameterCollection());
        return context.Object;
    }

    /// <summary>確認從已建戶開始。清理從已確認且完成 BeginCleanup 封存的原列開始。</summary>
    private static F12Reservation Reservation(bool cleaning)
    {
        var auth = new F12Authorization("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Guid.NewGuid(), Guid.NewGuid(), true, "g001");
        var scope = new F12Scope(Guid.NewGuid(), "17", "g001");
        var utc = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);
        var reservation = Guid.NewGuid();
        var create = Guid.NewGuid();
        var account = new F12Account(Guid.NewGuid(), scope.ApplicationId, scope.Code, "21", cleaning)
        {
            ApplicationTable = "new_tenantapplication", ReservationId = reservation, CreateOperation = create,
        };
        return new F12Reservation(reservation, auth, scope, Guid.NewGuid(), 8, utc, utc.AddMinutes(10))
        {
            State = cleaning ? F12State.Cleaning : F12State.Created,
            Generation = cleaning ? 3 : 1,
            Account = account,
            CreateOperation = create,
            CleanupOperation = cleaning ? Guid.NewGuid() : Guid.Empty,
            CleanupRequestGeneration = cleaning ? 2 : 0,
            Confirmation = cleaning ? new F12Confirmation(Guid.NewGuid(), scope, reservation, Guid.NewGuid(), 1, 2, utc, account)
            {
                OrganizationId = auth.OrganizationId, Round = auth.Round,
            } : null,
        };
    }

    /// <summary>使對照帳戶與原帳戶共用合成頻道，但屬另一教會及另一原案。</summary>
    private static Entity OtherAccount() =>
        AccountRow(new F12Account(Guid.NewGuid(), Guid.NewGuid(), "g002", "99", true)
        {
            ApplicationTable = "new_tenantapplication",
        }, Guid.NewGuid());

    /// <summary>建立有效帳戶的合成正式欄位與測試旗標，資料只由案例區域 SDK 擁有。</summary>
    private static Entity AccountRow(F12Account account, Guid channelId) => new(AccountTable, account.Id)
    {
        RowVersion = account.Version,
        ["new_product"] = "GoodShepherd2",
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(account.TestTenant ? 100000001 : 100000000),
        ["new_tenantcode"] = account.Code,
        ["new_f12protectedcode"] = account.Code,
        ["new_applicationid"] = new EntityReference("new_tenantapplication", account.ApplicationId),
        ["new_linechannelid"] = new EntityReference("new_linechannel", channelId),
    };

    /// <summary>以已知選項讀回合成旗標。缺旗標直接測試失敗。</summary>
    private static int Flag(Entity account) => account.GetAttributeValue<OptionSetValue>("new_istesttenant").Value;

    /// <summary>唯一合成交易 owner。持有已提交及單次候選快照，只有完整父分派返回才換成候選。</summary>
    private sealed class SyntheticTransaction
    {
        private Dictionary<Guid, Entity> committed;
        private Dictionary<Guid, Entity>? candidate;
        private readonly Guid reservationId;
        private readonly Guid accountId;
        private readonly Guid otherId;
        private bool accountDeleted;
        private bool flagWritten;
        private bool flagRead;

        /// <summary>只有最後保留寫入會收到此例外，以便斷言原例外確實離開分派。</summary>
        internal Exception ReceiptFault { get; } = new TimeoutException("synthetic receipt persistence failure");

        /// <summary>只保存確認案例的固定寫入順序與必要讀回，避免用未到達故障點的拋出通過測試。</summary>
        internal List<string> ConfirmPath { get; } = new();

        /// <summary>記錄權威讀取順序，證明租約身分錯誤時不讀取案件或產生回執。</summary>
        internal List<string> AuthorizationReads { get; } = new();

        /// <summary>固定初始版本。先複製原保留與兩個正式帳戶，避免替身持有測試預期斷言的 SDK 實體。</summary>
        internal SyntheticTransaction(F12Reservation row, Entity other)
        {
            reservationId = row.Id;
            accountId = row.Account!.Id;
            otherId = other.Id;
            var reservation = F12ReservationProjection.Write(row);
            reservation.RowVersion = "11";
            committed = new Dictionary<Guid, Entity>
            {
                [reservationId] = reservation,
                [accountId] = AccountRow(row.Account!, other.GetAttributeValue<EntityReference>("new_linechannelid").Id),
                [other.Id] = Copy(other),
            };
        }

        /// <summary>在同一父次，將真 Xrm adapter 接進 V2 resolver。例外時只丟棄測試候選，並原樣外拋。</summary>
        internal void Run(IPluginExecutionContext context, F12Authorization auth, RoundEvidence authority, bool failReceipt,
            bool missingClock = false, string? persistedGrant = null)
        {
            var pending = new Dictionary<Guid, Entity>(committed);
            candidate = pending;
            try
            {
                var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
                sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(raw =>
                {
                    var query = Assert.IsType<QueryExpression>(raw);
                    var condition = Assert.Single(query.Criteria.Conditions);
                    Assert.Equal(2, query.TopCount);
                    Assert.Equal(ConditionOperator.Equal, condition.Operator);
                    if (query.EntityName == "new_f12roundgrant")
                    {
                        Assert.NotNull(persistedGrant);
                        AuthorizationReads.Add("grant");
                        Assert.Equal("new_applicationguid", condition.AttributeName);
                        Assert.False(query.ColumnSet.AllColumns);
                        Assert.Contains("versionnumber", query.ColumnSet.Columns);
                        Assert.Equal(authority.ApplicationId.ToString("D"), Assert.Single(condition.Values));
                        return authority.ReadGrant(context.UserId, persistedGrant!);
                    }
                    if (query.EntityName == "new_f12clockauthority")
                    {
                        Assert.Equal("new_name", condition.AttributeName);
                        Assert.Equal("D365APP01", Assert.Single(condition.Values));
                        return missingClock ? new EntityCollection() : new EntityCollection { Entities = { authority.CreateCommittedClockRow() } };
                    }
                    var id = Assert.IsType<Guid>(Assert.Single(condition.Values));
                    if (query.EntityName == "new_tenantapplication")
                    {
                        Assert.Equal("new_tenantapplicationid", condition.AttributeName);
                        Assert.Contains("versionnumber", query.ColumnSet.Columns);
                        Assert.Contains("new_verifychecklist", query.ColumnSet.Columns);
                        Assert.DoesNotContain("new_applicantlineid", query.ColumnSet.Columns);
                        Assert.False(query.ColumnSet.AllColumns);
                        AuthorizationReads.Add("original");
                        return authority.ReadOriginal(id);
                    }
                    Assert.Equal(query.EntityName == ReservationTable ? reservationId : accountId, id);
                    Assert.Equal(query.EntityName == ReservationTable ? "new_f12reservationid" : "accountid", condition.AttributeName);
                    var entity = Read(pending, query.EntityName, id);
                    return entity is null ? new EntityCollection() : new EntityCollection { Entities = { entity } };
                });
                sdk.Setup(x => x.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                    .Returns<string, Guid, ColumnSet>((table, id, _) =>
                    {
                        var entity = Read(pending, table, id);
                        if (table == ReservationTable)
                            ConfirmPath.Add("reservation-read");
                        if (table == AccountTable && flagWritten)
                        {
                            Assert.Equal("22", entity!.RowVersion);
                            Assert.Equal(100000001, Flag(entity));
                            Assert.False(flagRead);
                            flagRead = true;
                            ConfirmPath.Add("flag-read");
                        }
                        return entity!;
                    });
                sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>()))
                    .Returns<OrganizationRequest>(request => Update(pending, Assert.IsType<UpdateRequest>(request), failReceipt));
                sdk.Setup(x => x.Execute(It.IsAny<DeleteRequest>()))
                    .Returns<OrganizationRequest>(request => Delete(pending, Assert.IsType<DeleteRequest>(request)));
                if (persistedGrant is null)
                    F12ParentDispatch.RunV2(context, _ =>
                        new F12Execution(auth, context.UserId, new F12XrmReservationTransaction(sdk.Object, context, auth, context.UserId, authority)));
                else
                {
                    sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(() =>
                    {
                        AuthorizationReads.Add("whoami");
                        return new WhoAmIResponse
                        {
                            Results = new ParameterCollection
                            {
                                ["UserId"] = persistedGrant == "wrong-service-user" ? Guid.NewGuid() : context.UserId,
                                ["OrganizationId"] = persistedGrant == "wrong-service-org" ? Guid.NewGuid() : context.OrganizationId,
                            },
                        };
                    });
                    F12ParentDispatch.RunV2WithPersistedGrant(context, sdk.Object, authority);
                }
                committed = pending;
            }
            finally
            {
                candidate = null;
            }
        }

        /// <summary>依原版本套用真實 SDK 條件更新。確認回執失敗必須發生在 flag 寫後核驗完成之後。</summary>
        private UpdateResponse Update(Dictionary<Guid, Entity> pending, UpdateRequest request, bool failReceipt)
        {
            var target = request.Target;
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
            Assert.Equal(target.LogicalName == ReservationTable ? reservationId : accountId, target.Id);
            var prior = pending[target.Id];
            Assert.Equal(prior.LogicalName, target.LogicalName);
            Assert.Equal(prior.RowVersion, target.RowVersion);
            if (target.LogicalName == AccountTable)
            {
                Assert.Equal("new_istesttenant", Assert.Single(target.Attributes).Key);
                Assert.Equal(100000001, Flag(target));
                Assert.Equal(100000000, Flag(prior));
                Assert.False(flagWritten);
                flagWritten = true;
                ConfirmPath.Add("flag");
            }
            else if (target.Attributes.Count == 1)
            {
                Assert.Equal("new_generation", Assert.Single(target.Attributes).Key);
                Assert.Equal(prior.GetAttributeValue<int>("new_generation") + 1,
                    target.GetAttributeValue<int>("new_generation"));
                ConfirmPath.Add("claim");
            }
            else if (target.GetAttributeValue<string>("new_receiptguid") != null && flagWritten)
            {
                Assert.True(flagRead);
                Assert.Equal("0000000000000000022", target.GetAttributeValue<string>("new_accountversion"));
                Assert.Equal(100000002, target.GetAttributeValue<OptionSetValue>("new_status").Value);
                ConfirmPath.Add("receipt");
                if (failReceipt)
                    throw ReceiptFault;
            }
            else
            {
                ConfirmPath.Add("fence");
            }

            var updated = Copy(prior);
            foreach (var attribute in target.Attributes)
                updated[attribute.Key] = attribute.Value;
            updated.RowVersion = (int.Parse(prior.RowVersion, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
            pending[target.Id] = updated;
            return new UpdateResponse();
        }

        /// <summary>只允許刪除本輪原帳戶與其正式版本，先記住成功的刪除再交給權威基線。</summary>
        private DeleteResponse Delete(Dictionary<Guid, Entity> pending, DeleteRequest request)
        {
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
            Assert.Equal(AccountTable, request.Target.LogicalName);
            Assert.Equal(accountId, request.Target.Id);
            Assert.Equal(pending[accountId].RowVersion, request.Target.RowVersion);
            Assert.False(accountDeleted);
            Assert.True(pending.Remove(accountId));
            accountDeleted = true;
            return new DeleteResponse();
        }

        /// <summary>基線確認先驗明原帳戶已在候選刪除，且另一教會仍在場。結果由外層案例模擬。</summary>
        internal void AssertCandidateAccountDeleted()
        {
            var pending = Assert.IsType<Dictionary<Guid, Entity>>(candidate);
            Assert.True(accountDeleted);
            Assert.False(pending.ContainsKey(accountId));
            Assert.True(pending.ContainsKey(otherId));
        }

        /// <summary>另起唯讀替身，只持有該次已提交快照，無權修改或觀察未提交資料。</summary>
        internal IOrganizationService OpenReadback()
        {
            Assert.Null(candidate);
            var snapshot = committed;
            var reader = new Mock<IOrganizationService>(MockBehavior.Strict);
            reader.Setup(x => x.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((table, id, _) => Read(snapshot, table, id)!);
            return reader.Object;
        }

        /// <summary>以精確表名及正式主鍵取出同一份狀態的獨立 SDK 實體。</summary>
        private static Entity? Read(Dictionary<Guid, Entity> rows, string table, Guid id)
        {
            if (!rows.TryGetValue(id, out var entity))
                return null;
            Assert.Equal(table, entity.LogicalName);
            return Copy(entity);
        }

        /// <summary>合成 SDK 不共享可變屬性容器。欄位值只用不可變純值或獨立參照、選項物件。</summary>
        private static Entity Copy(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
            foreach (var attribute in row.Attributes)
                copy[attribute.Key] = attribute.Value switch
                {
                    OptionSetValue option => new OptionSetValue(option.Value),
                    EntityReference reference => new EntityReference(reference.LogicalName, reference.Id),
                    _ => attribute.Value,
                };
            return copy;
        }
    }

    /// <summary>單案合成權威，只核對已知組織及原案，並控制本輪清理基線結果。無外部服務或權限主張。</summary>
    private sealed class RoundEvidence(F12Reservation original, SyntheticTransaction owner, bool baselineMatches,
        string originalFailure = "") : IF12RoundEvidence
    {
        /// <summary>計數精確原帳戶移除前的清冊核對。</summary>
        internal int Preparations { get; private set; }

        /// <summary>計數原帳戶移除後的基線核對。</summary>
        internal int BaselineChecks { get; private set; }

        /// <summary>只對此案例的上下文與權威允許進入真轉接器。</summary>
        public bool IsReady(IPluginExecutionContext context, F12Authorization authorization) =>
            context.OrganizationId == original.Authorization.OrganizationId && authorization == original.Authorization;

        /// <summary>本案的唯一合成案件主鍵，供約束清冊單一查詢鍵。</summary>
        internal Guid ApplicationId => original.Scope.ApplicationId;

        private readonly Guid reviewer = Guid.NewGuid();
        private readonly DateTime reviewedUtc = original.LastUtc.AddMinutes(-1);

        /// <summary>合成 SDK 原案查詢次數，錯清冊必須在任何案件查詢前拒絕。</summary>
        internal int OriginalReads { get; private set; }

        /// <summary>只用於同一次唯讀查詢的未知傳輸，不將其當成查無或重試。</summary>
        internal Exception OriginalFault { get; } = new TimeoutException("synthetic approval readback timeout");

        /// <summary>用正式 SDK 欄型重現一列合成持久清冊。每一故障只改一個資料來源，不調整測試管線。</summary>
        internal EntityCollection ReadGrant(Guid executor, string failure)
        {
            if (failure == "unknown-sdk") throw OriginalFault;
            if (failure == "missing") return new EntityCollection();
            var grant = new Entity("new_f12roundgrant", Guid.NewGuid())
            {
                RowVersion = "912",
                ["statecode"] = new OptionSetValue(failure == "disabled" ? 1 : 0),
                ["new_applicationguid"] = (failure == "foreign-app" ? Guid.NewGuid() : ApplicationId).ToString("D"),
                ["new_applicationversion"] = failure switch
                {
                    "old-version" => 16.ToString("D19", CultureInfo.InvariantCulture),
                    "unpadded-version" => original.Scope.ApplicationVersion,
                    _ => 17.ToString("D19", CultureInfo.InvariantCulture),
                },
                ["new_code"] = failure == "wrong-code" ? "g002" : original.Scope.Code,
                ["new_executorid"] = (failure == "wrong-executor" ? Guid.NewGuid() : executor).ToString("D"),
                ["new_operatorid"] = (failure == "wrong-operator" ? Guid.NewGuid() : original.Authorization.Operator).ToString("D"),
                ["new_roundguid"] = (failure == "wrong-round" ? Guid.NewGuid() : original.Authorization.Round).ToString("D"),
                ["new_purpose"] = new OptionSetValue(failure == "wrong-purpose" ? 100000002 : 100000001),
                ["new_reviewerguid"] = (failure == "wrong-reviewer" ? Guid.NewGuid() : reviewer).ToString("D"),
                ["new_reviewversion"] = 3,
                ["new_reviewedutc"] = DateTime.SpecifyKind(reviewedUtc, DateTimeKind.Unspecified),
            };
            if (failure != "missing-retain")
                grant["new_retainbaseline"] = failure switch
                {
                    "wrong-retain-type" => false,
                    "out-of-range-retain" => 2,
                    _ => 0,
                };
            var result = new EntityCollection { MoreRecords = failure == "partial", Entities = { grant } };
            if (failure == "duplicate") result.Entities.Add(grant);
            return result;
        }

        /// <summary>依獨立清冊回傳核准證據；按案例注入錯回合或錯代碼，與 SDK 案件投影保持分離。</summary>
        public F12OriginalApproval? AuthorizeOriginal(F12Authorization authorization, F12Scope scope) =>
            authorization == original.Authorization && scope == original.Scope
                ? new F12OriginalApproval(originalFailure == "wrong-round" ? authorization with { Round = Guid.NewGuid() } : authorization,
                    originalFailure == "wrong-code" ? scope with { Code = "g002" } : scope,
                    reviewer, 3, reviewedUtc)
                : null;

        /// <summary>只查同輪原主鍵，獨立注入資料與 SDK 讀回故障。</summary>
        internal EntityCollection ReadOriginal(Guid id)
        {
            Assert.Equal(original.Scope.ApplicationId, id);
            OriginalReads++;
            if (originalFailure == "timeout") throw OriginalFault;
            if (originalFailure == "missing") return new EntityCollection();
            var row = new Entity("new_tenantapplication", originalFailure == "different-id" ? Guid.NewGuid() : id)
            {
                RowVersion = originalFailure == "stale-version" ? "99" : original.Scope.ApplicationVersion,
                ["statecode"] = new OptionSetValue(originalFailure == "inactive" ? 1 : 0),
                ["new_product"] = originalFailure == "foreign-product" ? "GoodGuild" : "GoodShepherd2",
                ["new_appstatus"] = new OptionSetValue(originalFailure == "rejected" ? 100000004 : 100000003),
                ["new_reviewversion"] = originalFailure == "review-version" ? 4 : 3,
                ["new_verifiedby"] = (originalFailure == "reviewer" ? Guid.NewGuid() : reviewer).ToString("D"),
                ["new_verifiedon"] = originalFailure == "verified-time" ? reviewedUtc.AddSeconds(1) :
                    DateTime.SpecifyKind(reviewedUtc, DateTimeKind.Unspecified),
                ["new_orgname"] = originalFailure == "invalid-label" ? "合成\n教會" : "合成教會",
            };
            if (originalFailure != "checklist-missing")
                row["new_verifychecklist"] = Checklist();
            if (originalFailure == "rejection-reason") row["new_rejectreason"] = "合成駁回原因";
            var results = new EntityCollection { MoreRecords = originalFailure == "more-records", Entities = { row } };
            if (originalFailure == "duplicate") results.Entities.Add(row);
            return results;
        }

        /// <summary>重現營運儲存器的六欄形狀，僅在指定案例變造一個來源。LINE 識別及事件皆為合成資料。</summary>
        private string Checklist()
        {
            JObject Audit(string eventId) => new()
            {
                ["eventId"] = eventId,
                ["revision"] = 1,
                ["operatorLineUserId"] = "U" + new string('a', 32),
                ["recordedAtUtc"] = new DateTimeOffset(reviewedUtc.AddSeconds(-10)).ToString("O", CultureInfo.InvariantCulture),
            };

            var identity = Audit("event-a");
            var callback = Audit("event-b");
            var representative = Audit("event-c");
            var evidence = new JObject
            {
                ["identityAndNameVerified"] = true,
                ["publicPhoneCallbackVerified"] = true,
                ["authorizedRepresentativeDeclared"] = true,
            };
            if (originalFailure == "checklist-legacy")
                return evidence.ToString(Formatting.None);

            evidence["identityAudit"] = identity;
            evidence["callbackAudit"] = callback;
            evidence["representativeAudit"] = representative;
            switch (originalFailure)
            {
                case "checklist-false":
                    evidence["publicPhoneCallbackVerified"] = false;
                    break;
                case "checklist-string-true":
                    evidence["identityAndNameVerified"] = "true";
                    break;
                case "checklist-null-audit":
                    evidence["representativeAudit"] = JValue.CreateNull();
                    break;
                case "checklist-duplicate-audit":
                    callback["eventId"] = "event-a";
                    break;
                case "checklist-late-audit":
                    callback["recordedAtUtc"] = reviewedUtc.AddTicks(1).ToString("O", CultureInfo.InvariantCulture);
                    break;
                case "checklist-no-timezone":
                    callback["recordedAtUtc"] = "2026-12-06T07:58:50";
                    break;
                case "checklist-bad-operator":
                    representative["operatorLineUserId"] = "unverified";
                    break;
                case "checklist-bad-revision":
                    representative["revision"] = "1";
                    break;
            }

            var json = evidence.ToString(Formatting.None);
            return originalFailure switch
            {
                "checklist-duplicate-property" => json.Insert(1, "\"identityAndNameVerified\":true,"),
                "checklist-too-long" => json.PadRight(2001),
                "checklist-malformed" => json.Substring(0, json.Length - 1),
                _ => json,
            };
        }

        private readonly Guid boot = Guid.NewGuid();
        private readonly Guid clockId = Guid.NewGuid();

        /// <summary>代表父交易以外先提交的權威時鐘列。固定原世代，不由 ObserveClock 寫入或續租。</summary>
        internal Entity CreateCommittedClockRow() => new("new_f12clockauthority", clockId)
        {
            ["new_name"] = "D365APP01",
            ["new_host"] = "D365APP01",
            ["new_bootidentity"] = boot.ToString("D"),
            ["new_epoch"] = original.ClockEpoch,
            ["new_anchorutc"] = original.LastUtc,
            ["new_anchorticks"] = "0",
            ["new_tickfrequency"] = "1",
            ["new_highwaterutc"] = original.LastUtc,
            ["new_validthroughutc"] = original.LastUtc.AddMinutes(20),
            ["new_maxwallskewms"] = 1000,
        };

        /// <summary>同一節點的獨立合成時鐘觀察，不由 D365 列或 caller 供應。</summary>
        public F12ClockObservation ObserveClock(F12Authorization authorization)
        {
            Assert.Equal(original.Authorization, authorization);
            return new("D365APP01", boot, 1, 1, original.LastUtc.AddSeconds(1));
        }

        /// <summary>模擬相依列只留下本案原帳戶，並核對同一清理操作。</summary>
        public bool PrepareAccountRemoval(F12Reservation row, F12Account account)
        {
            Preparations++;
            Assert.Equal(original.CleanupOperation, row.CleanupOperation);
            Assert.Equal(original.Account, account);
            return true;
        }

        /// <summary>刪除已在同次候選發生才回覆注入的基線結果，失敗由外層交易丟棄候選。</summary>
        public bool CleanupMatchesBaseline(F12Reservation row)
        {
            BaselineChecks++;
            Assert.Equal(original.Id, row.Id);
            owner.AssertCandidateAccountDeleted();
            return baselineMatches;
        }
    }
}
