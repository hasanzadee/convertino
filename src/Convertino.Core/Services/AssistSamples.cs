namespace Convertino.Services;

/// <summary>Dev: what the pictures of the assistant's windows are made with.</summary>
public static class AssistSamples
{
    public static readonly string[] Requests = ["under 5 MB, without the GPS, in black and white", "поменьше, в чёрно-белом и убери метаданные", "make it look like a painting by the sea", "black and white, as a PDF with a password"];

    public static readonly (string? Question, Asking.Reply Reply)[] Talk =
    [
        (null, new("Договор аренды помещения между ООО «Лютик» и ИП Соколов А. В. Срок аренды — одиннадцать месяцев с 1 февраля 2026 года. Арендная плата — 1 850 манатов в месяц, залог равен двум месячным платежам.", [], "from 8 of 31 parts of the document, taken evenly", "Qwen3.5 4B", true)),
        ("Когда вернут залог и что для этого нужно сделать?", new("Залог возвращается в течение 14 дней после выезда, если помещение сдано без повреждений.", [("page 2", "Залог в размере двух месячных платежей возвращается в течение 14 дней после выезда"), ("page 3", "при отсутствии повреждений помещения и задолженности по оплате")], null, "Qwen3.5 4B", true, "Read for this: 11,600 of 274,594 characters (4%).")),
        ("Можно ли держать в квартире собаку?", new("Нет, держать собаку нельзя.", [("page 2", "Арендатор не вправе сдавать помещение в субаренду")], null, "Qwen3.5 4B", true, "Read for this: the whole text, 9,120 characters.", "the quotes don't speak of: собаку")),
        ("What is the landlord's phone number?", new("The document doesn't seem to say.", [], "The model gave an answer, but nothing in the file backs it, so it isn't shown.", "Qwen3.5 4B", false)),
    ];
}
