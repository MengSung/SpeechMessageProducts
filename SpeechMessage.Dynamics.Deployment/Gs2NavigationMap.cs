/*
檔案整體說明
目的與定位：好牧人測試導覽部署的純 XML 組裝與比對。以核定清冊指紋及固定目錄綁定圖檔，隔離任意路徑和外來 XML。
主要功能與流程：每個實體只出現一次，按清冊順序生成區域、群組和原生入口，只在根元素結尾插入，既有標籤和捷徑原樣保留。
使用邊界與維護：拒絕實體與 ID 衝突、部分部署、未知區域及外部實體。讀檔上限固定，所有串流由當次呼叫釋放。
不保有身份、連線或跨命令共用文件。組合測試核對首次、重跑與衝突路徑，實際授權仍由 D365 安全性角色負責。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>將已審核資料轉成傳統 Web 導覽，固定入口直接指向實體，沒有自訂網址或前端權限繞道。</summary>
internal static partial class Gs2Navigation
{
    private const string Manifest = "7B9F3E22D65B851FBB6CFE963529E3D49AA696E05DE3E54928A8BAAF6E7015AF";
    private const string AreaPrefix = "new_/navigation/";
    private const string IconPrefix = "new_/icons/";

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static byte[] ReadAsset(string path, int limit)
    {
        Schema.SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 1 || stream.Length > limit) throw new InvalidDataException();
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return data;
    }

    /// <summary>只解析版本庫固定清冊。新舊工作樹的換行方式可不同，審核指紋一律以 CRLF 計算。</summary>
    internal static XElement Load()
    {
        var raw = ReadAsset(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "registration", "gs2-navigation.xml"), 65536);
        var xml = new UTF8Encoding(false, true).GetString(raw).ReplaceLineEndings("\r\n");
        if (Hash(xml) != Manifest) throw new InvalidDataException();
        return Parse(xml);
    }

    private static string Value(XElement node, string key) => (string?)node.Attribute(key) ?? throw new InvalidDataException();
    private static string ImageName(XElement area) => "gs2_" + Value(area, "id") + ".png";

    private static XElement Titles(XElement node) =>
        new("Titles", new XElement("Title", new XAttribute("LCID", "1028"), new XAttribute("Title", Value(node, "title"))));

    private static XElement BuildArea(XElement area)
    {
        var id = "gs2_" + Value(area, "id");
        return new XElement("Area", new XAttribute("Id", id), new XAttribute("ShowGroups", "true"),
            new XAttribute("Icon", "$webresource:" + AreaPrefix + ImageName(area)), Titles(area),
            area.Elements("Group").Select((group, index) =>
                new XElement("Group", new XAttribute("Id", FormattableString.Invariant($"{id}_g{index + 1}")), Titles(group),
                    group.Elements("Entry").Select(entry =>
                    {
                        var name = Value(entry, "entity");
                        // 額外限制為現有可維護導覽的操作人員；不寫角色，實體讀取與資料列範圍仍依原生權限。
                        return new XElement("SubArea", new XAttribute("Id", "gs2_" + name),
                            new XAttribute("Entity", name), new XAttribute("Client", "Web"),
                            new XAttribute("Icon", "$webresource:" + IconPrefix + name + "_32.png"), Titles(entry),
                            new XElement("Privilege", new XAttribute("Entity", "sitemap"), new XAttribute("Privilege", "Write")));
                    }))));
    }

    /// <summary>僅接受既有四區，或四區後緊接完全符合候選的十區。任何部分符合、重複身份、跨區衝突都拒絕寫入。</summary>
    internal static string Merge(string original, XElement manifest)
    {
        var tree = Parse(original);
        var areas = tree.Elements().ToArray();
        if (tree.Name != "SiteMap" || areas.Any(a => a.Name != "Area") ||
            areas.Length is not (4 or 14) ||
            !areas.Take(4).Select(a => Value(a, "Id")).SequenceEqual(["Workplace", "CS", "Settings", "HLP"]))
            throw new InvalidDataException();
        var added = manifest.Elements("Area").Select(BuildArea).ToArray();
        var used = areas.Take(4).SelectMany(a => a.DescendantsAndSelf()).Attributes("Id")
            .Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var routes = areas.Take(4).Descendants("SubArea").Attributes("Entity")
            .Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (added.Length != 10 || added.Descendants("SubArea").Count() != 94 ||
            added.SelectMany(x => x.DescendantsAndSelf()).Attributes("Id").Any(x => !used.Add(x.Value)) ||
            added.Descendants("SubArea").Any(x => !routes.Add(Value(x, "Entity"))))
            throw new InvalidDataException();
        if (areas.Length == 14)
        {
            if (!areas.Skip(4).Zip(added).All(p => XNode.DeepEquals(p.First, p.Second))) throw new InvalidDataException();
            return original;
        }
        var end = original.LastIndexOf("</SiteMap>", StringComparison.Ordinal);
        if (end < 0 || original.AsSpan(end + 10).Trim().Length != 0) throw new InvalidDataException();
        var xml = original.Insert(end, string.Concat(added.Select(x => x.ToString(SaveOptions.DisableFormatting))));
        if (Merge(xml, manifest) != xml) throw new InvalidDataException();
        return xml;
    }
}
