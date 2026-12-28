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
        // PDF windows
        ["sign"] = "\uE929", ["watermark"] = "\uEB42", ["lock"] = "\uE72E", ["unlock"] = "\uE785", ["form"] = "\uE9D5", ["searchable"] = "\uE773", ["pages"] = "\uF0E2", ["certsign"] = "\uEB95",
        // photo tools
        ["idphoto"] = "\uE779", ["scan"] = "\uE8FE", ["scanauto"] = "\uE9F5", ["erase"] = "\uE75C", ["upscale"] = "\uE8A3", ["blurfaces"] = "\uE716", ["pickfaces"] = "\uE8B3",
        // recipes and your own commands
        ["recipe"] = "\uE945", ["terminal"] = "\uE756",
        // files as they are: rename, to the phone, the shelf; plugins
        ["rename"] = "\uE8AC", ["phone"] = "\uE8EA", ["shelf"] = "\uE7B8", ["plugin"] = "\uEA86",
        // the assistant
        ["wand"] = "\uEA80", ["ask"] = "\uE8F2", ["receipt"] = "\uE9F9",
        // drops out of a browser
        ["download"] = "\uE896",
        // size targets, speech and sound
        ["fit"] = "\uE9A6", ["speech"] = "\uE720", ["translate"] = "\uE8C1", ["speak"] = "\uE767", ["denoise"] = "\uE9E9", ["voice"] = "\uE77B", ["vocals"] = "\uEC4F", ["reels"] = "\uE8EA", ["reelsblur"] = "\uE8EA", ["burn"] = "\uECAD",
        // clipboard + screen capture
        ["clipboard"] = "", ["capture"] = "", ["record"] = "\uE714", ["keyboard"] = "",
    };

    public static string? Glyph(string? key) => key != null && Map.TryGetValue(key, out var g) ? g : null;
}
