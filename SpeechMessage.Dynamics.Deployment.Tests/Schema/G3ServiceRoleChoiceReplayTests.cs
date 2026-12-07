/*
檔案整體說明
目的與定位：驗證 G3 職分類別只採用同輪行事曆取證的指定伺服器預設。
主要流程：以另行指定的歷史八值唯讀原件模擬兩種完整讀回組合，換入原計畫職分欄位、八個核定
繁中標籤及合成正式序號。透過正式發布守門的純值預期函式，比對父欄與名稱衍生欄全量。
使用邊界與維護：來源不含資料列、憑證或租約。所有純值複本只由該案例使用，唯讀證據把手在當案關閉。
測試注入缺少參照、整組交換、額外業務預設、父或子版本漂移、錯標籤、錯值、超範圍參照及未補值來源，
確認無法藉由兩種已知組合之間切換。重播只驗離線契約。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;
using Tuple = SpeechMessage.Dynamics.Deployment.Schema.G3EightChoiceColumnObservation.ServerTuple;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以原計畫及完整 SDK 純值證據檢查職分類別的精確讀回。</summary>
public sealed class G3ServiceRoleChoiceReplayTests
{
    private const string Entity = "new_servicerole";
    private const string Column = "new_category";
    private const string Calendar = "new_calendarevent";
    private const string CalendarColumn = "new_eventtype";
    private const string Collection = Entity + ".Attributes";
    private const string ParentId = "a7d18707-82e5-4e5f-bc29-cf814232c9c9";
    private const string ChildId = "00371893-2f2e-483c-9fef-9456d1c5e52a";
    private const string Parent = Collection + "[id:" + ParentId + "]";
    private const string Child = Collection + "[id:" + ChildId + "]";
    private const string Eighth = ".OptionSet.Options[option:100000007]";
    private const string Historic = "1.0";
    private const string Current = "1.0.0.0";

    /// <summary>輸入的整組行事曆參照精確決定職分欄位預設，其他功能值仍由職分原計畫推導。</summary>
    [G3EightChoiceColumnObservationTests.ChoiceArchiveTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replays_Exact_Calendar_Tuple_On_Service_Role(bool historic)
    {
        var (before, actual, addition) = Capture(historic);
        var expected = Expected(before, addition, actual);
        Assert.Empty(BaselineNodeReplayProbe.Compare(expected, actual, default));
        Assert.Equal(317, expected.Count(pair => pair.Key == Parent || pair.Key.StartsWith(Parent + ".", StringComparison.Ordinal)));
        Assert.Equal(80, expected.Count(pair => pair.Key == Child || pair.Key.StartsWith(Child + ".", StringComparison.Ordinal)));
        Assert.Equal(Text(historic ? Historic : Current), expected[Child + ".IntroducedVersion"]);
    }

    /// <summary>所有功能值與來源預設都需逐值吻合，完整交換另一個已知組合仍會被拒絕。</summary>
    [G3EightChoiceColumnObservationTests.ChoiceArchiveTheory]
    [InlineData("other-tuple")]
    [InlineData("child-version")]
    [InlineData("label")]
    [InlineData("value")]
    [InlineData("extra-node")]
    [InlineData("wrong-default")]
    [InlineData("missing-reference")]
    [InlineData("wrong-reference")]
    [InlineData("no-owner")]
    public void Rejects_Unsupported_Service_Role_Readback(string fault)
    {
        var (before, actual, addition) = Capture(historic: true);
        switch (fault)
        {
            case "other-tuple":
                actual[Parent + ".DefaultFormValue"] = new("null", null);
                actual[Parent + ".IntroducedVersion"] = actual[Child + ".IntroducedVersion"] = Text(Current);
                break;
            case "child-version": actual[Child + ".IntroducedVersion"] = Text(Current); break;
            case "label": actual[Parent + Eighth + ".Label.UserLocalizedLabel.Label"] = Text("漂移"); break;
            case "value": actual[Parent + Eighth + ".Value"] = new("System.Int32", 100000000); break;
            case "extra-node": actual[Parent + Eighth + ".Unexpected"] = Text("漂移"); break;
            case "wrong-default": actual[Parent + ".DefaultFormValue"] = new("System.Int32", 100000007); break;
            case "missing-reference": addition = addition with { G3EightChoiceReference = null }; break;
            case "wrong-reference": addition = addition with { G3EightChoiceReference = new(-1, Historic, Current, Current) }; break;
            case "no-owner":
                Assert.Throws<InvalidDataException>(() => NewPlannedComponentServerDefaults.Complete(addition,
                    addition.Values.ToDictionary(pair => Parent + pair.Key, pair => pair.Value, StringComparer.Ordinal),
                    Parent, default));
                return;
        }
        Assert.Throws<InvalidDataException>(() =>
        {
            var expected = Expected(before, addition, actual);
            if (BaselineNodeReplayProbe.Compare(expected, actual, default).Count != 0)
                throw new InvalidDataException("Verified projection differs.");
        });
    }

    /// <summary>正式投影以精確表、欄別取用參照，套用到其他欄或讀回另一個數量均在純值完成時拒絕。</summary>
    [G3EightChoiceColumnObservationTests.ChoiceArchiveTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rejects_Reference_On_An_Unapproved_Candidate(bool wrongCount)
    {
        var (_, actual, addition) = Capture(historic: false);
        var changed = new Dictionary<string, Scalar>(addition.Values, StringComparer.Ordinal);
        if (wrongCount) changed[".OptionSet.Options"] = new("Collection", 7);
        else changed[".LogicalName"] = changed[".SchemaName"] = Text("new_isactive");
        addition = addition with { Values = changed };
        Assert.Throws<InvalidDataException>(() => NewPlannedComponentServerDefaults.Complete(addition, actual, Parent, default));
    }

    /// <summary>用同一封存八值形狀建立獨立合成來源，切換到原計畫職分類別的名稱與標籤。</summary>
    private static (Snapshot Baseline, Dictionary<string, Scalar> Actual, UiMetadataPublicationGuard.NodeAddition Addition)
        Capture(bool historic)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var entity = definition.Entities.Single(row => row.LogicalName == Entity);
        var field = entity.Fields.Single(row => row.LogicalName == Column);
        var calendar = definition.Entities.Single(row => row.LogicalName == Calendar);
        const string calendarAttributes = Calendar + ".Attributes";
        const string calendarOld = calendarAttributes + "[id:844afda0-d72c-4746-8cae-91fed7a2c022]";
        const string roleOld = Collection + "[id:844afda0-d72c-4746-8cae-91fed7a2c022]";
        var calendarState = new SchemaEntityState(Guid.NewGuid(), Calendar, Calendar + "id", "new_name",
            "UserOwned", true, true, false, [], []);
        var tableSource = new G3SamplingContinuation.Source(new SchemaSnapshot { Entities = [calendarState] },
            new Snapshot(new Dictionary<string, Scalar>(StringComparer.Ordinal)
            {
                [Calendar] = Text("calendar-baseline"), [calendarAttributes] = new("Collection", 1),
                [calendarOld + ".ColumnNumber"] = new("System.Int32", 40)
            }));
        var observedCalendar = G3EightChoiceColumnObservationTests.BuildAfter(tableSource, calendar, new Guid(ParentId), new Guid(ChildId), historic);

        var before = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [Entity] = Text("role-baseline"), [Collection] = new("Collection", 1),
            [roleOld + ".LogicalName"] = Text("new_code"), [roleOld + ".ColumnNumber"] = new("System.Int32", 40)
        };
        var observed = new Dictionary<string, Scalar>(before, StringComparer.Ordinal) { [Collection] = new("Collection", 3) };
        const string calendarParent = calendarAttributes + "[id:" + ParentId + "]";
        const string calendarChild = calendarAttributes + "[id:" + ChildId + "]";
        foreach (var node in observedCalendar.Wire.Values)
        {
            if (node.Key == calendarParent || node.Key.StartsWith(calendarParent + ".", StringComparison.Ordinal))
                observed.Add(Parent + node.Key[calendarParent.Length..], node.Value);
            if (node.Key == calendarChild || node.Key.StartsWith(calendarChild + ".", StringComparison.Ordinal))
                observed.Add(Child + node.Key[calendarChild.Length..], node.Value);
        }
        observed[Parent + ".EntityLogicalName"] = observed[Child + ".EntityLogicalName"] = Text(Entity);
        observed[Parent + ".LogicalName"] = observed[Parent + ".SchemaName"] = observed[Child + ".AttributeOf"] = Text(Column);
        observed[Parent + ".OptionSet.Name"] = Text(Entity + "_" + Column);
        observed[Child + ".LogicalName"] = Text(Column + "name");
        observed[Child + ".SchemaName"] = Text(Column + "Name");
        Rebind(".DisplayName", field.DisplayName);
        Rebind(".OptionSet.DisplayName", field.DisplayName);
        foreach (var option in field.Options)
            Rebind(".OptionSet.Options[option:" + option.Value.ToString(CultureInfo.InvariantCulture) + "].Label", option.Label);

        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        delta.Add(delta.CaptureAttribute(Entity, SchemaDeploymentEngine.Attribute(field, entity.Audit, 1028), default), new Guid(ParentId));
        return (new Snapshot(before), observed, delta.Additions.Single() with
        {
            IsG3WireReference = true,
            G3EightChoiceReference = historic ? new Tuple(-1, Historic, Current, Historic) : new Tuple(null, Current, Current, Current)
        });

        void Rebind(string path, string label) =>
            observed[Parent + path + ".LocalizedLabels[lcid:1028].Label"] =
                observed[Parent + path + ".UserLocalizedLabel.Label"] = Text(label);
    }

    /// <summary>沿用正式全量增量護欄，保留被呼叫方法的精確錯誤型別，沒有 SDK 寫入。</summary>
    private static IReadOnlyDictionary<string, Scalar> Expected(Snapshot baseline, UiMetadataPublicationGuard.NodeAddition addition,
        Dictionary<string, Scalar> actual)
    {
        var method = typeof(UiMetadataPublicationGuard).GetMethod("WithAdditions", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("The publication replay entry point is missing.");
        try
        {
            IReadOnlyList<UiMetadataPublicationGuard.NodeAddition> additions = [addition];
            return (IReadOnlyDictionary<string, Scalar>)method.Invoke(null, [baseline, additions, actual, true, CancellationToken.None])!;
        }
        catch (TargetInvocationException failure) when (failure.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(failure.InnerException).Throw();
            throw;
        }
    }

    /// <summary>區分 SDK 的明確字串、空文字及 null 節點。</summary>
    private static Scalar Text(string value) => new("System.String", value);
}
