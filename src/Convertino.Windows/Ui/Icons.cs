namespace Convertino.Ui;

/// <summary>Core icon keys → Segoe Fluent Icons glyphs.</summary>
public static class Icons
{
    static readonly Dictionary<string, string> Map = new()
    {
        ["compress"] = "", ["crop"] = "", ["addbg"] = "", ["annotate"] = "", ["redact"] = "",
        ["adjust"] = "", ["tag"] = "", ["ocr"] = "", ["zip"] = "", ["link"] = "",
        ["hash"] = "", ["code"] = "", ["rotate"] = "", ["cut"] = "", ["merge"] = "",
        ["mute"] = "", ["camera"] = "", ["resize"] = "", ["volume"] = "", ["folder"] = "",
        ["copy"] = "", ["update"] = "\uE896", ["check"] = "\uE73E", ["search"] = "\uE721", ["cutout"] = "",
        ["half"] = "", ["fithd"] = "", ["gray"] = "",
        ["picture"] = "",
        ["subtitles"] = "", ["encoding"] = "", ["eol"] = "",
        // image tools
        ["send"] = "", ["image"] = "", ["squareimg"] = "", ["rounded"] = "", ["palette"] = "",
        ["globe"] = "", ["qr"] = "", ["grid"] = "", ["slideshow"] = "", ["compare"] = "",
        // photo tools
        ["idphoto"] = "\uE779", ["scan"] = "\uE8FE", ["scanauto"] = "\uE9F5", ["erase"] = "\uE75C", ["upscale"] = "\uE8A3", ["blurfaces"] = "\uE716", ["pickfaces"] = "\uE8B3",
        // recipes and your own commands
        ["recipe"] = "\uE945", ["terminal"] = "\uE756",
        // drops out of a browser
        ["download"] = "\uE896",
        // clipboard + screen capture
        ["clipboard"] = "", ["capture"] = "", ["keyboard"] = "",
    };

    public static string? Glyph(string? key) => key != null && Map.TryGetValue(key, out var g) ? g : null;
}
