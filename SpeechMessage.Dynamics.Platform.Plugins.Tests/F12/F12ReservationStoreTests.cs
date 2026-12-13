/*
檔案整體說明
目的與定位：驗證 CX-034 的 D365 保留儲存在同一同步交易內的正式 SDK 請求。
主要流程：建造當次交易與合成列，測試小寫 D 格式的原 Reserve 唯一鍵查詢、二筆衝突、未取得版本時零寫及兩次 CAS 的回執。
範圍與擁有權：每案擁有自己的 SDK mock、輸入、投影及觀察，沒有新連線或延後工作。
測試證據只表示 SDK 請求形狀和拒絕效果。真交易回滾、索引與伺服器能力仍由實機另驗。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>保護保留列的索引查詢、正式 RowVersion 及同交易可寫所有權。</summary>
public sealed class F12ReservationStoreTests
{
    /// <summary>原作業查詢以完整 D 格式的唯一鍵限兩筆，看到第二筆就拒絕。</summary>
    [Fact]
    public void OperationLookupRejectsTwoMatches()
    {
        var row = Fixture();
        var mock = new Mock<IOrganizationService>(MockBehavior.Strict);
        mock.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Callback<QueryBase>(raw =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal("new_f12reservation", query.EntityName);
            Assert.Equal(2, query.TopCount);
            var filter = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_reserveoperation", filter.AttributeName);
            Assert.Equal(ConditionOperator.Equal, filter.Operator);
            Assert.Equal(row.ReserveOperation.ToString("D"), Assert.Single(filter.Values));
        }).Returns(new EntityCollection
        {
            Entities = { Wire(row, "40"), Wire(row with { Id = Guid.NewGuid() }, "41") },
        });

        var store = new F12ReservationStore(mock.Object, Context(row));
        Assert.Throws<InvalidOperationException>(() => store.FindOperation(row.ReserveOperation));
        mock.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Once);
        mock.VerifyNoOtherCalls();
    }

    /// <summary>沒有同一交易讀取、版本 Claim 或原主鍵的情況完全不送更新。</summary>
    [Fact]
    public void SavingUnclaimedRowDoesNotBorrowSdk()
    {
        var row = Fixture();
        var mock = new Mock<IOrganizationService>(MockBehavior.Strict);
        var store = new F12ReservationStore(mock.Object, Context(row));
        Assert.Throws<InvalidOperationException>(() => store.Save(row));
        mock.VerifyNoOtherCalls();
    }

    /// <summary>取得世代、進入清理及第二次保存各用上一個正式版本；批次禁止用普通 Update 或同版本重用。</summary>
    [Fact]
    public void SaveUsesClaimedRowVersionAndChecksWriteback()
    {
        var row = Fixture();
        var claimed = row with { Generation = 1 };
        var cleaning = claimed with { State = F12State.Cleaning, CleanupOperation = Guid.NewGuid() };
        var retired = cleaning with { State = F12State.Retired };
        var mock = new Mock<IOrganizationService>(MockBehavior.Strict);
        mock.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns(new EntityCollection { Entities = { Wire(row, "40") } });
        mock.SetupSequence(service => service.Retrieve("new_f12reservation", row.Id, It.IsAny<ColumnSet>()))
            .Returns(Wire(claimed, "41"))
            .Returns(Wire(cleaning, "42")).Returns(Wire(retired, "43"));
        var index = 0;
        var expected = new[] { "40", "41", "42" };
        mock.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Callback<OrganizationRequest>(raw =>
        {
            var update = Assert.IsType<UpdateRequest>(raw);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(expected[index++], update.Target.RowVersion);
            Assert.Equal(row.Id, update.Target.Id);
        }).Returns(new UpdateResponse());

        var store = new F12ReservationStore(mock.Object, Context(row));
        Assert.Equal(row, store.Find(row.Id));
        Assert.Equal(claimed, store.Claim(row));
        store.Save(cleaning);
        store.Save(retired);
        Assert.Equal(3, index);
    }

    /// <summary>讀回投影使用不同正式版本，模擬同交易的伺服器版本進展。</summary>
    private static Entity Wire(F12Reservation row, string version)
    {
        var wire = F12ReservationProjection.Write(row);
        wire.RowVersion = version;
        return wire;
    }

    /// <summary>每案都用唯一測試案件及操作，符合核定用途及權威時間格式。</summary>
    private static F12Reservation Fixture()
    {
        var auth = new F12Authorization("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Guid.NewGuid(), Guid.NewGuid(), true, "g001");
        var time = new DateTime(2026, 12, 6, 6, 40, 0, DateTimeKind.Utc);
        return new F12Reservation(Guid.NewGuid(), auth, new F12Scope(Guid.NewGuid(), "491", "g001"),
            Guid.NewGuid(), 2, time, time.AddMinutes(10));
    }

    /// <summary>模擬用於資料存取的正確組織與同步事務，沒有權限升級或背景工作。</summary>
    private static IPluginExecutionContext Context(F12Reservation row)
    {
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(value => value.OrganizationId).Returns(row.Authorization.OrganizationId);
        context.SetupGet(value => value.OrganizationName).Returns(row.Authorization.OrganizationName);
        context.SetupGet(value => value.IsInTransaction).Returns(true);
        context.SetupGet(value => value.InitiatingUserId).Returns(row.Authorization.Operator);
        return context.Object;
    }
}
