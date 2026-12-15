using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DroidTrace.Core.Scrcpy;

/// <summary>Android UI 控件树节点摘要（供 AI Agent 精准定位可交互元素坐标）。</summary>
public sealed record UiNodeInfo(
    string? Text,
    string? ContentDesc,
    string? ResourceId,
    string ClassName,
    bool Clickable,
    bool Enabled,
    bool Focused,
    int Left,
    int Top,
    int Right,
    int Bottom,
    int CenterX,
    int CenterY);

/// <summary>解析 Android <c>uiautomator dump</c> XML，仅保留有语义信息或可交互节点以大幅节省 Agent token。</summary>
public static partial class UiTreeParser
{
    [GeneratedRegex(@"\[(\d+),(\d+)\]\[(\d+),(\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex BoundsRegex();

    public static IReadOnlyList<UiNodeInfo> Parse(string xml, int maxNodes = 200)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return Array.Empty<UiNodeInfo>();

        var start = xml.IndexOf('<');
        if (start < 0)
            return Array.Empty<UiNodeInfo>();
        var end = xml.LastIndexOf('>');
        if (end <= start)
            return Array.Empty<UiNodeInfo>();

        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml[start..(end + 1)]);
        }
        catch
        {
            return Array.Empty<UiNodeInfo>();
        }

        var nodes = new List<UiNodeInfo>();
        foreach (var el in doc.Descendants("node"))
        {
            var text = NullIfBlank((string?)el.Attribute("text"));
            var desc = NullIfBlank((string?)el.Attribute("content-desc"));
            var resId = NullIfBlank((string?)el.Attribute("resource-id"));
            var clickable = string.Equals((string?)el.Attribute("clickable"), "true", StringComparison.OrdinalIgnoreCase);
            var enabled = !string.Equals((string?)el.Attribute("enabled"), "false", StringComparison.OrdinalIgnoreCase);
            var focused = string.Equals((string?)el.Attribute("focused"), "true", StringComparison.OrdinalIgnoreCase);

            // 仅保留带文字/描述/ID 或可点击/已聚焦的节点，过滤纯容器噪声
            if (text is null && desc is null && resId is null && !clickable && !focused)
                continue;

            var bounds = (string?)el.Attribute("bounds");
            if (string.IsNullOrWhiteSpace(bounds))
                continue;
            var m = BoundsRegex().Match(bounds);
            if (!m.Success)
                continue;

            // 超长数字会溢出 int.TryParse，按坏节点跳过（与本文其余解析失败策略一致）
            if (!int.TryParse(m.Groups[1].Value, out var left)
                || !int.TryParse(m.Groups[2].Value, out var top)
                || !int.TryParse(m.Groups[3].Value, out var right)
                || !int.TryParse(m.Groups[4].Value, out var bottom))
                continue;
            if (right <= left || bottom <= top)
                continue;

            var rawClass = (string?)el.Attribute("class") ?? "";
            var shortClass = rawClass.Contains('.') ? rawClass[(rawClass.LastIndexOf('.') + 1)..] : rawClass;

            nodes.Add(new UiNodeInfo(
                text,
                desc,
                resId,
                shortClass,
                clickable,
                enabled,
                focused,
                left,
                top,
                right,
                bottom,
                (left + right) / 2,
                (top + bottom) / 2));

            if (nodes.Count >= maxNodes)
                break;
        }

        return nodes;
    }

    private static string? NullIfBlank(string? s)
        => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
