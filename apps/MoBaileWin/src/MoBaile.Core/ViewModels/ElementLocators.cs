using MoBaile.Core.Dto;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Localizador, XPath e atributos de um elemento da hierarquia, iguais aos do
/// Mac (<c>HierarchyTreeView.swift</c>): as duas interfaces copiam o mesmo texto.
/// </summary>
public static class ElementLocators
{
    private static bool IsIos(UiElement e) => MirrorViewModel.IsIos(e.Platform);

    /// <summary>O que o motor usaria como localizador por ID: o identificador, ou o texto.</summary>
    public static string LocatorValue(this UiElement e) =>
        !string.IsNullOrEmpty(e.ResourceId) ? e.ResourceId
        : !string.IsNullOrEmpty(e.ContentDesc) ? e.ContentDesc
        : e.Text;

    /// <summary>XPath pelo atributo que identifica o elemento em cada plataforma.</summary>
    public static string XPath(this UiElement e)
    {
        var ios = IsIos(e);
        var cls = string.IsNullOrEmpty(e.ClassName) ? e.Tag : e.ClassName;
        if (!string.IsNullOrEmpty(e.ResourceId))
        {
            return $"//{cls}[@{(ios ? "name" : "resource-id")}=\"{e.ResourceId}\"]";
        }

        if (!string.IsNullOrEmpty(e.Text))
        {
            return $"//{cls}[@{(ios ? "label" : "text")}=\"{e.Text}\"]";
        }

        if (!string.IsNullOrEmpty(e.ContentDesc))
        {
            return $"//{cls}[@{(ios ? "label" : "content-desc")}=\"{e.ContentDesc}\"]";
        }

        return $"//{cls}";
    }

    /// <summary>Centro dos limites, em pixels do aparelho.</summary>
    public static (int X, int Y)? Center(this UiElement e) =>
        e.Bounds.Count == 4 ? ((e.Bounds[0] + e.Bounds[2]) / 2, (e.Bounds[1] + e.Bounds[3]) / 2) : null;

    /// <summary>Atributos na ordem do painel do Mac.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> AttributeRows(this UiElement e)
    {
        var b = e.Bounds;
        var center = e.Center();
        return
        [
            new("type", string.IsNullOrEmpty(e.ClassName) ? e.Tag : e.ClassName),
            new("name", e.ResourceId),
            new("label", string.IsNullOrEmpty(e.Text) ? e.ContentDesc : e.Text),
            new("bounds", b.Count == 4 ? $"[{b[0]},{b[1]}][{b[2]},{b[3]}]" : string.Empty),
            new("center", center is { } c ? $"[{c.X},{c.Y}]" : string.Empty),
            new("clickable", e.Clickable ? "true" : "false"),
        ];
    }

    public static string AttributesText(this UiElement e) =>
        string.Join("\n", e.AttributeRows().Select(r => $"{r.Key}: {(string.IsNullOrEmpty(r.Value) ? "—" : r.Value)}"));
}
