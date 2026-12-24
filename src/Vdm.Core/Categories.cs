namespace Vdm.Core;

/// <summary>Sorts files into IDM-style categories by extension.</summary>
public static class Categories
{
    public const string Compressed = "Compressed";
    public const string Documents = "Documents";
    public const string Music = "Music";
    public const string Programs = "Programs";
    public const string Video = "Video";
    public const string Images = "Images";
    public const string Other = "Other";

    public static readonly string[] All = { Compressed, Documents, Music, Programs, Video, Images, Other };

    private static readonly Dictionary<string, string> ByExtension = Build();

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string cat, string exts)
        {
            foreach (var e in exts.Split(' ', StringSplitOptions.RemoveEmptyEntries)) map[e] = cat;
        }
        Add(Compressed, "zip rar 7z tar gz tgz bz2 xz zst cab lz lzma iso img vhd vhdx");
        Add(Documents, "pdf doc docx xls xlsx xlsm ppt pptx odt ods odp txt rtf csv epub mobi azw3 djvu md html htm xml json log");
        Add(Music, "mp3 wav flac aac ogg m4a wma opus aiff amr mid midi");
        Add(Programs, "exe msi msix msixbundle appx appxbundle apk xapk dmg pkg deb rpm appimage bat cmd ps1 jar");
        Add(Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg 3gp ts m2ts mts vob ogv");
        Add(Images, "jpg jpeg jfif png gif bmp webp avif svg tif tiff ico heic heif psd raw cr2 nef arw dng");
        return map;
    }

    public static string For(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return Other;
        var ext = Path.GetExtension(fileName).TrimStart('.');
        return ByExtension.TryGetValue(ext, out var c) ? c : Other;
    }
}
