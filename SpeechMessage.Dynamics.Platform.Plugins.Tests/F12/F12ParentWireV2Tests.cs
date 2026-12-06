/*
檔案整體說明
目的與定位：離線驗 CX-034 暫定第 2 版 GUID 字串轉接，與原父解析及分派透過同一強型別資料連接。
主要流程：針對五個精確訊息生成合成 SDK 參數，再注入錯版本、格式、型別、管線與身分。
交易使用嚴格單案替身，核對回執及相同 OperationId 的 FindReserveOperation 重播。
使用邊界與維護：測試只使用合成識別和 Mock，不連線、不註冊外掛；所有輸入輸出由單案持有，
沒有寫入、背景作業、可變共用資料或須關閉的連線。斷言固定拒絕碼、零授權呼叫或不發布部分結果。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>驗五個動詞的 V2 傳輸，以及原業務請求中的強型別識別與守門。</summary>
public sealed class F12ParentWireV2Tests
{
    private const string Reserve = "new_F12ReserveAccount";
    private const string Create = "new_F12CreateReservedAccount";
    private const string Confirm = "new_F12ConfirmReservedAccount";
    private const string Begin = "new_F12BeginReservedCleanup";
    private const string Finish = "new_F12FinishReservedCleanup";
    private const string Application = "a13f4147-2ec9-40c9-8425-2c2a35c12122";
    private const string Operation = "fab230f1-2166-4680-b13d-876f3fef3404";
    private const string Reservation = "3cce8bf5-7871-4bc5-a29e-fcac74693928";
    private const string Account = "1ca10026-8907-46e2-8fa0-647db6d8caae";
    private const string Zero = "00000000-0000-0000-0000-000000000000";

    /// <summary>第 2 版輸入與原 Guid 請求解析出完全相等的命令，輸入不被轉接器修改。</summary>
    [Theory]
    [InlineData(Reserve)]
    [InlineData(Create)]
    [InlineData(Confirm)]
    [InlineData(Begin)]
    [InlineData(Finish)]
    public void V2_And_Original_Request_Resolve_The_Same_Guid_Contract(string message)
    {
        var wire = Input(message);
        var v2 = F12ParentRequest.ReadV2(Context(message, wire).Object);
        var native = new ParameterCollection();
        foreach (var pair in wire)
        {
            if (pair.Key == "WireVersion") continue;
            native.Add(pair.Key, pair.Key is "ApplicationId" or "OperationId" or "ReservationId" or "AccountId"
                ? (object)Guid.Parse((string)pair.Value) : pair.Value);
        }
        Assert.Equal(v2, F12ParentRequest.Read(Context(message, native).Object));
        Assert.Equal(Application, wire["ApplicationId"]);
        Assert.Equal("2", wire["WireVersion"]);
        Assert.Throws<InvalidOperationException>(() => F12ParentRequest.Read(Context(message, wire).Object));
        Assert.Throws<InvalidOperationException>(() => F12ParentRequest.ReadV2(Context(message, native).Object));
    }

    /// <summary>空帳戶的原清理哨兵仍可表示。正式確認和其他識別不得用空 GUID。</summary>
    [Theory]
    [InlineData(Begin)]
    [InlineData(Finish)]
    public void Empty_Account_Is_Only_A_Cleanup_Sentinel(string message)
    {
        var input = Input(message);
        input["AccountId"] = Zero;
        Assert.Equal(Guid.Empty, F12ParentRequest.ReadV2(Context(message, input).Object).AccountId);
    }

    /// <summary>所有非正規字串、原生 GUID、空識別及猜測性型別都先於授權與任何回執被拒絕。</summary>
    [Theory]
    [InlineData("native")][InlineData("upper")][InlineData("blank")][InlineData("leading")][InlineData("trailing")]
    [InlineData("braced")][InlineData("compact")][InlineData("zero")][InlineData("invalid")][InlineData("null")]
    [InlineData("version-int")][InlineData("version-blank")][InlineData("version-space")][InlineData("version-missing")][InlineData("version-old")]
    [InlineData("version-case")][InlineData("field-case")][InlineData("extra")][InlineData("missing")][InlineData("wrong-message")]
    [InlineData("reservation")][InlineData("account")][InlineData("generation")]
    public void Rejects_Bad_Wire_Before_Authorization(string fault)
    {
        var input = Input(Confirm);
        switch (fault)
        {
            case "native": input["ApplicationId"] = Guid.Parse(Application); break;
            case "upper": input["ApplicationId"] = Application.ToUpperInvariant(); break;
            case "blank": input["ApplicationId"] = ""; break;
            case "leading": input["ApplicationId"] = " " + Application; break;
            case "trailing": input["ApplicationId"] = Application + " "; break;
            case "braced": input["ApplicationId"] = "{" + Application + "}"; break;
            case "compact": input["ApplicationId"] = Guid.Parse(Application).ToString("N"); break;
            case "zero": input["ApplicationId"] = Zero; break;
            case "invalid": input["ApplicationId"] = "z" + Application.Substring(1); break;
            case "null": input["ApplicationId"] = null; break;
            case "version-int": input["WireVersion"] = 2; break;
            case "version-blank": input["WireVersion"] = ""; break;
            case "version-space": input["WireVersion"] = "2 "; break;
            case "version-missing": input.Remove("WireVersion"); break;
            case "version-old": input["WireVersion"] = "1"; break;
            case "version-case": input.Remove("WireVersion"); input["wireVersion"] = "2"; break;
            case "field-case": input.Remove("ApplicationId"); input["applicationId"] = Application; break;
            case "extra": input["Operator"] = Guid.NewGuid(); break;
            case "missing": input.Remove("OperationId"); break;
            case "reservation": input["ReservationId"] = Zero; break;
            case "account": input["AccountId"] = Zero; break;
            case "generation": input["Generation"] = 2L; break;
        }
        var context = Context(fault == "wrong-message" ? Create : Confirm, input).Object;
        var failure = Assert.Throws<InvalidOperationException>(() =>
            F12ParentDispatch.RunV2(context, _ => throw new NotSupportedException()));
        Assert.Equal("GS2_F12_PARENT_REQUEST_REJECTED", failure.Message);
        Assert.Empty(context.OutputParameters);
    }

    /// <summary>正規輸入仍須經原管線與服務身分守門，未知服務不借用交易。</summary>
    [Fact]
    public void Valid_Wire_Does_Not_Bypass_Platform_And_Executor_Checks()
    {
        var context = Context(Reserve, Input(Reserve));
        context.SetupGet(value => value.Stage).Returns(20);
        Assert.Throws<InvalidOperationException>(() => F12ParentDispatch.RunV2(context.Object, _ => throw new NotSupportedException()));
        context.SetupGet(value => value.Stage).Returns(30);
        var transaction = new ReserveTransaction();
        var authorization = Authorization(context.Object);
        Assert.Throws<InvalidOperationException>(() => F12ParentDispatch.RunV2(context.Object,
            _ => new F12Execution(authorization, Guid.NewGuid(), transaction)));
        Assert.Equal(0, transaction.Calls);
        Assert.Empty(context.Object.OutputParameters);
    }

    /// <summary>同一 V2 原案重播沿用正式 Guid 與舊保留，兩次完整輸出相同且只保存一次。</summary>
    [Fact]
    public void Replay_Uses_The_Same_Operation_Guid_And_Formats_The_Original_Receipt()
    {
        var context = Context(Reserve, Input(Reserve)).Object;
        var auth = Authorization(context);
        var tx = new ReserveTransaction();

        F12Execution Execute(F12ParentRequest request)
        {
            Assert.Equal(Guid.Parse(Operation), request.Operation);
            Assert.Equal(Guid.Parse(Application), request.Scope.ApplicationId);
            return new(auth, context.UserId, tx);
        }

        F12ParentDispatch.RunV2(context, Execute);
        var saved = Assert.IsType<F12Reservation>(tx.Stored);
        var output = context.OutputParameters;
        var originalId = Assert.IsType<string>(output["ReservationId"]);
        Assert.Equal(saved.Id.ToString("D"), originalId);
        Assert.Equal("2", output["WireVersion"]);
        Assert.Equal(Application, output["ApplicationId"]);
        Assert.Equal(Operation, output["OperationId"]);
        Assert.Equal(ReserveTransaction.Utc, output["ObservedUtc"]);
        Assert.False(output.Contains("AccountId"));

        var first = output.OrderBy(field => field.Key, StringComparer.Ordinal).ToArray();
        output.Clear();
        F12ParentDispatch.RunV2(context, Execute);
        Assert.Equal(first, output.OrderBy(field => field.Key, StringComparer.Ordinal));
        Assert.Equal(originalId, output["ReservationId"]);
        Assert.Equal(Operation, output["OperationId"]);
        Assert.Equal(1, tx.Inserts);
        Assert.Equal(2, tx.OperationReads);
    }

    /// <summary>正式回執不攜帶 SDK 參照的顯示名稱，未知欄位和空確認識別拒絕編碼。</summary>
    [Fact]
    public void Encodes_Only_Approved_Typed_Receipt_Fields()
    {
        var internalId = Guid.Parse(Account);
        var app = new EntityReference("new_tenantapplication", Guid.Parse(Application)) { Name = "合成顯示內容" };
        var receipt = new ParameterCollection { ["AccountId"] = internalId, ["ConfirmationId"] = internalId, ["ApplicationLookup"] = app };
        var encoded = F12ParentWireV2.Encode(receipt);
        Assert.Equal(Account, encoded["AccountId"]);
        Assert.Equal(Account, encoded["ConfirmationId"]);
        Assert.Equal("2", encoded["WireVersion"]);
        var reference = Assert.IsType<EntityReference>(encoded["ApplicationLookup"]);
        Assert.NotSame(app, reference);
        Assert.Null(reference.Name);
        Assert.Equal(app.Id, reference.Id);
        Assert.Equal(internalId, receipt["AccountId"]);
        receipt["ConfirmationId"] = Guid.Empty;
        Assert.Throws<InvalidOperationException>(() => F12ParentWireV2.Encode(receipt));
        receipt["ConfirmationId"] = internalId;
        receipt["OtherId"] = internalId;
        Assert.Throws<InvalidOperationException>(() => F12ParentWireV2.Encode(receipt));
    }

    /// <summary>建立單案、每個動詞的精確第 2 版輸入形狀。</summary>
    private static ParameterCollection Input(string message)
    {
        var input = new ParameterCollection
        {
            ["WireVersion"] = "2", ["ApplicationId"] = Application, ["ApplicationVersion"] = "1002",
            ["TenantCode"] = "g001", ["OperationId"] = Operation
        };
        if (message == Reserve) return input;
        input["ReservationId"] = Reservation;
        input["Generation"] = 2;
        if (message == Create) return input;
        input["AccountId"] = Account;
        if (message == Confirm) input["AccountVersion"] = "1020";
        return input;
    }

    /// <summary>模擬核定組織的根同步管線，輸入與輸出都由當次測試擁有。</summary>
    private static Mock<IPluginExecutionContext> Context(string message, ParameterCollection input)
    {
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(value => value.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(value => value.OrganizationId).Returns(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        context.SetupGet(value => value.UserId).Returns(Guid.NewGuid());
        context.SetupGet(value => value.InitiatingUserId).Returns(Guid.NewGuid());
        context.SetupGet(value => value.CorrelationId).Returns(Guid.NewGuid());
        context.SetupGet(value => value.MessageName).Returns(message);
        context.SetupGet(value => value.Stage).Returns(30);
        context.SetupGet(value => value.Mode).Returns(0);
        context.SetupGet(value => value.Depth).Returns(1);
        context.SetupGet(value => value.IsInTransaction).Returns(true);
        context.SetupGet(value => value.InputParameters).Returns(input);
        context.SetupGet(value => value.OutputParameters).Returns(new ParameterCollection());
        return context;
    }

    /// <summary>當案原操作者與核定回合的合成權威結果。</summary>
    private static F12Authorization Authorization(IPluginExecutionContext context) =>
        new(context.OrganizationName, context.OrganizationId, Operator: context.InitiatingUserId,
            Round: Guid.NewGuid(), IsRehearsal: true, RehearsalCode: "g001");

    /// <summary>合成 Reserve 一次持久化及重播端點。讀取、插入及時鐘皆可獨立計數，其他操作一律失敗。</summary>
    private sealed class ReserveTransaction : IF12ReservationTransaction
    {
        internal static readonly DateTime Utc = new(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);
        internal int Calls { get; private set; }
        internal int Inserts { get; private set; }
        internal int OperationReads { get; private set; }
        internal F12Reservation? Stored { get; private set; }

        /// <summary>只模擬核定管線的可用交易，任何越界呼叫無法透過替身成功。</summary>
        public bool Ready { get { Calls++; return true; } }
        /// <summary>斷言原案穿過傳輸後仍是同一合成正式 GUID。</summary>
        public bool IsApprovedOriginal(F12Scope scope) { Calls++; return scope.ApplicationId == Guid.Parse(Application); }
        /// <summary>同一操作 GUID 讀回原列，重播時不再取得時鐘或插入。</summary>
        public F12Reservation? FindReserveOperation(Guid operation)
        {
            Assert.Equal(Guid.Parse(Operation), operation);
            Calls++;
            OperationReads++;
            return Stored;
        }
        /// <summary>交易內借用合成權威時間，不使用主機目前時鐘。</summary>
        public F12Time ReadClock() { Calls++; return new F12Time(Utc, 3); }
        /// <summary>一次性保存模型列，用來核對兩次傳輸回執。</summary>
        public void Insert(F12Reservation row) { Calls++; Inserts++; Stored = row; }
        /// <summary>此案例限操作鍵讀回，拒絕掃描既有資料。</summary>
        public F12Reservation? FindReservation(Guid id) => throw new NotSupportedException();
        /// <summary>Reserve 不取得既有列寫入租約。</summary>
        public F12Reservation Claim(F12Reservation row) => throw new NotSupportedException();
        /// <summary>Reserve 不覆寫既有列。</summary>
        public void Save(F12Reservation row) => throw new NotSupportedException();
        /// <summary>Reserve 不觸發子 Create。</summary>
        public F12Account CreateOwnedAccount(F12Reservation parent, Guid accountId) => throw new NotSupportedException();
        /// <summary>Reserve 不查帳戶。</summary>
        public F12Account? FindAccount(Guid id) => throw new NotSupportedException();
        /// <summary>Reserve 不更改測試旗標。</summary>
        public F12Account SetTestFlag(F12Reservation parent, F12Account account) => throw new NotSupportedException();
        /// <summary>Reserve 不移除任何帳戶。</summary>
        public void RemoveOwnedAccount(F12Reservation parent, F12Account account) => throw new NotSupportedException();
        /// <summary>Reserve 不借用清理回讀。</summary>
        public bool CleanupMatchesBaseline(F12Reservation row) => throw new NotSupportedException();
    }
}
