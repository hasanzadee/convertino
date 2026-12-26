using Avalonia;
using Avalonia.Media;

namespace Convertino.Ui;

/// <summary>Stroke icons on a 24×24 grid (Feather-style), keyed like the core's PetalAction.Icon.</summary>
public static class Icons
{
    static readonly Dictionary<string, string> Paths = new()
    {
        ["compress"] = "M4 14h6v6 M20 10h-6V4 M14 10l7-7 M3 21l7-7",
        ["crop"] = "M6 2v14a2 2 0 0 0 2 2h14 M18 22V8a2 2 0 0 0-2-2H2",
        ["addbg"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M21 15l-5-5L5 21 M8.5 7a1.5 1.5 0 1 0 0 3a1.5 1.5 0 1 0 0-3z",
        ["annotate"] = "M12 20h9 M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z",
        ["redact"] = "M3 3l18 18 M10.6 10.6a2 2 0 0 0 2.8 2.8 M9.9 4.2A9 9 0 0 1 12 4c7 0 10 8 10 8a17 17 0 0 1-2.2 3.4 M6.6 6.6C3.9 8.4 2 12 2 12s3 8 10 8a9.5 9.5 0 0 0 5.4-1.6",
        ["adjust"] = "M4 21v-7 M4 10V3 M12 21v-9 M12 8V3 M20 21v-5 M20 12V3 M1 14h6 M9 8h6 M17 16h6",
        ["tag"] = "M20.6 13.4l-7.2 7.2a2 2 0 0 1-2.8 0L2 12V2h10l8.6 8.6a2 2 0 0 1 0 2.8z M7 7h.01",
        ["ocr"] = "M4 7V4h16v3 M9 20h6 M12 4v16",
        ["zip"] = "M21 8v13H3V8 M1 3h22v5H1z M10 12h4",
        ["link"] = "M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7 M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7",
        ["hash"] = "M4 9h16 M4 15h16 M10 3L8 21 M16 3l-2 18",
        ["code"] = "M16 18l6-6-6-6 M8 6l-6 6 6 6",
        ["rotate"] = "M21 12a9 9 0 1 1-2.6-6.4L21 8 M21 3v5h-5",
        ["cut"] = "M6 3a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M6 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M20 4L8.1 15.9 M14.5 14.5L20 20 M8.1 8.1L12 12",
        ["merge"] = "M12 2L2 7l10 5 10-5-10-5z M2 17l10 5 10-5 M2 12l10 5 10-5",
        ["mute"] = "M11 5L6 9H2v6h4l5 4V5z M23 9l-6 6 M17 9l6 6",
        ["camera"] = "M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z M12 9a4 4 0 1 0 0 8a4 4 0 1 0 0-8z",
        ["resize"] = "M15 3h6v6 M9 21H3v-6 M21 3l-7 7 M3 21l7-7",
        ["volume"] = "M11 5L6 9H2v6h4l5 4V5z M15.5 8.5a5 5 0 0 1 0 7 M19 5a10 10 0 0 1 0 14",
        ["folder"] = "M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z",
        ["copy"] = "M11 9h9a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-9a2 2 0 0 1-2-2v-9a2 2 0 0 1 2-2z M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1",
        ["picture"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M8.5 7a1.5 1.5 0 1 0 0 3a1.5 1.5 0 1 0 0-3z M21 15l-5-5L5 21",
        ["cutout"] = "M12 3a4 4 0 1 0 0 8a4 4 0 1 0 0-8z M4 21v-1a8 8 0 0 1 16 0v1 M2 2l3 3 M22 2l-3 3",
        ["half"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M3 12h9v9",
        ["fithd"] = "M4 3h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M8 21h8 M12 17v4",
        ["gray"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M12 2v20 M12 7h8.5 M12 12h10 M12 17h8.5",
        ["subtitles"] = "M5 5h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z M7 15h4 M15 15h2 M7 11h2 M13 11h4",
        ["encoding"] = "M5 8l6 6 M4 14l6-6 2-3 M2 5h12 M7 2h1 M22 22l-5-10-5 10 M14 18h6",
        ["eol"] = "M20 4v7a4 4 0 0 1-4 4H4 M9 10l-5 5 5 5",
        ["send"] = "M22 2L11 13 M22 2L15 22L11 13L2 9z",
        ["image"] = "M8 7h12a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2z M2 17V5a3 3 0 0 1 3-3h12 M22 17l-4-4-9 9 M11 10.5a1.5 1.5 0 1 0 0 3a1.5 1.5 0 1 0 0-3z",
        ["squareimg"] = "M3 8V5a2 2 0 0 1 2-2h3 M16 3h3a2 2 0 0 1 2 2v3 M21 16v3a2 2 0 0 1-2 2h-3 M8 21H5a2 2 0 0 1-2-2v-3 M9 7h6v10H9z",
        ["rounded"] = "M6 2h9a4 4 0 0 1 4 4v9a4 4 0 0 1-4 4H6a4 4 0 0 1-4-4V6a4 4 0 0 1 4-4z M22 9v8a5 5 0 0 1-5 5H9",
        ["palette"] = "M12 2a10 10 0 1 0 0 20c1.1 0 2-.9 2-2v-.5c0-1.1.9-2 2-2h2a4 4 0 0 0 4-4C22 6.5 17.5 2 12 2z M7.5 11.5h.01 M10 7h.01 M15 7h.01",
        ["globe"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M2 12h20 M12 2a15.3 15.3 0 0 1 4 10a15.3 15.3 0 0 1-4 10a15.3 15.3 0 0 1-4-10a15.3 15.3 0 0 1 4-10z",
        ["qr"] = "M3 3h6v6H3z M15 3h6v6h-6z M3 15h6v6H3z M15 15h2v2h-2z M20 15v.01 M15 20h.01 M18 18v3h3 M12 3v4 M12 11v.01 M3 12h4 M11 12h3",
        ["grid"] = "M3 3h7v7H3z M14 3h7v7h-7z M14 14h7v7h-7z M3 14h7v7H3z",
        ["slideshow"] = "M3 4h18a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z M10 8l5 2.5-5 2.5z M8 21h8 M12 17v4",
        ["compare"] = "M12 2v20 M9 5H5a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h4 M15 5h4a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-4 M16.5 12h.01",
        ["sign"] = "M2 18c3-1 6-12 8-12s-3 11-1 11 3-5 4.5-5 0 4 1.5 4 2-2 3-2 1 1 4 1 M3 22h18",
        ["watermark"] = "M12 2.5S5 10 5 15a7 7 0 0 0 14 0c0-5-7-12.5-7-12.5z M9 15a3 3 0 0 0 3 3",
        ["lock"] = "M5 11h14a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2z M7 11V7a5 5 0 0 1 10 0v4 M12 16v2",
        ["unlock"] = "M5 11h14a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2z M7 11V7a5 5 0 0 1 9.8-1.5 M12 16v2",
        ["form"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M7 8.5l1.2 1.2L10.5 7.5 M13 8.5h4.5 M7 15.5l1.2 1.2 2.3-2.2 M13 15.5h4.5",
        ["pages"] = "M5 3h5v7H5z M14 3h5v7h-5z M5 14h5v7H5z M14 14h5v7h-5z",
        ["certsign"] = "M12 2a6 6 0 1 0 0 12a6 6 0 1 0 0-12z M8.2 12.7L7 22l5-3 5 3-1.2-9.3 M9.8 8l1.6 1.6L14.4 6.6",
        ["trash"] = "M3 6h18 M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2 M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6 M10 11v6 M14 11v6",
        ["searchable"] = "M20 10V8l-6-6H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h5 M14 2v6h6 M16 13a3.5 3.5 0 1 0 0 7a3.5 3.5 0 1 0 0-7z M21.5 22l-3-3 M8 13h3 M8 17h2",
        ["clipboard"] = "M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2 M9 2h6a1 1 0 0 1 1 1v2a1 1 0 0 1-1 1H9a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1z",
        ["record"] = "M15.5 9.5l5-3v11l-5-3z M5 6h8.5a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2z",
        ["capture"] = "M3 8V5a2 2 0 0 1 2-2h3 M16 3h3a2 2 0 0 1 2 2v3 M21 16v3a2 2 0 0 1-2 2h-3 M8 21H5a2 2 0 0 1-2-2v-3 M12 9v6 M9 12h6",
        ["keyboard"] = "M4 6h16a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2z M6 10h.01 M10 10h.01 M14 10h.01 M18 10h.01 M7 14h10",
        ["fit"] = "M9 3v6H3 M15 3v6h6 M9 21v-6H3 M15 21v-6h6",
        ["speech"] = "M12 2a3 3 0 0 0-3 3v6a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3z M5 10v1a7 7 0 0 0 14 0v-1 M12 18v4 M8 22h8",
        ["wand"] = "M4 20L15 9 M15 4v3 M15 11v3 M10 9h3 M17 9h3 M18.500 5.500l-1.500 1.500 M18.500 12.500l-1.500-1.500", ["ask"] = "M4 5h16v11H11l-4 4v-4H4z M9.500 9a2.500 2.500 0 1 1 2.500 2.500 M12 13.500v.100",
        ["receipt"] = "M6 3h12v18l-2-1.500-2 1.500-2-1.500-2 1.500-2-1.500-2 1.500z M9 8h6 M9 11.500h6 M9 15h3",
        ["speak"] = "M4 9.500v5h3.500L12 18.500v-13L7.500 9.500z M15.500 9a4.200 4.200 0 0 1 0 6 M18.300 6.300a8 8 0 0 1 0 11.400",
        ["translate"] = "M3 5h12 M9 3v2 M13 5c0 4-4.5 9-9 10 M6 9c1 2.500 3.500 4.500 6 5.500 M11 21l5-11 5 11 M12.800 17h6.400",
        ["denoise"] = "M3 10v4 M7 6v12 M11 3v18 M15 8v8 M19 10v4",
        ["voice"] = "M9 4a4 4 0 1 0 0 8a4 4 0 1 0 0-8z M2 21v-1a7 7 0 0 1 14 0v1 M17 5a5 5 0 0 1 0 6 M20 2.5a9 9 0 0 1 0 11",
        ["vocals"] = "M9 18V5l12-2v13 M6 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 13a3 3 0 1 0 0 6a3 3 0 1 0 0-6z",
        ["reels"] = "M7 2h10a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z M10 9l5 3-5 3z",
        ["reelsblur"] = "M7 2h10a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z M5 8h14 M5 16h14",
        ["burn"] = "M12 2c1 4 6 6 6 12a6 6 0 0 1-12 0c0-2 1-3.5 2-4.5 .3 1.500 1 2.500 2 3C9.500 9 10 5 12 2z",
        ["setstart"] = "M6 4v16 M20 12H10 M14 8l-4 4 4 4",
        ["setend"] = "M18 4v16 M4 12h10 M10 8l4 4-4 4",
        ["idphoto"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M12 7a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M6.5 21a5.5 5.5 0 0 1 11 0",
        ["scan"] = "M3 7V5a2 2 0 0 1 2-2h2 M17 3h2a2 2 0 0 1 2 2v2 M21 17v2a2 2 0 0 1-2 2h-2 M7 21H5a2 2 0 0 1-2-2v-2 M8 7h8v10H8z",
        ["scanauto"] = "M3 7V5a2 2 0 0 1 2-2h2 M17 3h2a2 2 0 0 1 2 2v2 M21 17v2a2 2 0 0 1-2 2h-2 M7 21H5a2 2 0 0 1-2-2v-2 M8 12l3 3 5-6",
        ["erase"] = "M20 20H8l-5-5a2 2 0 0 1 0-2.8l9.2-9.2a2 2 0 0 1 2.8 0l5.5 5.5a2 2 0 0 1 0 2.8L12 20 M8.5 7L17 15.5",
        ["upscale"] = "M3 14h7v7H3z M10 3h11v11 M21 3l-9 9 M6 10V3h4 M21 18v3h-7",
        ["blurfaces"] = "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18z M8 9h3v3H8z M13 9h3v3h-3z M8 15h8",
        ["pickfaces"] = "M4 8V5a1 1 0 0 1 1-1h3 M16 4h3a1 1 0 0 1 1 1v3 M20 16v3a1 1 0 0 1-1 1h-3 M8 20H5a1 1 0 0 1-1-1v-3 M9 10h.01 M15 10h.01 M9 14.5a4 4 0 0 0 6 0",
        ["check"] = "M20 6L9 17l-5-5",
        ["pause"] = "M8 5v14 M16 5v14", ["play"] = "M7 4l13 8-13 8z",
        ["search"] = "M11 3a8 8 0 1 0 0 16a8 8 0 1 0 0-16z M21 21l-4.35-4.35",
        ["chevron"] = "M6 9l6 6 6-6",
        ["chevronup"] = "M6 15l6-6 6 6",
        ["update"] = "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M7 10l5 5 5-5 M12 15V3",
        ["download"] = "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M7 10l5 5 5-5 M12 15V3",
        ["x"] = "M18 6L6 18 M6 6l12 12",
        ["alert"] = "M12 9v4 M12 17h.01 M10.3 3.9L1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z",
        ["file"] = "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6",
        ["undo"] = "M3 7v6h6 M21 17a9 9 0 0 0-15-6.7L3 13",
        ["redo"] = "M21 7v6h-6 M3 17a9 9 0 0 1 15-6.7L21 13",
        ["arrow"] = "M7 17L17 7 M7 7h10v10",
        ["pen"] = "M12 20h9 M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z",
        ["marker"] = "M9 11l-6 6v3h9l3-3 M22 12l-4.6 4.6a2 2 0 0 1-2.8 0l-5.2-5.2a2 2 0 0 1 0-2.8L14 4",
        ["square"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z",
        ["circle"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z",
        ["text"] = "M4 7V4h16v3 M9 20h6 M12 4v16",
        ["step"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M10 8l2-1v10",
        ["flip"] = "M12 3v18 M16 7l4 5-4 5 M8 7l-4 5 4 5",
        ["log"] = "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M16 13H8 M16 17H8 M10 9H8",
        ["power"] = "M18.36 6.64a9 9 0 1 1-12.73 0 M12 2v10",
        ["recipe"] = "M13 2L3 14h9l-1 8 10-12h-9l1-8z",
        ["terminal"] = "M4 17l6-6-6-6 M12 19h8",
        ["rename"] = "M8 4h6 M11 4v16 M8 20h6 M7 8H4a2 2 0 0 0-2 2v4a2 2 0 0 0 2 2h3 M15 8h5a2 2 0 0 1 2 2v4a2 2 0 0 1-2 2h-5",
        ["phone"] = "M7 2h10a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z M12 18h.01",
        ["shelf"] = "M22 12h-6l-2 3h-4l-2-3H2 M5.5 5.1L2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.5-6.9A2 2 0 0 0 16.8 4H7.2a2 2 0 0 0-1.7 1.1z",
        ["plugin"] = "M9 7V2 M15 7V2 M6 7h12v5a6 6 0 0 1-12 0z M12 18v4",
        ["star"] = "M12 2l3.1 6.3 6.9 1-5 4.9 1.2 6.8-6.2-3.3L5.8 21 7 14.2 2 9.3l6.9-1z",
        ["left"] = "M15 18l-6-6 6-6", ["right"] = "M9 18l6-6-6-6",
        ["down"] = "M6 9l6 6 6-6",
        ["up"] = "M18 15l-6-6-6 6",
        ["plus"] = "M12 5v14 M5 12h14",
    };

    static readonly Dictionary<string, Geometry> Cache = [];

    public static Geometry? Get(string? key)
    {
        if (key == null || !Paths.TryGetValue(key, out var d)) return null;
        if (!Cache.TryGetValue(key, out var g)) Cache[key] = g = Geometry.Parse(d);
        return g;
    }

    /// <summary>Draw an icon centred on <paramref name="c"/> at <paramref name="size"/> px.</summary>
    public static void Draw(DrawingContext dc, string? key, Point c, double size, IBrush brush, double weight = 2)
    {
        var g = Get(key);
        if (g == null) return;
        double s = size / 24.0;
        var m = Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(s, s) * Matrix.CreateTranslation(c.X, c.Y);
        using (dc.PushTransform(m))
            dc.DrawGeometry(null, new Pen(brush, weight, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
    }
}

/// <summary>Icon as a control (toolbars, toasts).</summary>
public sealed class IconView : Avalonia.Controls.Control
{
    public string? Key { get; set; }
    public IBrush Brush { get; set; } = Brushes.White;
    public double Weight { get; set; } = 2;

    public override void Render(DrawingContext dc)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        Icons.Draw(dc, Key, new Point(Bounds.Width / 2, Bounds.Height / 2), size, Brush, Weight);
    }
}
