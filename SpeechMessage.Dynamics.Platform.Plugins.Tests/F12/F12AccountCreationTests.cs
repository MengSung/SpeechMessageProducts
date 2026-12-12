/*
檔案整體說明
目的與定位：驗證 C-041 受限 F12 建戶接點只送核定原案及正式帳戶影子鍵。
主要流程：模擬正式 Xrm 子 Create，對照完整欄位、空測試旗標和正式寫後 RowVersion；
注入不相符保留、錯原案、舊版次、錯讀回和未在交易等故障。基準身分由核定原案決定，只能與正式帳戶同一次新增並讀回。
使用邊界與維護：每案獨占替身、固定原案與回執，無 SDK 連線、秘密、計時器或工作。只證正式 SDK 請求形狀和拒絕，
不能代替實機父子交易、審核來源、權限與精確回收。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>核對受限子 Create 只建立原保留的正式主鍵，禁止另找帳戶或自行標記為測試。</summary>
public sealed class F12AccountCreationTests
{
    /// <summary>只有同一案件、權威版次、預定帳戶與影子鍵可送，並一律讀回正式原版次。</summary>
    [Fact]
    public void CreatesExactOriginalAccountAndReadsBackVersion()
    {
        var row = Fixture();
        var original = new F12ApprovedApplication(row.Scope.ApplicationId, row.Scope.ApplicationVersion, "合成測試教會");
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        Entity? written = null;
        service.Setup(x => x.Create(It.IsAny<Entity>())).Callback<Entity>(account => written = account).Returns(row.Account!.Id);
        service.Setup(x => x.Retrieve("account", row.Account.Id, It.IsAny<ColumnSet>())).Returns(() =>
        {
            Assert.NotNull(written);
            written.RowVersion = "431";
            return written;
        });

        var actual = F12AccountCreation.Run(service.Object, Context(row, "none"), row, original, row.Account.Id);
        Assert.Equal(row.Account with { Version = "431" }, actual);
        Assert.NotNull(written);
        Assert.Equal(7, written.Attributes.Count);
        Assert.Equal(original.Label, written.GetAttributeValue<string>("name"));
        Assert.Equal(row.Scope.Code, written.GetAttributeValue<string>("new_f12protectedcode"));
        Assert.Equal(100000001, written.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value);
        Assert.False(written.Contains("new_istesttenant"));
    }

    /// <summary>標記必須與原帳戶同批寫入並重讀；營運名稱本身不授權保留，錯主鍵或缺欄使父交易失敗。</summary>
    [Theory]
    [InlineData(false, "none")]
    [InlineData(true, "none")]
    [InlineData(true, "missing")]
    [InlineData(true, "foreign")]
    public void RehearsalBaseline_IsWrittenOnlyFromApprovedCaseAndReadBack(bool retain, string drift)
    {
        var row = Fixture();
        var original = new F12ApprovedApplication(row.Scope.ApplicationId, row.Scope.ApplicationVersion, "彩排基準合成教會")
        {
            RetainRehearsalBaseline = retain,
        };
        var id = row.Account!.Id;
        const string column = "new_f12rehearsalbaselineid";
        Entity? written = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Create(It.IsAny<Entity>())).Callback<Entity>(account => written = account).Returns(id);
        sdk.Setup(x => x.Retrieve("account", id, It.IsAny<ColumnSet>())).Returns<string, Guid, ColumnSet>((_, _, columns) =>
        {
            Assert.NotNull(written);
            Assert.Equal(retain, columns.Columns.Contains(column));
            var actual = new Entity("account", id) { RowVersion = "431" };
            foreach (var field in written.Attributes)
                actual[field.Key] = field.Value;
            if (drift == "missing") actual.Attributes.Remove(column);
            if (drift == "foreign") actual[column] = Guid.NewGuid().ToString("D");
            return actual;
        });

        var failure = Record.Exception(() => F12AccountCreation.Run(sdk.Object, Context(row, "none"), row, original, id));
        if (drift == "none") Assert.Null(failure);
        else Assert.Equal("GS2_F12_APPROVED_ACCOUNT_CREATE_REJECTED", Assert.IsType<InvalidOperationException>(failure).Message);
        Assert.NotNull(written);
        Assert.Equal(retain, written.Contains(column));
        if (retain) Assert.Equal(id.ToString("D"), written.GetAttributeValue<string>(column));
        sdk.Verify(x => x.Create(It.IsAny<Entity>()), Times.Once());
    }

    /// <summary>尚未取得同一交易或原案不符時零 SDK 呼叫。</summary>
    [Theory]
    [InlineData("foreign")]
    [InlineData("outside-transaction")]
    [InlineData("wrong-account")]
    [InlineData("wrong-case")]
    [InlineData("wrong-version")]
    [InlineData("existing-account")]
    [InlineData("baseline-in-stress")]
    [InlineData("baseline-name-mismatch")]
    public void RejectsBeforeSdkWhenAuthorityMismatches(string fault)
    {
        var row = Fixture();
        var original = new F12ApprovedApplication(fault == "wrong-case" ? Guid.NewGuid() : row.Scope.ApplicationId,
            fault == "wrong-version" ? "41" : row.Scope.ApplicationVersion, "合成測試教會");
        if (fault == "existing-account")
            row = row with { Account = row.Account! with { Version = "431" }, State = F12State.Created };
        if (fault == "baseline-in-stress")
            row = row with { Authorization = row.Authorization with { IsStressRound = true } };
        if (fault is "baseline-in-stress" or "baseline-name-mismatch")
            original = original with { RetainRehearsalBaseline = true,
                Label = fault == "baseline-in-stress" ? "彩排基準合成教會" : original.Label };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        Assert.Throws<InvalidOperationException>(() => F12AccountCreation.Run(service.Object, Context(row, fault), row,
            original, fault == "wrong-account" ? Guid.NewGuid() : row.Account!.Id));
        service.VerifyNoOtherCalls();
    }

    /// <summary>合成當輪的固定原案及事務中已保全的預定帳戶。</summary>
    private static F12Reservation Fixture()
    {
        var organization = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var scope = new F12Scope(Guid.NewGuid(), "433", "g001");
        var auth = new F12Authorization("goodshepherd20", organization, Guid.NewGuid(), Guid.NewGuid(), true, "g001");
        var utc = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);
        var row = new F12Reservation(Guid.NewGuid(), auth, scope, Guid.NewGuid(), 5, utc, utc.AddMinutes(10));
        var create = Guid.NewGuid();
        return row with
        {
            Generation = 1, CreateOperation = create,
            Account = new F12Account(Guid.NewGuid(), scope.ApplicationId, scope.Code, "", false)
            {
                ApplicationTable = "new_tenantapplication", ReservationId = row.Id, CreateOperation = create,
            }
        };
    }

    /// <summary>管線替身不提供 User Secrets 或取得實際權限，僅執行平台上下文斷言。</summary>
    private static IPluginExecutionContext Context(F12Reservation row, string fault)
    {
        var mock = new Mock<IPluginExecutionContext>();
        mock.SetupGet(x => x.IsInTransaction).Returns(fault != "outside-transaction");
        mock.SetupGet(x => x.OrganizationId).Returns(fault == "foreign" ? Guid.NewGuid() : row.Authorization.OrganizationId);
        mock.SetupGet(x => x.OrganizationName).Returns("goodshepherd20");
        mock.SetupGet(x => x.InitiatingUserId).Returns(row.Authorization.Operator);
        mock.SetupGet(x => x.UserId).Returns(Guid.NewGuid());
        mock.SetupGet(x => x.Depth).Returns(1);
        mock.SetupGet(x => x.Stage).Returns(30);
        mock.SetupGet(x => x.MessageName).Returns("new_F12CreateReservedAccount");
        return mock.Object;
    }
}
