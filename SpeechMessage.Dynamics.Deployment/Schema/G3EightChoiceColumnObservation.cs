/*
檔案整體說明
目的與定位：驗證 G3 唯一核定行事曆八值欄的新建取證。它為後續離線重播保留觀察值，沒有發布或一般套用授權。
主要流程：由呼叫端提供本輪建表和建欄正式回應及三份完整 SDK 純值。舊節點逐一比對，新父欄和名稱衍生欄
必須在兩來源以相同正式身分完整出現。保留原始表單預設、三個版本值及父子純值，供證據封存。
驗證範圍：只接同次建表後、建欄前的純值基準。以核定選項及繁中標籤和現行局部選項／衍生欄補值器
核對完整樹。觀察的預設值必須符合已知的完整組合。比較副本的變換不反寫來源或商品設定。
信任邊界與生命週期：外層以固定測試組織及基礎語言重算計畫，在同一組織鎖中取得並獨立保存三份來源。
本檔借用最多三份各 50 萬節點、64 MiB 已投影純值，只建立兩個欄及各小型比較副本，沒有 SDK、憑證、
連線、檔案、共享可變狀態或背景工作。取消、範圍外節點及任何不一致均立即拒絕，沒有部分輸出。
驗證方式：使用封存八值形狀與已知組合重播，注入標籤、序號、身分、來源和舊節點漂移。離線通過只證明比對。
*/
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>讀回驗證固定行事曆新欄，結果只可供保全與離線重播。</summary>
internal static class G3EightChoiceColumnObservation
{
    /// <summary>兩來源完整相同的原始預設。版本的位元值不做 Version 解析或重寫。</summary>
    internal sealed record ServerTuple(int? DefaultFormValue, string AttributeIntroducedVersion,
        string OptionSetIntroducedVersion, string DerivedIntroducedVersion);

    /// <summary>同次正式欄與衍生欄身分、未變換的 SDK 純值及原始已核定的完整寫前請求。</summary>
    internal sealed record Evidence(Guid AttributeId, Guid DerivedAttributeId, ServerTuple Tuple,
        IReadOnlyDictionary<string, Scalar> RequestedAttribute,
        IReadOnlyDictionary<string, Scalar> PublishedAttribute, IReadOnlyDictionary<string, Scalar> WorkingAttribute,
        IReadOnlyDictionary<string, Scalar> PublishedDerived, IReadOnlyDictionary<string, Scalar> WorkingDerived);

    /// <summary>只有此表的原核定建立回應能被用來辨識新增欄位。</summary>
    internal const string Table = "new_calendarevent";

    /// <summary>固定八值取證欄，其他同名欄也不可透過本入口取證。</summary>
    internal const string Column = "new_eventtype";

    private const string Attributes = Table + ".Attributes";
    private const string AttributeRootPrefix = Attributes + "[id:";
    private const string Options = ".OptionSet.Options";
    private const string OptionPrefix = Options + "[option:";
    private const int BaseLanguage = 1028;
    private const int FirstOption = 100000000;
    private const int OptionCount = 8;
    private const int WindowSize = 4;
    private const int ParentNodes = 317;
    private const int DerivedNodes = 80;
    private const int MaximumSnapshotNodes = 500_000;
    private const long MaximumSnapshotBytes = 64L * 1024 * 1024;
    private const string ContemporaryVersion = "1.0.0.0";
    private const string HistoricVersion = "1.0";

    /// <summary>
    /// 逐項比對兩來源與建表後原基準，只有新選項與其名稱衍生欄可以新增。
    /// 呼叫端先重驗固定組織及原計畫，表與欄身分必須來自同輪 SDK 正式回應。
    /// </summary>
    internal static Evidence Compare(SchemaEntity entity, SchemaField field, Guid entityId, Guid primaryAttributeId,
        Guid attributeId, Snapshot beforeColumn, Snapshot published, Snapshot working, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entity is not { LogicalName: Table, IsNew: true, PrimaryName: "new_name", OwnershipType: "UserOwned", Audit: true } ||
            field is not { LogicalName: Column, Type: "choice", Phase: G3ProductPhase.Number, Secured: false, Required: false, Options.Count: OptionCount } ||
            !entity.Fields.Contains(field) || attributeId == Guid.Empty || attributeId == entityId || attributeId == primaryAttributeId)
            throw Invalid();
        for (var index = 0; index < OptionCount; index++)
            if (field.Options[index] is not { } option || option.Value != FirstOption + index || string.IsNullOrWhiteSpace(option.Label))
                throw Invalid();
        if (!WithinBudget(beforeColumn) || !WithinBudget(published) || !WithinBudget(working))
            throw Invalid();
        UiMetadataPublicationGuard.RequireCreatedTable(beforeColumn, entity, entityId, primaryAttributeId);

        var root = Root(attributeId);
        var (parent, derived, derivedRoot, priorColumn) = ReadAdditions(beforeColumn, published, working, root, ct);
        var derivedId = Read<Guid>(derived, ".MetadataId", typeof(Guid).FullName!);
        if (derivedId == Guid.Empty || derivedId == entityId || derivedId == primaryAttributeId ||
            derivedId == attributeId || derivedRoot != Root(derivedId))
            throw Invalid();
        var optionSetId = Read<Guid>(parent, ".OptionSet.MetadataId", typeof(Guid).FullName!);
        if (optionSetId == Guid.Empty || optionSetId == entityId || optionSetId == primaryAttributeId ||
            optionSetId == attributeId || optionSetId == derivedId)
            throw Invalid();

        var tuple = ReadTuple(parent, derived);
        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        var candidate = SchemaDeploymentEngine.Attribute(field, entity.Audit, BaseLanguage);
        delta.Add(delta.CaptureAttribute(Table, candidate, ct), attributeId);
        var addition = delta.Additions.Single() with { IsG3WireReference = true, PriorColumnMaximum = priorColumn };

        // 以不連到部署的純值副本重播兩個四值區段。兩段都保留選項組與所有非選項成員，
        // 所有八個原始值，以及其原值域路徑，都在轉移到補值器固定序號之前驗證。
        if (Read<int>(parent, Options, "Collection") != OptionCount || Read<int>(addition.Values, Options, "Collection") != OptionCount)
            throw Invalid();
        CheckParentWindow(addition, parent, root, offset: 0, ct);
        CheckParentWindow(addition, parent, root, offset: WindowSize, ct);
        CheckDerived(beforeColumn, addition, parent, derived, root, derivedRoot, ct);

        // 兩來源全部逐值相等後可共享此不可變結果。原始欄樹保留原始 tuple，不保留比較副本。
        var observedParent = new ReadOnlyDictionary<string, Scalar>(parent);
        var observedChild = new ReadOnlyDictionary<string, Scalar>(derived);
        ct.ThrowIfCancellationRequested();
        return new(attributeId, derivedId, tuple, addition.Values, observedParent, observedParent, observedChild, observedChild);
    }

    /// <summary>依既有 SDK 投影限制拒絕超出取證範圍的快照，不另行複製整份來源。</summary>
    private static bool WithinBudget(Snapshot source) =>
        source.Values.Count is >= 1 and <= MaximumSnapshotNodes && source.CapturedBytes is >= 0 and <= MaximumSnapshotBytes;

    /// <summary>
    /// 先驗舊節點、欄集合增量和原最高欄序。只保留兩棵新樹，雙來源所有值及正式鍵必須完全相同。
    /// 格式、範圍、少節點及多一個根都遭拒絕。不依名稱採認本次 SDK 回應以外的父欄。
    /// </summary>
    private static (Dictionary<string, Scalar> Parent, Dictionary<string, Scalar> Derived, string DerivedRoot, int PriorColumn)
        ReadAdditions(Snapshot baseline, Snapshot published, Snapshot working, string root, CancellationToken ct)
    {
        var before = baseline.Values;
        var expectedCount = Read<int>(before, Attributes, "Collection");
        if (expectedCount is < 1 or > 2046 || before.ContainsKey(root) ||
            working.Values.Count != before.Count + ParentNodes + DerivedNodes ||
            published.Values.Count != working.Values.Count)
            throw Invalid();

        var priorColumn = 0;
        var newCount = new Scalar("Collection", expectedCount + 2);
        foreach (var pair in before)
        {
            ct.ThrowIfCancellationRequested();
            if (!working.Values.TryGetValue(pair.Key, out var observed) ||
                observed != (pair.Key == Attributes ? newCount : pair.Value))
                throw Invalid();

            if (pair.Key.StartsWith(AttributeRootPrefix, StringComparison.Ordinal) &&
                pair.Key.EndsWith("].ColumnNumber", StringComparison.Ordinal) &&
                pair.Value is { Type: "System.Int32", Value: int column } && column > priorColumn)
                priorColumn = column;
        }
        if (priorColumn is <= 0 or > int.MaxValue - 2)
            throw Invalid();

        var parent = new Dictionary<string, Scalar>(ParentNodes, StringComparer.Ordinal);
        var derived = new Dictionary<string, Scalar>(DerivedNodes, StringComparer.Ordinal);
        string? derivedRoot = null;
        foreach (var pair in working.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (!published.Values.TryGetValue(pair.Key, out var other) || other != pair.Value)
                throw Invalid();
            if (before.ContainsKey(pair.Key))
                continue;

            var addedRoot = AttributeRoot(pair.Key);
            var (tree, limit) = addedRoot == root ? (parent, ParentNodes) : (derived, DerivedNodes);
            if (addedRoot != root)
            {
                derivedRoot ??= addedRoot;
                if (derivedRoot != addedRoot || before.ContainsKey(addedRoot))
                    throw Invalid();
            }

            if (tree.Count == limit || !tree.TryAdd(pair.Key[addedRoot.Length..], pair.Value))
                throw Invalid();
        }
        if (derivedRoot is null || parent.Count != ParentNodes || derived.Count != DerivedNodes ||
            Read<int>(parent, ".ColumnNumber", typeof(int).FullName!) != priorColumn + 1)
            throw Invalid();
        return (parent, derived, derivedRoot, priorColumn);
    }

    /// <summary>驗證新增純值鍵確實在本表屬性正式根內，子路徑必須直接接在根分隔字元後。</summary>
    private static string AttributeRoot(string path)
    {
        const int idLength = 36;
        var close = AttributeRootPrefix.Length + idLength;
        if (!path.StartsWith(AttributeRootPrefix, StringComparison.Ordinal) ||
            path.Length <= close || path[close] != ']' || path.Length > close + 1 && path[close + 1] != '.')
            throw Invalid();
        return path[..(close + 1)];
    }

    /// <summary>
    /// 只接受已觀察到的完整組合。新版七值參照的空預設與四段版本，或原八值參照的 -1 及兩段父子版本。
    /// 局部選項組在兩種來源皆使用四段版本。未記錄的組合交由外層保留原證據並停止。
    /// </summary>
    private static ServerTuple ReadTuple(Dictionary<string, Scalar> parent, Dictionary<string, Scalar> derived)
    {
        // 明確檢查應存在的 null 節點，避免與不存在的欄位混淆。
        if (!parent.TryGetValue(".DefaultFormValue", out var value))
            throw Invalid();
        var version = Read<string>(parent, ".IntroducedVersion", typeof(string).FullName!);
        var optionVersion = Read<string>(parent, ".OptionSet.IntroducedVersion", typeof(string).FullName!);
        var derivedVersion = Read<string>(derived, ".IntroducedVersion", typeof(string).FullName!);
        return (value, version, optionVersion, derivedVersion) switch
        {
            ({ Type: "null", Value: null }, ContemporaryVersion, ContemporaryVersion, ContemporaryVersion) =>
                new(null, version, optionVersion, derivedVersion),
            ({ Type: "System.Int32", Value: -1 }, HistoricVersion, ContemporaryVersion, HistoricVersion) =>
                new(-1, version, optionVersion, derivedVersion),
            _ => throw Invalid()
        };
    }

    /// <summary>使用原 SDK 寫前投影完成一個四值區段，並與比較副本逐節點精確比對。</summary>
    private static void CheckParentWindow(UiMetadataPublicationGuard.NodeAddition addition, Dictionary<string, Scalar> parent,
        string root, int offset, CancellationToken ct)
    {
        var candidate = Window(addition.Values, offset, ct);
        var observed = Window(parent, offset, ct);
        // 已驗明整組原始值才可讓共同補值器在固定新建形狀上比較。對外留存原樹。
        observed[".DefaultFormValue"] = new("null", null);
        observed[".IntroducedVersion"] = Text(ContemporaryVersion);
        var rooted = new Dictionary<string, Scalar>(observed.Count, StringComparer.Ordinal);
        foreach (var pair in observed)
            rooted.Add(root + pair.Key, pair.Value);
        var expected = NewPlannedComponentServerDefaults.Complete(addition with { Values = candidate }, rooted, root, ct);
        if (expected.Count != observed.Count)
            throw Invalid();
        foreach (var pair in expected)
        {
            ct.ThrowIfCancellationRequested();
            if (!observed.TryGetValue(pair.Key, out var value) || value != pair.Value)
                throw Invalid();
        }
    }

    /// <summary>
    /// 依節點路徑的正式數值選出固定四項。原值必須先等於路徑識別才可轉移區段的序號。
    /// 除已逐筆驗證的另一區段與集合計數，其他節點全部保留以讓完整比對拒絕未知成員。
    /// </summary>
    private static Dictionary<string, Scalar> Window(IReadOnlyDictionary<string, Scalar> source, int offset, CancellationToken ct)
    {
        const int digits = 9;
        var end = OptionPrefix.Length + digits;
        var values = new Dictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var pair in source)
        {
            ct.ThrowIfCancellationRequested();
            if (!pair.Key.StartsWith(OptionPrefix, StringComparison.Ordinal))
            {
                values.Add(pair.Key, pair.Key == Options ? new("Collection", WindowSize) : pair.Value);
                continue;
            }

            if (pair.Key.Length <= end || pair.Key[end] != ']' ||
                pair.Key.Length > end + 1 && pair.Key[end + 1] != '.' ||
                !int.TryParse(pair.Key.AsSpan(OptionPrefix.Length, digits), NumberStyles.None, CultureInfo.InvariantCulture, out var option) ||
                option is < FirstOption or >= FirstOption + OptionCount)
                throw Invalid();
            var suffix = pair.Key[(end + 1)..];
            if (suffix == ".Value" && pair.Value != new Scalar(typeof(int).FullName!, option))
                throw Invalid();
            var slot = option - FirstOption - offset;
            if (slot is < 0 or >= WindowSize)
                continue;
            var ordinal = FirstOption + slot;
            values.Add(OptionPrefix + ordinal.ToString(CultureInfo.InvariantCulture) + "]" + suffix,
                suffix == ".Value" ? new(typeof(int).FullName!, ordinal) : pair.Value);
        }
        return values;
    }

    /// <summary>
    /// 重用正式衍生欄規則核對完整 80 節點、欄序及時間。未知節點或另一個衍生身分不能加入預期。
    /// 只為已確認的舊版本 tuple 在操作區域比較副本改寫版本。
    /// </summary>
    private static void CheckDerived(Snapshot baseline, UiMetadataPublicationGuard.NodeAddition addition,
        Dictionary<string, Scalar> parent, Dictionary<string, Scalar> derived, string root, string derivedRoot, CancellationToken ct)
    {
        var expected = new Dictionary<string, Scalar>(ParentNodes + DerivedNodes + 1, StringComparer.Ordinal);
        foreach (var pair in parent)
            expected.Add(root + pair.Key, pair.Value);
        var beforeCount = Read<int>(baseline.Values, Attributes, "Collection");
        expected.Add(Attributes, new("Collection", beforeCount + 1));
        var observed = new Dictionary<string, Scalar>(DerivedNodes, StringComparer.Ordinal);
        foreach (var pair in derived)
            observed.Add(derivedRoot + pair.Key, pair.Key == ".IntroducedVersion" ? Text(ContemporaryVersion) : pair.Value);

        NewDerivedAttributeDefaults.Add(baseline, [addition], expected, observed, requireAll: true, ct);
        if (expected.Count != ParentNodes + DerivedNodes + 1 || expected[Attributes] != new Scalar("Collection", beforeCount + 2))
            throw Invalid();
        foreach (var pair in observed)
        {
            ct.ThrowIfCancellationRequested();
            if (!expected.TryGetValue(pair.Key, out var value) || value != pair.Value)
                throw Invalid();
        }
    }

    /// <summary>以小寫正式 GUID 表示本表欄位根，拒絕同名回推的替代身分。</summary>
    private static string Root(Guid id) => AttributeRootPrefix + id.ToString("D") + "]";

    /// <summary>型別標記及 CLR 值均必須精確，保留 null、字串及序號的區別。</summary>
    private static T Read<T>(IReadOnlyDictionary<string, Scalar> values, string path, string type) =>
        values.TryGetValue(path, out var scalar) && scalar.Type == type && scalar.Value is T value ? value : throw Invalid();

    /// <summary>固定 SDK 的純字串型別，區分空文字與 null 節點。</summary>
    private static Scalar Text(string value) => new(typeof(string).FullName!, value);

    /// <summary>只回固定拒絕訊息，原始欄位值與身分由呼叫端的受限證據檔保全。</summary>
    private static InvalidDataException Invalid() => new("G3 eight-choice observation does not match the bounded scope.");
}
