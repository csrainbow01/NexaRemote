using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace NexaRemote.Windows.Shared;

/// <summary>
/// Loads the UI fonts directly from the Windows font files. Resolving a font by
/// name through GDI+ can take many seconds on machines with a cold font cache,
/// while loading the same files through a PrivateFontCollection is fast.
/// </summary>
public static class AppFonts
{
    private static readonly object Sync = new();
    private static readonly List<PrivateFontCollection> Collections = [];
    private static readonly Lazy<FontFamily> Text = new(LoadText, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<FontFamily> Semibold = new(LoadSemibold, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<FontFamily> Icons = new(LoadIcons, LazyThreadSafetyMode.ExecutionAndPublication);

    public static FontFamily TextFamily => Text.Value;

    public static FontFamily SemiboldFamily => Semibold.Value;

    public static FontFamily IconFamily => Icons.Value;

    public static Font Create(float size, FontStyle style = FontStyle.Regular) =>
        new(TextFamily, size, style, GraphicsUnit.Point);

    public static Font CreateSemibold(float size, FontStyle style = FontStyle.Regular) =>
        new(SemiboldFamily, size, style, GraphicsUnit.Point);

    public static Font CreateIcon(float size) =>
        new(IconFamily, size, FontStyle.Regular, GraphicsUnit.Point);

    public static void Initialize()
    {
        _ = TextFamily;
        _ = SemiboldFamily;
        _ = IconFamily;
    }

    private static FontFamily LoadText() =>
        TryLoad("segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf")
        ?? new FontFamily("Segoe UI");

    private static FontFamily LoadSemibold() =>
        TryLoad("seguisb.ttf") ?? TextFamily;

    private static FontFamily LoadIcons() =>
        TryLoad("segmdl2.ttf") ?? TextFamily;

    private static FontFamily? TryLoad(params string[] fileNames)
    {
        try
        {
            var collection = new PrivateFontCollection();
            var fontsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (var fileName in fileNames)
            {
                var path = Path.Combine(fontsDirectory, fileName);
                if (File.Exists(path))
                {
                    collection.AddFontFile(path);
                }
            }

            if (collection.Families.Length > 0)
            {
                lock (Sync)
                {
                    Collections.Add(collection);
                }
                return collection.Families[0];
            }

            collection.Dispose();
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException)
        {
        }

        return null;
    }
}
