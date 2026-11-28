/*
檔案整體說明
目的與定位：FS construction 首次apply的891節點失敗重播；固定fixture來自完整原baseline
與兩來源相同的唯讀報告。為避免把原始大型metadata證據放進repo，fixture只保留本案
八個新欄、一個新鍵、三個衍生欄、原集合計數與舊節點哨兵；不宣稱含完整67,291節點。
主要流程：忠實還原原CLR純值與正式元件ID，將原寫前候選交給真正WithAdditions與Equal。
修正前必須在同一InvalidDataException特徵失敗，修正後891差異全部精確消失。
故障注入：舊節點異動／遺失、未知欄或屬性、錯AttributeOf／名稱／功能值、錯集合計數、
舊元件冒稱新增與取消，均必須拒絕。不能將actual整包作為expected或忽略新子樹。
資源與隔離：每案using釋放JsonDocument，字典與候選皆操作區域且沒有SDK、秘密、
連線、timer或背景Task；反射只呼叫既有純函式並保留原例外。離線結果不是實機成功。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Ui;

/// <summary>以真實精簡fixture保護新增元件補值邊界，完整原baseline仍由repo外證據保管。</summary>
public sealed class NewComponentNormalizationTests
{
    /// <summary>真891差異必須經正式預期增量與Equal通過，任何遺留差異都不能被當成成功。</summary>
    [Fact]
    public void PlannedNewComponents_Real891NodeFixture_MatchesExactExpected()
    {
        var (baseline, additions, actual) = ReadFixture();
        var expected = Compute(baseline, additions, actual, default);
        Equal(expected, actual);
        Assert.Empty(BaselineNodeReplayProbe.Compare(expected, actual, default));
    }

    /// <summary>精確白名單不能吞掉既有節點漂移、未知元件、錯身分、錯功能值或錯衍生父欄。</summary>
    /// <param name="fault">本案唯一故障；其餘fixture保持真實有效，確保拒絕由該故障造成。</param>
    [Theory]
    [InlineData("old-change")]
    [InlineData("old-remove")]
    [InlineData("unknown-property")]
    [InlineData("unknown-component")]
    [InlineData("wrong-parent")]
    [InlineData("unknown-derived-name")]
    [InlineData("count")]
    [InlineData("capture-old")]
    [InlineData("new-label")]
    [InlineData("new-type")]
    [InlineData("new-target")]
    [InlineData("new-option")]
    [InlineData("empty-formal-id")]
    [InlineData("derived-column")]
    [InlineData("derived-time")]
    [InlineData("derived-type")]
    [InlineData("derived-id")]
    public void UnplannedOrChangedNode_FailsClosed(string fault)
    {
        var (baseline, additions, actual) = ReadFixture();
        var attribute = additions.First(item => item.Collection == "Attributes");
        var root = Root(attribute);
        var derived = actual.Single(pair => pair.Key.EndsWith("].LogicalName", StringComparison.Ordinal)
            && pair.Value.Value is string name && name == "new_istenantname").Key[..^12];
        switch (fault)
        {
            case "old-change": actual["account.Description"] = new("System.String", "unplanned"); break;
            case "old-remove": _ = actual.Remove("account.Description"); break;
            case "unknown-property": actual[root + ".UnplannedProperty"] = new("System.Boolean", true); break;
            case "unknown-component": actual["account.Attributes[id:80000000-0000-0000-0000-000000000001]"] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.AttributeMetadata"); break;
            case "wrong-parent": actual[derived + ".AttributeOf"] = new("System.String", "name"); break;
            case "unknown-derived-name": actual[derived + ".LogicalName"] = new("System.String", "new_othername"); break;
            case "count": actual["account.Attributes"] = new("Collection", (int)actual["account.Attributes"].Value! + 1); break;
            case "capture-old":
                var old = new Dictionary<string, UiMetadataPublicationGuard.Scalar>(baseline.Values, StringComparer.Ordinal) { [root] = actual[root] };
                baseline = new(old); break;
            case "new-label":
                actual[root + ".DisplayName.LocalizedLabels[lcid:1028].Label"] = new("System.String", "unplanned"); break;
            case "new-type": actual[root + ".AttributeType"] = new("Microsoft.Xrm.Sdk.Metadata.AttributeTypeCode", 14L); break;
            case "new-target":
                var lookup = additions.Single(item => item.Values.TryGetValue(".LogicalName", out var value) && value.Value is "new_channelslot");
                actual[Root(lookup) + ".Targets[text:new_channelslot]"] = new("System.String", "account"); break;
            case "new-option":
                actual[root + ".OptionSet.Options[option:100000001].Label.LocalizedLabels[lcid:1028].Label"] = new("System.String", "unplanned"); break;
            case "empty-formal-id": actual[root + ".MetadataId"] = new("System.Guid", Guid.Empty); break;
            case "derived-column": actual[derived + ".ColumnNumber"] = new("System.Int32", 11000); break;
            case "derived-time": actual[derived + ".CreatedOn"] = new("DateTime", 0L); break;
            case "derived-type": actual[derived + ".AttributeType"] = new("Microsoft.Xrm.Sdk.Metadata.AttributeTypeCode", 14L); break;
            case "derived-id": actual[derived + ".MetadataId"] = new("System.Guid", Guid.Empty); break;
            default: throw new InvalidOperationException("Unknown synthetic fault.");
        }
        _ = Assert.Throws<InvalidDataException>(() => Equal(Compute(baseline, additions, actual, default), actual));
    }

    /// <summary>已取消操作不能產出部分預期或註冊延後工作，且不修改任何fixture字典。</summary>
    [Fact]
    public void Cancelled_ReplayPublishesNoCandidate()
    {
        var (baseline, additions, actual) = ReadFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        _ = Assert.Throws<OperationCanceledException>(() => Compute(baseline, additions, actual, cancellation.Token));
    }

    /// <summary>獨立隔離250衍生節點規則：父欄視為已驗證輸入，補值必須精確且不修改來源。</summary>
    [Fact]
    public void DerivedOnly_Real250Nodes_MatchesAndLeavesSourceDetached()
    {
        var (baseline, additions, actual) = ReadFixture();
        var before = actual.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        var roots = actual.Where(pair => pair.Key.EndsWith("].AttributeOf", StringComparison.Ordinal)
            && pair.Value.Value is string parent && parent is "new_istenant" or "new_istesttenant" or "new_channelslot")
            .Select(pair => pair.Key[..^12]).ToArray();
        Assert.Equal(3, roots.Length);
        // 本案只驗衍生補值器；顯式父欄的獨立驗證由完整891案例與另一補值器測試保護。
        var expected = actual.Where(pair => !roots.Any(root => pair.Key == root || pair.Key.StartsWith(root + ".", StringComparison.Ordinal)))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        Assert.Equal(250, actual.Count - expected.Count);
        expected["account.Attributes"] = new("Collection", (int)actual["account.Attributes"].Value! - 3);
        NewDerivedAttributeDefaults.Add(baseline, additions, expected, actual, true, default);
        Equal(expected, actual);
        Assert.Equal(before, actual.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }

    /// <summary>兩來源各自符合新元件型別規則仍不足；輔助收據不同必須視為未審漂移。</summary>
    /// <param name="fault">只變動技術收據或衍生正式根，其餘資料保持不變。</param>
    [Theory]
    [InlineData("label-id")]
    [InlineData("time")]
    [InlineData("column")]
    [InlineData("derived-root")]
    [InlineData("key-job")]
    public void SharedNewReceipts_DifferentSources_Refused(string fault)
    {
        var (_, additions, actual) = ReadFixture();
        var unpublished = new Dictionary<string, UiMetadataPublicationGuard.Scalar>(actual, StringComparer.Ordinal);
        var root = Root(additions.First(item => item.Collection == "Attributes"));
        var alternate = new Guid("90000000-0000-0000-0000-000000000001");
        if (fault == "label-id")
        {
            unpublished[root + ".DisplayName.LocalizedLabels[lcid:1028].MetadataId"] = new("System.Guid", alternate);
            unpublished[root + ".DisplayName.UserLocalizedLabel.MetadataId"] = new("System.Guid", alternate);
        }
        else if (fault == "time") unpublished[root + ".CreatedOn"] = new("DateTime", (long)actual[root + ".CreatedOn"].Value! + 1);
        else if (fault == "column") unpublished[root + ".ColumnNumber"] = new("System.Int32", (int)actual[root + ".ColumnNumber"].Value! + 1);
        else if (fault == "key-job") unpublished[Root(additions.Single(item => item.IsKey)) + ".AsyncJob.Id"] = new("System.Guid", alternate);
        else
        {
            var child = actual.Single(pair => pair.Key.EndsWith("].LogicalName", StringComparison.Ordinal)
                && pair.Value.Value is "new_istenantname").Key[..^12];
            foreach (var key in unpublished.Keys.Where(key => key == child || key.StartsWith(child + ".", StringComparison.Ordinal)).ToArray())
            {
                var value = unpublished[key];
                _ = unpublished.Remove(key);
                unpublished["account.Attributes[id:" + alternate.ToString("D") + "]" + key[child.Length..]] = value;
            }
        }
        _ = Assert.Throws<InvalidDataException>(() => Invoke("EqualSharedValues", [actual, unpublished, additions, CancellationToken.None]));
    }

    /// <summary>既有非同步新鍵狀態轉換保留，但不能由此豁免同鍵其他成員或任何舊鍵。</summary>
    [Fact]
    public void SharedNewReceipts_OnlyKnownKeyStatusMayProgress()
    {
        var (_, additions, actual) = ReadFixture();
        var unpublished = new Dictionary<string, UiMetadataPublicationGuard.Scalar>(actual, StringComparer.Ordinal);
        unpublished[Root(additions.Single(item => item.IsKey)) + ".EntityKeyIndexStatus"] =
            new("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 1L);
        _ = Invoke("EqualSharedValues", [actual, unpublished, additions, CancellationToken.None]);
    }

    /// <summary>完整讀取固定fixture後立即脫離JsonDocument，保留純值實際型別與正式ID。</summary>
    /// <returns>本案獨占且可供故障注入的字典與原候選，沒有文件或SDK參照。</returns>
    private static (UiMetadataPublicationGuard.Snapshot Baseline,
        IReadOnlyList<UiMetadataPublicationGuard.NodeAddition> Additions,
        Dictionary<string, UiMetadataPublicationGuard.Scalar> Actual) ReadFixture()
    {
        var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "SpeechMessage.Dynamics.Deployment.Tests",
            "Fixtures", "fs-new-components-normalization.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var fixture = document.RootElement;
        Assert.Equal(67291, fixture.GetProperty("originalBaselineNodes").GetInt32());
        Assert.False(fixture.GetProperty("containsFullOriginalBaseline").GetBoolean());
        Assert.Equal(891, fixture.GetProperty("differenceCount").GetInt32());
        Assert.Equal("de6001a94b4aa211f22865bf87bf051f54e7c6148292d56267ff187f77ac663d",
            fixture.GetProperty("sourceDifferenceSha256").GetString());
        Assert.Equal("b77bbb161bbd6a93e0eb53c3b9d9176a7140f01adcc0f6b6f3ac02a2c43d863a",
            fixture.GetProperty("originalBaselineSha256").GetString());
        var additions = fixture.GetProperty("additions").EnumerateArray().Select(item =>
            new UiMetadataPublicationGuard.NodeAddition(item.GetProperty("entity").GetString()!,
                item.GetProperty("collection").GetString()!, item.GetProperty("identity").GetString()!,
                RestoreCandidate(item.GetProperty("values")),
                item.GetProperty("maximum").GetInt32(), item.GetProperty("isKey").GetBoolean())).ToArray();
        Assert.Equal(9, additions.Length);
        return (new(BaselineNodeReplayProbe.RestoreScalars(fixture.GetProperty("baseline"))), additions,
            new(BaselineNodeReplayProbe.RestoreScalars(fixture.GetProperty("actual")), StringComparer.Ordinal));
    }

    /// <summary>正式ID組成的原子樹路徑，不能以名稱或fixture的順序代替元件身分。</summary>
    private static string Root(UiMetadataPublicationGuard.NodeAddition addition) =>
        addition.Entity + "." + addition.Collection + "[" + addition.Identity + "]";

    /// <summary>相對候選的空根先加固定前綴，以沿用完整純值還原器的非空路徑契約；返回前移除前綴。</summary>
    private static Dictionary<string, UiMetadataPublicationGuard.Scalar> RestoreCandidate(JsonElement values)
    {
        var prefixed = values.EnumerateObject().ToDictionary(item => "candidate" + item.Name, item => item.Value, StringComparer.Ordinal);
        using var document = JsonSerializer.SerializeToDocument(prefixed);
        return BaselineNodeReplayProbe.RestoreScalars(document.RootElement)
            .ToDictionary(pair => pair.Key[9..], pair => pair.Value, StringComparer.Ordinal);
    }

    /// <summary>呼叫正式預期增量；只解開反射包裝，原例外與取消語意完整保留。</summary>
    private static Dictionary<string, UiMetadataPublicationGuard.Scalar> Compute(UiMetadataPublicationGuard.Snapshot baseline,
        IReadOnlyList<UiMetadataPublicationGuard.NodeAddition> additions,
        Dictionary<string, UiMetadataPublicationGuard.Scalar> actual, CancellationToken ct) =>
        (Dictionary<string, UiMetadataPublicationGuard.Scalar>)Invoke("WithAdditions", [baseline, additions, actual, true, ct]);

    /// <summary>使用正式完整Equal判定，不以fixture自身的列數或來源相等取代護欄。</summary>
    private static void Equal(IReadOnlyDictionary<string, UiMetadataPublicationGuard.Scalar> expected,
        Dictionary<string, UiMetadataPublicationGuard.Scalar> actual) => _ = Invoke("Equal", [expected, actual, CancellationToken.None]);

    /// <summary>封閉的兩個純函式反射入口，void正常返回與受控例外均保持原本意義。</summary>
    private static object Invoke(string method, object[] arguments)
    {
        var target = typeof(UiMetadataPublicationGuard).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("Guard contract missing.");
        try { return target.Invoke(null, arguments) ?? new object(); }
        catch (TargetInvocationException failure) when (failure.InnerException is not null)
        { ExceptionDispatchInfo.Capture(failure.InnerException).Throw(); throw; }
    }
}
