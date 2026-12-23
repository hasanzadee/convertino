namespace Convertino.Services;

/// <summary>The photo tools on a picture's Tools rings: enlarge, erase, blur faces, ID photo, straighten a page.</summary>
public static class PhotoPetals
{
    public static IEnumerable<PetalAction> For(bool single)
    {
        PetalAction? Window(string id, string label, string icon, string verb, Func<Job, Task>? first = null)
        {
            if (Platform.Current.Editor(id) is not { } open) return null;
            return Catalog.Tool(id, label, icon, verb, first == null ? open : async j => { await first(j); await open(j); }, interactive: true);
        }
        var blur = Hide.Offered ? Catalog.Tool("blurfaces", "Blur faces", "blurfaces", "Blur faces and plates", Hide.Run) : null;
        var auto = Catalog.Tool("scanauto", "Auto scan", "scanauto", "Straighten photographed pages", Scan.Auto);
        PetalAction?[] all = single
            ? [
                Window("idphoto", "ID photo", "idphoto", "Passport and ID photo", IdPhoto.Prepare),
                Window("scan", "Scan", "scan", "Straighten a photographed page"),
                Models.Offered("erase") ? Window("erase", "Erase", "erase", "Erase an object", j => Models.Require(j, "erase")) : null,
                .. Upscale.Petals(),
                blur,
                Hide.Offered ? Window("pickfaces", "Pick faces", "pickfaces", "Choose which faces and plates to blur", Hide.Require) : null,
                auto,
            ]
            : [.. Upscale.Petals(), blur, auto];
        return all.OfType<PetalAction>();
    }
}
