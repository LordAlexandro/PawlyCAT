using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PawlyCAT.Desktop.Controls;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Skins;

public static class SkinIcons
{
    // Minimal 24x24 vector stroke icon geometries.
    public static readonly IReadOnlyDictionary<string, string> PixelPaths = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PawlyIconProjects"] = "M 3 6 a 2 2 0 0 1 2 -2 h 4 a 2 2 0 0 1 1.7 1 l 0.6 1 a 2 2 0 0 0 1.7 1 h 6 a 2 2 0 0 1 2 2 v 9 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 z",
        ["PawlyIconTm"] = "M 6 3 h 12 a 3 3 0 0 1 0 6 H 6 a 3 3 0 0 1 0 -6 Z m 0 6 h 12 a 3 3 0 0 1 0 6 H 6 a 3 3 0 0 1 0 -6 Z m 0 6 h 12 a 3 3 0 0 1 0 6 H 6 a 3 3 0 0 1 0 -6 z M 15 6 h 0.1 m 2.9 0 h 0.1 M 15 12 h 0.1 m 2.9 0 h 0.1 M 15 18 h 0.1 m 2.9 0 h 0.1",
        ["PawlyIconTb"] = "M 6 21 a 2 2 0 0 1 -2 -2 V 6 a 3 3 0 0 1 3 -3 h 12 a 1 1 0 0 1 1 1 v 15 a 2 2 0 0 1 -2 2 z M 4 19 a 2 2 0 0 1 2 -2 h 14 M 13 3 v 6 l 2 -1.6 L 17 9 V 3",
        ["PawlyIconAgent"] = "M 4 12 a 4 4 0 0 1 4 -4 h 8 a 4 4 0 0 1 4 4 v 4 a 4 4 0 0 1 -4 4 H 8 a 4 4 0 0 1 -4 -4 z M 5 9 V 5 a 1.4 1.4 0 0 1 2.4 -1 L 11 8 m 2 0 3.6 -4 A 1.4 1.4 0 0 1 19 5 v 4 M 4 12 H 3 a 1 1 0 0 0 -1 1 v 2 a 1 1 0 0 0 1 1 h 1 m 16 -4 h 1 a 1 1 0 0 1 1 1 v 2 a 1 1 0 0 1 -1 1 h -1",
        ["PawlyIconSettings"] = "M 10 3 h 4 l 0.5 2.1 1.5 0.7 1.9 -1.1 2.8 2.8 -1.1 1.9 0.7 1.5 2.1 0.5 v 3.2 l -2.1 0.5 -0.7 1.5 1.1 1.9 -2.8 2.8 -1.9 -1.1 -1.5 0.7 -0.5 2.1 h -4 l -0.5 -2.1 -1.5 -0.7 -1.9 1.1 -2.8 -2.8 1.1 -1.9 -0.7 -1.5 -2.1 -0.5 v -3.2 l 2.1 -0.5 0.7 -1.5 -1.1 -1.9 2.8 -2.8 1.9 1.1 1.5 -0.7 z M 15.5 13 a 3.5 3.5 0 1 1 -7 0 3.5 3.5 0 0 1 7 0 z",
        ["PawlyIconAccount"] = "M 16 8 a 4 4 0 1 1 -8 0 4 4 0 0 1 8 0 z M 4 20 a 8 6 0 0 1 16 0",
        ["PawlyIconSearch"] = "M 18 10.5 a 7.5 7.5 0 1 1 -15 0 7.5 7.5 0 0 1 15 0 z m -2.2 5.3 L 21 21",
        ["PawlyIconSend"] = "M 21 3 3.8 9.4 a 0.9 0.9 0 0 0 0 1.7 l 6.2 2.8 2.9 6.3 a 0.9 0.9 0 0 0 1.7 0 L 21 3 Z m 0 0 L 10 13.9",
        ["PawlyIconTrash"] = "M 5 7 h 14 m -10 0 V 5 a 1 1 0 0 1 1 -1 h 4 a 1 1 0 0 1 1 1 v 2 M 6 7 l 1 12 a 1.5 1.5 0 0 0 1.5 1.4 h 7 a 1.5 1.5 0 0 0 1.5 -1.4 l 1 -12 M 10 10 v 7 m 4 -7 v 7",
        ["PawlyIconPlus"] = "M 12 5 v 14 m -7 -7 h 14",
        ["PawlyIconCheck"] = "m 5 12 4 4 L 19 6",
        ["PawlyIconClose"] = "m 6 6 12 12 M 18 6 6 18",
        ["PawlyIconTheme"] = "M 21 15.1 A 9 9 0 0 1 8.9 3 a 9 9 0 1 0 12.1 12.1 z",
        ["PawlyIconSun"] = "M 17 12 a 5 5 0 1 1 -10 0 5 5 0 0 1 10 0 z M 12 2 v 2 m 0 16 v 2 M 2 12 h 2 m 16 0 h 2 M 4.9 4.9 l 1.4 1.4 m 11.4 11.4 1.4 1.4 m 0 -14.2 -1.4 1.4 M 6.3 17.7 l -1.4 1.4",
        ["PawlyIconCollapseLeft"] = "M 5 4 h 14 a 2 2 0 0 1 2 2 v 12 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 z M 3 8 h 18 M 10 8 v 12 m 2.5 -6 h 5 m -3 -2 -2 2 2 2",
        ["PawlyIconCollapseRight"] = "M 5 4 h 14 a 2 2 0 0 1 2 2 v 12 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 z M 3 8 h 18 M 14 8 v 12 m -2.5 -6 h -5 m 3 -2 2 2 -2 2",
        ["PawlyIconChevronRight"] = "m 9 5 7 7 -7 7",
        ["PawlyIconRefresh"] = "M 4 9 a 8 8 0 0 1 14 -3 l 2 2 m 0 -5 v 5 h -5 m 5 7 a 8 8 0 0 1 -14 3 l -2 -2 m 0 5 v -5 h 5",
        ["PawlyIconSparkle"] = "M 9 3 c 0.7 4 2 5.3 6 6 -4 0.7 -5.3 2 -6 6 -0.7 -4 -2 -5.3 -6 -6 4 -0.7 5.3 -2 6 -6 z m 9 10 c 0.4 2.7 1.3 3.6 4 4 -2.7 0.4 -3.6 1.3 -4 4 -0.4 -2.7 -1.3 -3.6 -4 -4 2.7 -0.4 3.6 -1.3 4 -4 z",
        ["PawlyIconDocument"] = "M 6 3 h 8 l 5 5 v 11 a 2 2 0 0 1 -2 2 H 6 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z m 8 0 v 5 h 5",
        ["PawlyIconEdit"] = "M 4 16 16 4 a 2.8 2.8 0 0 1 4 4 L 8 20 l -5 1 1 -5 z m 10 -10 4 4 M 4 16 l 4 4",
        ["PawlyIconBack"] = "m 10 6 -6 6 6 6 m -6 -6 h 16",
        ["PawlyIconDownload"] = "M 12 3 v 12 m -4 -4 4 4 4 -4 m -12 5 v 3 a 2 2 0 0 0 2 2 h 12 a 2 2 0 0 0 2 -2 v -3",
        ["PawlyIconWarning"] = "M 10.6 4.5 a 1.6 1.6 0 0 1 2.8 0 l 8.1 14 a 1.6 1.6 0 0 1 -1.4 2.4 H 3.9 a 1.6 1.6 0 0 1 -1.4 -2.4 z M 12 9 v 4.5 m 0 3 h 0.1",
        ["PawlyIconShield"] = "M 12 3 c 2.4 1.5 5.1 2.5 8 3 v 5.5 c 0 4.6 -3.2 7.6 -8 9.5 -4.8 -1.9 -8 -4.9 -8 -9.5 V 6 c 2.9 -0.5 5.6 -1.5 8 -3 z m -3.5 9 2.4 2.4 4.6 -4.6",
        ["PawlyIconInfo"] = "M 21 12 a 9 9 0 1 1 -18 0 9 9 0 0 1 18 0 z M 12 11 v 5 m 0 -8 h 0.1",
        ["PawlyIconCopy"] = "M 8 7 h 6 l 4 4 v 8 a 2 2 0 0 1 -2 2 H 6 a 2 2 0 0 1 -2 -2 V 9 a 2 2 0 0 1 2 -2 z m 6 0 v 4 h 4 M 8 7 V 5 a 2 2 0 0 1 2 -2 h 8 a 2 2 0 0 1 2 2 v 10 a 2 2 0 0 1 -2 2",
        ["PawlyIconHistory"] = "M 3 12 a 9 9 0 1 1 2.6 6.4 M 3 8 v 4 h 4 m 5 -5 v 5 l 3.5 2",
        ["PawlyIconSwap"] = "M 4 8 h 16 m -4 -4 4 4 -4 4 m 4 4 H 4 m 4 -4 -4 4 4 4",
        ["PawlyIconSplit"] = "M 5 5 h 14 a 2 2 0 0 1 2 2 v 10 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 7 a 2 2 0 0 1 2 -2 z m 7 0 v 14",
        ["PawlyIconWindow"] = "M 5 4 h 14 a 2 2 0 0 1 2 2 v 12 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 z M 3 9 h 18 M 6 6.5 h 0.1 m 2.4 0 h 0.1 m 2.4 0 h 0.1",
        ["PawlyIconGlobe"] = "M 21 12 a 9 9 0 1 1 -18 0 9 9 0 0 1 18 0 z M 12 3 c 2.2 0 4 4 4 9 s -1.8 9 -4 9 -4 -4 -4 -9 1.8 -9 4 -9 z M 4.5 7.5 c 2 1 4.6 1.5 7.5 1.5 s 5.5 -0.5 7.5 -1.5 m -15 9 c 2 -1 4.6 -1.5 7.5 -1.5 s 5.5 0.5 7.5 1.5",
        ["PawlyIconChevronDown"] = "m 5 9 7 7 7 -7",
        ["PawlyIconDockLeft"] = "M 5 5 v 14 m 10 -12 -5 5 5 5",
        ["PawlyIconDockRight"] = "M 19 5 v 14 M 9 7 l 5 5 -5 5",
        ["PawlyIconDockUp"] = "M 5 5 h 14 M 7 15 l 5 -5 5 5",
        ["PawlyIconDockDown"] = "M 5 19 h 14 M 7 9 l 5 5 5 -5",
        ["PawlyIconCloud"] = "M 7 18 h 10 a 4 4 0 0 0 0.8 -7.9 A 5.5 5.5 0 0 0 7.2 8.5 A 3.5 3.5 0 0 0 7 18 z",
        ["PawlyIconLock"] = "M 7 11 h 10 a 2 2 0 0 1 2 2 v 6 a 2 2 0 0 1 -2 2 H 7 a 2 2 0 0 1 -2 -2 v -6 a 2 2 0 0 1 2 -2 z M 9 11 V 8 a 3 3 0 0 1 6 0 v 3"
    };

    public static IReadOnlyDictionary<string, string> IconPaths => PixelPaths;

    private static readonly IReadOnlyDictionary<string, StreamGeometry> CachedGeometries = BuildCachedGeometries();

    private static IReadOnlyDictionary<string, StreamGeometry> BuildCachedGeometries()
    {
        var map = new Dictionary<string, StreamGeometry>(PixelPaths.Count, StringComparer.Ordinal);
        foreach (var kv in PixelPaths)
        {
            var strokeGeometry = StreamGeometry.Parse(kv.Value);
            Geometry? fillGeometry = string.Equals(kv.Key, "PawlyIconAgent", StringComparison.Ordinal)
                ? BuildAgentEyesGeometry()
                : null;
            VectorIconBank.Register(kv.Key, strokeGeometry, fillGeometry, strokeWidth: 1.5);
            map[kv.Key] = strokeGeometry;
        }

        return map;
    }

    private static Geometry BuildAgentEyesGeometry()
    {
        var group = new GeometryGroup();
        group.Children.Add(new EllipseGeometry(new Rect(8.9 - 1.35, 14.0 - 1.35, 2.7, 2.7)));
        group.Children.Add(new EllipseGeometry(new Rect(15.1 - 1.35, 14.0 - 1.35, 2.7, 2.7)));
        return group;
    }

    public static void PopulateIcons(IResourceDictionary target)
    {
        foreach (var kv in CachedGeometries)
            target[kv.Key] = kv.Value;
    }

    public static Geometry GetSidebarGeometry(SidebarNavSection section)
    {
        var key = section switch
        {
            SidebarNavSection.Projects => "PawlyIconProjects",
            SidebarNavSection.TranslationMemory => "PawlyIconTm",
            SidebarNavSection.TermBase => "PawlyIconTb",
            SidebarNavSection.Agent => "PawlyIconAgent",
            SidebarNavSection.Settings => "PawlyIconSettings",
            _ => "PawlyIconProjects"
        };

        return CachedGeometries[key];
    }
}
