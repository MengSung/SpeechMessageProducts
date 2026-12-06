/*
檔案整體說明
目的與定位：測試 CX-034 的受限 Xrm 父 Action 如何取得伺服器權威交易並發布原 Reserve 回執。
主要流程：以固定同步上下文與獨立交易替身觀察拒絕和成功分支，變造授權操作者及固定身分，
再斷言交易未借用、OutputParameters 未變更，或只回傳同一原持久保留的受限欄位。
使用邊界與維護：各案擁有上下文、交易替身及輸出集合，不連 D365、沒有背景工作或跨案例資源。
合成案例不證明 D365 真註冊、有效權利或平台事務。
*/
using System;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>拒絕未從權威取證的外部呼叫，成功才對受限正式輸出集合發布完整回執。</summary>
public sealed class F12ParentDispatchTests
{
    /// <summary>可驗授權組織、服務身分與原操作者才叫核心。提交的 Reserve 投影與原案完全一致。</summary>
    [Fact]
    public void PublishesOnlyOriginalReservationAfterScopedAuthorization()
    {
        var (context, authorization) = Setup();
        var transaction = new ReserveTransaction();
        F12ParentDispatch.Run(context, request => new F12Execution(authorization, context.UserId, transaction));

        var stored = transaction.Stored;
        Assert.NotNull(stored);
        Assert.Equal(stored.Id, context.OutputParameters["ReservationId"]);
        Assert.Equal(stored.Scope.ApplicationId, context.OutputParameters["ApplicationId"]);
        Assert.Equal(stored.ReserveOperation, context.OutputParameters["OperationId"]);
        Assert.Equal(stored.LastUtc, context.OutputParameters["ObservedUtc"]);
        Assert.Equal(stored.Authorization.Round, context.OutputParameters["RoundId"]);
        Assert.DoesNotContain("Operator", context.OutputParameters.Keys);
        Assert.DoesNotContain("AccountId", context.OutputParameters.Keys);
    }

    /// <summary>不相符的權威執行者或原操作者拒絕資料存取和任何預先回執。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefusesMismatchedAuthorizationBeforeTransaction(bool alterExecutor)
    {
        var (context, authorization) = Setup();
        var transaction = new ReserveTransaction();
        Assert.Throws<InvalidOperationException>(() => F12ParentDispatch.Run(context,
            request => new F12Execution(alterExecutor ? authorization : authorization with { Operator = Guid.NewGuid() },
                alterExecutor ? Guid.NewGuid() : context.UserId, transaction)));
        Assert.Equal(0, transaction.Calls);
        Assert.Empty(context.OutputParameters);
    }

    /// <summary>建立固定組織中不同服務身分與原操作者的同步 Custom API 第一層上下文。</summary>
    private static (IPluginExecutionContext Context, F12Authorization Authorization) Setup()
    {
        var organization = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var authorization = new F12Authorization("goodshepherd20", organization, Guid.NewGuid(), Guid.NewGuid(), true, "g001");
        var inputs = new ParameterCollection
        {
            ["ApplicationId"] = Guid.NewGuid(), ["ApplicationVersion"] = "1002", ["TenantCode"] = "g001", ["OperationId"] = Guid.NewGuid()
        };
        var executor = Guid.NewGuid();
        var mock = new Mock<IPluginExecutionContext>();
        mock.SetupGet(context => context.OrganizationId).Returns(organization);
        mock.SetupGet(context => context.OrganizationName).Returns(authorization.OrganizationName);
        mock.SetupGet(context => context.InitiatingUserId).Returns(authorization.Operator);
        mock.SetupGet(context => context.UserId).Returns(executor);
        mock.SetupGet(context => context.CorrelationId).Returns(Guid.NewGuid());
        mock.SetupGet(context => context.IsInTransaction).Returns(true);
        mock.SetupGet(context => context.Depth).Returns(1);
        mock.SetupGet(context => context.Stage).Returns(30);
        mock.SetupGet(context => context.MessageName).Returns("new_F12ReserveAccount");
        mock.SetupGet(context => context.InputParameters).Returns(inputs);
        mock.SetupGet(context => context.OutputParameters).Returns(new ParameterCollection());
        return (mock.Object, authorization);
    }

    /// <summary>單案交易替身，只允許 Reserve 讀寫。未預期的動詞立即失敗，沒有網路或背景資源。</summary>
    private sealed class ReserveTransaction : IF12ReservationTransaction
    {
        /// <summary>此次模型保留唯一持久結果，用於逐欄回執比對。</summary>
        internal F12Reservation? Stored { get; private set; }
        /// <summary>計算權威交易被借用的次數，未授權決定應保持零。</summary>
        internal int Calls { get; private set; }
        /// <summary>替身以固定權威交易供合法案例獨立執行。</summary>
        public bool Ready { get { Calls++; return true; } }
        /// <summary>僅供測試指定的 g001 測試案。</summary>
        public bool IsApprovedOriginal(F12Scope scope) { Calls++; return scope.Code == "g001"; }
        /// <summary>首次 Reserve 查無原操作，插入後由測試成員核對。</summary>
        public F12Reservation? FindReserveOperation(Guid operation) { Calls++; return Stored; }
        /// <summary>以固定合成 UTC 模擬正式時鐘。</summary>
        public F12Time ReadClock()
        {
            Calls++;
            return new F12Time(new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc), 3);
        }
        /// <summary>保存這一次且唯一的保留，沒有網路行為。</summary>
        public void Insert(F12Reservation row) { Calls++; Stored = row; }
        /// <summary>Reserve 不須主鍵讀回，視為不預期呼叫。</summary>
        public F12Reservation? FindReservation(Guid id) => throw new NotSupportedException();
        /// <summary>Reserve 不須取得既有世代，視為不預期呼叫。</summary>
        public F12Reservation Claim(F12Reservation row) => throw new NotSupportedException();
        /// <summary>Reserve 不修改既有資料，視為不預期呼叫。</summary>
        public void Save(F12Reservation row) => throw new NotSupportedException();
        /// <summary>不得於 Reserve 建戶。</summary>
        public F12Account CreateOwnedAccount(F12Reservation parent, Guid accountId) => throw new NotSupportedException();
        /// <summary>不得於 Reserve 讀帳戶。</summary>
        public F12Account? FindAccount(Guid id) => throw new NotSupportedException();
        /// <summary>不得於 Reserve 設旗標。</summary>
        public F12Account SetTestFlag(F12Reservation parent, F12Account account) => throw new NotSupportedException();
        /// <summary>不得於 Reserve 刪帳戶。</summary>
        public void RemoveOwnedAccount(F12Reservation parent, F12Account account) => throw new NotSupportedException();
        /// <summary>不得於 Reserve 主張清理。</summary>
        public bool CleanupMatchesBaseline(F12Reservation row) => throw new NotSupportedException();
    }
}
