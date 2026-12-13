/*
檔案整體說明
目的與定位：驗證 CX-034 父 Action 與正式 D365 保留列間的雙向欄位契約。
主要流程：建造各保留狀態的合成 Xrm Entity，驗小寫 D 格式正式識別、十九位補零版次、原操作、保留世代與原確認回執在清理推進後仍精確保留；變造欄位型別、遺失欄位或錯列以測試拒絕。
使用邊界與維護：測試只使用當案擁有的不可變模型及 Entity，沒有 D365、SQL、背景工作或共用資料。重播斷言不等同於伺服器上的交易、稽核或時鐘證據。
*/
using System;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>保護跨程序重讀同一權威保留的持久欄位與格式。</summary>
public sealed class F12ReservationProjectionTests
{
    /// <summary>保留、建戶、確認、清理及退休均須保留原案與動詞識別；清理後不可誤以目前世代取代確認世代。</summary>
    [Theory]
    [InlineData("reserved")]
    [InlineData("planned")]
    [InlineData("created")]
    [InlineData("confirmed")]
    [InlineData("cleaning")]
    [InlineData("retired")]
    public void ReadbackPreservesOriginalOperationsAndConfirmation(string state)
    {
        var row = Fixture(state);
        var entity = F12ReservationProjection.Write(row);
        entity.RowVersion = "42";
        Assert.Equal("new_f12reservation", entity.LogicalName);
        Assert.Equal(row.Id, entity.Id);
        Assert.Equal(row.Id.ToString("D"), entity["new_name"]);
        Assert.Equal(row.Scope.ApplicationId.ToString("D"), entity["new_applicationguid"]);
        Assert.Equal("0000000000000000018", entity["new_applicationversion"]);
        Assert.Equal(row.Authorization.Operator.ToString("D"), entity["new_operatorguid"]);
        Assert.Equal(row.Authorization.Round.ToString("D"), entity["new_roundguid"]);
        Assert.Equal(row.ReserveOperation.ToString("D"), entity["new_reserveoperation"]);
        Assert.Equal(row.Account?.Id.ToString("D"), entity["new_accountguid"]);
        Assert.Equal(state switch
        {
            "reserved" or "planned" => null,
            "created" => "0000000000000000021",
            _ => "0000000000000000022"
        }, entity.GetAttributeValue<string>("new_accountversion"));
        if (row.CreateOperation != Guid.Empty)
            Assert.Equal(row.CreateOperation.ToString("D"), entity["new_createoperation"]);
        if (row.CleanupOperation != Guid.Empty)
            Assert.Equal(row.CleanupOperation.ToString("D"), entity["new_cleanupoperation"]);
        Assert.Equal(row.Confirmation?.Operation.ToString("D"), entity["new_confirmoperation"]);
        Assert.Equal(row.Confirmation?.Id.ToString("D"), entity["new_receiptguid"]);
        Assert.Equal(row.Generation, entity.GetAttributeValue<int>("new_generation"));
        Assert.Equal(row, F12ReservationProjection.Read(entity));
        if (state == "cleaning")
        {
            Assert.NotEqual(row.Generation, entity.GetAttributeValue<int>("new_confirmgeneration"));
            Assert.Equal(row.Confirmation!.Generation, entity.GetAttributeValue<int>("new_confirmgeneration"));
        }
    }

    /// <summary>服務模型使用未補零的正整數。驗證最小與最大版次可逆，拒絕別名、零與溢位值。</summary>
    [Theory]
    [InlineData("1", "0000000000000000001")]
    [InlineData("9223372036854775807", "9223372036854775807")]
    [InlineData("01", null)]
    [InlineData("0", null)]
    [InlineData("9223372036854775808", null)]
    public void OnlyCanonicalModelVersionsRoundTrip(string version, string? stored)
    {
        var row = Fixture("reserved");
        row = row with { Scope = row.Scope with { ApplicationVersion = version } };
        if (stored is null)
        {
            Assert.Throws<InvalidOperationException>(() => F12ReservationProjection.Write(row));
            return;
        }

        var entity = F12ReservationProjection.Write(row);
        Assert.Equal(stored, entity["new_applicationversion"]);
        entity.RowVersion = "42";
        Assert.Equal(row, F12ReservationProjection.Read(entity));
    }

    /// <summary>持久值須符合唯一格式。將正式識別改為短式或竄改欄位版次，讀回時必須拒絕整列。</summary>
    [Theory]
    [InlineData("new_reserveoperation", "12ab34cd12ab34cd12ab34cd12ab34cd")]
    [InlineData("new_accountguid", "12AB34CD-12AB-34CD-12AB-34CD12AB34CD")]
    [InlineData("new_applicationversion", "18")]
    [InlineData("new_applicationversion", "0000000000000000000")]
    [InlineData("new_accountversion", "22")]
    [InlineData("new_accountversion", "9223372036854775808")]
    [InlineData("new_accountversion", "000000000000000002x")]
    public void ReadbackRejectsNoncanonicalWireValues(string column, string value)
    {
        var entity = F12ReservationProjection.Write(Fixture("cleaning"));
        entity.RowVersion = "42";
        entity[column] = value;
        Assert.Throws<InvalidOperationException>(() => F12ReservationProjection.Read(entity));
    }

    /// <summary>建戶前只有真正的缺欄可代表尚未取得帳戶版本，禁止將十九位零解讀為空值。</summary>
    [Fact]
    public void PlannedAccountRejectsZeroVersion()
    {
        var entity = F12ReservationProjection.Write(Fixture("planned"));
        entity.RowVersion = "42";
        entity["new_accountversion"] = "0000000000000000000";
        Assert.Throws<InvalidOperationException>(() => F12ReservationProjection.Read(entity));
    }

    /// <summary>缺失的回執、錯版、錯資料型別或無效時鐘不得解碼成可用的保留。</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("cut-confirmation")]
    [InlineData("flag-type")]
    [InlineData("future-confirmation-generation")]
    [InlineData("wrong-time-kind")]
    [InlineData("noncanonical-code")]
    [InlineData("foreign-table")]
    public void ReadbackRejectsCorruptPersistentRow(string fault)
    {
        var entity = F12ReservationProjection.Write(Fixture("cleaning"));
        entity.RowVersion = "42";
        switch (fault)
        {
            case "version": entity.RowVersion = "changed"; break;
            case "cut-confirmation": entity.Attributes.Remove("new_receiptguid"); break;
            case "flag-type": entity["new_accounttestflag"] = true; break;
            case "future-confirmation-generation": entity["new_confirmgeneration"] = 200; break;
            case "wrong-time-kind": entity["new_lastutc"] = DateTime.SpecifyKind((DateTime)entity["new_lastutc"], DateTimeKind.Local); break;
            case "noncanonical-code": entity["new_code"] = "G001"; break;
            case "foreign-table": entity.LogicalName = "new_other"; break;
        }

        Assert.Throws<InvalidOperationException>(() => F12ReservationProjection.Read(entity));
    }

    /// <summary>壓力彩排授權必須由獨立持久用途值往返；把它改成一般彩排時，即使代碼仍在壓力區也要拒絕。</summary>
    [Fact]
    public void ReadbackPreservesExplicitStressAuthorizationAndRejectsPurposeDowngrade()
    {
        var row = Fixture("reserved") with
        {
            Scope = new F12Scope(Guid.NewGuid(), "18", "g050"),
            Authorization = new F12Authorization("goodshepherd20",
                new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), Guid.NewGuid(), Guid.NewGuid(),
                true, "g050") { IsStressRound = true },
        };

        var entity = F12ReservationProjection.Write(row);
        entity.RowVersion = "42";

        Assert.Equal(100000002, entity.GetAttributeValue<OptionSetValue>("new_purpose").Value);
        Assert.Equal(row, F12ReservationProjection.Read(entity));

        entity["new_purpose"] = new OptionSetValue(100000001);
        Assert.Throws<InvalidOperationException>(() => F12ReservationProjection.Read(entity));
    }

    /// <summary>建立合成狀態，確認與清理重播仍錨定原始操作及已提交世代。</summary>
    private static F12Reservation Fixture(string state)
    {
        var id = Guid.NewGuid();
        var scope = new F12Scope(Guid.NewGuid(), "18", "g001");
        var auth = new F12Authorization("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Guid.NewGuid(), Guid.NewGuid(), true, "g001");
        var utc = new DateTime(2026, 12, 6, 3, 0, 0, DateTimeKind.Utc);
        var row = new F12Reservation(id, auth, scope, Guid.NewGuid(), 2, utc, utc.AddMinutes(10));
        if (state == "reserved")
            return row;

        var create = Guid.NewGuid();
        var account = new F12Account(Guid.NewGuid(), scope.ApplicationId, scope.Code, "", false)
        {
            ApplicationTable = "new_tenantapplication",
            ReservationId = id,
            CreateOperation = create,
        };
        row = row with { Account = account, CreateOperation = create, Generation = 1 };
        if (state == "planned")
            return row;
        row = row with { Account = account with { Version = "21" }, State = F12State.Created };
        if (state == "created")
            return row;

        var flagged = row.Account! with { Version = "22", TestTenant = true };
        var receipt = new F12Confirmation(Guid.NewGuid(), scope, id, Guid.NewGuid(), 1, 2, utc.AddSeconds(1), flagged)
        {
            OrganizationId = auth.OrganizationId, Round = auth.Round,
        };
        row = row with
        {
            State = F12State.Confirmed, Generation = 2, LastUtc = receipt.Utc,
            Account = flagged, Confirmation = receipt,
        };
        if (state == "confirmed")
            return row;
        row = row with { State = F12State.Cleaning, Generation = 3, CleanupOperation = Guid.NewGuid(), CleanupRequestGeneration = 2 };
        return state == "retired" ? row with { State = F12State.Retired, Generation = 4, Confirmation = null } : row;
    }
}
